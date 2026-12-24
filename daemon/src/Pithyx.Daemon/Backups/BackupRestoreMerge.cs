using Microsoft.Win32.SafeHandles;
using Pithyx.Daemon.Files;

namespace Pithyx.Daemon.Backups;

/// <summary>What a restore does with a file that is already in place.</summary>
public enum BackupRestoreConflict
{
    /// <summary>The restored file goes next to it, named after the version's time, unless the two have the same size and time, or are links with the same target.</summary>
    KeepBoth,

    /// <summary>The restored file replaces it; a folder is never replaced, the two are kept instead.</summary>
    Overwrite,

    /// <summary>It stays, the restored file is dropped.</summary>
    Skip,
}

/// <summary>What a restore did, entry by entry.</summary>
public sealed class BackupRestoreTally
{
    /// <summary>Entries put where nothing was; a folder counts once with everything in it.</summary>
    public long Restored { get; set; }

    public long Replaced { get; set; }

    /// <summary>Entries kept next to one in place under a name with the version's time.</summary>
    public long Renamed { get; set; }

    public long Skipped { get; set; }
}

/// <summary>
/// Moves what restic restored into a private folder of the share to its place (#395, D419), by handles only: every
/// step opens one name below a folder it holds open, without following a symlink, so nothing a user puts into the share
/// meanwhile can send the daemon's writes elsewhere. Folders in place are merged; files follow the conflict choice.
/// Staging and place must be on one file system: moves are renames. A folder in place that is a dataset of its own (a
/// server backup's) is handed back with its staged folder for a copy across.
/// </summary>
internal static class BackupRestoreMerge
{
    /// <summary>
    /// Moves entry <paramref name="name"/> of <paramref name="from"/> to <paramref name="target"/> in <paramref name="to"/>.
    /// Folders to merge that are on different file systems are left as they are and added to <paramref name="across"/>;
    /// the caller disposes them.
    /// </summary>
    public static void Entry(
        SafeFileHandle from,
        string name,
        SafeFileHandle to,
        string target,
        BackupRestoreConflict conflict,
        DateTimeOffset versionTime,
        BackupRestoreTally tally,
        Queue<(SafeFileHandle Source, SafeFileHandle Place)> across,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var existing = FileService.TryStat(to, target);
        if (existing is null)
        {
            try
            {
                LinuxFs.Rename(from, name, to, target);
                tally.Restored++;
                return;
            }
            catch (FsError error) when (error.Errno == LinuxFs.EEXIST)
            {
                // Something appeared there meanwhile: handled as a conflict.
                existing = LinuxFs.Stat(to, target);
            }
        }
        var incoming = LinuxFs.Stat(from, name);
        if (incoming.Kind == FsKind.Folder && existing.Kind == FsKind.Folder)
        {
            if (Device(incoming) != Device(existing))
            {
                var staged = LinuxFs.OpenBeneath(from, name, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
                try
                {
                    across.Enqueue((staged, LinuxFs.OpenBeneath(to, target, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow)));
                }
                catch
                {
                    staged.Dispose();
                    throw;
                }
                return;
            }
            using var source = LinuxFs.OpenBeneath(from, name, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
            using var place = LinuxFs.OpenBeneath(to, target, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
            foreach (var (child, _) in LinuxFs.ReadNames(source))
            {
                Entry(source, child, place, child, conflict, versionTime, tally, across, cancellationToken);
            }
            return;
        }
        if (conflict == BackupRestoreConflict.KeepBoth && (Same(incoming, existing) || SameLink(from, name, incoming, to, target, existing)))
        {
            // Unchanged since the version, compared as restic compares: a copy next to it would only clutter the folder.
            tally.Skipped++;
            return;
        }
        switch (conflict)
        {
            case BackupRestoreConflict.Skip:
                tally.Skipped++;
                return;
            case BackupRestoreConflict.Overwrite when incoming.Kind != FsKind.Folder && existing.Kind != FsKind.Folder:
                LinuxFs.Rename(from, name, to, target, replace: true);
                tally.Replaced++;
                return;
            default:
                var versioned = PreviousVersions.VersionName(target, versionTime);
                LinuxFs.Rename(from, name, to, FileService.TryStat(to, versioned) is null ? versioned : FileOperations.FreeName(to, versioned));
                tally.Renamed++;
                return;
        }
    }

    /// <summary>The file system of an entry: its id without the inode.</summary>
    private static string Device(FsStat stat) => stat.Id[..stat.Id.LastIndexOf('.')];

    /// <summary>Whether two files have the same size and modification time.</summary>
    private static bool Same(FsStat incoming, FsStat existing) =>
        incoming.Kind == FsKind.File && existing.Kind == FsKind.File && incoming.Size == existing.Size && incoming.Modified == existing.Modified;

    /// <summary>Whether two entries are symbolic links with the same target.</summary>
    private static bool SameLink(SafeFileHandle from, string name, FsStat incoming, SafeFileHandle to, string target, FsStat existing)
    {
        static string? Target(SafeFileHandle folder, string link) => new FileInfo($"/proc/self/fd/{folder.DangerousGetHandle()}/{link}").LinkTarget;
        return incoming.Kind == FsKind.Symlink && existing.Kind == FsKind.Symlink && Target(from, name) is { } link && link == Target(to, target);
    }

    /// <summary>
    /// Opens the folders of <paramref name="path"/> (an absolute path as restic stored it) one by one below
    /// <paramref name="root"/>, where restic restored it; null when restic did not restore it.
    /// </summary>
    public static SafeFileHandle? OpenStaged(SafeFileHandle root, string path)
    {
        var current = LinuxFs.OpenBeneath(root, ".", LinuxFs.ReadOnly | LinuxFs.Directory);
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var next = LinuxFs.OpenBeneath(current, part, LinuxFs.ReadOnly | LinuxFs.Directory | LinuxFs.NoFollow);
                current.Dispose();
                current = next;
            }
            catch (FsError error) when (error.Errno is LinuxFs.ENOENT or LinuxFs.ENOTDIR or LinuxFs.ELOOP)
            {
                current.Dispose();
                return null;
            }
        }
        return current;
    }
}
