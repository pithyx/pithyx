using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Jobs;

namespace Pithyx.Daemon.Backups;

/// <summary>Where a job's repository is and how it is opened.</summary>
/// <param name="Endpoint">The target's server and how the box signs in.</param>
/// <param name="RemotePath">The repository's folder on the server.</param>
/// <param name="Key">The repository's key.</param>
/// <param name="UploadLimitKib">0 for none.</param>
/// <param name="DownloadLimitKib">0 for none.</param>
/// <param name="CacheDir">restic's cache on a pool; null for none.</param>
public sealed record ResticRepository(TargetEndpoint Endpoint, string RemotePath, string Key, int UploadLimitKib = 0, int DownloadLimitKib = 0, string? CacheDir = null);

/// <summary>
/// Runs restic through <see cref="ICommandRunner"/> (D415). The target's key, its known_hosts line and the repository's
/// key go to restic in a <see cref="KeyFolder"/>, removed after each call; nothing secret is on a command line. A target's
/// share is mounted for the call.
/// </summary>
public sealed class BackupRestic(ICommandRunner commands, BackupSmb smb)
{
    public static readonly TimeSpan SetupTimeout = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan BackupTimeout = TimeSpan.FromDays(7);
    public static readonly TimeSpan PruneTimeout = TimeSpan.FromHours(24);
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromDays(2);
    public static readonly TimeSpan StatsTimeout = TimeSpan.FromHours(1);
    public static readonly TimeSpan MountTimeout = TimeSpan.FromDays(1);
    public static readonly TimeSpan RestoreTimeout = TimeSpan.FromDays(7);

    /// <summary>Makes a new repository. Throws <see cref="ErrorCodes.BackupRepositoryExists"/> or a connection error.</summary>
    public async Task InitAsync(ResticRepository repository, CancellationToken cancellationToken)
    {
        var result = await RunAsync(repository, ResticCommands.Init, null, SetupTimeout, null, cancellationToken);
        if (ResticOutput.Failure(result.ExitCode, result.StandardError, repository.RemotePath) is { } error)
        {
            throw error;
        }
    }

    /// <summary>Opens an existing repository. Throws <see cref="ErrorCodes.BackupRepositoryNotFound"/>, <see cref="ErrorCodes.BackupRepositoryWrongKey"/> or a connection error.</summary>
    public async Task VerifyAsync(ResticRepository repository, CancellationToken cancellationToken)
    {
        var result = await RunAsync(repository, ResticCommands.Verify, null, SetupTimeout, null, cancellationToken);
        if (ResticOutput.Failure(result.ExitCode, result.StandardError, repository.RemotePath) is { } error)
        {
            throw error;
        }
    }

    /// <summary>Backs up <paramref name="paths"/> with the snapshots mounted over them; restic's lines go to <paramref name="report"/>.</summary>
    public async Task<CommandResult> BackupAsync(
        ResticRepository repository,
        IReadOnlyList<SnapshotMount> mounts,
        IReadOnlyList<string> paths,
        IReadOnlyList<string> excludes,
        ResticReport report,
        Action onProgress,
        CancellationToken cancellationToken)
    {
        var host = Environment.MachineName;
        return await RunAsync(
            repository,
            global => ResticCommands.Backup(global, paths, excludes, host),
            mounts,
            BackupTimeout,
            line =>
            {
                if (ResticOutput.Read(line, report))
                {
                    onProgress();
                }
            },
            cancellationToken,
            report);
    }

    /// <summary>Applies the retention; null when it keeps everything.</summary>
    public async Task<CommandResult?> ForgetAsync(ResticRepository repository, BackupRetention retention, CancellationToken cancellationToken)
    {
        if (ResticCommands.Forget([], retention) is null)
        {
            return null;
        }
        return await RunAsync(repository, global => ResticCommands.Forget(global, retention)!, null, PruneTimeout, null, cancellationToken);
    }

