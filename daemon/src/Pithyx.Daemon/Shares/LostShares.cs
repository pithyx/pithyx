using Dapper;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Storage;
using Pithyx.Daemon.Storage.Zfs;
using Pithyx.Daemon.Users;

namespace Pithyx.Daemon.Shares;

/// <summary>
/// Makes the dataset of a shared folder or home again that Pithyx knows but its pool does not have (D435): a box
/// installed again with its configuration backup knows every shared folder, while its new pool of the same name is
/// empty. Only a restore from a backup into the original place asks for it.
/// </summary>
public sealed partial class LostShares(
    SqliteConnectionFactory connections,
    ICommandRunner commands,
    PoolInventory pools,
    SystemStateService state,
    Homes homes,
    ShareAcls acls,
    ShareChanges changes,
    ILogger<LostShares> logger)
{
    /// <summary>
    /// Whether the dataset can be made again at <paramref name="path"/>: its pool is there and writable, has the parent
    /// for shared folders or homes, and lacks only this one. Pure.
    /// </summary>
    public static bool CanMake(string dataset, string path, PoolList pools)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(pools);
        var slash = dataset.LastIndexOf('/');
        var pool = pools.Pools.FirstOrDefault(candidate => candidate.Name == dataset.Split('/')[0]);
        if (pool is not { State: "ONLINE" or "DEGRADED", ReadOnly: false } || pools.Datasets.Any(candidate => candidate.Name == dataset))
        {
            return false;
        }
        var parent = dataset[..slash];
        // The shares dataset does not mount itself but hands its mount point down (D100).
        return (parent == $"{pool.Name}/pithyx/shares" || parent == HomePlans.HomesDataset(pool.Name))
            && pools.Datasets.FirstOrDefault(candidate => candidate.Name == parent) is { MountPoint: { } root, KeyStatus: null or "available" }
            && $"{root.TrimEnd('/')}/{dataset[(slash + 1)..]}" == path;
    }

    /// <summary>
    /// Checks that the shared folder or home at <paramref name="path"/> can be written, or could be after making it
    /// again, which <paramref name="make"/> does. Throws <see cref="ErrorCodes.FsShareUnavailable"/> otherwise.
    /// </summary>
    public async Task EnsureAsync(string path, bool make, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<(string Name, string? Dataset, long Home, long? Uid)?>(new CommandDefinition(
            "SELECT shares.name, shares.dataset, shares.home, users.uid FROM shares LEFT JOIN users ON users.id = shares.home_user_id WHERE shares.path = @path",
            new { path },
            cancellationToken: cancellationToken));
        if (row is not { Dataset: { } dataset } share)
        {
            return;
        }
        await state.RefreshPoolsAsync(cancellationToken);
        if (ShareAvailability.Reason(dataset, pools.Current, pools.Available) is not { } reason)
        {
            return;
        }
        if (!CanMake(dataset, path, pools.Current))
        {
            throw Unavailable(share.Name, reason);
        }
        if (!make)
        {
            return;
        }
        var parts = dataset.Split('/');
        if (share.Home == 1)
        {
            await homes.MakeAsync(parts[0], parts[^1], share.Uid ?? 0, cancellationToken);
        }
        else
        {
            foreach (var step in ZfsPlans.CreateShareDataset(parts[0], parts[^1]))
            {
                await commands.RunAsync(step.Command, cancellationToken);
            }
        }
        await state.RefreshPoolsAsync(cancellationToken);
        if (ShareAvailability.Reason(dataset, pools.Current, pools.Available) is { } still)
        {
            throw Unavailable(share.Name, still);
        }
        LogMade(share.Name, dataset);
        await acls.ReconcileAsync(cancellationToken);
        await homes.ReconcileAsync(cancellationToken);
        changes.Announce();
    }

    private static PithyxException Unavailable(string name, string reason) => new(ErrorCodes.FsShareUnavailable, new Dictionary<string, object?>
    {
        ["name"] = name.StartsWith(Homes.RowPrefix, StringComparison.Ordinal) ? $"{Homes.AllName}/{name[Homes.RowPrefix.Length..]}" : name,
        ["reason"] = reason,
    });

    [LoggerMessage(Level = LogLevel.Information, Message = "Made the folder of {Share} again as dataset {Dataset}, since its pool did not have it any more")]
    private partial void LogMade(string share, string dataset);
}
