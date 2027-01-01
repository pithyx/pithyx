using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Jobs;

namespace Pithyx.Daemon.Backups;

/// <summary>A snapshot mounted read-only over a live folder while restic runs, so the stored paths are the live ones.</summary>
/// <param name="Snapshot">The snapshot, <c>&lt;dataset&gt;@&lt;name&gt;</c>.</param>
/// <param name="Mountpoint">The dataset's mountpoint.</param>
public sealed record SnapshotMount(string Snapshot, string Mountpoint);

/// <summary>
/// restic's command lines (D415), pure: every call runs with a cleared environment, the repository over SFTP through
/// the target's hardened ssh (<see cref="BackupSsh.Options"/>) or in a mounted share (<see cref="BackupSmb"/>), the key
/// from a file, and JSON output.
/// </summary>
public static class ResticCommands
{
    /// <summary>restic's exit codes.</summary>
    public const int Incomplete = 3;
    public const int RepositoryMissing = 10;
    public const int Locked = 11;
    public const int WrongPassword = 12;
    public const int Interrupted = 130;

    /// <summary>The tag of versions the retention always keeps.</summary>
    public const string ProtectedTag = "pithyx-protected";

    /// <summary>The tag of every version the box makes. The retention only looks at versions with it.</summary>
    public const string OwnTag = "pithyx";

    /// <summary>The namespace script's exit code when a snapshot could not be mounted.</summary>
    public const int MountFailed = 70;

    /// <summary>Progress lines per second; restic prints none without it when stdout is no terminal.</summary>
    public const string ProgressFps = "0.5";

    /// <summary>
    /// Where the namespace script mounts the snapshots before it binds them over their live folders. A tmpfs is mounted
    /// on it inside the namespace, so the host only ever sees the empty folder.
    /// </summary>
    public const string StageDirectory = "/run/pithyx/backup-stage";

    /// <summary>
    /// Mounts each snapshot read-only on an empty folder of a private tmpfs and binds it over the dataset's mountpoint
    /// (ZFS refuses to mount over a folder that is not empty), then runs the rest. Runs in a private mount namespace, so
    /// nobody else sees the mounts and they go away with the process. Never goes through <c>.zfs/snapshot</c>, whose
    /// automounts would reach every bind of the share on the host and keep the snapshot busy.
    /// </summary>
    public const string MountScript =
        """
        stage=$1
        shift
        mkdir -p "$stage" && mount -t tmpfs -o mode=0700,size=64k pithyx-backup "$stage" || exit 70
        i=0
        while [ "$1" != "--" ]; do
          i=$((i + 1))
          mkdir "$stage/$i" && mount -t zfs -o ro "$1" "$stage/$i" && mount --bind "$stage/$i" "$2" || exit 70
          shift 2
        done
        shift
        exec "$@"
        """;

    /// <summary>The repository URL: the target's alias and the folder on the server, relative to the login folder or absolute.</summary>
    public static string Repository(string remotePath) => "sftp:" + BackupSsh.Alias + ":" + remotePath;

    /// <summary>
    /// restic's <c>sftp.command</c>: ssh with the target's options. restic splits it at spaces, so no option may hold a
    /// space or a quote; the options are checked values and paths of the key folder.
    /// </summary>
    public static string SftpCommand(IReadOnlyList<string> sshOptions)
    {
        ArgumentNullException.ThrowIfNull(sshOptions);
        if (sshOptions.Any(option => option.Length == 0 || option.Any(character => char.IsWhiteSpace(character) || character is '"' or '\'' or '\\')))
        {
            throw new ArgumentException("An ssh option holds a space or a quote.", nameof(sshOptions));
        }
        return "ssh " + string.Join(' ', sshOptions) + " " + BackupSsh.Alias + " -s sftp";
    }

    /// <summary>The flags of a repository on a server, reached with <paramref name="sshOptions"/>.</summary>
    public static IReadOnlyList<string> OverSftp(string remotePath, IReadOnlyList<string> sshOptions) =>
        ["-r", Repository(remotePath), "-o", "sftp.command=" + SftpCommand(sshOptions)];

