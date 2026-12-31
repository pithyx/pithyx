using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Microsoft.Win32.SafeHandles;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files;
using Pithyx.Daemon.Jobs;
using Pithyx.Daemon.Users;

namespace Pithyx.Daemon.Backups;

/// <summary>
/// Browsing and restoring versions (#395, D419). Browsing reads a <see cref="BackupBrowser"/> session's mount by
/// handles; a restore is a box job of the administrator that lets restic restore into a private folder of the target
/// share and then moves the entries in place with <see cref="BackupRestoreMerge"/>. The versions of server backups are
/// snapshots on the box and take the same way without a session (<see cref="CopyVersionAsync"/>).
/// </summary>
public sealed partial class BackupJobService
{
    public const string RestoreKind = "backup.restore";
    public const string VersionRestored = "backup.version.restored";
    public const string VersionDownloaded = "backup.version.downloaded";
    public const string VersionPreviewed = "backup.version.previewed";

    /// <summary>The most entries one restore takes.</summary>
    public const int MaxRestorePaths = 1000;

    /// <summary>The private folder a restore makes in the share; the job's id follows.</summary>
    public const string StagingPrefix = ".pithyx-restore-";

    /// <summary>How long looking at a file again counts as the same preview.</summary>
    private static readonly TimeSpan _previewWindow = TimeSpan.FromMinutes(10);

    /// <summary>When a user last looked at a file of a version, by user, version and path.</summary>
    private readonly ConcurrentDictionary<(long UserId, long VersionId, string Path), DateTimeOffset> _previewed = new();

    /// <summary>Restores going on, by job id; they hold off runs, checks, changes of versions and deleting the job.</summary>
    private readonly ConcurrentDictionary<long, int> _restoring = new();

