using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Win32.SafeHandles;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files;
using Pithyx.Daemon.Jobs;

namespace Pithyx.Daemon.Backups;

/// <summary>
/// Restore tests (#459, D432): the newest version is read from the target as after losing the box, with nothing but the
/// key and an empty cache of its own, restored portion by portion into a private folder of the pool, compared byte by byte with the
/// originals that did not change since, and removed again. The version is ticked off when every file came back.
/// </summary>
public sealed partial class BackupJobService
{
    /// <summary>The largest portion a test writes to the pool at once.</summary>
    public const long MaxPortionBytes = 100L << 30;

    /// <summary>A pool with less room than this for a portion is too full for a test.</summary>
    public const long MinPortionBytes = 64L << 20;

    private const int CompareBuffer = 1 << 20;

    private async Task<(BackupRunState State, PithyxException? Error)> TestAsync(JobRow row, ResticReport report, JobContext context)
    {
        var settings = Settings(row);
        var sources = await ResolveSourcesAsync(settings, context.Cancellation);
        var pool = sources.Count > 0 ? sources[0].Dataset.Split('/')[0] : FirstPool() ?? throw SourceUnavailable("", "unavailable", "");
        var root = await TestRootAsync(pool, context.Cancellation);
        var folder = Path.Combine(root, row.Id.ToString(CultureInfo.InvariantCulture));
        RemoveTestFolder(folder);
        try
        {
            return await TestInAsync(folder, row, settings, report, context);
        }
        finally
        {
            RemoveTestFolder(folder);
        }
    }

    private async Task<(BackupRunState State, PithyxException? Error)> TestInAsync(string root, JobRow row, BackupJobSettings settings, ResticReport report, JobContext context)
    {
        Directory.CreateDirectory(root);
        var folder = Path.Combine(root, "files");
        // The box's cache would hide damage on the target. A new one still spares fetching every folder alone.
        var location = await LocationAsync(row, Path.Combine(root, "cache"), context.Cancellation);
        var listing = await restic.ListVersionsAsync(location, context.Cancellation);
        if (ResticOutput.DamagedSnapshot(listing.StandardError) is { } unreadable)
        {
            // restic only leaves such a version out of the list; the newest one may be the damaged one.
            LogVersionUnreadable(row.Id, unreadable);
            throw new PithyxException(ErrorCodes.BackupRepositoryDamaged);
        }
        if (ResticOutput.Failure(listing.ExitCode, listing.StandardError, location.RemotePath) is { } failure)
        {
            throw failure;
        }
        var newest = (ResticVersions.Snapshots(listing.StandardOutput) ?? []).MaxBy(snapshot => snapshot.Time)
            ?? throw new PithyxException(ErrorCodes.BackupVersionNotFound, new Dictionary<string, object?> { ["id"] = 0 });
        report.Snapshot = newest.Id;
        report.Compared = 0;
        var room = Math.Min(new DriveInfo(Path.GetDirectoryName(root)!).AvailableFreeSpace / 4, MaxPortionBytes);
        room = settings.TestLimitGib > 0 ? Math.Min(room, (long)settings.TestLimitGib << 30) : room;
        if (room < MinPortionBytes)
        {
            throw new PithyxException(ErrorCodes.FsVolumeFull);
        }
        var plan = await PlanTestAsync(row, location, newest.Id, room, context);
        var limit = (long)settings.TestLimitGib << 30;
        var all = plan.Portions();
        var (portions, position) = BackupTestPlan.Limit(all, limit, row.TestPosition);
        report.LeftOut = limit == 0 ? 0 : all.Count(portion => portion.Bytes > limit);
        var test = new TestProgress(report, context, portions.Sum(portion => portion.Files), portions.Sum(portion => portion.Bytes), await ShareRootsAsync(context.Cancellation));
        foreach (var portion in portions)
        {
            await (portion.Stream ? StreamPortionAsync(row, location, newest.Id, portion, test) : RestorePortionAsync(row, location, newest.Id, portion, folder, test));
            test.Done(portion);
        }
        report.Files = test.Files;
        report.Bytes = test.Bytes;
        await using var connection = await connections.OpenAsync(CancellationToken.None);
        if (report.Warnings > 0)
        {
            if (report.WarningItems.Any(item => item.Damaged))
            {
                await NoteDamageAsync(row.Id);
            }
            if (logger.IsEnabled(LogLevel.Error))
            {
                LogTestFailed(row.Id, report.Warnings, string.Join(", ", report.WarningItems.Take(20).Select(item => item.Item + ": " + item.Message)));
            }
            return (BackupRunState.Failed, new PithyxException(ErrorCodes.BackupTestFailed, new Dictionary<string, object?>
            {
                ["count"] = report.Warnings,
                ["files"] = string.Join(", ", report.WarningItems.Take(3).Select(item => item.Item)),
            }));
        }
        await connection.ExecuteAsync("UPDATE backup_jobs SET test_position = @position WHERE id = @Id", new { row.Id, position });
        if (test.Files == plan.Total.Files)
        {
            await connection.ExecuteAsync(
                "UPDATE backup_versions SET tested_at = @now WHERE job_id = @Id AND origin = @Origin",
                new { row.Id, newest.Origin, now = SessionService.Format(time.GetUtcNow()) });
        }
        var shown = ResticVersions.ShortId(newest.Id);
        LogTestPassed(row.Id, shown, test.Files, report.Compared ?? 0);
        return (BackupRunState.Succeeded, null);
    }

