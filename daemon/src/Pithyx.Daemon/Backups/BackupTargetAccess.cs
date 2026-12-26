using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Backups;

/// <summary>What a target needs for a connection, by its kind.</summary>
public abstract record TargetEndpoint;

/// <summary>The size of the file system behind a target's folder and what its user can still write, in bytes.</summary>
public sealed record TargetSpace(long TotalBytes, long FreeBytes);

/// <summary>What a target's connection test found: null for no error, and the space when the server reported it.</summary>
public sealed record TargetProbe(PithyxException? Error, TargetSpace? Space);

/// <summary>What the box does on a target beside restic, over SFTP (<see cref="BackupSsh"/>) or SMB (<see cref="BackupSmb"/>).</summary>
public sealed class BackupTargetAccess(BackupSsh ssh, BackupSmb smb)
{
    private const int SearchDepth = 2;
    private const int MaxSearchedFolders = 200;

    /// <summary>Connects, creates the folder if missing, writes and removes a test file, and asks for the space.</summary>
    public Task<TargetProbe> ProbeAsync(TargetEndpoint endpoint, string path, CancellationToken cancellationToken) =>
        endpoint is SmbEndpoint share ? smb.ProbeAsync(share, path, cancellationToken) : ssh.ProbeAsync((SshEndpoint)endpoint, path, cancellationToken);

    /// <summary>The space behind the target's folder; null when the server cannot be reached or does not report it.</summary>
    public Task<TargetSpace?> SpaceAsync(TargetEndpoint endpoint, string path, CancellationToken cancellationToken) =>
        endpoint is SmbEndpoint share ? smb.SpaceAsync(share, cancellationToken) : ssh.SpaceAsync((SshEndpoint)endpoint, path, cancellationToken);

    /// <summary>
    /// The restic repositories below a folder of the target, at most two folders deep, with how many versions each has.
    /// Throws the connection's error.
    /// </summary>
    public Task<IReadOnlyList<(string Path, int Versions)>> FindRepositoriesAsync(TargetEndpoint endpoint, string path, CancellationToken cancellationToken) =>
        endpoint is SmbEndpoint share ? smb.FindRepositoriesAsync(share, path, cancellationToken) : ssh.FindRepositoriesAsync((SshEndpoint)endpoint, path, cancellationToken);

    /// <summary>The config and key files of a restic repository by their path in it; empty when they cannot be read.</summary>
    public Task<IReadOnlyDictionary<string, byte[]>> GetRepositoryFilesAsync(TargetEndpoint endpoint, string repository, CancellationToken cancellationToken) =>
        endpoint is SmbEndpoint share ? smb.GetRepositoryFilesAsync(share, repository, cancellationToken) : ssh.GetRepositoryFilesAsync((SshEndpoint)endpoint, repository, cancellationToken);

    /// <summary>Writes files into a folder on the target, over what is there. Throws the connection's error or <see cref="ErrorCodes.BackupTargetNotWritable"/>.</summary>
    public Task PutFilesAsync(TargetEndpoint endpoint, string path, IReadOnlyDictionary<string, byte[]> files, CancellationToken cancellationToken) =>
        endpoint is SmbEndpoint share ? smb.PutFilesAsync(share, path, files, cancellationToken) : ssh.PutFilesAsync((SshEndpoint)endpoint, path, files, cancellationToken);

    /// <summary>Moves the file of a version whose id starts with <paramref name="id"/> to <c>damaged-&lt;id&gt;</c> beside restic's folders; false when that failed.</summary>
    public Task<bool> MoveVersionAwayAsync(TargetEndpoint endpoint, string repository, string id, CancellationToken cancellationToken) =>
        endpoint is SmbEndpoint share ? smb.MoveVersionAwayAsync(share, repository, id, cancellationToken) : ssh.MoveVersionAwayAsync((SshEndpoint)endpoint, repository, id, cancellationToken);

    /// <summary>
    /// What the messages of restic or its connection say about a target that could not be used: ssh's, or those of a
    /// share that did not mount or went away for good. Null when they name nothing of that.
    /// </summary>
    public static PithyxException? ConnectionFailure(string standardError) =>
        BackupSmb.MountFailure(standardError)
        ?? (BackupSmb.LostShare(standardError) ? BackupSsh.Unreachable("lost") : BackupSsh.ConnectionFailure(standardError));

    /// <summary>
    /// Looks for repositories with <paramref name="list"/>, which gives the names in each folder it gets, in their order.
    /// </summary>
    public static async Task<IReadOnlyList<(string Path, int Versions)>> SearchAsync(Func<List<string>, Task<List<(string Folder, IReadOnlySet<string> Names)>>> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var found = new List<string>();
        var folders = new List<string> { "" };
        for (var depth = 0; depth <= SearchDepth && folders.Count > 0; depth++)
        {
            var next = new List<string>();
            foreach (var (folder, names) in await list(folders))
            {
                if (names.Contains("config") && names.Contains("keys") && names.Contains("snapshots"))
                {
                    found.Add(folder);
                }
                else
                {
                    // Names BackupJobRules.CheckRepository would refuse cannot be connected anyway.
                    next.AddRange(names.Where(name => !name.StartsWith('.') && !name.Any(character => character is '"' or '\\' or ':' or '*' or '?' or '[')).Select(name => folder.Length == 0 ? name : folder + "/" + name));
                }
            }
            folders = [.. next.Take(MaxSearchedFolders)];
        }
        var versions = await list([.. found.Select(entry => (entry.Length == 0 ? "" : entry + "/") + "snapshots")]);
        return [.. found.Select((entry, index) => (entry, index < versions.Count ? versions[index].Names.Count : 0)).OrderBy(entry => entry.entry, StringComparer.OrdinalIgnoreCase)];
    }
}