    /// <summary>
    /// Opens a browse session of the job unless one is open: reads the versions again, so a session sees what the
    /// repository holds, and mounts it. Refused while a run or check goes on. A server backup needs no session.
    /// </summary>
    public async Task BrowseAsync(long id, CancellationToken cancellationToken)
    {
        JobRow row;
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            row = await RowAsync(connection, id, cancellationToken);
        }
        if (row.Kind == MirrorKind)
        {
            throw Unsupported("mirror");
        }
        if (row.Kind == PullKind)
        {
            _ = PullMount(row);
            return;
        }
        if (browser.IsOpen(id))
        {
            await browser.OpenAsync(id, _ => LocationAsync(row, null, cancellationToken), cancellationToken);
            return;
        }
        if (!_active.TryAdd(id, 0))
        {
            throw Busy(row.Name);
        }
        try
        {
            var cacheDir = await CacheDirOfAsync(row, cancellationToken);
            var location = await LocationAsync(row, cacheDir, cancellationToken);
            try
            {
                await SyncVersionsAsync(row, location, null, null, [], cancellationToken);
                await browser.OpenAsync(id, _ => Task.FromResult(location), cancellationToken);
            }
            catch (PithyxException error) when (error.Code.StartsWith("backup.target.", StringComparison.Ordinal))
            {
                await NoteConnectionFailureAsync(row.TargetId, error, CancellationToken.None);
                throw;
            }
        }
        finally
        {
            _active.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Runs a read of versions. When the browse session answers with an I/O error, it is ended, so the client's next one
    /// connects again (<see cref="BackupBrowser.BrokenAsync"/>).
    /// </summary>
    public async Task<T> ReadVersionsAsync<T>(long id, Func<Task<T>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        try
        {
            return await read();
        }
        catch (Exception exception) when ((exception as FsError ?? exception.InnerException as FsError)?.Errno is LinuxFs.EIO or LinuxFs.ENOTCONN && browser.IsOpen(id))
        {
            throw await browser.BrokenAsync(id);
        }
    }

    /// <summary>A folder of a version, with what changed against the version before. A box backup needs a browse session.</summary>
    public async Task<BackupFileList> FilesAsync(long id, long versionId, string? path, CancellationToken cancellationToken)
    {
        var name = BackupRestorePaths.Clean(path);
        var (version, previous, sources) = await VersionWithSourcesAsync(id, versionId, cancellationToken);
        using var root = OpenVersion(id, version);
        if (name.Length == 0 && version.Mount is null)
        {
            return new BackupFileList("", false, [.. sources
                .Select(source => StatBeneath(root, source.Path) is { } stat ? Entry(source.Name, stat, null) : null)
                .OfType<BackupFileEntry>()
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)]);
        }
        var stored = name.Length == 0 ? "/" : BackupRestorePaths.Stored(name, sources) ?? throw new PithyxException(ErrorCodes.FsEntryNotFound);
        using var folder = OpenStored(root, stored, LinuxFs.ReadOnly | LinuxFs.Directory);
        using var before = previous is null ? null : OpenVersion(id, previous);
        using var compared = before is null ? null : TryOpenStored(before, previous!.Sources, name);
        var entries = new List<BackupFileEntry>();
        foreach (var (entryName, _) in LinuxFs.ReadNames(folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stat = FileService.TryStat(folder, entryName);
            if (stat is null)
            {
                continue;
            }
            BackupChangeKind? change = null;
            if (before is not null)
            {
                var old = compared is null ? null : FileService.TryStat(compared, entryName);
                change = old is null ? BackupChangeKind.Added
                    : old.Kind != stat.Kind || old.Modified != stat.Modified || (stat.Kind == FsKind.File && old.Size != stat.Size) ? BackupChangeKind.Modified
                    : null;
            }
            entries.Add(Entry(entryName, stat, change));
        }
        return new BackupFileList(name, before is not null, [.. entries
            .OrderBy(entry => entry.Kind != BackupFileKind.Folder)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>A file or folder in every version, newest first, and on the box now. A box backup needs a browse session.</summary>
    public async Task<BackupFileHistory> HistoryAsync(long id, string? path, CancellationToken cancellationToken)
    {
        var name = BackupRestorePaths.Clean(path);
        if (name.Length == 0)
        {
            throw new PithyxException(ErrorCodes.FsEntryNotFound);
        }
        var (versions, roots) = await BrowseVersionsAsync(id, cancellationToken);
        // The ids in a server backup are the server's; the box's names for them would be wrong.
        var owners = versions is [{ Mount: not null }, ..] ? [] : await OwnerNamesAsync(cancellationToken);
        var result = new List<BackupFileVersion>();
        (string Root, string Relative)? live = null;
        foreach (var version in versions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var at = BackupRestorePaths.Stored(name, version.Sources);
            FsStat? stat = null;
            if (at is not null)
            {
                live ??= LivePlace(version, at, roots);
                using var root = OpenVersion(id, version);
                stat = StatBeneath(root, at);
            }
            result.Add(stat is null
                ? new BackupFileVersion(version.Id, version.Time, null, null, null, null, null)
                : new BackupFileVersion(
                    version.Id,
                    version.Time,
                    Kind(stat.Kind),
                    stat.Kind == FsKind.File ? stat.Size : null,
                    stat.Modified,
                    owners.GetValueOrDefault(stat.Uid) ?? stat.Uid.ToString(CultureInfo.InvariantCulture),
                    "0" + Convert.ToString(stat.Mode & 0x1FF, 8).PadLeft(3, '0')));
        }
        BackupFileCurrent? current = null;
        if (live is { } place)
        {
            try
            {
                using var share = LinuxFs.OpenRoot(place.Root);
                if (StatBeneath(share, place.Relative) is { } now)
                {
                    current = new BackupFileCurrent(Kind(now.Kind), now.Kind == FsKind.File ? now.Size : null, now.Modified);
                }
            }
            catch (FsError)
            {
                // The share's folder is not there now: nothing to compare with.
            }
        }
        return new BackupFileHistory(name, current, result);
    }

    /// <summary>
    /// A file of a version for download, or a folder, which the endpoint sends as a zip. A box backup needs a browse
    /// session.
    /// A preview is logged like a download, since it shows the same content, but once while the user looks at the
    /// file: a PDF is read in many ranges. The caller disposes the handle.
    /// </summary>
    public async Task<(SafeFileHandle Handle, FsStat Stat, string Name)> OpenVersionEntryAsync(ClaimsPrincipal caller, long id, long versionId, string? path, bool preview, CancellationToken cancellationToken)
    {
        var name = BackupRestorePaths.Clean(path);
        var (version, _, sources) = await VersionWithSourcesAsync(id, versionId, cancellationToken);
        var stored = BackupRestorePaths.Stored(name, sources) ?? throw new PithyxException(ErrorCodes.FsEntryNotFound);
        using var root = OpenVersion(id, version);
        var stat = StatBeneath(root, stored) ?? throw new PithyxException(ErrorCodes.FsEntryNotFound);
        if (stat.Kind is not (FsKind.File or FsKind.Folder))
        {
            throw new PithyxException(ErrorCodes.FsEntryNotFound);
        }
        var handle = OpenStored(root, stored, stat.Kind == FsKind.Folder ? LinuxFs.ReadOnly | LinuxFs.Directory : LinuxFs.ReadOnly);
        preview &= stat.Kind == FsKind.File;
        if (!preview || IsNewPreview(CurrentUser.Id(caller), versionId, name))
        {
            await audit.RecordAsync(caller, preview ? VersionPreviewed : VersionDownloaded, version.JobName, new Dictionary<string, string>
            {
                ["version"] = ResticVersions.ShortId(version.Snapshot),
                ["path"] = name,
            }, CancellationToken.None);
        }
        return (handle, stat, BackupRestorePaths.Last(name));
    }

    private bool IsNewPreview(long userId, long versionId, string path)
    {
        var now = time.GetUtcNow();
        foreach (var (seen, at) in _previewed)
        {
            if (now - at > _previewWindow)
            {
                _previewed.TryRemove(seen, out _);
            }
        }
        var key = (userId, versionId, path);
        var isNew = !_previewed.ContainsKey(key);
        _previewed[key] = now;
        return isNew;
    }

    /// <summary>Writes a folder of a version into a zip, files and folders only; symlinks and devices are left out.</summary>
    public static async Task WriteZipAsync(SafeFileHandle folder, string name, Stream output, CancellationToken cancellationToken)
    {
        await using var held = new HeldWrites(output);
        await using (var zip = new ZipArchive(held, ZipArchiveMode.Create, leaveOpen: true))
        {
            await AddFolderAsync(zip, folder, name + "/", cancellationToken);
        }
        await held.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// ZipArchive writes each entry's header synchronously, which the response refuses: the header is held here and
    /// goes out with the next asynchronous write or flush.
    /// </summary>
    private sealed class HeldWrites(Stream inner) : Stream
    {
        private readonly MemoryStream _held = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await SendHeldAsync(cancellationToken);
            await inner.FlushAsync(cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _held.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _held.Write(buffer);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await SendHeldAsync(cancellationToken);
            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _held.Dispose();
            }
            base.Dispose(disposing);
        }

        private async Task SendHeldAsync(CancellationToken cancellationToken)
        {
            if (_held.Length > 0)
            {
                await inner.WriteAsync(_held.GetBuffer().AsMemory(0, (int)_held.Length), cancellationToken);
                _held.SetLength(0);
            }
        }
    }

    /// <summary>
    /// Starts restoring entries of a version as a box job of the caller. Refused while a run or check goes on; runs,
    /// checks and changes of versions of the job wait for it.
    /// </summary>
    public async Task<Job> RestoreAsync(ClaimsPrincipal caller, long id, BackupRestoreRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Paths is not { Count: > 0 and <= MaxRestorePaths } || !Enum.IsDefined(request.Conflict))
        {
            throw new PithyxException(ErrorCodes.RequestBodyInvalid);
        }
        var (version, _, sources) = await VersionWithSourcesAsync(id, request.VersionId, cancellationToken);
        var names = request.Paths.Select(BackupRestorePaths.Clean).Distinct(StringComparer.Ordinal).ToList();
        var stored = names.Select(name => BackupRestorePaths.Stored(name, sources) ?? throw new PithyxException(ErrorCodes.FsEntryNotFound)).ToList();
        if (version.Mount is not null)
        {
            using var root = OpenVersion(id, version);
            EnsureInVersion(root, stored);
        }
        SshEndpoint? server = null;
        string? password = null;
        if (request.Server is { } back)
        {
            if (version.Mount is null || request.Destination is not null)
            {
                throw Unsupported("server");
            }
            password = BackupTargetRules.CheckPassword(back.Password);
            var user = BackupTargetRules.CheckUser(back.User);
            server = (await targets.ServerAsync((await JobRowAsync(id)).TargetId, cancellationToken, BackupTargetPurpose.Server)).Endpoint with { User = user };
        }
        ResolvedRestoreTarget? into = null;
        if (request.Destination is { } destination)
        {
            var share = await shares.ResolveAsync(caller, destination.ShareId, write: true, cancellationToken);
            into = new ResolvedRestoreTarget(share.Path, BackupRestorePaths.Clean(destination.Path), share.Name);
            foreach (var name in names)
            {
                // Refuses the recycle bin of the share as the folder and as an entry's name.
                FsPath.Normalize(FsPath.Join(into.Folder, BackupRestorePaths.Last(name)));
            }
            using var root = LinuxFs.OpenRoot(share.Path);
            using var _ = FileService.Open(root, into.Folder, LinuxFs.ReadOnly | LinuxFs.Directory);
        }
        else if (version.Mount is null)
        {
            var roots = await ShareRootsAsync(cancellationToken);
            foreach (var (appId, relative) in stored.Select(path => AppPlace(path, roots)).OfType<(string, string)>())
            {
                if (relative.Length > 0)
                {
                    // Single files of a running database put back in place would break it.
                    throw new PithyxException(ErrorCodes.BackupAppPartial, new Dictionary<string, object?> { ["id"] = appId });
                }
                apps.RequireRestorable(appId);
            }
            foreach (var root in stored.Where(path => AppPlace(path, roots) is null).Select(path => LivePlace(version, path, roots)?.Root).OfType<string>().Distinct())
            {
                await lost.EnsureAsync(root, make: false, cancellationToken);
            }
        }
        var userId = CurrentUser.Id(caller);
        _restoring.AddOrUpdate(id, 1, (_, count) => count + 1);
        try
        {
            if (_active.ContainsKey(id))
            {
                throw Busy(version.JobName);
            }
            return await jobs.StartAsync(
                userId,
                RestoreKind,
                new { jobId = id, name = version.JobName, version = ResticVersions.ShortId(version.Snapshot), count = names.Count },
                context => server is null
                    ? RestoreWorkAsync(caller, id, version, names, stored, into, request.Conflict, context)
                    : ServerRestoreWorkAsync(caller, id, version, names, stored, server, password!, context),
                cancellationToken,
                new JobOptions(OwnSlot: true));
        }
        catch
        {
            EndRestore(id);
            throw;
        }
    }

    private async Task RestoreWorkAsync(
        ClaimsPrincipal caller,
        long id,
        BrowseVersion version,
        List<string> names,
        List<string> stored,
        ResolvedRestoreTarget? into,
        BackupRestoreConflict conflict,
        JobContext context)
    {
        try
        {
            var row = await JobRowAsync(id);
            Func<SafeFileHandle, List<string>, string, Task<RestoreFailures>> fill;
            if (version.Mount is null)
            {
                var location = await LocationAsync(row, await CacheDirOfAsync(row, context.Cancellation), context.Cancellation);
                fill = (_, paths, target) => ResticRestoreAsync(row, location, version, paths, target, context);
            }
            else
            {
                // Asks ZFS that the dataset is still the backup's own and mounted before anything is written.
                version = version with { Mount = await PullMountpointAsync(row, context.Cancellation) };
                fill = (place, paths, target) => CopyVersionAsync(row, version, paths, place, target, into is not null, context);
            }
            var tally = new BackupRestoreTally();
            var roots = await ShareRootsAsync(context.Cancellation);
            // Each group goes through a staging folder in the share it ends up in, so the moves are renames.
            var entries = stored.Select((path, index) => (Path: path, Name: names[index])).ToList();
            var held = into is null && version.Mount is null
                ? entries.Select(item => (App: AppPlace(item.Path, roots), item.Path)).Where(item => item.App is not null).ToDictionary(item => item.App!.Value.AppId, item => item.Path, StringComparer.Ordinal)
                : [];
            List<(string Root, List<(string Path, string Name)> Items)> groups = into is not null
                ? [(into.Root, entries)]
                : [.. entries
                    .Where(item => !held.ContainsValue(item.Path))
                    .GroupBy(item => LivePlace(version, item.Path, roots)?.Root
                        ?? throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?> { ["reason"] = "place", ["path"] = item.Name }))
                    .Select(group => (group.Key, group.ToList()))];
            var failures = new RestoreFailures(0, []);
            foreach (var (shareRoot, items) in groups)
            {
                if (into is null && version.Mount is null)
                {
                    await lost.EnsureAsync(shareRoot, make: true, context.Cancellation);
                }
                var failed = await RestoreGroupAsync(fill, version, shareRoot, items, into, conflict, tally, context);
                failures = new RestoreFailures(failures.Count + failed.Count, [.. failures.Damaged, .. failed.Damaged]);
            }
            foreach (var (appId, path) in held)
            {
                await RestoreAppAsync(row, version, appId, path, context);
                tally.Restored++;
            }
            await audit.RecordAsync(caller, VersionRestored, row.Name, new Dictionary<string, string>
            {
                ["version"] = ResticVersions.ShortId(version.Snapshot),
                ["paths"] = string.Join(", ", names.Take(20)) + (names.Count > 20 ? ", ..." : ""),
                ["destination"] = into is null ? "original" : (into.Share + "/" + into.Folder).TrimEnd('/'),
                ["conflict"] = JsonNamingPolicy.CamelCase.ConvertName(conflict.ToString()),
            }, CancellationToken.None);
            var shown = ResticVersions.ShortId(version.Snapshot);
            LogRestored(id, shown, names.Count, tally.Restored, tally.Replaced, tally.Renamed, tally.Skipped, failures.Count);
            if (failures.Damaged.Count > 0)
            {
                await NoteDamageAsync(id);
                throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?>
                {
                    ["reason"] = "damaged",
                    ["count"] = failures.Damaged.Count,
                    ["files"] = string.Join(", ", failures.Damaged.Take(3).Select(path => BackupRestorePaths.Name(path, roots))),
                    ["path"] = "",
                });
            }
            if (failures.Count > 0)
            {
                throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?> { ["reason"] = "errors", ["count"] = failures.Count, ["path"] = "" });
            }
            context.SetResult(new BackupRestoreResult(tally.Restored, tally.Replaced, tally.Renamed, tally.Skipped));
        }
        finally
        {
            EndRestore(id);
        }
    }