    /// <summary>The flags of a repository in a mounted share.</summary>
    public static IReadOnlyList<string> InFolder(string mountpoint, string path) =>
        ["-r", Path.Combine(mountpoint, path.TrimStart('/'))];

    /// <summary>The flags every call has: where the repository is, its key, limits and the cache.</summary>
    public static IReadOnlyList<string> Global(IReadOnlyList<string> repository, string passwordFile, int uploadLimitKib, int downloadLimitKib, string? cacheDir)
    {
        var arguments = new List<string>([.. repository, "--password-file", passwordFile, "--json"]);
        if (uploadLimitKib > 0)
        {
            arguments.AddRange(["--limit-upload", Text(uploadLimitKib)]);
        }
        if (downloadLimitKib > 0)
        {
            arguments.AddRange(["--limit-download", Text(downloadLimitKib)]);
        }
        arguments.AddRange(cacheDir is null ? ["--no-cache"] : ["--cache-dir", cacheDir]);
        return arguments;
    }

    /// <summary>
    /// <c>env</c>'s arguments that run restic with a cleared environment and <paramref name="arguments"/>. For a
    /// repository in a mounted share Go's scheduler sends no signals, since they interrupt calls of the kernel's SMB
    /// client (restic's documentation asks for it).
    /// </summary>
    public static IReadOnlyList<string> Env(IReadOnlyList<string> arguments, bool inShare = false) =>
        [.. BackupSsh.CleanEnvironment(), "RESTIC_PROGRESS_FPS=" + ProgressFps, .. inShare ? ["GODEBUG=asyncpreemptoff=1"] : Array.Empty<string>(), "restic", .. arguments];

    public static IReadOnlyList<string> Init(IReadOnlyList<string> global) => [.. global, "init"];

    /// <summary>Reads the repository's config: proves the repository is there and the key opens it.</summary>
    public static IReadOnlyList<string> Verify(IReadOnlyList<string> global) => [.. global, "cat", "config"];

    public static IReadOnlyList<string> Backup(IReadOnlyList<string> global, IReadOnlyList<string> paths, IReadOnlyList<string> excludes, string host)
    {
        var arguments = new List<string>(global) { "backup", "--group-by", "", "--host", host, "--tag", OwnTag };
        foreach (var pattern in excludes)
        {
            arguments.AddRange(["--exclude", pattern]);
        }
        arguments.Add("--");
        arguments.AddRange(paths);
        return arguments;
    }

    /// <summary>
    /// <c>unshare</c>'s arguments that mount the snapshots in a private namespace and then run <paramref name="command"/>.
    /// Parents are mounted before their children; a child's mountpoint is then a folder in the parent's snapshot.
    /// </summary>
    public static IReadOnlyList<string> InNamespace(IReadOnlyList<SnapshotMount> mounts, IReadOnlyList<string> command)
    {
        ArgumentNullException.ThrowIfNull(mounts);
        var arguments = new List<string> { "--mount", "--propagation", "private", "--", "sh", "-c", MountScript, "sh", StageDirectory };
        foreach (var mount in mounts.OrderBy(mount => mount.Mountpoint.Length).ThenBy(mount => mount.Mountpoint, StringComparer.Ordinal))
        {
            arguments.AddRange([mount.Snapshot, mount.Mountpoint]);
        }
        arguments.Add("--");
        arguments.AddRange(command);
        return arguments;
    }