    /// <summary>What the repository takes on the target; null when restic could not tell.</summary>
    public async Task<long?> StatsAsync(ResticRepository repository, CancellationToken cancellationToken)
    {
        try
        {
            var result = await RunAsync(repository, ResticCommands.Stats, null, StatsTimeout, null, cancellationToken);
            return result.ExitCode == 0 ? ResticOutput.RepositoryBytes(result.StandardOutput) : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>Every version in the repository. Throws a connection or repository error.</summary>
    public async Task<IReadOnlyList<ResticSnapshot>> SnapshotsAsync(ResticRepository repository, CancellationToken cancellationToken)
    {
        var result = await RunAsync(repository, ResticCommands.Snapshots, null, SetupTimeout, null, cancellationToken);
        if (ResticOutput.Failure(result.ExitCode, result.StandardError, repository.RemotePath) is { } error)
        {
            throw error;
        }
        return ResticVersions.Snapshots(result.StandardOutput)
            ?? throw new PithyxException(ErrorCodes.BackupRunFailed, new Dictionary<string, object?> { ["reason"] = "output" });
    }

    /// <summary>The listing of the versions as restic gives it, for a repository that may be damaged.</summary>
    public async Task<CommandResult> ListVersionsAsync(ResticRepository repository, CancellationToken cancellationToken) =>
        await RunAsync(repository, ResticCommands.Snapshots, null, SetupTimeout, null, cancellationToken);

    /// <summary>What changed between two versions; null when restic could not tell.</summary>
    public async Task<ResticDiff?> DiffAsync(ResticRepository repository, string from, string to, CancellationToken cancellationToken)
    {
        try
        {
            var result = await RunAsync(repository, global => ResticCommands.Diff(global, from, to), null, StatsTimeout, null, cancellationToken);
            return result.ExitCode == 0 ? ResticVersions.Diff(result.StandardOutput) : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>Hands every line of a version's listing to <paramref name="onLine"/> (<see cref="ResticVersions.Name"/>).</summary>
    public async Task<CommandResult> ListNamesAsync(ResticRepository repository, string snapshot, Action<string> onLine, CancellationToken cancellationToken) =>
        await RunAsync(repository, global => ResticCommands.List(global, snapshot), null, StatsTimeout, onLine, cancellationToken);

    /// <summary>Hands every line of what changed between two versions to <paramref name="onLine"/> (<see cref="ResticVersions.Name"/>).</summary>
    public async Task<CommandResult> DiffNamesAsync(ResticRepository repository, string from, string to, Action<string> onLine, CancellationToken cancellationToken) =>
        await RunAsync(repository, global => ResticCommands.Diff(global, from, to), null, StatsTimeout, onLine, cancellationToken);

    /// <summary>Protects a version or releases it. Returns its new id, or null when restic changed nothing. Throws a connection or repository error.</summary>
    public async Task<string?> ProtectAsync(ResticRepository repository, string snapshot, bool protect, CancellationToken cancellationToken)
    {
        var result = await RunAsync(repository, global => ResticCommands.Protect(global, snapshot, protect), null, SetupTimeout, null, cancellationToken);
        if (ResticOutput.Failure(result.ExitCode, result.StandardError, repository.RemotePath) is { } error)
        {
            throw error;
        }
        return ResticVersions.TagChanged(result.StandardOutput);
    }

    /// <summary>
    /// Mounts every version below <paramref name="mountpoint"/> and serves it until <paramref name="cancellationToken"/>
    /// stops restic, which unmounts; <paramref name="onReady"/> runs once the mount is there. The keys stay in their
    /// folder while the mount serves.
    /// </summary>
    public async Task<CommandResult> MountAsync(ResticRepository repository, string mountpoint, Action onReady, CancellationToken cancellationToken) =>
        await RunAsync(
            repository,
            global => ResticCommands.Mount(global, mountpoint),
            null,
            MountTimeout,
            line =>
            {
                if (line.Contains(ResticCommands.MountReady, StringComparison.Ordinal))
                {
                    onReady();
                }
            },
            cancellationToken);

    /// <summary>
    /// Restores <paramref name="paths"/> of a version below <paramref name="target"/>; restic's errors go to
    /// <paramref name="report"/>. restic restores nothing when the index lacks the data of a single file, so it then
    /// runs again without those files, which are reported like the damaged ones.
    /// </summary>
    public async Task<CommandResult> RestoreAsync(
        ResticRepository repository,
        string snapshot,
        string target,
        IReadOnlyList<string> paths,
        ResticReport report,
        Action<JobProgress> onProgress,
        CancellationToken cancellationToken)
    {
        Task<CommandResult> RunWithoutAsync(IReadOnlyList<string> without) => RunAsync(
            repository,
            global => ResticCommands.Restore(global, snapshot, target, paths, without),
            null,
            RestoreTimeout,
            line =>
            {
                if (ResticOutput.RestoreProgress(line) is { } progress)
                {
                    onProgress(progress);
                }
            },
            cancellationToken,
            report);
        var result = await RunWithoutAsync([]);
        if (result.ExitCode == 0 || !ResticOutput.StoppedAtLost(result.StandardError))
        {
            return result;
        }
        var (_, versions) = await FindLostAsync(repository, snapshot, cancellationToken);
        // restic goes on by itself after a folder it cannot read.
        var lost = versions
            .SelectMany(version => version.Entries)
            .Where(entry => !entry.Folder && paths.Any(path => entry.Path == path || entry.Path.StartsWith(path.TrimEnd('/') + "/", StringComparison.Ordinal)))
            .Select(entry => entry.Path)
            .ToList();
        if (lost.Count == 0 || ResticCommands.Fitting(lost).Count < lost.Count)
        {
            return result;
        }
        report.Warnings = 0;
        report.WarningItems.Clear();
        result = await RunWithoutAsync(lost);
        if (result.ExitCode != 0 && report.Warnings == 0)
        {
            return result;
        }
        report.Warnings += lost.Count;
        report.WarningItems.AddRange(lost.Take(report.MaxWarningItems - report.WarningItems.Count).Select(path => new ResticUnreadable(path, ResticOutput.LostMessage)));
        return result;
    }

    /// <summary>
    /// Reads one file of a version and compares it with the open file at <paramref name="original"/>, without writing it
    /// anywhere; without an original it is only read. The exit code is 1 for another content.
    /// </summary>
    public async Task<CommandResult> CompareAsync(ResticRepository repository, string snapshot, string path, string? original, CancellationToken cancellationToken) =>
        await RunAsync(
            repository,
            global => ResticCommands.Dump(global, snapshot, path),
            null,
            RestoreTimeout,
            null,
            cancellationToken,
            pipeTo: original is null ? new CommandRequest("wc", ["--bytes"]) : new CommandRequest("cmp", ["--silent", "--", "-", original]));

    /// <summary>Builds the repository's index again.</summary>
    public async Task<CommandResult> RepairIndexAsync(ResticRepository repository, CancellationToken cancellationToken) =>
        await RunAsync(repository, ResticCommands.RepairIndex, null, CheckTimeout, null, cancellationToken);

    /// <summary>What each version, or only <paramref name="snapshot"/>, misses in the repository. Folders only count when <see cref="ResticOutput.ReadFailed"/> says no.</summary>
    public async Task<(CommandResult Result, IReadOnlyList<ResticLostVersion> Versions)> FindLostAsync(ResticRepository repository, string? snapshot, CancellationToken cancellationToken)
    {
        var lost = new ResticLost();
        var result = await RunAsync(repository, global => ResticCommands.FindLost(global, snapshot), null, CheckTimeout, lost.Read, cancellationToken);
        return (result, lost.Versions);
    }

    /// <summary>Takes files and folders out of a version, which gets a new id.</summary>
    public async Task<CommandResult> TakeOutAsync(ResticRepository repository, string snapshot, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        await RunAsync(repository, global => ResticCommands.TakeOut(global, snapshot, paths), null, CheckTimeout, null, cancellationToken);

    /// <summary>Takes the intact parts out of damaged packs. restic leaves copies of them in its working folder, <paramref name="folder"/>.</summary>
    public async Task<CommandResult> RepairPacksAsync(ResticRepository repository, IReadOnlyList<string> packs, string folder, CancellationToken cancellationToken) =>
        await RunAsync(repository, global => ResticCommands.RepairPacks(global, packs), null, CheckTimeout, null, cancellationToken, workingFolder: folder);

    public async Task<CommandResult> CheckAsync(ResticRepository repository, int readPercent, ResticReport report, CancellationToken cancellationToken) =>
        await RunAsync(repository, global => ResticCommands.Check(global, readPercent), null, CheckTimeout, line => ResticOutput.Read(line, report), cancellationToken, report);

    private async Task<CommandResult> RunAsync(
        ResticRepository repository,
        Func<IReadOnlyList<string>, IReadOnlyList<string>> command,
        IReadOnlyList<SnapshotMount>? mounts,
        TimeSpan timeout,
        Action<string>? outputLine,
        CancellationToken cancellationToken,
        ResticReport? report = null,
        CommandRequest? pipeTo = null,
        string? workingFolder = null)
    {
        await using var share = repository.Endpoint is SmbEndpoint endpoint ? await smb.MountAsync(endpoint, cancellationToken) : null;
        if (share is { Result.ExitCode: not 0 })
        {
            return share.Result;
        }
        using var folder = new KeyFolder();
        var global = ResticCommands.Global(
            share is null
                ? ResticCommands.OverSftp(repository.RemotePath, BackupSsh.Options(folder, (SshEndpoint)repository.Endpoint))
                : ResticCommands.InFolder(share.Path, repository.RemotePath),
            folder.Write("repository", repository.Key),
            repository.UploadLimitKib,
            repository.DownloadLimitKib,
            repository.CacheDir);
        var env = ResticCommands.Env(command(global), inShare: share is not null);
        if (workingFolder is not null)
        {
            env = ["--chdir=" + workingFolder, .. env];
        }
        var request = mounts is null
            ? new CommandRequest("env", env, timeout, OutputLine: outputLine, Interruptible: true, PipeTo: pipeTo)
            : new CommandRequest("unshare", ResticCommands.InNamespace(mounts, ["env", .. env]), timeout, OutputLine: outputLine, Interruptible: true);
        var result = await commands.RunAsync(request, cancellationToken);
        if (result.ExitCode == ResticCommands.Locked)
        {
            // A run that was cut off leaves its lock behind for good. Only stale locks go, one in use stays.
            var unlock = await commands.RunAsync(new CommandRequest("env", ResticCommands.Env(ResticCommands.Unlock(global), inShare: share is not null), SetupTimeout, Interruptible: true), cancellationToken);
            if (unlock.ExitCode == 0)
            {
                result = await commands.RunAsync(request, cancellationToken);
            }
        }
        if (report is not null)
        {
            // restic prints its errors as JSON on stderr.
            foreach (var line in result.StandardError.Split('\n'))
            {
                ResticOutput.Read(line, report);
            }
        }
        return result;
    }
}
