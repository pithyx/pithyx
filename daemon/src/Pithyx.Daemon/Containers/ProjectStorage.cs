using System.Text.RegularExpressions;
using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Storage;
using Pithyx.Daemon.Storage.Zfs;

namespace Pithyx.Daemon.Containers;

/// <summary>
/// The datasets of the projects on the app pool: <c>&lt;pool&gt;/pithyx/projects/&lt;name&gt;</c>, mounted at
/// <c>/&lt;pool&gt;/.pithyx/projects/&lt;name&gt;</c> with <c>files/</c> (the Compose file, <c>.env</c> and what lies next to
/// them), <c>volumes/</c> (the named volumes) and <c>run/</c> (the file the box runs). In simulation a folder stands in.
/// </summary>
public sealed partial class ProjectStorage(ICommandRunner commands, PoolInventory pools, SystemStateService state, AppStorage apps, AppStorageOptions options)
{
    public const int MaxName = 50;

    public static bool IsName(string? name) => name is not null && name.Length <= MaxName && Name().IsMatch(name) && !name.StartsWith("pithyx-", StringComparison.Ordinal);

    /// <summary>Throws <see cref="ErrorCodes.AppPoolUnavailable"/> unless the pool can take projects now.</summary>
    public void RequirePool(string pool) => apps.RequirePool(pool);

    public string? Unavailable(string pool) => apps.Unavailable(pools.Current, pool);

    /// <summary>Where the project's dataset is mounted when it is.</summary>
    public string FolderOf(string pool, string name)
    {
        if (!IsName(name))
        {
            throw new ArgumentException($"Not a project name: {name}.", nameof(name));
        }
        return Path.Combine(options.UseZfs ? "/" : options.FolderRoot, pool, ".pithyx", "projects", name);
    }

    /// <summary>The project's folder while its dataset is mounted, or null.</summary>
    public string? RootOf(string pool, string name)
    {
        if (!options.UseZfs)
        {
            var folder = FolderOf(pool, name);
            return Directory.Exists(folder) ? folder : null;
        }
        return pools.Current.Datasets.FirstOrDefault(dataset => dataset.Name == ZfsPlans.ProjectDataset(pool, name)) is { Mounted: true, MountPoint: { } mountPoint } ? mountPoint : null;
    }

    /// <summary>Creates the project's dataset unless it exists (a removal that kept the data leaves it) and its folders.</summary>
    public async Task<string> EnsureAsync(string pool, string name, CancellationToken cancellationToken)
    {
        RequirePool(pool);
        if (options.UseZfs && !pools.Current.Datasets.Any(dataset => dataset.Name == ZfsPlans.ProjectDataset(pool, name)))
        {
            await RunAsync(ZfsPlans.CreateProjectDataset(pool, name), cancellationToken);
            await state.RefreshPoolsAsync(cancellationToken);
        }
        else if (!options.UseZfs)
        {
            Directory.CreateDirectory(FolderOf(pool, name));
        }
        var root = RootOf(pool, name) ?? throw new PithyxException(
            ErrorCodes.AppPoolUnavailable, new Dictionary<string, object?> { ["pool"] = pool, ["reason"] = "locked" });
        foreach (var folder in new[] { ProjectRewriter.FilesFolder, ProjectRewriter.VolumesFolder, ProjectRewriter.RunFolder })
        {
            Directory.CreateDirectory(Path.Combine(root, folder));
        }
        if (OperatingSystem.IsLinux())
        {
            // The rewritten file holds the values of .env.
            File.SetUnixFileMode(Path.Combine(root, ProjectRewriter.RunFolder), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return root;
    }

    /// <summary>Removes the project's dataset with its snapshots, or its folder in simulation.</summary>
    public async Task DestroyAsync(string pool, string name, CancellationToken cancellationToken)
    {
        if (!options.UseZfs)
        {
            if (RootOf(pool, name) is { } folder)
            {
                Directory.Delete(folder, recursive: true);
            }
            return;
        }
        if (pools.Current.Datasets.Any(dataset => dataset.Name == ZfsPlans.ProjectDataset(pool, name)))
        {
            var folder = RootOf(pool, name);
            await RunAsync(ZfsPlans.DestroyProjectDataset(pool, name), cancellationToken);
            await state.RefreshPoolsAsync(cancellationToken);
            // ZFS leaves the folder of a mount point that is not inherited.
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
    }

    private async Task RunAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        var result = await commands.RunAsync(request, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw StorageCommandError.Of(request.FileName, result);
        }
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