    /// <summary>
    /// <c>forget --prune</c> with the retention, over every version the box made; null when it keeps all. Versions that
    /// somebody else made in a repository the box was connected to stay, and versions with the tag <see cref="ProtectedTag"/> are always kept.
    /// </summary>
    public static IReadOnlyList<string>? Forget(IReadOnlyList<string> global, BackupRetention retention)
    {
        ArgumentNullException.ThrowIfNull(retention);
        if (retention.KeepsAll)
        {
            return null;
        }
        var arguments = new List<string>(global) { "forget", "--prune", "--tag", OwnTag, "--group-by", "", "--keep-tag", ProtectedTag };
        void Keep(string flag, int count)
        {
            if (count > 0)
            {
                arguments.AddRange([flag, Text(count)]);
            }
        }
        Keep("--keep-last", retention.Last);
        Keep("--keep-hourly", retention.Hourly);
        Keep("--keep-daily", retention.Daily);
        Keep("--keep-weekly", retention.Weekly);
        Keep("--keep-monthly", retention.Monthly);
        Keep("--keep-yearly", retention.Yearly);
        return arguments;
    }

    /// <summary>
    /// Removes stale locks only: of a process of this host that is gone, or not refreshed for 30 minutes. A running
    /// restic refreshes its lock every 5 minutes.
    /// </summary>
    public static IReadOnlyList<string> Unlock(IReadOnlyList<string> global) => [.. global, "unlock"];

    /// <summary>Every version in the repository.</summary>
    public static IReadOnlyList<string> Snapshots(IReadOnlyList<string> global) => [.. global, "snapshots"];

    /// <summary>What changed from version <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static IReadOnlyList<string> Diff(IReadOnlyList<string> global, string from, string to) => [.. global, "diff", "--", from, to];

    /// <summary>Every file and folder of a version.</summary>
    public static IReadOnlyList<string> List(IReadOnlyList<string> global, string snapshot) => [.. global, "ls", "--", snapshot];

    /// <summary>Adds or removes <see cref="ProtectedTag"/> on a version; restic gives the version a new id.</summary>
    public static IReadOnlyList<string> Protect(IReadOnlyList<string> global, string snapshot, bool protect) =>
        [.. global, "tag", protect ? "--add" : "--remove", ProtectedTag, "--", snapshot];

    /// <summary>
    /// <c>mount</c> of every version at <c>ids/&lt;full id&gt;</c> below <paramref name="mountpoint"/>, read-only, for the
    /// daemon's user only. It serves until it gets SIGINT, which unmounts.
    /// </summary>
    public static IReadOnlyList<string> Mount(IReadOnlyList<string> global, string mountpoint) =>
        [.. global, "mount", "--path-template", MountIds + "/%I", "--", mountpoint];

    /// <summary>The folder of the mount that holds each version under its full id.</summary>
    public const string MountIds = "ids";

    /// <summary>The line <c>mount</c> prints once the mount is there.</summary>
    public const string MountReady = "Now serving the repository";

    /// <summary>
    /// <c>restore</c> of <paramref name="paths"/> (live paths as stored, with their parents) of a version below
    /// <paramref name="target"/>, which then holds each path in full but for <paramref name="without"/>.
    /// </summary>
    public static IReadOnlyList<string> Restore(IReadOnlyList<string> global, string snapshot, string target, IReadOnlyList<string> paths, IReadOnlyList<string>? without = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var arguments = new List<string>(global) { "restore", "--target", target };
        foreach (var path in paths)
        {
            arguments.AddRange(["--include", Literal(path)]);
        }
        foreach (var path in without ?? [])
        {
            arguments.AddRange(["--include", "!" + LiteralOfRestic(path)]);
        }
        arguments.AddRange(["--", snapshot]);
        return arguments;
    }

    /// <summary><c>dump</c> of one file of a version to stdout.</summary>
    public static IReadOnlyList<string> Dump(IReadOnlyList<string> global, string snapshot, string path) => [.. global, "dump", "--", snapshot, path];

    /// <summary>Builds the index again from the packs that are there.</summary>
    public static IReadOnlyList<string> RepairIndex(IReadOnlyList<string> global) => [.. global, "repair", "index"];

    /// <summary>Takes what is intact out of damaged packs and removes them, so that a backup adds the rest again.</summary>
    public static IReadOnlyList<string> RepairPacks(IReadOnlyList<string> global, IReadOnlyList<string> packs) => [.. global, "repair", "packs", "--", .. packs];

