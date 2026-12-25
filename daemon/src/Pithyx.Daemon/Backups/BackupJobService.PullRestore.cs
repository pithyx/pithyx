using System.Globalization;
using System.Security.Claims;
using Microsoft.Win32.SafeHandles;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files;
using Pithyx.Daemon.Jobs;

namespace Pithyx.Daemon.Backups;

/// <summary>
/// Browsing and restoring the versions of server backups (#421, D424): their snapshots are read below
/// <c>.zfs/snapshot</c> of the backup's dataset by handles, without a session or a process. What a server put into its
/// folders is not trusted: nothing is reached through a symlink, and setuid bits and file capabilities, which the
/// dataset ignores, stay behind when files leave it. A restore back onto the server signs in there with a password the
/// administrator enters for it (D428): the box's own key can only read.
/// </summary>
public sealed partial class BackupJobService
{
    /// <summary>A server backup shows its folder as it is, with the server's paths from the top.</summary>
    private static readonly IReadOnlyList<BackupVersionSource> _serverTree = [new("", "")];

    /// <summary>The mountpoint of a server backup's dataset as the box last read its pools, so reading a version starts no process.</summary>
    private string PullMount(JobRow row) =>
        pools.Current.Datasets.FirstOrDefault(dataset => dataset.Name == row.DestinationDataset) is { Type: "filesystem", Mounted: true, MountPoint: { } mount }
            ? mount
            : throw DestinationUnavailable(row.DestinationFolder ?? "", "unavailable");

    /// <summary>The top folder of a version: in the browse session's mount, or a server backup's snapshot.</summary>
    private SafeFileHandle OpenVersion(long id, BrowseVersion version)
    {
        if (version.Mount is not { } mount)
        {
            return browser.Version(id, version.Snapshot);
        }
        try
        {
            using var dataset = LinuxFs.OpenRoot(mount);
            // Opened for reading, not as a path: that makes ZFS mount the snapshot.
            return LinuxFs.OpenBeneath(dataset, $"{PreviousVersions.SnapshotFolder}/{version.Snapshot}/.", LinuxFs.ReadOnly | LinuxFs.Directory);
        }
        catch (FsError error) when (error.Errno == LinuxFs.ENOENT)
        {
            throw new PithyxException(ErrorCodes.BackupVersionNotFound, new Dictionary<string, object?> { ["id"] = version.Id });
        }
        catch (FsError error)
        {
            throw FsErrors.From(error);
        }
    }

    /// <summary>Where a stored path lives on the box now: the folder that holds it and the path below; null when none does.</summary>
    private static (string Root, string Relative)? LivePlace(BrowseVersion version, string stored, IReadOnlyList<BackupShareRoot> roots) =>
        version.Mount is { } mount ? (mount, stored.TrimStart('/'))
        : BackupRestorePaths.Place(stored, roots) is { } place ? (place.Root.Path, place.Relative)
        : null;

    /// <summary>
    /// Checks that a server backup's version has every entry, with real folders above it: rsync would walk through a
    /// symlink there. A snapshot never changes, so this holds until the restore reads it.
    /// </summary>
    private static void EnsureInVersion(SafeFileHandle root, IEnumerable<string> stored)
    {
        foreach (var path in stored)
        {
            var slash = path.LastIndexOf('/');
            using var parent = BackupRestoreMerge.OpenStaged(root, path[..slash]);
            if (parent is null || FileService.TryStat(parent, path[(slash + 1)..]) is null)
            {
                throw new PithyxException(ErrorCodes.FsEntryNotFound);
            }
        }
    }

