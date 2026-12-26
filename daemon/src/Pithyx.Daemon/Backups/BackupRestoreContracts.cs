namespace Pithyx.Daemon.Backups;

/// <summary>What an entry of a version is.</summary>
public enum BackupFileKind
{
    File,
    Folder,
    Symlink,
    Other,
}

/// <summary>An entry of a folder in a version.</summary>
/// <param name="Name">Its name; at the top of a version the folder the backup holds, as the shared folder's or home's name and the path below it.</param>
/// <param name="Kind">File, folder, symlink or other.</param>
/// <param name="Size">Bytes of a file; null for anything else.</param>
/// <param name="Modified">When it was last changed, UTC.</param>
/// <param name="Change">Against the version before: added or modified; null when unchanged, or for the oldest version.</param>
public sealed record BackupFileEntry(string Name, BackupFileKind Kind, long? Size, DateTimeOffset Modified, BackupChangeKind? Change);

/// <summary>A folder of a version.</summary>
/// <param name="Path">The folder, as the shared folder's or home's name and the path below it; empty at the top.</param>
/// <param name="Compared">Whether <see cref="BackupFileEntry.Change"/> compares with a version before.</param>
/// <param name="Entries">Its entries by name.</param>
public sealed record BackupFileList(string Path, bool Compared, IReadOnlyList<BackupFileEntry> Entries);

/// <summary>A file or folder in one version, or its absence there.</summary>
/// <param name="VersionId">The version.</param>
/// <param name="Time">When the version was made, UTC.</param>
/// <param name="Kind">Null when the version does not have it.</param>
/// <param name="Size">Bytes of a file.</param>
/// <param name="Modified">When it was last changed, UTC.</param>
/// <param name="Owner">Its owner's user name, or the uid without an account.</param>
/// <param name="Mode">Its permission bits, octal as <c>ls</c> counts them (for example <c>0640</c>).</param>
public sealed record BackupFileVersion(long VersionId, DateTimeOffset Time, BackupFileKind? Kind, long? Size, DateTimeOffset? Modified, string? Owner, string? Mode);

/// <summary>The file or folder on the box now.</summary>
/// <param name="Kind">File, folder, symlink or other.</param>
/// <param name="Size">Bytes of a file.</param>
/// <param name="Modified">When it was last changed, UTC.</param>
public sealed record BackupFileCurrent(BackupFileKind Kind, long? Size, DateTimeOffset Modified);

/// <summary>A file or folder in every version of a backup.</summary>
/// <param name="Path">As in <see cref="BackupFileList.Path"/>.</param>
/// <param name="Current">It on the box now; null when it is not there.</param>
/// <param name="Versions">Newest first, one per version.</param>
public sealed record BackupFileHistory(string Path, BackupFileCurrent? Current, IReadOnlyList<BackupFileVersion> Versions);

/// <summary>A file or folder whose name matched a search, in the versions that have it.</summary>
/// <param name="Source">The folder of the backup that holds it, as at the top of a version.</param>
/// <param name="Path">Its path below that folder.</param>
/// <param name="Kind">Folder, or file for anything else.</param>
/// <param name="VersionId">The newest version that has it.</param>
/// <param name="Time">When that version was made, UTC.</param>
/// <param name="Versions">How many versions have it.</param>
/// <param name="GoneSince">When the first version without it was made, UTC; null when the newest version has it.</param>
public sealed record BackupNameHit(string Source, string Path, BackupFileKind Kind, long VersionId, DateTimeOffset Time, int Versions, DateTimeOffset? GoneSince);

/// <summary>What a search in a backup's versions found.</summary>
/// <param name="Hits">Names that start with the first word first, then the shorter ones; at most 100.</param>
/// <param name="Complete">False while the box has not read the names of every version yet; the next run reads them.</param>
/// <param name="More">There are more hits than these.</param>
public sealed record BackupNameResults(IReadOnlyList<BackupNameHit> Hits, bool Complete, bool More);

/// <summary>Where a restore puts the entries.</summary>
/// <param name="ShareId">The shared folder or home.</param>
/// <param name="Path">The folder in it, empty for its top.</param>
public sealed record BackupRestoreDestination(long ShareId, string Path);

/// <summary>Puts the entries of a server backup back onto its server.</summary>
/// <param name="User">The user who writes them there; often not the one the box reads with.</param>
/// <param name="Password">That user's password, used for this restore only and not stored.</param>
public sealed record BackupRestoreServer(string User, string Password);

/// <summary>Restores entries of a version.</summary>
/// <param name="VersionId">The version.</param>
/// <param name="Paths">1 to 1000 files or folders, as in <see cref="BackupFileList.Path"/>.</param>
/// <param name="Destination">Null puts each where it was, with the folders above it; otherwise each goes into this folder under its name.</param>
/// <param name="Conflict">What happens with a file that is already there (keep both by default); folders are merged.</param>
/// <param name="Server">
/// For a server backup, instead of a destination: back onto the server, where the entries came from. A file replaced
/// there stays beside it with <c>.before-restore-&lt;time&gt;</c> behind its name; <paramref name="Conflict"/> does not count.
/// </param>
public sealed record BackupRestoreRequest(
    long VersionId,
    IReadOnlyList<string> Paths,
    BackupRestoreDestination? Destination = null,
    BackupRestoreConflict Conflict = BackupRestoreConflict.KeepBoth,
    BackupRestoreServer? Server = null);

/// <summary>What a restore did, the result of its box job.</summary>
/// <param name="Restored">Entries put where nothing was; a folder counts once with everything in it.</param>
/// <param name="Replaced">Files that replaced one in place.</param>
/// <param name="Renamed">Entries kept next to one in place under a name with the version's time.</param>
/// <param name="Skipped">Files left out because one was in place.</param>
public sealed record BackupRestoreResult(long Restored, long Replaced, long Renamed, long Skipped);