    /// <summary>The app that holds a stored path when no share does now, and the path below its folder.</summary>
    private static (string AppId, string Relative)? AppPlace(string stored, IReadOnlyList<BackupShareRoot> roots) =>
        BackupRestorePaths.Place(stored, roots) is { } place
            ? place.Root.AppId is { } appId ? (appId, place.Relative) : null
            : BackupRestorePaths.App(stored);

    /// <summary>Puts an app's data back as a whole. With damaged or missing files in it the app keeps what it has.</summary>
    private async Task RestoreAppAsync(JobRow row, BrowseVersion version, string appId, string stored, JobContext context)
    {
        var location = await LocationAsync(row, await CacheDirOfAsync(row, context.Cancellation), context.Cancellation);
        await apps.RestoreAsync(appId, StagingPrefix + context.JobId.ToString(CultureInfo.InvariantCulture), async staging =>
        {
            var failures = await ResticRestoreAsync(row, location, version, [stored], HandlePath(staging) + "/r", context);
            if (failures.Damaged.Count > 0)
            {
                await NoteDamageAsync(row.Id);
            }
            if (failures.Count > 0)
            {
                throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?>
                {
                    ["reason"] = failures.Damaged.Count > 0 ? "app_damaged" : "app_errors",
                    ["count"] = failures.Count,
                    ["id"] = appId,
                });
            }
            using var restored = LinuxFs.OpenBeneath(staging, "r", LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
            return BackupRestoreMerge.OpenStaged(restored, stored);
        }, context.Cancellation);
    }