    /// <summary>
    /// Copies entries of a server backup's version into <paramref name="target"/>, the private folder their restore
    /// moves them from. The owners follow the backup: the server's ids and permissions, or the rights of
    /// <paramref name="place"/>, the folder the entries end up in. Returns what could not be copied.
    /// </summary>
    private async Task<RestoreFailures> CopyVersionAsync(JobRow row, BrowseVersion version, List<string> paths, SafeFileHandle place, string target, bool outside, JobContext context)
    {
        var owners = PullSettings(row)!.Owners;
        if (owners == BackupPullOwners.Box && await CopyRightsAsync(HandlePath(place) + "/.", target, context.Cancellation) is { } refused)
        {
            LogRestoreRightsFailed(row.Id, refused.StandardError);
            throw RestoreFailed(refused.ExitCode);
        }
        var report = new RsyncReport();
        CommandResult result;
        using (var root = OpenVersion(row.Id, version))
        {
            var arguments = BackupRsync.RestoreArguments(HandlePath(root), paths.Select(path => path.TrimStart('/')), target, owners, outside);
            try
            {
                result = await commands.RunAsync(
                    new CommandRequest("env", arguments, BackupRestic.BackupTimeout, OutputLine: line =>
                    {
                        var before = report.Progress;
                        BackupRsync.ReadLine(line, report);
                        if (report.Progress is { } progress && !ReferenceEquals(progress, before))
                        {
                            context.Report(progress);
                        }
                    }, Interruptible: true),
                    context.Cancellation);
            }
            catch (TimeoutException)
            {
                throw new PithyxException(ErrorCodes.BackupRunFailed, new Dictionary<string, object?> { ["reason"] = "timeout" });
            }
        }
        if (result.ExitCode == 0)
        {
            return new RestoreFailures(0, []);
        }
        LogRsyncFailed(row.Id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
        if (BackupRsync.IsFull(result.StandardError))
        {
            throw new PithyxException(ErrorCodes.FsVolumeFull);
        }
        BackupRsync.ReadErrors(result.StandardError, report);
        return result.ExitCode == BackupRsync.Partial && report.UnreadableCount > 0 ? new RestoreFailures(report.UnreadableCount, []) : throw RestoreFailed(result.ExitCode);
    }

    /// <summary>Writes entries of a version back onto the server they came from, signed in with the password of <paramref name="server"/>'s user.</summary>
    private async Task ServerRestoreWorkAsync(
        ClaimsPrincipal caller,
        long id,
        BrowseVersion version,
        List<string> names,
        List<string> stored,
        SshEndpoint server,
        string password,
        JobContext context)
    {
        try
        {
            var row = await JobRowAsync(id);
            version = version with { Mount = await PullMountpointAsync(row, context.Cancellation) };
            var (_, path) = await targets.EndpointAsync(row.TargetId, context.Cancellation, BackupTargetPurpose.Server);
            var suffix = ".before-restore-" + time.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var report = new RsyncReport();
            var (added, replaced) = (0L, 0L);
            CommandResult result;
            using (var keys = new KeyFolder())
            using (var root = OpenVersion(id, version))
            {
                var arguments = BackupRsync.ServerRestoreArguments(
                    BackupSsh.PasswordEnvironment(keys, password),
                    BackupSsh.PasswordOptions(keys, server),
                    HandlePath(root),
                    stored.Select(entry => entry.TrimStart('/')),
                    path,
                    PullSettings(row)!.Owners,
                    suffix);
                try
                {
                    result = await commands.RunAsync(
                        new CommandRequest("env", arguments, BackupRestic.RestoreTimeout, OutputLine: line =>
                        {
                            if (BackupRsync.Sent(line) is { } isNew)
                            {
                                (added, replaced) = isNew ? (added + 1, replaced) : (added, replaced + 1);
                            }
                            var before = report.Progress;
                            BackupRsync.ReadLine(line, report);
                            if (report.Progress is { } progress && !ReferenceEquals(progress, before))
                            {
                                context.Report(progress);
                            }
                        }, Interruptible: true),
                        context.Cancellation);
                }
                catch (TimeoutException)
                {
                    throw new PithyxException(ErrorCodes.BackupRunFailed, new Dictionary<string, object?> { ["reason"] = "timeout" });
                }
            }
            var shown = ResticVersions.ShortId(version.Snapshot);
            var refused = BackupRsync.NotWritten(result.StandardError);
            if (result.ExitCode != 0)
            {
                LogRsyncFailed(id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
                // The two warnings mean rsync reached the server, where some files could not be written.
                if (result.ExitCode is not (BackupRsync.Partial or BackupRsync.Vanished))
                {
                    var failure = BackupRsync.Failure(result.ExitCode, result.StandardError, path)!;
                    throw failure.Code == ErrorCodes.BackupTargetAuthFailed ? BackupSsh.PasswordRefused(result.StandardError) : failure;
                }
            }
            await audit.RecordAsync(caller, VersionRestored, row.Name, new Dictionary<string, string>
            {
                ["version"] = shown,
                ["paths"] = string.Join(", ", names.Take(20)) + (names.Count > 20 ? ", ..." : ""),
                ["destination"] = "server " + server.Host,
                ["user"] = server.User,
            }, CancellationToken.None);
            LogRestored(id, shown, names.Count, added, replaced, 0, 0, refused);
            if (result.ExitCode != 0)
            {
                throw new PithyxException(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?> { ["reason"] = "server", ["count"] = Math.Max(refused, 1), ["user"] = server.User, ["path"] = "" });
            }
            context.SetResult(new BackupRestoreResult(added, replaced, 0, 0));
        }
        finally
        {
            EndRestore(id);
        }
    }

    private static PithyxException RestoreFailed(int exitCode) =>
        new(ErrorCodes.BackupRestoreFailed, new Dictionary<string, object?> { ["reason"] = "copy", ["exitCode"] = exitCode, ["path"] = "" });

    [LoggerMessage(Level = LogLevel.Warning, Message = "The restore of server backup {JobId} could not take the rights of its folder: {Reason}")]
    private partial void LogRestoreRightsFailed(long jobId, string reason);
}