    /// <summary>
    /// Says what each version, or only <paramref name="snapshot"/>, misses in the repository (<see cref="ResticLost"/>).
    /// Always a dry run: for real, restic would leave the files in the versions, only shorter (D431).
    /// </summary>
    public static IReadOnlyList<string> FindLost(IReadOnlyList<string> global, string? snapshot) =>
        [.. global, "repair", "snapshots", "--dry-run", .. snapshot is null ? Array.Empty<string>() : ["--", snapshot]];

    /// <summary>
    /// Takes <paramref name="paths"/> out of a version. It gets a new id and keeps its time, its tags and the id it was
    /// made with.
    /// </summary>
    public static IReadOnlyList<string> TakeOut(IReadOnlyList<string> global, string snapshot, IReadOnlyList<string> paths) =>
        [.. global, "rewrite", "--forget", .. paths.SelectMany(path => new[] { "--exclude", LiteralOfRestic(path) }), "--", snapshot];

    /// <summary>The most bytes of paths one call takes; Linux allows about 2 MiB of arguments.</summary>
    public const int MaxPathBytes = 1 << 20;

    /// <summary>The first of <paramref name="paths"/> that fit into one call.</summary>
    public static IReadOnlyList<string> Fitting(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var bytes = 0;
        // Each comes with its flag, its end and its share of the argument table.
        return [.. paths.TakeWhile(path => (bytes += System.Text.Encoding.UTF8.GetByteCount(LiteralOfRestic(path)) + 32) <= MaxPathBytes)];
    }

    /// <summary>A path restic named as a pattern. A byte that is no UTF-8 cannot be written as text, so it matches any character.</summary>
    private static string LiteralOfRestic(string path) => Literal(path).Replace('\uFFFD', '?');

    /// <summary>A path as a restic pattern that matches only itself: the pattern characters escaped.</summary>
    public static string Literal(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var builder = new System.Text.StringBuilder(path.Length + 8);
        foreach (var character in path)
        {
            if (character is '\\' or '*' or '?' or '[')
            {
                builder.Append('\\');
            }
            builder.Append(character);
        }
        return builder.ToString();
    }

    /// <summary><c>stats</c> in raw-data mode: what the repository takes on the target after compression and deduplication.</summary>
    public static IReadOnlyList<string> Stats(IReadOnlyList<string> global) => [.. global, "stats", "--mode", "raw-data"];