    /// <summary>
    /// Restores the entries of one share through a staging folder, which <paramref name="fill"/> gets with the folder
    /// the entries end up in and their stored paths; returns what could not be restored. A file with damaged data never
    /// takes the place of the good one: it goes beside it with the word damaged in its name.
    /// </summary>
    private async Task<RestoreFailures> RestoreGroupAsync(
        Func<SafeFileHandle, List<string>, string, Task<RestoreFailures>> fill,
        BrowseVersion version,
        string shareRoot,
        List<(string Path, string Name)> items,
        ResolvedRestoreTarget? into,
        BackupRestoreConflict conflict,
        BackupRestoreTally tally,
        JobContext context)
    {
        using var share = LinuxFs.OpenRoot(shareRoot);
        // The folder may be a dataset of its own (a server backup's), so the staging folder goes into it, not into the share.
        using var root = FileService.Open(share, into?.Folder ?? "", LinuxFs.ReadOnly | LinuxFs.Directory);
        var stagingName = StagingPrefix + context.JobId.ToString(CultureInfo.InvariantCulture);
        var across = new Queue<(SafeFileHandle Source, SafeFileHandle Place)>();
        using var staging = MakeStaging(root, stagingName);
        try
        {
            var failures = await fill(root, [.. items.Select(item => item.Path)], HandlePath(staging) + "/r");
            using var restored = LinuxFs.OpenBeneath(staging, "r", LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
            var renamed = MarkDamaged(restored, failures.Damaged, version.Time);
            if (version.Mount is null)
            {
                await AdoptAsync(restored, root, shareRoot, version.Sources, [.. items.Select(item => item.Path)], keepOwn: into is null && version.Own, context.Cancellation);
            }
            try
            {
                if (into is null)
                {
                    // Back in place: the staged image of the share's folder merges into it, with the folders above each entry.
                    using var image = BackupRestoreMerge.OpenStaged(restored, version.Mount is null ? shareRoot : "/");
                    if (image is not null)
                    {
                        foreach (var (child, _) in LinuxFs.ReadNames(image))
                        {
                            BackupRestoreMerge.Entry(image, child, root, child, conflict, version.Time, tally, across, context.Cancellation);
                        }
                    }
                }
                else
                {
                    foreach (var (path, name) in items)
                    {
                        var slash = path.LastIndexOf('/');
                        var marked = renamed.GetValueOrDefault(path);
                        using var parent = BackupRestoreMerge.OpenStaged(restored, slash <= 0 ? "/" : path[..slash]);
                        if (parent is not null && FileService.TryStat(parent, marked ?? path[(slash + 1)..]) is not null)
                        {
                            BackupRestoreMerge.Entry(parent, marked ?? path[(slash + 1)..], root, marked ?? BackupRestorePaths.Last(name), conflict, version.Time, tally, across, context.Cancellation);
                        }
                    }
                }
                while (across.TryDequeue(out var folders))
                {
                    using (folders.Source)
                    using (folders.Place)
                    {
                        await MergeAcrossAsync(folders.Source, folders.Place, stagingName, version, conflict, tally, across, context.Cancellation);
                    }
                }
            }
            catch (FsError error) when (error.Errno == LinuxFs.EXDEV)
            {
                throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?> { ["reason"] = "file_system", ["path"] = items[0].Name }, error);
            }
            catch (FsError error)
            {
                throw FsErrors.From(error);
            }
            return failures;
        }
        finally
        {
            foreach (var (source, place) in across)
            {
                source.Dispose();
                place.Dispose();
            }
            RemoveStaging(root, stagingName, staging);
        }
    }

