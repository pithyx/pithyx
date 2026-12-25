using System.Text.Json;
using System.Text.RegularExpressions;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Backups;

/// <summary>What a target needs for a connection: where it is and the keys on both ends.</summary>
public sealed record SshEndpoint(string Host, int Port, string User, string HostKey, string PrivateKey);

/// <summary>The size of the file system behind an SFTP folder and what its user can still write, in bytes.</summary>
public sealed record SftpSpace(long TotalBytes, long FreeBytes);

/// <summary>What a target's connection test found: null for no error, and the space when the server reported it.</summary>
public sealed record SftpProbe(PithyxException? Error, SftpSpace? Space);

/// <summary>
/// SSH for backup targets, through <see cref="ICommandRunner"/> and hardened like the catalogs' git (D414): no system or
/// user configuration (<c>-F /dev/null</c>, <c>env -i</c>), no agent, only the target's own key, only the pinned host key
/// (<c>StrictHostKeyChecking=yes</c> against a known_hosts file holding nothing else), and the server named only through
/// options, so no host or user can be read as an option. Keys go to ssh in a folder only root can enter, removed after
/// each call.
/// </summary>
public sealed partial class BackupSsh(ICommandRunner commands)
{
    /// <summary>The name ssh knows the target by in its known_hosts file, whatever its address and port.</summary>
    public const string Alias = "pithyx-target";

    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(60);

    private const int MaxRepositoryFiles = 20;
    private const int SearchDepth = 2;
    private const int MaxSearchedFolders = 200;
    private const int MaxRepositoryFileSize = 64 * 1024;

    /// <summary>Makes an Ed25519 key; returns the private key in OpenSSH format and the public line.</summary>
    public async Task<(string PrivateKey, string PublicKey)> KeygenAsync(string comment, CancellationToken cancellationToken)
    {
        using var folder = new KeyFolder();
        var key = Path.Combine(folder.Path, "key");
        var result = await commands.RunAsync(new CommandRequest("ssh-keygen", ["-q", "-t", "ed25519", "-N", "", "-C", comment, "-f", key], TimeSpan.FromSeconds(30), SecretOutput: true), cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new PithyxException(ErrorCodes.SystemInternalUnexpected);
        }
        return (File.ReadAllText(key), File.ReadAllText(key + ".pub").Trim());
    }

    /// <summary>The host keys the server offers. Throws <see cref="ErrorCodes.BackupHostKeyScanFailed"/>.</summary>
    public async Task<IReadOnlyList<BackupHostKey>> ScanAsync(string host, int port, CancellationToken cancellationToken)
    {
        CommandResult result;
        try
        {
            result = await commands.RunAsync(
                new CommandRequest("ssh-keyscan", ["-T", "15", "-t", string.Join(',', SshHostKeys.Types), "-p", BackupTargetRules.Text(port), "--", host], TimeSpan.FromSeconds(30)),
                cancellationToken);
        }
        catch (TimeoutException)
        {
            throw ScanFailed("timeout");
        }
        var keys = SshHostKeys.ParseScan(result.StandardOutput);
        if (keys.Count > 0)
        {
            return keys;
        }
        throw ScanFailed(result.StandardError.Contains("Name or service not known", StringComparison.Ordinal)
            || result.StandardError.Contains("No address associated", StringComparison.Ordinal)
            || result.StandardError.Contains("Temporary failure in name resolution", StringComparison.Ordinal)
            ? "dns"
            : "none");
    }

    /// <summary>
    /// Signs in to the target, creates its folder if missing, writes and removes a test file, and asks for the space.
    /// The error is null when all worked, else <see cref="ErrorCodes.BackupTargetUnreachable"/>,
    /// <see cref="ErrorCodes.BackupTargetHostKeyChanged"/>, <see cref="ErrorCodes.BackupTargetAuthFailed"/> or
    /// <see cref="ErrorCodes.BackupTargetNotWritable"/>.
    /// </summary>
    public async Task<SftpProbe> ProbeAsync(SshEndpoint endpoint, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var folder = new KeyFolder();
        var empty = Path.Combine(folder.Path, "empty");
        File.WriteAllBytes(empty, []);
        var testFile = ".pithyx-test-" + Auth.Secrets.NewToken(8).ToLowerInvariant();
        var script = ProbeScript(path, empty, testFile);
        CommandResult result;
        try
        {
            result = await commands.RunAsync(
                new CommandRequest("env", [.. CleanEnvironment(), "sftp", .. Options(folder, endpoint), "-b", "-", Alias], ProbeTimeout, StandardInput: script),
                cancellationToken);
        }
        catch (TimeoutException)
        {
            return new SftpProbe(Unreachable("timeout"), null);
        }
        var error = ProbeOutcome(result, path);
        return new SftpProbe(error, error is null ? ParseSpace(result.StandardOutput) : null);
    }