    /// <summary>
    /// <c>check</c>, reading back <paramref name="readPercent"/> percent of the data. Never with <c>--with-cache</c>: the
    /// box's copy of the index would hide that the target's is damaged.
    /// </summary>
    public static IReadOnlyList<string> Check(IReadOnlyList<string> global, int readPercent)
    {
        var arguments = new List<string>(global) { "check" };
        if (readPercent > 0)
        {
            arguments.Add("--read-data-subset=" + Text(readPercent) + "%");
        }
        return arguments;
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>What a run of restic reported, collected from its JSON lines.</summary>
public sealed class ResticReport
{
    public JobProgress? Progress { get; set; }
    public long? Files { get; set; }
    public long? Bytes { get; set; }
    public long? AddedBytes { get; set; }
    public string? Snapshot { get; set; }

    /// <summary>What the repository takes on the target after the run, from <c>stats</c>.</summary>
    public long? RepositoryBytes { get; set; }

    /// <summary>Files and folders restic could not read.</summary>
    public int Warnings { get; set; }

    /// <summary>The first of them with restic's message, for the log and the run's details.</summary>
    public List<ResticUnreadable> WarningItems { get; } = [];

    /// <summary>Errors a check found.</summary>
    public int CheckErrors { get; set; }

    /// <summary>Unchanged files a backup sent again because their data was gone from the repository.</summary>
    public int Healed { get; set; }

    /// <summary>A restore test's files that are larger than its limit and were left out.</summary>
    public long LeftOut { get; set; }

    /// <summary>The packs a check found damaged; <c>repair packs</c> takes them.</summary>
    public List<string> BrokenPacks { get; } = [];

    /// <summary>A restore test's files that were the same as the originals; null for the other runs.</summary>
    public long? Compared { get; set; }

    /// <summary>How many of <see cref="WarningItems"/> are kept.</summary>
    public int MaxWarningItems { get; init; } = ResticOutput.KeptWarningItems;
}

/// <summary>A file or folder restic could not read: its path as restic saw it and restic's message.</summary>
public sealed record ResticUnreadable(string Item, string Message)
{
    /// <summary>A restore or a restore test could not read its data on the target.</summary>
    public bool Damaged { get; init; }

    /// <summary>Why, as the run's details name it: <c>permission</c>, <c>missing</c> (gone while the run read it), <c>damaged</c> or <c>other</c>.</summary>
    public string Reason =>
        Message.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ? "permission"
        : Damaged ? "damaged"
        : Message.Contains("no such file", StringComparison.OrdinalIgnoreCase) ? "missing"
        : "other";
}

/// <summary>A file or folder of a version whose data is gone from the repository.</summary>
/// <param name="Path">Its path as restic stored it; <c>/</c> when nothing of the version can be read.</param>
/// <param name="Folder">The list of a folder is gone, and with it everything below.</param>
public sealed record ResticLostEntry(string Path, bool Folder);

/// <summary>A version that misses data, by the start of its id.</summary>
public sealed record ResticLostVersion(string Snapshot, IReadOnlyList<ResticLostEntry> Entries);

/// <summary>Collects what versions miss from the lines of <see cref="ResticCommands.FindLost"/>, which are text also with <c>--json</c>.</summary>
public sealed partial class ResticLost
{
    private readonly List<(string Snapshot, List<ResticLostEntry> Entries)> _versions = [];

    /// <summary>The versions that miss something.</summary>
    public IReadOnlyList<ResticLostVersion> Versions =>
        [.. _versions.Where(version => version.Entries.Count > 0).Select(version => new ResticLostVersion(version.Snapshot, version.Entries))];

    public void Read(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (Version().Match(line) is { Success: true } version)
        {
            _versions.Add((version.Groups["id"].Value, []));
        }
        else if (_versions.Count > 0 && Entry().Match(line) is { Success: true } entry)
        {
            _versions[^1].Entries.Add(new ResticLostEntry(Unquote(entry.Groups["path"].Value), entry.Groups["kind"].Value == "dir"));
        }
    }

    /// <summary>The text of a string quoted by Go's <c>%q</c>; a byte that is no UTF-8 becomes U+FFFD.</summary>
    public static string Unquote(string quoted) => Escape().Replace(quoted, match =>
    {
        var escape = match.Value[1..];
        return escape[0] switch
        {
            'a' => "\a",
            'b' => "\b",
            'f' => "\f",
            'n' => "\n",
            'r' => "\r",
            't' => "\t",
            'v' => "\v",
            'x' or 'u' or 'U' when escape.Length > 1 => Character(int.Parse(escape.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture), escape[0] == 'x'),
            _ => escape,
        };
    });

    private static string Character(int value, bool isByte) =>
        (isByte && value >= 0x80) || !System.Text.Rune.IsValid(value) ? "\uFFFD" : new System.Text.Rune(value).ToString();

    [GeneratedRegex(@"^snapshot (?<id>[0-9a-f]{8,64}) of \[")]
    private static partial Regex Version();

    [GeneratedRegex(@"^  (?<kind>file|dir) ""(?<path>(?:[^""\\]|\\.)*)"": (?:removed missing content|replaced with empty directory|not readable)$")]
    private static partial Regex Entry();

    [GeneratedRegex(@"\\(?:x[0-9a-f]{2}|u[0-9a-f]{4}|U[0-9a-f]{8}|.)")]
    private static partial Regex Escape();
}

/// <summary>restic's JSON lines and exit codes (D415), pure.</summary>
public static partial class ResticOutput
{
    /// <summary>
    /// Whether restic's message says that data on the target is damaged or gone, as against a target that did not answer.
    /// </summary>
    public static bool IsDamage(string message) => Damage().IsMatch(message) || Crash().IsMatch(message);

    /// <summary>The message of a file whose data is gone from the repository, in restic's words.</summary>
    public const string LostMessage = "not found in repository";

    /// <summary>The start of the id of a version whose file on the target cannot be read, from restic's message; null without one.</summary>
    public static string? DamagedSnapshot(string message) =>
        UnreadableSnapshot().Match(message) is { Success: true } match ? match.Groups["id"].Value : null;

    [GeneratedRegex(@"invalid data returned|file is too short|returned invalid hash|does not match|ciphertext verification failed|is damaged|unexpected pack id|unexpected file size|not found in (index|repository|the index)|[Uu]nknown blob|index is not complete|: does not exist|no such file or directory|file does not exist|contains \d+ errors|repository contains (errors|damaged)")]
    private static partial Regex Damage();

    /// <summary>Whether a restore ended at the first file whose data the index does not know, before it wrote anything.</summary>
    public static bool StoppedAtLost(string standardError) => UnknownBlob().IsMatch(standardError);

    /// <summary>
    /// Whether restic could not read something while it looked for what versions miss. It then calls folders lost that
    /// may be intact, and still ends with 0.
    /// </summary>
    public static bool ReadFailed(string standardError) => LostConnection(standardError) || FailedRead().IsMatch(standardError);

    [GeneratedRegex(@"[Uu]nknown blob")]
    private static partial Regex UnknownBlob();

    [GeneratedRegex(@"\b(Load|LoadRaw|List|Stat)\(.*(failed|returned error)")]
    private static partial Regex FailedRead();

    // restic 0.18 crashes when it lists a version with a folder it cannot read.
    [GeneratedRegex(@"panic: runtime error[\s\S]*restic/internal/walker")]
    private static partial Regex Crash();

    [GeneratedRegex(@"LoadRaw\(<snapshot/(?<id>[0-9a-f]{8,64})>\)")]
    private static partial Regex UnreadableSnapshot();

    /// <summary>Unreadable files kept per run.</summary>
    public const int KeptWarningItems = 100;

    /// <summary>Reads one line of stdout or stderr into <paramref name="report"/>. Returns whether it was a progress line.</summary>
    public static bool Read(string line, ResticReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith('{'))
        {
            return false;
        }
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            switch (String(root, "message_type"))
            {
                case "status":
                    report.Progress = new JobProgress(
                        Number(root, "files_done"),
                        Number(root, "total_files"),
                        Number(root, "bytes_done"),
                        Number(root, "total_bytes"),
                        root.TryGetProperty("current_files", out var current) && current.ValueKind == JsonValueKind.Array && current.GetArrayLength() > 0
                            ? current[0].GetString()
                            : null);
                    return true;
                case "summary" when root.TryGetProperty("snapshot_id", out _) || root.TryGetProperty("total_files_processed", out _):
                    report.Files = Number(root, "total_files_processed");
                    report.Bytes = Number(root, "total_bytes_processed");
                    report.AddedBytes = Number(root, "data_added_packed");
                    report.Snapshot = String(root, "snapshot_id");
                    return false;
                case "summary" when root.TryGetProperty("num_errors", out _):
                    report.CheckErrors = (int)Number(root, "num_errors");
                    if (root.TryGetProperty("broken_packs", out var packs) && packs.ValueKind == JsonValueKind.Array)
                    {
                        report.BrokenPacks.AddRange(packs.EnumerateArray().Select(pack => pack.GetString()).OfType<string>());
                    }
                    return false;
                case "error" when root.TryGetProperty("error", out var again) && (String(again, "message") ?? "").Contains("storing the file again", StringComparison.Ordinal):
                    // Not a problem but its end: the file's blocks were gone from the repository and are there again.
                    report.Healed++;
                    return false;
                case "error":
                    report.Warnings++;
                    if (report.WarningItems.Count < report.MaxWarningItems)
                    {
                        // A check names no file, only what is wrong.
                        var message = root.TryGetProperty("error", out var error) ? String(error, "message") ?? "" : String(root, "message") ?? "";
                        report.WarningItems.Add(new ResticUnreadable(String(root, "item") ?? "", message));
                    }
                    return false;
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A status line of <c>restore --json</c> as progress; null for any other line.</summary>
    public static JobProgress? RestoreProgress(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith('{'))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            return String(root, "message_type") == "status"
                ? new JobProgress(Number(root, "files_restored"), Number(root, "total_files"), Number(root, "bytes_restored"), Number(root, "total_bytes"), null)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The repository's stored size from the JSON of <c>stats --mode raw-data</c>; null without it.</summary>
    public static long? RepositoryBytes(string standardOutput)
    {
        ArgumentNullException.ThrowIfNull(standardOutput);
        foreach (var line in standardOutput.Split('\n'))
        {
            if (!line.TrimStart().StartsWith('{'))
            {
                continue;
            }
            try
            {
                using var document = JsonDocument.Parse(line);
                if (document.RootElement.TryGetProperty("total_size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var bytes) && bytes >= 0)
                {
                    return bytes;
                }
            }
            catch (JsonException)
            {
            }
        }
        return null;
    }

    /// <summary>
    /// Whether the connection broke off while restic worked. restic does not connect again: everything it reads or writes
    /// after that fails, which says nothing about the files.
    /// </summary>
    public static bool LostConnection(string standardError)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        return standardError.Contains(": connection lost", StringComparison.Ordinal) || standardError.Contains(": ssh command exited", StringComparison.Ordinal);
    }

    /// <summary>
    /// The error of a failed call, or null for exit 0 (and 3 of a backup, which is a warning). Connection failures are
    /// read from the messages in stderr, as for a target's test.
    /// </summary>
    public static PithyxException? Failure(int exitCode, string standardError, string remotePath)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        if (exitCode is 0 or ResticCommands.Incomplete)
        {
            return null;
        }
        if (BackupTargetAccess.ConnectionFailure(standardError) is { } connection)
        {
            return connection;
        }
        return exitCode switch
        {
            ResticCommands.RepositoryMissing => new PithyxException(ErrorCodes.BackupRepositoryNotFound, new Dictionary<string, object?> { ["path"] = remotePath }),
            ResticCommands.Locked => new PithyxException(ErrorCodes.BackupRepositoryLocked),
            ResticCommands.WrongPassword => new PithyxException(ErrorCodes.BackupRepositoryWrongKey),
            ResticCommands.MountFailed => new PithyxException(ErrorCodes.BackupSourceUnavailable, new Dictionary<string, object?> { ["reason"] = "snapshot", ["share"] = "" }),
            _ when standardError.Contains("config file already exists", StringComparison.Ordinal) =>
                new PithyxException(ErrorCodes.BackupRepositoryExists, new Dictionary<string, object?> { ["path"] = remotePath }),
            _ when LostConnection(standardError) => BackupSsh.Unreachable("lost"),
            _ when standardError.Contains("sftp: no space left on device", StringComparison.Ordinal) || BackupSmb.FullShare(standardError) =>
                new PithyxException(ErrorCodes.BackupTargetNotWritable, new Dictionary<string, object?> { ["path"] = remotePath, ["reason"] = "full" }),
            _ when BackupSmb.ReadOnlyShare(standardError) =>
                new PithyxException(ErrorCodes.BackupTargetNotWritable, new Dictionary<string, object?> { ["path"] = remotePath, ["reason"] = "write" }),
            _ when IsDamage(standardError) => new PithyxException(ErrorCodes.BackupRepositoryDamaged),
            _ => new PithyxException(ErrorCodes.BackupRunFailed, new Dictionary<string, object?> { ["reason"] = "exit", ["exitCode"] = exitCode }),
        };
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number
        : element.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Number ? (long)value.GetDouble()
        : 0;
}
