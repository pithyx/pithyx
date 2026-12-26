using System.Text.Json;

namespace Pithyx.Daemon.Backups;

/// <summary>How the box reaches a backup target; more kinds come later (#398).</summary>
public enum BackupTargetKind
{
    /// <summary>A server reached over SSH: SFTP for versioned backups, rsync over SSH for mirrors.</summary>
    Sftp,

    /// <summary>A folder shared over SMB, for versioned backups only (D437).</summary>
    Smb,
}

/// <summary>What a target is for (#396, D420): backups go to a target; the box pulls the folders of a server.</summary>
public enum BackupTargetPurpose
{
    /// <summary>Versioned backups (and mirrors) of this box go there.</summary>
    Target,

    /// <summary>A Linux server whose folders the box pulls with rsync over SSH, through a read-only key.</summary>
    Server,
}

/// <summary>A host key of a server.</summary>
/// <param name="Type">The key type, for example <c>ssh-ed25519</c>.</param>
/// <param name="Key">The key as <c>&lt;type&gt; &lt;base64&gt;</c>, the form a target stores and a request sends back.</param>
/// <param name="Fingerprint">The SHA-256 fingerprint as OpenSSH prints it, <c>SHA256:...</c>.</param>
public sealed record BackupHostKey(string Type, string Key, string Fingerprint);

/// <summary>The outcome of a target's last connection test.</summary>
/// <param name="TestedAt">When it ran, UTC.</param>
/// <param name="Succeeded">The box signed in, created the folder if needed, and wrote and removed a test file.</param>
/// <param name="ErrorCode">Why it failed: <c>backup.target.unreachable</c>, <c>backup.target.host_key_changed</c>, <c>backup.target.auth_failed</c>, <c>backup.target.not_writable</c> or, over SMB, <c>backup.target.password_refused</c> and <c>backup.target.share_not_found</c>.</param>
/// <param name="ErrorParams">The error's params.</param>
public sealed record BackupTargetTest(DateTimeOffset TestedAt, bool Succeeded, string? ErrorCode, JsonElement? ErrorParams);

/// <summary>The space of the file system the target's folder is on, as the server reported it.</summary>
/// <param name="TotalBytes">Its size.</param>
/// <param name="FreeBytes">What the target's user can still write.</param>
/// <param name="MeasuredAt">When the server reported it: the last connection test or backup run, UTC.</param>
public sealed record BackupTargetSpace(long TotalBytes, long FreeBytes, DateTimeOffset MeasuredAt);

/// <summary>A place backups go to.</summary>
/// <param name="Id">Stable id.</param>
/// <param name="Name">The name the administrator gave it, unique on the box.</param>
/// <param name="Kind">How the box reaches it.</param>
/// <param name="Host">The server's name or address.</param>
/// <param name="Port">The SSH or SMB port.</param>
/// <param name="User">The user the box signs in as.</param>
/// <param name="Path">
/// The folder on the server, relative to the user's login folder or absolute; empty for the login folder. Over SMB the
/// folder in the share; empty for the share itself.
/// </param>
/// <param name="HostKey">The host key the administrator confirmed; the box accepts no other. Null over SMB.</param>
/// <param name="PublicKey">The public half of the target's own SSH key, the line for the server's <c>authorized_keys</c>. Null over SMB.</param>
/// <param name="CreatedAt">When it was added, UTC.</param>
/// <param name="LastTest">The last connection test, or none yet.</param>
/// <param name="Space">The space on the server; null until a test or run measured it, or when the server does not report it.</param>
/// <param name="Purpose">A target backups go to, or a server the box pulls from.</param>
/// <param name="AuthorizedKeys">
/// For a server: the line for its <c>authorized_keys</c>, which lets the key only read below <paramref name="Path"/>
/// (<c>restrict</c> and rsync's <c>rrsync -ro</c>); null for a target.
/// </param>
/// <param name="Share">Over SMB: the shared folder's name on the server; null over SFTP.</param>
public sealed record BackupTarget(
    long Id,
    string Name,
    BackupTargetKind Kind,
    string Host,
    int Port,
    string User,
    string Path,
    BackupHostKey? HostKey,
    string? PublicKey,
    DateTimeOffset CreatedAt,
    BackupTargetTest? LastTest,
    BackupTargetSpace? Space,
    BackupTargetPurpose Purpose,
    string? AuthorizedKeys,
    string? Share);

/// <summary>Every backup target, by name.</summary>
public sealed record BackupTargetList(IReadOnlyList<BackupTarget> Targets);

/// <summary>A new target, or the changes to one.</summary>
/// <param name="Name">1 to 64 characters, unique on the box.</param>
/// <param name="Host">A host name, IPv4 or IPv6 address.</param>
/// <param name="User">The user on the server; over SMB also <c>DOMAIN\name</c>.</param>
/// <param name="Port">The port; 22, or 445 over SMB, when left out.</param>
/// <param name="Path">
/// The folder on the server; empty or left out for the login folder. For a server, the absolute folder its key may read
/// below, <c>/</c> when left out. Over SMB the folder in the share.
/// </param>
/// <param name="HostKey">
/// The host key the administrator confirmed, as <c>&lt;type&gt; &lt;base64&gt;</c> or a known_hosts line. Required for a
/// new target and when the host or port changes; left out, a change keeps the key.
/// </param>
/// <param name="Purpose">A target or a server; set when it is added, a change keeps it.</param>
/// <param name="Password">
/// For a new target: the user's password on the server. The box signs in with it once, adds its key and tests the
/// connection; nothing is saved when that fails. It is not stored, and a change ignores it. Over SMB it is required and
/// stored, because every connection needs it; a change without one keeps it unless the server or the user changes.
/// </param>
/// <param name="Kind">SFTP or SMB; set when it is added, a change keeps it.</param>
/// <param name="Share">Over SMB: the shared folder's name on the server.</param>
public sealed record BackupTargetRequest(
    string Name,
    string Host,
    string User,
    int? Port = null,
    string? Path = null,
    string? HostKey = null,
    BackupTargetPurpose Purpose = BackupTargetPurpose.Target,
    string? Password = null,
    BackupTargetKind Kind = BackupTargetKind.Sftp,
    string? Share = null);

/// <summary>The user's password on a target's server: used for one sign-in and not stored, or kept for an SMB target.</summary>
public sealed record BackupTargetPassword(string Password);

/// <summary>A server whose host keys the box reads before a target is saved.</summary>
/// <param name="Host">A host name, IPv4 or IPv6 address.</param>
/// <param name="Port">The SSH port; 22 when left out.</param>
public sealed record BackupHostKeyScanRequest(string Host, int? Port = null);

/// <summary>The host keys the server offered, Ed25519 first.</summary>
public sealed record BackupHostKeyScan(IReadOnlyList<BackupHostKey> Keys);

/// <summary>The new host key of a target, after the administrator checked its fingerprint.</summary>
/// <param name="HostKey">As <c>&lt;type&gt; &lt;base64&gt;</c> or a known_hosts line.</param>
public sealed record BackupHostKeyRequest(string HostKey);

/// <summary>A backup the box found on a target.</summary>
/// <param name="Repository">Its folder below the target's path, for a new job with the backup's key.</param>
/// <param name="Versions">How many versions it holds.</param>
/// <param name="JobId">The job of this box that uses it; null when none does.</param>
public sealed record BackupRepositoryFound(string Repository, int Versions, long? JobId);

/// <summary>The backups on a target, by folder.</summary>
public sealed record BackupRepositoryList(IReadOnlyList<BackupRepositoryFound> Repositories);