    /// <summary>
    /// Signs in to a server as a pull does and lists the top of the folder its key may read. Null when that worked, else
    /// the connection's error, <see cref="ErrorCodes.BackupServerRsyncMissing"/> or <see cref="ErrorCodes.BackupServerRefused"/>.
    /// </summary>
    public async Task<PithyxException?> ProbeServerAsync(SshEndpoint endpoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var folder = new KeyFolder();
        try
        {
            return BackupRsync.ProbeOutcome(await commands.RunAsync(BackupRsync.Probe(folder, endpoint), cancellationToken));
        }
        catch (TimeoutException)
        {
            return Unreachable("timeout");
        }
    }

    /// <summary>The space behind the target's folder; null when the server cannot be reached or does not report it.</summary>
    public async Task<SftpSpace?> SpaceAsync(SshEndpoint endpoint, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(path);
        using var folder = new KeyFolder();
        var script = (path.Length > 0 ? $"cd \"{path}\"\n" : "") + "df\n";
        try
        {
            var result = await commands.RunAsync(
                new CommandRequest("env", [.. CleanEnvironment(), "sftp", .. Options(folder, endpoint), "-b", "-", Alias], ProbeTimeout, StandardInput: script),
                cancellationToken);
            return result.ExitCode == 0 ? ParseSpace(result.StandardOutput) : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// The restic repositories below a folder of the target, at most two folders deep, with how many versions each has.
    /// Throws the connection's error.
    /// </summary>
    public async Task<IReadOnlyList<(string Path, int Versions)>> FindRepositoriesAsync(SshEndpoint endpoint, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(path);
        var found = new List<(string, int)>();
        var folders = new List<string> { "" };
        for (var depth = 0; depth <= SearchDepth && folders.Count > 0; depth++)
        {
            var listings = await ListAsync(endpoint, path, folders, cancellationToken);
            var next = new List<string>();
            foreach (var (folder, names) in listings)
            {
                if (names.Contains("config") && names.Contains("keys") && names.Contains("snapshots"))
                {
                    found.Add((folder, 0));
                }
                else
                {
                    // Names BackupJobRules.CheckRepository would refuse cannot be connected anyway.
                    next.AddRange(names.Where(name => !name.StartsWith('.') && !name.Any(character => character is '"' or '\\' or ':' or '*' or '?' or '[')).Select(name => folder.Length == 0 ? name : folder + "/" + name));
                }
            }
            folders = [.. next.Take(MaxSearchedFolders)];
        }
        var versions = await ListAsync(endpoint, path, [.. found.Select(entry => (entry.Item1.Length == 0 ? "" : entry.Item1 + "/") + "snapshots")], cancellationToken);
        return [.. found.Select((entry, index) => (entry.Item1, index < versions.Count ? versions[index].Names.Count : 0)).OrderBy(entry => entry.Item1, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The names in each folder below <paramref name="path"/>; none for one that is no folder.</summary>
    private async Task<List<(string Folder, IReadOnlySet<string> Names)>> ListAsync(SshEndpoint endpoint, string path, List<string> folders, CancellationToken cancellationToken)
    {
        if (folders.Count == 0)
        {
            return [];
        }
        using var keys = new KeyFolder();
        var script = new System.Text.StringBuilder();
        foreach (var folder in folders)
        {
            var full = folder.Length == 0 ? path : path.Length == 0 ? folder : path.TrimEnd('/') + "/" + folder;
            // The slash makes sftp list a folder's content and refuse a file.
            script.Append(System.Globalization.CultureInfo.InvariantCulture, $"-ls -1 \"{(full.Length == 0 ? "." : full)}/\"\n");
        }
        var result = await BatchAsync(keys, endpoint, script.ToString(), cancellationToken) ?? throw Unreachable("timeout");
        if (result.ExitCode != 0)
        {
            throw ConnectionFailure(result.StandardError) ?? Unreachable("failed");
        }
        var listings = new List<(string, IReadOnlySet<string>)>();
        HashSet<string>? names = null;
        foreach (var line in result.StandardOutput.Split('\n').Select(line => line.TrimEnd('\r')))
        {
            // sftp repeats each command before its answer.
            if (line.StartsWith("sftp> ", StringComparison.Ordinal))
            {
                names = new HashSet<string>(StringComparer.Ordinal);
                listings.Add((folders[Math.Min(listings.Count, folders.Count - 1)], names));
            }
            else if (line.Length > 0)
            {
                names?.Add(line.TrimEnd('/')[(line.TrimEnd('/').LastIndexOf('/') + 1)..]);
            }
        }
        return listings;
    }

    /// <summary>The config and key files of a restic repository by their path in it; empty when they cannot be read.</summary>
    public async Task<IReadOnlyDictionary<string, byte[]>> GetRepositoryFilesAsync(SshEndpoint endpoint, string repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var folder = new KeyFolder();
        var local = Path.Combine(folder.Path, "files");
        Directory.CreateDirectory(Path.Combine(local, "keys"));
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        // The pattern stays outside the quotes: sftp takes one inside them by its letter.
        if (await BatchAsync(folder, endpoint, $"get \"{repository}/config\" \"{local}/config\"\nget \"{repository}/keys\"/* \"{local}/keys/\"\n", cancellationToken) is not { ExitCode: 0 })
        {
            return files;
        }
        foreach (var path in Directory.EnumerateFiles(local, "*", SearchOption.AllDirectories).Take(MaxRepositoryFiles))
        {
            if (new FileInfo(path).Length <= MaxRepositoryFileSize)
            {
                files[Path.GetRelativePath(local, path)] = await File.ReadAllBytesAsync(path, cancellationToken);
            }
        }
        return files;
    }

    /// <summary>Writes files into a folder on the server, over what is there. Throws the connection's error or <see cref="ErrorCodes.BackupTargetNotWritable"/>.</summary>
    public async Task PutFilesAsync(SshEndpoint endpoint, string path, IReadOnlyDictionary<string, byte[]> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(files);
        using var folder = new KeyFolder();
        var script = new System.Text.StringBuilder();
        var number = 0;
        foreach (var (name, content) in files)
        {
            var local = Path.Combine(folder.Path, "put" + (number++).ToString(System.Globalization.CultureInfo.InvariantCulture));
            await File.WriteAllBytesAsync(local, content, cancellationToken);
            // restic makes its files read-only, and a folder may be gone with them.
            script.Append(System.Globalization.CultureInfo.InvariantCulture, $"-mkdir \"{path}/{Path.GetDirectoryName(name)}\"\n-chmod 600 \"{path}/{name}\"\nput \"{local}\" \"{path}/{name}\"\n");
        }
        var result = await BatchAsync(folder, endpoint, script.ToString(), cancellationToken) ?? throw Unreachable("timeout");
        if (result.ExitCode != 0)
        {
            throw ConnectionFailure(result.StandardError) ?? new PithyxException(ErrorCodes.BackupTargetNotWritable, new Dictionary<string, object?> { ["path"] = path, ["reason"] = "write" });
        }
    }

    /// <summary>Moves the file of a version whose id starts with <paramref name="id"/> to <c>damaged-&lt;id&gt;</c> beside restic's folders; false when that failed.</summary>
    public async Task<bool> MoveVersionAwayAsync(SshEndpoint endpoint, string repository, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var folder = new KeyFolder();
        var listing = await BatchAsync(folder, endpoint, $"ls -1 \"{repository}/snapshots\"\n", cancellationToken);
        var name = listing?.StandardOutput.Split('\n').Select(line => line.Trim()).Where(line => !line.StartsWith("sftp>", StringComparison.Ordinal))
            .Select(line => line[(line.LastIndexOf('/') + 1)..]).FirstOrDefault(line => line.StartsWith(id, StringComparison.Ordinal) && line.All(char.IsAsciiHexDigit));
        return name is not null
            && await BatchAsync(folder, endpoint, $"rename \"{repository}/snapshots/{name}\" \"{repository}/damaged-{name}\"\n", cancellationToken) is { ExitCode: 0 };
    }

    private async Task<CommandResult?> BatchAsync(KeyFolder folder, SshEndpoint endpoint, string script, CancellationToken cancellationToken)
    {
        try
        {
            return await commands.RunAsync(
                new CommandRequest("env", [.. CleanEnvironment(), "sftp", .. Options(folder, endpoint), "-b", "-", Alias], ProbeTimeout, StandardInput: script),
                cancellationToken);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads sftp's <c>df</c> table (OpenSSH, statvfs@openssh.com): a header with Size, Used and Avail, then a line of
    /// KiB. Null without the table, which a server without the extension leaves out.
    /// </summary>
    public static SftpSpace? ParseSpace(string standardOutput)
    {
        ArgumentNullException.ThrowIfNull(standardOutput);
        var lines = standardOutput.Split('\n');
        for (var index = 0; index < lines.Length - 1; index++)
        {
            var header = lines[index].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (header is not ["Size", "Used", "Avail", ..])
            {
                continue;
            }
            var values = lines[index + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (values.Length >= 3
                && long.TryParse(values[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var size)
                && long.TryParse(values[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var available)
                && size > 0)
            {
                return new SftpSpace(size * 1024, Math.Min(available, size) * 1024);
            }
            return null;
        }
        return null;
    }

    /// <summary>
    /// The sftp batch of a probe: each folder of the path made if missing (the leading <c>-</c> ignores an error), then
    /// the test file, then the space, whose error is ignored too (not every server has the extension).
    /// </summary>
    public static string ProbeScript(string path, string localEmptyFile, string testFile)
    {
        ArgumentNullException.ThrowIfNull(path);
        var lines = new List<string>();
        foreach (var folder in BackupTargetRules.Ancestry(path))
        {
            lines.Add($"-mkdir \"{folder}\"");
        }
        if (path.Length > 0)
        {
            lines.Add($"cd \"{path}\"");
        }
        lines.Add($"put \"{localEmptyFile}\" \"{testFile}\"");
        lines.Add($"rm \"{testFile}\"");
        lines.Add("-df");
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>
    /// What a probe's sftp run means. sftp echoes each batch command before it runs it and stops at the first that fails
    /// (exit 1); ssh failures before the session end with 255.
    /// </summary>
    public static PithyxException? ProbeOutcome(CommandResult result, string path)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.ExitCode == 0)
        {
            return null;
        }
        var error = result.StandardError;
        if (ConnectionFailure(error) is { Code: not ErrorCodes.BackupTargetUnreachable } refused)
        {
            return refused;
        }
        if (result.ExitCode == 255 || !result.StandardOutput.Contains("sftp> ", StringComparison.Ordinal))
        {
            return Unreachable(
                error.Contains("Could not resolve hostname", StringComparison.Ordinal) ? "dns"
                : error.Contains("Connection refused", StringComparison.Ordinal) ? "refused"
                : error.Contains("timed out", StringComparison.OrdinalIgnoreCase) ? "timeout"
                : error.Contains("No route to host", StringComparison.Ordinal) || error.Contains("Network is unreachable", StringComparison.Ordinal) ? "network"
                : "failed");
        }
        var last = result.StandardOutput.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.StartsWith("sftp> ", StringComparison.Ordinal)) ?? "";
        return new PithyxException(ErrorCodes.BackupTargetNotWritable, new Dictionary<string, object?>
        {
            ["reason"] = last.StartsWith("sftp> cd ", StringComparison.Ordinal) ? "path" : "write",
            // The login folder has no name of its own; ~ is how SSH users know it.
            ["path"] = path.Length == 0 ? "~" : path,
        });
    }

    /// <summary>
    /// What ssh's messages in <paramref name="standardError"/> say about a connection that failed: a changed host key, a
    /// refused key, or a server it could not reach; null when they name none of these.
    /// </summary>
    public static PithyxException? ConnectionFailure(string standardError)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        if (standardError.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED", StringComparison.Ordinal)
            || standardError.Contains("Host key verification failed", StringComparison.Ordinal))
        {
            var parameters = new Dictionary<string, object?>();
            if (OfferedFingerprint().Match(standardError) is { Success: true } offered)
            {
                parameters["fingerprint"] = offered.Groups["fingerprint"].Value;
            }
            return new PithyxException(ErrorCodes.BackupTargetHostKeyChanged, parameters);
        }
        // ssh names the methods it tried ("Permission denied (publickey)", none for a user who may not sign in at all); rsync and sftp name an errno ("(13)").
        if (SshDenied().IsMatch(standardError) || standardError.Contains("Too many authentication failures", StringComparison.Ordinal))
        {
            return new PithyxException(ErrorCodes.BackupTargetAuthFailed);
        }
        var reason =
            standardError.Contains("Could not resolve hostname", StringComparison.Ordinal) ? "dns"
            : standardError.Contains("Connection refused", StringComparison.Ordinal) ? "refused"
            : standardError.Contains("Connection timed out", StringComparison.Ordinal) || standardError.Contains("Operation timed out", StringComparison.Ordinal) ? "timeout"
            : standardError.Contains("No route to host", StringComparison.Ordinal) || standardError.Contains("Network is unreachable", StringComparison.Ordinal) ? "network"
            : null;
        return reason is null ? null : Unreachable(reason);
    }

    /// <summary>The error a stored test outcome carries, as JSON for the table.</summary>
    public static string Params(PithyxException error) => JsonSerializer.Serialize(error.Parameters);

    /// <summary>
    /// The ssh options of every connection to a target; writes the target's key and its known_hosts line into
    /// <paramref name="folder"/>. The destination is always <see cref="Alias"/>.
    /// </summary>
    public static IReadOnlyList<string> Options(KeyFolder folder, SshEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(endpoint);
        var key = folder.Write("key", endpoint.PrivateKey.EndsWith('\n') ? endpoint.PrivateKey : endpoint.PrivateKey + "\n");
        var hosts = folder.Write("known_hosts", $"{Alias} {endpoint.HostKey}\n");
        return
        [
            "-F", "/dev/null",
            "-i", key,
            "-o", "IdentitiesOnly=yes",
            "-o", "IdentityAgent=none",
            "-o", "UserKnownHostsFile=" + hosts,
            "-o", "GlobalKnownHostsFile=/dev/null",
            "-o", "StrictHostKeyChecking=yes",
            "-o", "UpdateHostKeys=no",
            "-o", "BatchMode=yes",
            "-o", "ConnectTimeout=" + BackupTargetRules.Text((int)ConnectTimeout.TotalSeconds),
            "-o", "ServerAliveInterval=30",
            "-o", "LogLevel=ERROR",
            "-o", "HostKeyAlias=" + Alias,
            "-o", "HostName=" + endpoint.Host,
            "-o", "Port=" + BackupTargetRules.Text(endpoint.Port),
            "-o", "User=" + endpoint.User,
        ];
    }

    /// <summary><c>env</c>'s arguments that clear the daemon's environment for an ssh tool.</summary>
    public static IReadOnlyList<string> CleanEnvironment() => ["-i", "PATH=/usr/bin:/bin", "LC_ALL=C.UTF-8", "HOME=/nonexistent"];

    public static PithyxException Unreachable(string reason) =>
        new(ErrorCodes.BackupTargetUnreachable, new Dictionary<string, object?> { ["reason"] = reason });

    private static PithyxException ScanFailed(string reason) =>
        new(ErrorCodes.BackupHostKeyScanFailed, new Dictionary<string, object?> { ["reason"] = reason });

    [GeneratedRegex(@"key sent by the remote host is\s+(?<fingerprint>SHA256:[A-Za-z0-9+/]+)")]
    private static partial Regex OfferedFingerprint();

    [GeneratedRegex(@"Permission denied \([a-z-]*[,)]")]
    private static partial Regex SshDenied();
}

/// <summary>A folder in the temporary folder only the daemon's user can enter, for keys; deleted when disposed.</summary>
public sealed class KeyFolder : IDisposable
{
    public KeyFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pithyx-backup-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsLinux())
        {
            Directory.CreateDirectory(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        else
        {
            Directory.CreateDirectory(Path);
        }
    }

    public string Path { get; }

    /// <summary>Writes a file only the daemon's user can read and returns its path.</summary>
    public string Write(string name, string content)
    {
        var file = System.IO.Path.Combine(Path, name);
        File.WriteAllText(file, content);
        // ssh refuses a key others can read.
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return file;
    }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