    /// <summary>What a running test counted so far, and how it names files.</summary>
    private sealed class TestProgress(ResticReport report, JobContext context, long totalFiles, long totalBytes, IReadOnlyList<BackupShareRoot> roots)
    {
        public ResticReport Report => report;
        public JobContext Context => context;
        public IReadOnlyList<BackupShareRoot> Roots => roots;
        public long Files { get; private set; }
        public long Bytes { get; private set; }

        public void Done(BackupTestPortion portion)
        {
            Files += portion.Files;
            Bytes += portion.Bytes;
            Show(null);
        }

        /// <summary>The whole test's progress with what restic said of the portion it restores.</summary>
        public void Show(JobProgress? portion) => context.Report(new JobProgress(
            Files + (portion?.ItemsDone ?? 0),
            totalFiles,
            Bytes + (portion?.BytesDone ?? 0),
            totalBytes,
            portion?.CurrentItem));

        public void Fail(string stored, string message, bool damaged)
        {
            report.Warnings++;
            if (report.WarningItems.Count < report.MaxWarningItems)
            {
                report.WarningItems.Add(new ResticUnreadable(BackupRestorePaths.Name(stored, roots), message) { Damaged = damaged });
            }
        }
    }

    private async Task<BackupTestPlan> PlanTestAsync(JobRow row, ResticRepository location, string snapshot, long portion, JobContext context)
    {
        var plan = new BackupTestPlan(portion);
        async Task ListAsync(Action<ResticNode> add)
        {
            var result = await restic.ListNamesAsync(location, snapshot, line =>
            {
                if (ResticVersions.Node(line) is { } node)
                {
                    add(node);
                }
            }, context.Cancellation);
            if (ResticOutput.Failure(result.ExitCode, result.StandardError, location.RemotePath) is { } failure)
            {
                LogResticFailed(row.Id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
                throw failure;
            }
        }
        await ListAsync(plan.Add);
        plan.PlanFolders();
        if (plan.NeedsFiles)
        {
            await ListAsync(plan.AddLoose);
        }
        return plan;
    }

    /// <summary>Restores a portion into the private folder, as a restore does, compares it and removes it.</summary>
    private async Task RestorePortionAsync(JobRow row, ResticRepository location, string snapshot, BackupTestPortion portion, string folder, TestProgress test)
    {
        Directory.CreateDirectory(folder);
        var report = new ResticReport { MaxWarningItems = int.MaxValue };
        var result = await restic.RestoreAsync(location, snapshot, folder, portion.Paths, report, test.Show, test.Context.Cancellation);
        if (BackupTargetAccess.ConnectionFailure(result.StandardError) is { } lost)
        {
            throw lost;
        }
        if (BackupRsync.IsFull(result.StandardError))
        {
            throw new PithyxException(ErrorCodes.FsVolumeFull);
        }
        if (result.ExitCode != 0 && report.WarningItems.Count == 0)
        {
            LogResticFailed(row.Id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
            throw ResticOutput.Failure(result.ExitCode, result.StandardError, location.RemotePath)
                ?? new PithyxException(ErrorCodes.BackupRunFailed, new Dictionary<string, object?> { ["reason"] = "exit", ["exitCode"] = result.ExitCode });
        }
        var failed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in report.WarningItems.Where(item => failed.Add(item.Item)))
        {
            test.Fail(item.Item, item.Message, ResticOutput.IsDamage(item.Message));
        }
        long found = 0;
        using (var restored = LinuxFs.OpenRoot(folder))
        {
            foreach (var path in portion.Paths)
            {
                var slash = path.LastIndexOf('/');
                using var parent = BackupRestoreMerge.OpenStaged(restored, slash <= 0 ? "/" : path[..slash]);
                if (parent is null)
                {
                    continue;
                }
                using var live = OpenLive(slash <= 0 ? "/" : path[..slash], test.Roots);
                found += CompareEntry(parent, live, path[(slash + 1)..], path, failed, test);
            }
        }
        if (found < portion.Files && failed.Count == 0)
        {
            // restic said nothing, but not every file is there.
            test.Fail(portion.Paths[0], $"{portion.Files - found} files missing", damaged: true);
        }
        RemoveTestFolder(folder);
    }

    /// <summary>Counts the files of a restored entry and compares each with the original beside it; returns how many files there are.</summary>
    private static long CompareEntry(SafeFileHandle restored, SafeFileHandle? live, string name, string stored, HashSet<string> failed, TestProgress test)
    {
        test.Context.Cancellation.ThrowIfCancellationRequested();
        var stat = FileService.TryStat(restored, name);
        if (stat is null)
        {
            return 0;
        }
        var original = live is null ? null : FileService.TryStat(live, name);
        if (stat.Kind == FsKind.Folder)
        {
            using var folder = LinuxFs.OpenBeneath(restored, name, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
            // A portion may start above the shared folder: its originals begin where the shared folder does.
            using var beside = original?.Kind == FsKind.Folder ? TryOpen(live!, name, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow)
                : test.Roots.Any(root => root.Path.TrimEnd('/') == stored) ? OpenLive(stored, test.Roots)
                : null;
            long files = 0;
            foreach (var (child, _) in LinuxFs.ReadNames(folder))
            {
                files += CompareEntry(folder, beside, child, stored + "/" + child, failed, test);
            }
            return files;
        }
        if (stat.Kind != FsKind.File)
        {
            return 0;
        }
        if (failed.Contains(stored) || original is not { Kind: FsKind.File } || original.Size != stat.Size || original.Modified != stat.Modified)
        {
            return 1;
        }
        if (SameContent(restored, live!, name, test.Context.Cancellation) is not { } same)
        {
            return 1;
        }
        if (same)
        {
            test.Report.Compared++;
        }
        else if (FileService.TryStat(live!, name) is { } now && now.Size == original.Size && now.Modified == original.Modified && now.Changed == original.Changed)
        {
            test.Fail(stored, "different content", damaged: false);
        }
        return 1;
    }

    /// <summary>Whether two files hold the same; null when the original cannot be read now.</summary>
    private static bool? SameContent(SafeFileHandle restored, SafeFileHandle live, string name, CancellationToken cancellationToken)
    {
        using var one = LinuxFs.OpenBeneath(restored, name, LinuxFs.ReadOnly | LinuxFs.NoFollow);
        using var other = TryOpen(live, name, LinuxFs.ReadOnly | LinuxFs.NoFollow);
        if (other is null)
        {
            return null;
        }
        var buffer = ArrayPool<byte>.Shared.Rent(CompareBuffer * 2);
        try
        {
            for (long offset = 0; ;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = RandomAccess.Read(one, buffer.AsSpan(0, CompareBuffer), offset);
                var filled = 0;
                while (filled < read && RandomAccess.Read(other, buffer.AsSpan(CompareBuffer + filled, read - filled), offset + filled) is > 0 and var more)
                {
                    filled += more;
                }
                if (filled < read || !buffer.AsSpan(0, read).SequenceEqual(buffer.AsSpan(CompareBuffer, read)))
                {
                    return false;
                }
                if (read == 0)
                {
                    return true;
                }
                offset += read;
            }
        }
        catch (IOException)
        {
            // A disk error of the original is the pool's to report.
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads one large file through without writing it, against the original when that did not change since.</summary>
    private async Task StreamPortionAsync(JobRow row, ResticRepository location, string snapshot, BackupTestPortion portion, TestProgress test)
    {
        var path = portion.Paths[0];
        var slash = path.LastIndexOf('/');
        using var folder = OpenLive(slash <= 0 ? "/" : path[..slash], test.Roots);
        var before = folder is null ? null : FileService.TryStat(folder, path[(slash + 1)..]);
        using var original = before is { Kind: FsKind.File } && before.Size == portion.Bytes && before.Modified == portion.Modified ? TryOpen(folder!, path[(slash + 1)..], LinuxFs.ReadOnly | LinuxFs.NoFollow) : null;
        var result = await restic.CompareAsync(location, snapshot, path, original is null ? null : HandlePath(original), test.Context.Cancellation);
        if (result.ExitCode == 0)
        {
            test.Report.Compared += original is null ? 0 : 1;
            return;
        }
        if (BackupTargetAccess.ConnectionFailure(result.StandardError) is { } lost)
        {
            throw lost;
        }
        if (result.ExitCode == 1 && original is not null && !result.StandardError.Contains("Fatal", StringComparison.Ordinal))
        {
            if (FileService.TryStat(folder!, path[(slash + 1)..]) is { } now && now.Size == before!.Size && now.Modified == before.Modified && now.Changed == before.Changed)
            {
                test.Fail(path, "different content", damaged: false);
                return;
            }
            // The original changed meanwhile: only read the file to the end.
            result = await restic.CompareAsync(location, snapshot, path, null, test.Context.Cancellation);
            if (result.ExitCode == 0)
            {
                return;
            }
        }
        LogResticFailed(row.Id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
        test.Fail(path, result.StandardError.Trim(), ResticOutput.IsDamage(result.StandardError));
    }

    /// <summary>The live folder of a stored path, by handles without following a link; null when it is not there now.</summary>
    private static SafeFileHandle? OpenLive(string stored, IReadOnlyList<BackupShareRoot> roots)
    {
        if (BackupRestorePaths.Place(stored, roots) is not { } place)
        {
            return null;
        }
        try
        {
            using var root = LinuxFs.OpenRoot(place.Root.Path);
            return BackupRestoreMerge.OpenStaged(root, place.Relative);
        }
        catch (FsError)
        {
            return null;
        }
    }

    private static SafeFileHandle? TryOpen(SafeFileHandle folder, string name, int flags)
    {
        try
        {
            return LinuxFs.OpenBeneath(folder, name, flags);
        }
        catch (FsError)
        {
            return null;
        }
    }

    /// <summary>The folder for tests on the pool of the first source, on a dataset of its own that compresses: a file with holes stays small.</summary>
    private async Task<string> TestRootAsync(string pool, CancellationToken cancellationToken)
    {
        var made = await commands.RunAsync(Storage.Zfs.ZfsPlans.CreateBackupTestDataset(pool), cancellationToken);
        if (made.ExitCode != 0 || await MountpointAsync(pool + "/pithyx/backup-test", cancellationToken) is not { } root)
        {
            LogCacheUnavailable(pool, made.StandardError);
            throw SourceUnavailable(pool, "unavailable", "");
        }
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return root;
    }

    private void RemoveTestFolder(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return;
            }
            using var root = LinuxFs.OpenRoot(Path.GetDirectoryName(folder)!);
            TrashService.RemoveTree(root, Path.GetFileName(folder));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogCacheUnavailable(folder, exception.Message);
        }
    }

    /// <summary>Remembers that the job's repository is damaged; backups warn until it is repaired or found intact.</summary>
    private async Task NoteDamageAsync(long id)
    {
        await using var connection = await connections.OpenAsync(CancellationToken.None);
        await connection.ExecuteAsync(
            "UPDATE backup_jobs SET damage = @damage WHERE id = @id AND (damage IS NULL OR json_extract(damage, '$.onlyOlder') = 1)",
            new { id, damage = JsonSerializer.Serialize(new BackupDamage(time.GetUtcNow(), false), _json) });
    }

    private async Task ClearDamageAsync(long id)
    {
        await using var connection = await connections.OpenAsync(CancellationToken.None);
        await connection.ExecuteAsync("UPDATE backup_jobs SET damage = NULL WHERE id = @id", new { id });
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Restore test of backup job {JobId}: the file of version {Snapshot} cannot be read")]
    private partial void LogVersionUnreadable(long jobId, string snapshot);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restore test of backup job {JobId}, version {Snapshot}: {Files} files came back, {Compared} the same as the originals")]
    private partial void LogTestPassed(long jobId, string snapshot, long files, long compared);

    [LoggerMessage(Level = LogLevel.Error, Message = "Restore test of backup job {JobId}: {Count} files did not come back as they were: {Items}")]
    private partial void LogTestFailed(long jobId, int count, string items);
}
