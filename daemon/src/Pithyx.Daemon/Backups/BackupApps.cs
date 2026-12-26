using System.Globalization;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Apps.Proxy;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files;
using Pithyx.Daemon.Storage;
using Pithyx.Daemon.Storage.Zfs;

namespace Pithyx.Daemon.Backups;

/// <summary>
/// The data of apps in versioned backups (#468, D436): an app's folder on the app pool with its volumes and, as
/// <see cref="ValuesFile"/>, what it keeps per user in the box's database; its program is not in it. A run snapshots it
/// between two states of the app, never during an update; a restore puts the whole state back while the backend is
/// stopped, and takes the old one again when the backend does not start with it.
/// </summary>
public sealed partial class BackupApps(
    AppRegistry registry,
    AppStorage storage,
    AppBackendRuntime runtime,
    AppBackends states,
    AppValueStore values,
    PoolInventory pools,
    ICommandRunner commands,
    TimeProvider time,
    ILogger<BackupApps> logger)
{
    /// <summary>The values of the app's users, written into its folder only while the snapshot is taken.</summary>
    public const string ValuesFile = "storage.json";

    /// <summary>Where a restore keeps the state it replaces until the app runs with the restored one.</summary>
    private const string OldFolder = "old";

    /// <summary>Beside <see cref="OldFolder"/> once the whole state from before is in it.</summary>
    private const string EmptiedMark = "emptied";

    /// <summary>How long a run waits for an install, update or restore of an app.</summary>
    public static readonly TimeSpan BusyTimeout = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan _busyPause = TimeSpan.FromSeconds(2);

    /// <summary>Every installed app, for choosing.</summary>
    public IReadOnlyList<BackupAppOption> Options() => [.. registry.Apps.Values.Select(app =>
    {
        var dataset = registry.Pool is { } pool ? pools.Current.Datasets.FirstOrDefault(candidate => candidate.Name == ZfsPlans.AppDataset(pool, app.Id)) : null;
        var summary = AppRegistry.Summary(app);
        return new BackupAppOption(app.Id, summary.Name, summary.Icon, registry.IsAvailable(app.Id), dataset?.ReferencedBytes);
    })];

    /// <summary>The app pool, or null before the first install.</summary>
    public string? Pool => registry.Pool;

    public bool IsInstalled(string appId) => registry.Find(appId) is not null;

    /// <summary>The installed apps whose folders are there now, as places of a version's entries.</summary>
    public IReadOnlyList<BackupShareRoot> Roots() => [.. registry.Apps.Keys
        .Select(id => RootOf(id) is { } root ? new BackupShareRoot(0, BackupRestorePaths.AppName(id), root, id) : null)
        .OfType<BackupShareRoot>()];

    /// <summary>
    /// The folder and dataset of an app, or null for one that was removed with its data: nothing is left to back up.
    /// Throws when it is installed but its pool is away.
    /// </summary>
    public (string Root, string Dataset)? Locate(string appId)
    {
        if (registry.Pool is { } pool && storage.RootOf(pool, appId) is { } root)
        {
            return (root.TrimEnd('/'), ZfsPlans.AppDataset(pool, appId));
        }
        if (registry.Find(appId) is null && registry.Pool is { } there && storage.Unavailable(pools.Current, there) is null)
        {
            LogGone(appId);
            return null;
        }
        throw new PithyxException(ErrorCodes.BackupSourceUnavailable, new Dictionary<string, object?>
        {
            ["share"] = BackupRestorePaths.AppName(appId),
            ["reason"] = "unavailable",
            ["path"] = "",
        });
    }

    /// <summary>What a run leaves out of an app: its program, and what its manifest says it can rebuild (D391). restic patterns.</summary>
    public IEnumerable<string> Excludes(string appId, string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var folder = BackupJobRules.EscapePattern(root);
        string[] program = [AppStorage.VersionsFolder, AppStorage.CurrentLink, AppStorage.RunFolder, BackupJobService.StagingPrefix + "*"];
        return program.Concat(Hints(appId) is { } hints && hints.TryGetProperty("exclude", out var exclude)
                ? exclude.EnumerateArray().Select(path => AppStorage.VolumesFolder + "/" + BackupJobRules.EscapePattern(path.GetString()!))
                : [])
            .Select(path => folder + "/" + path);
    }

    /// <summary>
    /// Holds the apps while a run takes its snapshots: none is installed, updated or restored meanwhile, their users'
    /// values lie in their folders, and the backends stop whose manifest asks for it. Disposing lets them go on; the
    /// supervisor starts the stopped ones again.
    /// </summary>
    public async Task<IAsyncDisposable> HoldAsync(IReadOnlyList<string> appIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(appIds);
        var hold = new Hold(this);
        try
        {
            await BeginAllAsync(hold.Apps, appIds, cancellationToken);
            foreach (var appId in hold.Apps)
            {
                var root = RootOf(appId) ?? throw new PithyxException(ErrorCodes.BackupSourceUnavailable, new Dictionary<string, object?>
                {
                    ["share"] = BackupRestorePaths.AppName(appId),
                    ["reason"] = "unavailable",
                    ["path"] = "",
                });
                await FinishInterruptedAsync(appId, root);
                await WriteValuesAsync(appId, root, cancellationToken);
                if (states.IsRunning(appId) && Hints(appId) is { } hints && hints.TryGetProperty("stop", out var stop) && stop.GetBoolean())
                {
                    await runtime.StopAsync(appId, registry.Pool, cancellationToken);
                }
            }
            return hold;
        }
        catch
        {
            await hold.DisposeAsync();
            throw;
        }
    }

    /// <summary>Takes all the apps at once; while one is busy it holds none, so the others go on.</summary>
    private async Task BeginAllAsync(List<string> begun, IReadOnlyList<string> appIds, CancellationToken cancellationToken)
    {
        var until = time.GetUtcNow() + BusyTimeout;
        while (true)
        {
            var busy = appIds.FirstOrDefault(registry.IsBusy);
            if (busy is null)
            {
                foreach (var appId in appIds)
                {
                    if (!registry.TryBegin(appId))
                    {
                        busy = appId;
                        break;
                    }
                    begun.Add(appId);
                }
            }
            if (busy is null)
            {
                return;
            }
            begun.ForEach(registry.End);
            begun.Clear();
            if (time.GetUtcNow() >= until)
            {
                throw new PithyxException(ErrorCodes.AppAppBusy, new Dictionary<string, object?> { ["id"] = busy });
            }
            await Task.Delay(_busyPause, time, cancellationToken);
        }
    }

    /// <summary>Throws unless the app is installed and its folder is there, so its data can be put back.</summary>
    public void RequireRestorable(string appId)
    {
        if (registry.Find(appId) is null || RootOf(appId) is null || registry.FilesMissing(appId))
        {
            throw new PithyxException(ErrorCodes.BackupAppNotInstalled, new Dictionary<string, object?> { ["id"] = appId });
        }
    }

    /// <summary>
    /// Puts an app's state of a version in place of the one now. <paramref name="fill"/> restores the app's folder into
    /// the staging folder it gets and returns it there, or null when the version has nothing of it. A backend that does
    /// not start with the restored data gets the data from before back.
    /// </summary>
    public async Task RestoreAsync(string appId, string stagingName, Func<SafeFileHandle, Task<SafeFileHandle?>> fill, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fill);
        if (!registry.TryBegin(appId))
        {
            throw new PithyxException(ErrorCodes.AppAppBusy, new Dictionary<string, object?> { ["id"] = appId });
        }
        try
        {
            RequireRestorable(appId);
            var app = registry.Find(appId)!;
            var pool = registry.Pool!;
            var rootPath = RootOf(appId)!;
            await FinishInterruptedAsync(appId, rootPath);
            using var root = LinuxFs.OpenRoot(rootPath);
            using var staging = BackupJobService.MakeStaging(root, stagingName);
            var undoing = false;
            try
            {
                using var restored = await fill(staging) ?? throw new PithyxException(ErrorCodes.FsEntryNotFound);
                var held = FileService.TryStat(restored, AppStorage.VolumesFolder)?.Kind == FsKind.Folder;
                using var incoming = held ? OpenFolder(restored, AppStorage.VolumesFolder) : null;
                // Read before anything is replaced, so what cannot be read leaves the app as it is.
                var kept = await ReadValuesAsync(appId, restored, cancellationToken);
                if (incoming is not null)
                {
                    await AdoptAsync(app, incoming, cancellationToken);
                }
                Directory.CreateDirectory(Path.Combine(rootPath, AppStorage.VolumesFolder));
                using var volumes = OpenFolder(root, AppStorage.VolumesFolder);
                var backend = BackendApp.Of(app);
                if (backend.HasBackend)
                {
                    await runtime.StopAsync(appId, pool, cancellationToken);
                    states.SetStatus(appId, AppBackends.Updating);
                }
                LinuxFs.MakeDirectory(staging, OldFolder, 0x1C0);
                using var old = OpenFolder(staging, OldFolder);
                try
                {
                    MoveAll(volumes, old);
                    LinuxFs.MakeDirectory(staging, EmptiedMark, 0x1C0);
                    if (incoming is not null)
                    {
                        MoveAll(incoming, volumes);
                    }
                    if (backend.HasBackend && app.Enabled && AppBackendRuntime.UnmappedRequired(backend).Count == 0)
                    {
                        await runtime.StartAsync(pool, backend, null, cancellationToken);
                    }
                }
                catch (Exception exception)
                {
                    LogRestoreUndone(exception, appId);
                    undoing = true;
                    await StopQuietlyAsync(appId, pool);
                    PutBack(staging, volumes, old);
                    undoing = false;
                    if (exception is OperationCanceledException)
                    {
                        throw;
                    }
                    throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?>
                    {
                        ["reason"] = "app_start",
                        ["id"] = appId,
                    }, exception);
                }
                if (kept is not null)
                {
                    var (users, unknown) = await values.ImportAsync(appId, kept, CancellationToken.None);
                    LogValuesRestored(appId, users, unknown);
                }
                // From here on a restart leaves the restored state.
                LinuxFs.Rename(staging, OldFolder, staging, OldFolder + "-done");
                LogRestored(appId);
            }
            finally
            {
                // While the state from before is not back whole, the next run or start puts it back.
                if (!undoing)
                {
                    RemoveTree(root, stagingName);
                }
            }
        }
        finally
        {
            registry.End(appId);
        }
    }

    /// <summary>After a restart, once the pools are read: puts the data back of apps whose restore was cut off.</summary>
    public async Task RecoverAsync(CancellationToken cancellationToken)
    {
        await PoolsReadAsync(cancellationToken);
        foreach (var appId in registry.Apps.Keys)
        {
            if (RootOf(appId) is not { } root || !Leftovers(root).Any())
            {
                continue;
            }
            var begun = new List<string>();
            try
            {
                await BeginAllAsync(begun, [appId], cancellationToken);
                await FinishInterruptedAsync(appId, root);
            }
            catch (Exception exception) when (exception is FsError or IOException or UnauthorizedAccessException or PithyxException)
            {
                LogRecoverFailed(exception, appId);
            }
            finally
            {
                begun.ForEach(registry.End);
            }
        }
    }

    private async Task PoolsReadAsync(CancellationToken cancellationToken)
    {
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged()
        {
            if (pools.Available)
            {
                read.TrySetResult();
            }
        }
        pools.Changed += OnChanged;
        try
        {
            OnChanged();
            await read.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            pools.Changed -= OnChanged;
        }
    }

    /// <summary>
    /// Undoes a restore the daemon did not finish: its staging folder still holds the state from before. The caller holds
    /// the app.
    /// </summary>
    private async Task FinishInterruptedAsync(string appId, string rootPath)
    {
        foreach (var leftover in Leftovers(rootPath).ToList())
        {
            var name = Path.GetFileName(leftover);
            using var root = LinuxFs.OpenRoot(rootPath);
            using (var staging = OpenFolder(root, name))
            {
                if (FileService.TryStat(staging, OldFolder)?.Kind == FsKind.Folder)
                {
                    await runtime.StopAsync(appId, registry.Pool, CancellationToken.None);
                    using var volumes = OpenFolder(root, AppStorage.VolumesFolder);
                    using var old = OpenFolder(staging, OldFolder);
                    PutBack(staging, volumes, old);
                    LogPutBack(appId);
                }
            }
            RemoveTree(root, name);
        }
        File.Delete(Path.Combine(rootPath, ValuesFile));
    }

    private static IEnumerable<string> Leftovers(string root) => Directory.EnumerateDirectories(root, BackupJobService.StagingPrefix + "*");

    /// <summary>
    /// Moves the state from before back. Without <see cref="EmptiedMark"/> a part of it never left its place, so only
    /// what stands in the way of an entry goes.
    /// </summary>
    private static void PutBack(SafeFileHandle staging, SafeFileHandle volumes, SafeFileHandle old)
    {
        const string Failed = "failed";
        if (FileService.TryStat(staging, Failed) is null)
        {
            LinuxFs.MakeDirectory(staging, Failed, 0x1C0);
        }
        using var aside = OpenFolder(staging, Failed);
        if (FileService.TryStat(staging, EmptiedMark) is not null)
        {
            // Without the mark a second try after a failure in between takes nothing away that is back already.
            MoveAll(volumes, aside);
            LinuxFs.Unlink(staging, EmptiedMark, folder: true);
        }
        foreach (var (name, _) in LinuxFs.ReadNames(old))
        {
            if (FileService.TryStat(volumes, name) is not null)
            {
                LinuxFs.Rename(volumes, name, aside, name);
            }
            LinuxFs.Rename(old, name, volumes, name);
        }
    }

    private static void MoveAll(SafeFileHandle from, SafeFileHandle to)
    {
        foreach (var (name, _) in LinuxFs.ReadNames(from))
        {
            LinuxFs.Rename(from, name, to, name);
        }
    }

    /// <summary>Gives the restored volumes the app's uid when it had another one, as on another box or after a new install.</summary>
    private async Task AdoptAsync(InstalledApp app, SafeFileHandle volumes, CancellationToken cancellationToken)
    {
        // An app that runs as root in its containers has the same uids on every box.
        if (app.Manifest.TryGetProperty("backend", out var backend) && backend.TryGetProperty("root", out var asRoot) && asRoot.GetBoolean())
        {
            return;
        }
        var owners = LinuxFs.ReadNames(volumes)
            .Select(entry => (long)LinuxFs.Stat(volumes, entry.Name).Uid)
            .Where(uid => uid != app.Uid && uid is >= Users.UidAllocator.MinAppUid and <= Users.UidAllocator.MaxAppUid)
            .Distinct();
        var folder = string.Create(CultureInfo.InvariantCulture, $"/proc/{Environment.ProcessId}/fd/{volumes.DangerousGetHandle()}/.");
        foreach (var owner in owners)
        {
            string[][] changes =
            [
                [string.Create(CultureInfo.InvariantCulture, $"--from=:{owner}"), string.Create(CultureInfo.InvariantCulture, $":{app.Uid}")],
                [string.Create(CultureInfo.InvariantCulture, $"--from={owner}"), string.Create(CultureInfo.InvariantCulture, $"{app.Uid}")],
            ];
            foreach (var change in changes)
            {
                var result = await commands.RunAsync(new CommandRequest("chown", ["-R", "-h", "-P", .. change, "--", folder], Users.ShareAcls.WalkTimeout), cancellationToken);
                if (result.ExitCode != 0)
                {
                    throw new PithyxException(ErrorCodes.StorageCommandFailed, new Dictionary<string, object?> { ["command"] = "chown", ["exitCode"] = result.ExitCode });
                }
            }
        }
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>?> ReadValuesAsync(string appId, SafeFileHandle restored, CancellationToken cancellationToken)
    {
        if (FileService.TryStat(restored, ValuesFile)?.Kind != FsKind.File)
        {
            return null;
        }
        try
        {
            using var file = LinuxFs.OpenBeneath(restored, ValuesFile, LinuxFs.ReadOnly | LinuxFs.NoFollow);
            await using var stream = new FileStream(file, FileAccess.Read, 1, isAsync: false);
            return await AppValueStore.ReadExportAsync(stream, cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?> { ["reason"] = "app_errors", ["count"] = 1, ["id"] = appId }, exception);
        }
    }

    private async Task WriteValuesAsync(string appId, string root, CancellationToken cancellationToken)
    {
        var path = Path.Combine(root, ValuesFile);
        File.Delete(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (OperatingSystem.IsLinux())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        await using var stream = new FileStream(path, options);
        await values.ExportAsync(appId, stream, cancellationToken);
    }

    private async Task StopQuietlyAsync(string appId, string pool)
    {
        try
        {
            await runtime.StopAsync(appId, pool, CancellationToken.None);
        }
#pragma warning disable CA1031 // The data goes back whatever the containers do.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogRecoverFailed(exception, appId);
        }
    }

    private void RemoveTree(SafeFileHandle root, string name)
    {
        try
        {
            TrashService.RemoveTree(root, name);
        }
        catch (Exception exception) when (exception is FsError or PithyxException)
        {
            LogLeft(exception, name);
        }
    }

    private string? RootOf(string appId) => registry.Pool is { } pool ? storage.RootOf(pool, appId)?.TrimEnd('/') : null;

    private JsonElement? Hints(string appId) =>
        registry.Find(appId) is { } app && app.Manifest.TryGetProperty("backend", out var backend) && backend.TryGetProperty("backup", out var hints) ? hints : null;

    private static SafeFileHandle OpenFolder(SafeFileHandle root, string name) =>
        LinuxFs.OpenBeneath(root, name, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);

    private void Release(List<string> appIds)
    {
        foreach (var appId in appIds)
        {
            try
            {
                if (RootOf(appId) is { } root)
                {
                    File.Delete(Path.Combine(root, ValuesFile));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The next run writes it anew.
                LogRecoverFailed(exception, appId);
            }
            registry.End(appId);
        }
        appIds.Clear();
    }

    private sealed class Hold(BackupApps owner) : IAsyncDisposable
    {
        public List<string> Apps { get; } = [];

        public ValueTask DisposeAsync()
        {
            owner.Release(Apps);
            return ValueTask.CompletedTask;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "App {AppId} was removed with its data; its backup goes on without it")]
    private partial void LogGone(string appId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restored the data of app {AppId}")]
    private partial void LogRestored(string appId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restored what app {AppId} keeps for {Users} users; {Unknown} are not on this box")]
    private partial void LogValuesRestored(string appId, int users, int unknown);

    [LoggerMessage(Level = LogLevel.Warning, Message = "App {AppId} did not run with the restored data and gets its data from before back")]
    private partial void LogRestoreUndone(Exception exception, string appId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A restore of app {AppId} was cut off; the app has its data from before again")]
    private partial void LogPutBack(string appId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleaning up after the backup or restore of app {AppId} failed")]
    private partial void LogRecoverFailed(Exception exception, string appId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Restore folder {Name} of an app could not be removed")]
    private partial void LogLeft(Exception exception, string name);
}