    /// <summary>
    /// Gives staged entries the rights of the shared folder or home they end up in when they carry those of another one:
    /// from another share, another box or this one before it was installed again, the groups in their ACL are nobody's or
    /// somebody else's here (D434). They then belong to the owner of the folder they go into. Entries with the share's own
    /// groups keep owner and ACL as stored. With <paramref name="keepOwn"/> a version this box made goes back to where it
    /// was, so only groups that are gone are foreign (D446).
    /// </summary>
    private async Task AdoptAsync(SafeFileHandle restored, SafeFileHandle place, string shareRoot, IReadOnlyList<BackupVersionSource> sources, List<string> paths, bool keepOwn, CancellationToken cancellationToken)
    {
        (long? Read, long? Write) groups;
        HashSet<long>? known = null;
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            groups = await connection.QuerySingleOrDefaultAsync<(long?, long?)>(new CommandDefinition(
                "SELECT read_gid, write_gid FROM shares WHERE path = @shareRoot AND dataset IS NOT NULL", new { shareRoot }, cancellationToken: cancellationToken));
            if (keepOwn)
            {
                known = [.. await connection.QueryAsync<long>(new CommandDefinition(
                    "SELECT read_gid FROM shares WHERE read_gid IS NOT NULL UNION SELECT write_gid FROM shares WHERE write_gid IS NOT NULL UNION SELECT id FROM groups", cancellationToken: cancellationToken))];
            }
        }
        if (groups is not ({ } read, { } write))
        {
            return;
        }
        foreach (var source in sources.Where(source => !sources.Any(other => other != source && source.Path.StartsWith(other.Path + "/", StringComparison.Ordinal))))
        {
            var held = paths.Where(path => (path == source.Path || path.StartsWith(source.Path + "/", StringComparison.Ordinal)) && IsStaged(restored, path)).ToList();
            var foreign = await ForeignAsync(held, path => HandlePath(restored) + path, acl => known is null ? !acl.Overlaps([read, write]) : acl.Count > 0 && !acl.Overlaps(known), cancellationToken);
            if (foreign.Count == 0)
            {
                continue;
            }
            // From another box or share as a whole, everything is; otherwise the others keep their owner and rights (#502).
            string[] tops = foreign.Count == held.Count ? [HandlePath(restored) + source.Path] : [.. foreign.Select(path => HandlePath(restored) + path)];
            foreach (var top in tops)
            {
                await AdoptAsync(top, place, read, write, cancellationToken);
            }
            LogAdopted(source.Path, shareRoot);
        }
    }

    private static bool IsStaged(SafeFileHandle restored, string path)
    {
        var slash = path.LastIndexOf('/');
        using var parent = BackupRestoreMerge.OpenStaged(restored, slash <= 0 ? "/" : path[..slash]);
        return parent is not null && FileService.TryStat(parent, path[(slash + 1)..])?.Kind is FsKind.File or FsKind.Folder;
    }

    /// <summary>The entries <paramref name="isForeign"/> says so of from the groups of Pithyx in their ACL; a folder stands for everything in it.</summary>
    private async Task<List<string>> ForeignAsync(List<string> held, Func<string, string> staged, Func<HashSet<long>, bool> isForeign, CancellationToken cancellationToken)
    {
        var foreign = new List<string>();
        foreach (var batch in held.Chunk(100))
        {
            var acls = await commands.RunAsync(new Commands.CommandRequest("getfacl", ["--omit-header", "--numeric", "--absolute-names", "--", .. batch.Select(staged)]), cancellationToken);
            // One block per entry, in the order asked, with an empty line behind each.
            var blocks = acls.StandardOutput.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
            if (acls.ExitCode != 0 || blocks.Length != batch.Length)
            {
                continue;
            }
            foreign.AddRange(batch.Where((_, index) => isForeign(PithyxGroups(blocks[index]))));
        }
        return foreign;
    }

    private static HashSet<long> PithyxGroups(string acl) =>
        [.. Users.ShareAcls.ParseGetfacl(acl)
            .Select(entry => entry.Split(':'))
            .Where(parts => parts[0] == "group")
            .Select(parts => long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var gid) ? gid : 0)
            .Where(gid => gid is >= Users.GroupReconciler.MinGid and <= Users.GroupReconciler.MaxGid)];

    private async Task AdoptAsync(string top, SafeFileHandle place, long read, long write, CancellationToken cancellationToken)
    {
        // The owner first: changing it takes setuid bits away.
        Commands.CommandRequest[] steps =
        [
            new("chown", ["-R", "-h", "-P", "--reference=" + HandlePath(place) + "/.", "--", top], Users.ShareAcls.WalkTimeout),
            .. Users.ShareAcls.Commands(top, Users.ShareAcls.Entries(read, write)),
        ];
        foreach (var step in steps)
        {
            var result = await commands.RunAsync(step, cancellationToken);
            if (result.ExitCode != 0)
            {
                LogCopyAcrossFailed(result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
                throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?> { ["reason"] = "errors", ["count"] = 1, ["path"] = "" });
            }
        }
    }

    /// <summary>
    /// Merges a staged folder into one in place that is a dataset of its own, where renames do not reach: its content is
    /// copied into a staging folder there first.
    /// </summary>
    private async Task MergeAcrossAsync(
        SafeFileHandle source,
        SafeFileHandle place,
        string stagingName,
        BrowseVersion version,
        BackupRestoreConflict conflict,
        BackupRestoreTally tally,
        Queue<(SafeFileHandle Source, SafeFileHandle Place)> across,
        CancellationToken cancellationToken)
    {
        using var staging = MakeStaging(place, stagingName);
        try
        {
            var copy = await commands.RunAsync(
                new Commands.CommandRequest("cp", ["-a", "--", HandlePath(source) + "/.", HandlePath(staging) + "/r"], BackupRestic.RestoreTimeout), cancellationToken);
            if (copy.ExitCode != 0)
            {
                LogCopyAcrossFailed(copy.ExitCode, copy.StandardError.Length > 4000 ? copy.StandardError[..4000] : copy.StandardError);
                throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?> { ["reason"] = "errors", ["count"] = 1, ["path"] = "" });
            }
            using var copied = LinuxFs.OpenBeneath(staging, "r", LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
            foreach (var (child, _) in LinuxFs.ReadNames(copied))
            {
                BackupRestoreMerge.Entry(copied, child, place, child, conflict, version.Time, tally, across, cancellationToken);
            }
        }
        finally
        {
            RemoveStaging(place, stagingName, staging);
        }
    }

    /// <summary>Makes the staging folder <paramref name="name"/> with its folder <c>r</c>, which only the daemon may enter.</summary>
    internal static SafeFileHandle MakeStaging(SafeFileHandle root, string name)
    {
        LinuxFs.MakeDirectory(root, name, 0x1C0);
        var staging = LinuxFs.OpenBeneath(root, name, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
        try
        {
            // The share's default ACL would let its users into the folder.
            LinuxFs.RemoveAcls(staging);
            LinuxFs.ChangeMode(staging, 0x1C0);
            LinuxFs.MakeDirectory(staging, "r", 0x1C0);
            return staging;
        }
        catch
        {
            staging.Dispose();
            LinuxFs.Unlink(root, name, folder: true);
            throw;
        }
    }

    /// <summary>What a restore could not bring back: how many entries, and the stored paths of those with damaged data.</summary>
    private sealed record RestoreFailures(int Count, IReadOnlyList<string> Damaged);

    /// <summary>
    /// Gives staged files with damaged data a name that says so and returns the new names by stored path. One that cannot
    /// get the name is removed: it must not pass for the good file.
    /// </summary>
    private static Dictionary<string, string> MarkDamaged(SafeFileHandle restored, IReadOnlyList<string> damaged, DateTimeOffset versionTime)
    {
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in damaged)
        {
            var slash = path.LastIndexOf('/');
            var name = path[(slash + 1)..];
            using var parent = BackupRestoreMerge.OpenStaged(restored, slash <= 0 ? "/" : path[..slash]);
            if (parent is null || FileService.TryStat(parent, name) is not { Kind: FsKind.File })
            {
                continue;
            }
            var extension = Path.GetExtension(name);
            var marked = PreviousVersions.VersionName(name[..^extension.Length] + " (damaged)" + extension, versionTime);
            try
            {
                LinuxFs.Rename(parent, name, parent, marked);
                renamed[path] = marked;
            }
            catch (FsError)
            {
                TrashService.RemoveTree(parent, name);
            }
        }
        return renamed;
    }

    /// <summary>Lets restic restore entries of a version into <paramref name="target"/>; returns what it could not restore.</summary>
    private async Task<RestoreFailures> ResticRestoreAsync(JobRow row, ResticRepository location, BrowseVersion version, List<string> paths, string target, JobContext context)
    {
        var report = new ResticReport { MaxWarningItems = int.MaxValue };
        Commands.CommandResult result;
        try
        {
            result = await restic.RestoreAsync(location, version.Snapshot, target, paths, report, context.Report, context.Cancellation);
        }
        catch (TimeoutException)
        {
            throw new PithyxException(ErrorCodes.BackupRunFailed, new Dictionary<string, object?> { ["reason"] = "timeout" });
        }
        // A connection that breaks off fails every file that is left; that is one error, not a damaged backup.
        if (result.ExitCode != 0 && (report.Warnings == 0 || BackupTargetAccess.ConnectionFailure(result.StandardError) is not null || ResticOutput.LostConnection(result.StandardError)))
        {
            LogResticFailed(row.Id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
            var failure = ResticOutput.Failure(result.ExitCode, result.StandardError, location.RemotePath)
                ?? new PithyxException(ErrorCodes.BackupRunFailed, new Dictionary<string, object?> { ["reason"] = "exit", ["exitCode"] = result.ExitCode });
            if (failure.Code.StartsWith("backup.target.", StringComparison.Ordinal))
            {
                await NoteConnectionFailureAsync(row.TargetId, failure, CancellationToken.None);
            }
            throw failure;
        }
        if (report.Warnings > 0)
        {
            LogRestoreErrors(row.Id, report.Warnings, string.Join(", ", report.WarningItems.Take(20).Select(item => item.Item + ": " + item.Message)));
        }
        var items = report.WarningItems.DistinctBy(item => item.Item).ToList();
        return new RestoreFailures(items.Count, [.. items.Where(item => ResticOutput.IsDamage(item.Message)).Select(item => item.Item)]);
    }

    /// <summary>A folder by the daemon's handle for a command, so a rename or a symlink in the share cannot redirect it.</summary>
    private static string HandlePath(SafeFileHandle folder) =>
        string.Create(CultureInfo.InvariantCulture, $"/proc/{Environment.ProcessId}/fd/{folder.DangerousGetHandle()}");

    /// <summary>Removes what is left in the staging folder, then the folder, unless a user put something else under its name.</summary>
    private void RemoveStaging(SafeFileHandle root, string name, SafeFileHandle staging)
    {
        try
        {
            foreach (var (child, _) in LinuxFs.ReadNames(staging))
            {
                TrashService.RemoveTree(staging, child);
            }
            if (FileService.TryStat(root, name) is { } there && there.Id == LinuxFs.Stat(staging, "").Id)
            {
                LinuxFs.Unlink(root, name, folder: true);
            }
        }
        catch (FsError error)
        {
            LogStagingLeft(name, error.Errno);
        }
    }

    private void EndRestore(long id)
    {
        while (_restoring.TryGetValue(id, out var count))
        {
            if (count <= 1 ? _restoring.TryRemove(new KeyValuePair<long, int>(id, count)) : _restoring.TryUpdate(id, count - 1, count))
            {
                return;
            }
        }
    }

    private bool Restoring(long id) => _restoring.ContainsKey(id);

    /// <summary>The cache of the job on the pool of what it backs up, or of a backup of nothing here on the first pool; null without one.</summary>
    private async Task<string?> CacheDirOfAsync(JobRow row, CancellationToken cancellationToken) =>
        (await SourcePoolAsync(Settings(row), cancellationToken) ?? FirstPool()) is { } pool ? await CacheDirAsync(pool, row.Id, cancellationToken) : null;

    /// <summary>A pool the box set up and that is there, for a backup of another box, which has no folder on this one.</summary>
    private string? FirstPool() =>
        pools.Current.Datasets.Where(dataset => dataset.Mounted && dataset.Name.EndsWith("/pithyx/system", StringComparison.Ordinal)).Select(dataset => dataset.Pool).Order(StringComparer.Ordinal).FirstOrDefault();

    private async Task<JobRow> JobRowAsync(long id)
    {
        await using var connection = await connections.OpenAsync(CancellationToken.None);
        return await RowAsync(connection, id, CancellationToken.None);
    }

    /// <summary>Every shared folder and home and the folders of the installed apps now, with the names the app shows.</summary>
    private async Task<List<BackupShareRoot>> ShareRootsAsync(CancellationToken cancellationToken)
    {
        var names = (await shares.ListPathsAsync(cancellationToken)).ToDictionary(share => share.Id, share => DisplayName(share.Name));
        return [.. (await shares.ListIndexRootsAsync(cancellationToken))
            .Where(root => names.ContainsKey(root.Id))
            .Select(root => new BackupShareRoot(root.Id, names[root.Id], root.Path)), .. apps.Roots()];
    }

    /// <summary>A version with its folders, and the version before it.</summary>
    private async Task<(BrowseVersion Version, BrowseVersion? Previous, IReadOnlyList<BackupVersionSource> Sources)> VersionWithSourcesAsync(long id, long versionId, CancellationToken cancellationToken)
    {
        var (versions, _) = await BrowseVersionsAsync(id, cancellationToken);
        var index = versions.FindIndex(version => version.Id == versionId);
        if (index < 0)
        {
            throw new PithyxException(ErrorCodes.BackupVersionNotFound, new Dictionary<string, object?> { ["id"] = versionId });
        }
        return (versions[index], index + 1 < versions.Count ? versions[index + 1] : null, versions[index].Sources);
    }

    /// <summary>Every version of the job, newest first, with its folders as the app shows them now.</summary>
    private async Task<(List<BrowseVersion> Versions, List<BackupShareRoot> Roots)> BrowseVersionsAsync(long id, CancellationToken cancellationToken)
    {
        JobRow row;
        List<VersionRow> rows;
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            row = await RowAsync(connection, id, cancellationToken);
            if (row.Kind == MirrorKind)
            {
                throw Unsupported("mirror");
            }
            rows = [.. await connection.QueryAsync<VersionRow>(new CommandDefinition(
                SelectVersion + " WHERE job_id = @id ORDER BY time DESC, id DESC", new { id }, cancellationToken: cancellationToken))];
        }
        if (row.Kind == PullKind)
        {
            var mount = PullMount(row);
            return ([.. rows.Select(version => new BrowseVersion(version.Id, version.Snapshot, SessionService.Parse(version.Time), row.Name, _serverTree, mount))], []);
        }
        var roots = await ShareRootsAsync(cancellationToken);
        // Versions read before the box kept their folders: the job's folders now.
        var settings = Settings(row);
        var fallback = settings.Sources
            .Select(source => roots.FirstOrDefault(root => root.Id == source.ShareId) is { } root
                ? (root.Path.TrimEnd('/') + "/" + source.Path).TrimEnd('/')
                : null)
            .OfType<string>()
            .Concat(roots.Where(root => root.AppId is not null && settings.Apps?.Contains(root.AppId) == true).Select(root => root.Path))
            .ToList();
        var versions = rows.Select(version =>
        {
            var paths = version.Paths is not null && JsonSerializer.Deserialize<List<string>>(version.Paths) is { Count: > 0 } stored ? stored : fallback;
            return new BrowseVersion(
                version.Id,
                version.Snapshot,
                SessionService.Parse(version.Time),
                row.Name,
                [.. paths.Select(path => new BackupVersionSource(BackupRestorePaths.Name(path, roots), path))],
                Own: version.Own != 0);
        }).ToList();
        return (versions, roots);
    }

    /// <summary>User names by uid from the accounts file.</summary>
    private async Task<Dictionary<uint, string>> OwnerNamesAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = new Dictionary<uint, string>();
            foreach (var entry in PasswdParser.Parse(await File.ReadAllTextAsync(accounts.PasswdPath, cancellationToken)))
            {
                if (entry.Uid is >= 0 and <= uint.MaxValue)
                {
                    result.TryAdd((uint)entry.Uid, entry.Name);
                }
            }
            return result;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static async Task AddFolderAsync(ZipArchive zip, SafeFileHandle folder, string prefix, CancellationToken cancellationToken)
    {
        await (await zip.CreateEntry(prefix).OpenAsync(cancellationToken)).DisposeAsync();
        foreach (var (name, _) in LinuxFs.ReadNames(folder).OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stat = FileService.TryStat(folder, name);
            if (stat?.Kind == FsKind.Folder)
            {
                using var child = LinuxFs.OpenBeneath(folder, name, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
                await AddFolderAsync(zip, child, prefix + name + "/", cancellationToken);
            }
            else if (stat?.Kind == FsKind.File)
            {
                using var file = LinuxFs.OpenBeneath(folder, name, LinuxFs.ReadOnly | LinuxFs.NoFollow);
                await using var input = new FileStream(file, FileAccess.Read, 1, isAsync: false);
                var entry = zip.CreateEntry(prefix + name, CompressionLevel.Fastest);
                entry.LastWriteTime = stat.Modified;
                await using var output = await entry.OpenAsync(cancellationToken);
                await input.CopyToAsync(output, 81920, cancellationToken);
            }
        }
    }

    private static BackupFileEntry Entry(string name, FsStat stat, BackupChangeKind? change) =>
        new(name, Kind(stat.Kind), stat.Kind == FsKind.File ? stat.Size : null, stat.Modified, change);

    private static BackupFileKind Kind(FsKind kind) => kind switch
    {
        FsKind.File => BackupFileKind.File,
        FsKind.Folder => BackupFileKind.Folder,
        FsKind.Symlink => BackupFileKind.Symlink,
        _ => BackupFileKind.Other,
    };

    /// <summary>A stored path below a version's folder, opened one name at a time without following a symlink.</summary>
    private static SafeFileHandle OpenStored(SafeFileHandle root, string stored, int flags)
    {
        try
        {
            return LinuxFs.OpenBeneath(root, FsPath.ForOpen(stored.TrimStart('/')), flags | LinuxFs.NoFollow);
        }
        catch (FsError error)
        {
            throw FsErrors.From(error);
        }
    }

    private static SafeFileHandle? TryOpenStored(SafeFileHandle root, IReadOnlyList<BackupVersionSource> sources, string name)
    {
        if ((name.Length == 0 ? "/" : BackupRestorePaths.Stored(name, sources)) is not { } stored)
        {
            return null;
        }
        try
        {
            return LinuxFs.OpenBeneath(root, FsPath.ForOpen(stored.TrimStart('/')), LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
        }
        catch (FsError)
        {
            return null;
        }
    }

    /// <summary>Metadata of a path below a folder without following its last part; null when it is not there.</summary>
    private static FsStat? StatBeneath(SafeFileHandle root, string path)
    {
        var relative = path.Trim('/');
        if (relative.Length == 0)
        {
            return LinuxFs.Stat(root, "");
        }
        var slash = relative.LastIndexOf('/');
        try
        {
            using var parent = LinuxFs.OpenBeneath(root, slash < 0 ? "." : relative[..slash], LinuxFs.Path | LinuxFs.Directory);
            return LinuxFs.Stat(parent, relative[(slash + 1)..]);
        }
        catch (FsError error) when (error.Errno is LinuxFs.ENOENT or LinuxFs.ENOTDIR or LinuxFs.ELOOP or LinuxFs.EXDEV)
        {
            return null;
        }
    }

    /// <param name="Id">The version.</param>
    /// <param name="Snapshot">restic's id, or the ZFS snapshot of a server backup.</param>
    /// <param name="Time">When it was made.</param>
    /// <param name="JobName">The backup's name.</param>
    /// <param name="Sources">The folders it holds.</param>
    /// <param name="Mount">Where a server backup's dataset is mounted; null for a version in a repository.</param>
    /// <param name="Own">This box made it, so the owners and groups stored in it are those of this box.</param>
    private sealed record BrowseVersion(long Id, string Snapshot, DateTimeOffset Time, string JobName, IReadOnlyList<BackupVersionSource> Sources, string? Mount = null, bool Own = false);

    private sealed record ResolvedRestoreTarget(string Root, string Folder, string Share);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup job {JobId} restored {Count} entries of version {Snapshot}: {Restored} restored, {Replaced} replaced, {Renamed} kept next to one, {Skipped} skipped, {Errors} errors")]
    private partial void LogRestored(long jobId, string snapshot, int count, long restored, long replaced, long renamed, long skipped, int errors);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} entries of backup job {JobId} could not be restored: {Items}")]
    private partial void LogRestoreErrors(long jobId, int count, string items);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Restore folder {Name} could not be removed: errno {Errno}")]
    private partial void LogStagingLeft(string name, int errno);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A restore could not copy into a folder on a dataset of its own, exit code {ExitCode}: {StandardError}")]
    private partial void LogCopyAcrossFailed(int exitCode, string standardError);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restored entries of {Source} got the owner and the rights of {Share}")]
    private partial void LogAdopted(string source, string share);
}
