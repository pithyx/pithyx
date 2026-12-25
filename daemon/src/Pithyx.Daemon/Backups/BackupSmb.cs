using System.Text.RegularExpressions;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Backups;

/// <summary>A folder shared over SMB and the user who signs in to it.</summary>
public sealed record SmbEndpoint(string Host, int Port, string Share, string User, string Password) : TargetEndpoint;

/// <summary>Where SMB shares are mounted while the box works on them.</summary>
/// <param name="Root">Holds one mountpoint per mount; only the daemon's user may enter it.</param>
public sealed record BackupSmbOptions(string Root);

/// <summary>A share that is mounted until it is disposed, or the answer of a mount that failed.</summary>
public sealed class SmbMount(string path, CommandResult result, Func<Task> unmount) : IAsyncDisposable
{
    public string Path { get; } = path;

    /// <summary>What <c>mount</c> said; with another exit code than 0 there is no mount.</summary>
    public CommandResult Result { get; } = result;

    public async ValueTask DisposeAsync() => await unmount();
}

/// <summary>
/// SMB shares as backup targets (#398, D437), through the kernel's client. Each run, check and test mounts the share for
/// itself below <see cref="BackupSmbOptions.Root"/> and unmounts it afterwards, so nothing hangs on a server that is
/// switched off, and a check reads from the server instead of a cache. The password goes to <c>mount.cifs</c> in a file
/// only root can read.
/// </summary>
public sealed partial class BackupSmb(ICommandRunner commands, BackupSmbOptions options, ILogger<BackupSmb> logger) : IHostedService
{
    /// <summary>The folder every mountpoint is in; restic's messages about the target name it.</summary>
    public const string RootName = "backup-smb";

    public static readonly TimeSpan MountTimeout = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan FileTimeout = TimeSpan.FromSeconds(90);

    /// <summary>Unmounts what a daemon that crashed left behind.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        List<string> left;
        try
        {
            left = Directory.Exists(options.Root) ? [.. Directory.EnumerateDirectories(options.Root)] : [];
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // A daemon without the rights of the one that made the root (the build's OpenAPI run).
            LogRootUnreadable(options.Root, exception.Message);
            left = [];
        }
        foreach (var folder in left)
        {
            await commands.RunAsync(LazyUnmount(folder), cancellationToken);
            RemoveMountpoint(folder);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Mounts the share. Never throws for a server that refuses or does not answer: the result says so, and
    /// <see cref="MountFailure"/> reads it.
    /// </summary>
    public async Task<SmbMount> MountAsync(SmbEndpoint endpoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var mountpoint = Path.Combine(options.Root, Guid.NewGuid().ToString("N"));
        CreatePrivate(options.Root);
        CreatePrivate(mountpoint);
        CommandResult result;
        try
        {
            using var folder = new KeyFolder();
            result = await commands.RunAsync(MountCommand(endpoint, folder.Write("credentials", Credentials(endpoint)), mountpoint), cancellationToken);
        }
        catch (TimeoutException)
        {
            await UnmountAsync(mountpoint);
            return new SmbMount(mountpoint, new CommandResult(32, "", "mount error(110): Connection timed out", MountTimeout), () => Task.CompletedTask);
        }
        catch
        {
            await UnmountAsync(mountpoint);
            throw;
        }
        if (result.ExitCode != 0)
        {
            RemoveMountpoint(mountpoint);
            return new SmbMount(mountpoint, result, () => Task.CompletedTask);
        }
        return new SmbMount(mountpoint, result, () => UnmountAsync(mountpoint));
    }

    /// <inheritdoc cref="BackupTargetAccess.ProbeAsync"/>
    public async Task<TargetProbe> ProbeAsync(SmbEndpoint endpoint, string path, CancellationToken cancellationToken)
    {
        try
        {
            return await OnShareAsync(endpoint, path, root =>
            {
                var folder = Below(root, path);
                try
                {
                    Directory.CreateDirectory(folder);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && LostErrno(exception) is null)
                {
                    throw NotWritable(path, "path");
                }
                var file = Path.Combine(folder, ".pithyx-test-" + Auth.Secrets.NewToken(8).ToLowerInvariant());
                File.WriteAllText(file, "pithyx");
                File.Delete(file);
                return new TargetProbe(null, Space(folder));
            }, cancellationToken);
        }
        catch (PithyxException error)
        {
            return new TargetProbe(error, null);
        }
    }

    /// <summary>The share's space; null when the server cannot be reached.</summary>
    public async Task<TargetSpace?> SpaceAsync(SmbEndpoint endpoint, CancellationToken cancellationToken)
    {
        try
        {
            return await OnShareAsync(endpoint, "", Space, cancellationToken);
        }
        catch (PithyxException)
        {
            return null;
        }
    }

    /// <inheritdoc cref="BackupTargetAccess.FindRepositoriesAsync"/>
    public async Task<IReadOnlyList<(string Path, int Versions)>> FindRepositoriesAsync(SmbEndpoint endpoint, string path, CancellationToken cancellationToken) =>
        await OnShareAsync(endpoint, path, root =>
        {
            var top = Below(root, path);
            // The listing never waits, so the search is done when the call returns.
            return BackupTargetAccess.SearchAsync(folders => Task.FromResult(folders.ConvertAll<(string, IReadOnlySet<string>)>(folder => (folder, Names(Path.Combine(top, folder)))))).GetAwaiter().GetResult();
        }, cancellationToken);

    /// <inheritdoc cref="BackupTargetAccess.GetRepositoryFilesAsync"/>
    public async Task<IReadOnlyDictionary<string, byte[]>> GetRepositoryFilesAsync(SmbEndpoint endpoint, string repository, CancellationToken cancellationToken)
    {
        try
        {
            return await OnShareAsync(endpoint, repository, root =>
            {
                var folder = Below(root, repository);
                return Directory.EnumerateFiles(Path.Combine(folder, "keys")).Append(Path.Combine(folder, "config"))
                    .Take(BackupSsh.MaxRepositoryFiles)
                    .Where(file => new FileInfo(file).Length <= BackupSsh.MaxRepositoryFileSize)
                    .ToDictionary(file => Path.GetRelativePath(folder, file), File.ReadAllBytes, StringComparer.Ordinal);
            }, cancellationToken);
        }
        catch (PithyxException)
        {
            return new Dictionary<string, byte[]>();
        }
    }

    /// <inheritdoc cref="BackupTargetAccess.PutFilesAsync"/>
    public async Task PutFilesAsync(SmbEndpoint endpoint, string path, IReadOnlyDictionary<string, byte[]> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        await OnShareAsync(endpoint, path, root =>
        {
            foreach (var (name, content) in files)
            {
                var file = Path.Combine(Below(root, path), name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                // restic makes its files read-only.
                if (OperatingSystem.IsLinux() && File.Exists(file))
                {
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                File.WriteAllBytes(file, content);
            }
            return true;
        }, cancellationToken);
    }

    /// <inheritdoc cref="BackupTargetAccess.MoveVersionAwayAsync"/>
    public async Task<bool> MoveVersionAwayAsync(SmbEndpoint endpoint, string repository, string id, CancellationToken cancellationToken)
    {
        try
        {
            return await OnShareAsync(endpoint, repository, root =>
            {
                var folder = Below(root, repository);
                var name = Names(Path.Combine(folder, "snapshots")).FirstOrDefault(name => name.StartsWith(id, StringComparison.Ordinal) && name.All(char.IsAsciiHexDigit));
                if (name is null)
                {
                    return false;
                }
                File.Move(Path.Combine(folder, "snapshots", name), Path.Combine(folder, "damaged-" + name));
                return true;
            }, cancellationToken);
        }
        catch (PithyxException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>mount</c> of the share: <c>nosharesock</c> gives every mount its own connection and cache, <c>soft</c> lets a
    /// call fail when the server stays away, and everything belongs to root whatever the server says (<c>nounix</c>,
    /// <c>noperm</c>).
    /// </summary>
    public static CommandRequest MountCommand(SmbEndpoint endpoint, string credentialsFile, string mountpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new CommandRequest(
            "mount",
            [
                "-t", "cifs",
                "-o", $"credentials={credentialsFile},port={BackupTargetRules.Text(endpoint.Port)},nosharesock,soft,echo_interval=15,uid=0,gid=0,file_mode=0600,dir_mode=0700,noperm,nounix,nosuid,nodev,noexec",
                "--", $"//{endpoint.Host}/{endpoint.Share}", mountpoint,
            ],
            MountTimeout);
    }

    /// <summary>The credentials file of <c>mount.cifs</c>; a user <c>DOMAIN\name</c> is split.</summary>
    public static string Credentials(SmbEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var parts = endpoint.User.Split('\\', 2);
        return $"username={parts[^1]}\npassword={endpoint.Password}\n" + (parts.Length == 2 ? $"domain={parts[0]}\n" : "");
    }

    /// <summary>What <c>mount.cifs</c>'s message in <paramref name="standardError"/> says; null when there is none.</summary>
    public static PithyxException? MountFailure(string standardError)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        if (standardError.Contains("could not resolve address", StringComparison.Ordinal))
        {
            return BackupSsh.Unreachable("dns");
        }
        if (MountError().Match(standardError) is not { Success: true } match)
        {
            return null;
        }
        return match.Groups["errno"].Value switch
        {
            // A server answers a wrong password and a user who may not open the share alike.
            "13" or "126" or "127" or "129" => new PithyxException(ErrorCodes.BackupTargetPasswordRefused, new Dictionary<string, object?> { ["reason"] = "share" }),
            "2" or "6" => new PithyxException(ErrorCodes.BackupTargetShareNotFound),
            "111" => BackupSsh.Unreachable("refused"),
            "110" or "115" => BackupSsh.Unreachable("timeout"),
            "101" or "113" => BackupSsh.Unreachable("network"),
            "95" or "112" => BackupSsh.Unreachable("protocol"),
            _ => BackupSsh.Unreachable("failed"),
        };
    }

    /// <summary>
    /// Whether restic gave up on the share because its server went away. The kernel connects again by itself and restic
    /// tries for a quarter of an hour, so messages of a try that has a next one say nothing.
    /// </summary>
    public static bool LostShare(string standardError) => Lost().IsMatch(standardError);

    /// <summary>Whether the share has no space left, from restic's message.</summary>
    public static bool FullShare(string standardError) => Full().IsMatch(standardError);

    /// <summary>Whether the share takes no more changes, from restic's message.</summary>
    public static bool ReadOnlyShare(string standardError) => Refused().IsMatch(standardError);

    /// <summary>Runs <paramref name="work"/> on the mounted share and turns its file errors into the target's.</summary>
    private async Task<T> OnShareAsync<T>(SmbEndpoint endpoint, string path, Func<string, T> work, CancellationToken cancellationToken)
    {
        await using var mount = await MountAsync(endpoint, cancellationToken);
        if (mount.Result.ExitCode != 0)
        {
            throw MountFailure(mount.Result.StandardError) ?? BackupSsh.Unreachable("failed");
        }
        try
        {
            return await Task.Run(() => work(mount.Path), cancellationToken).WaitAsync(FileTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw BackupSsh.Unreachable("timeout");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogFileError(path, exception.Message);
            throw LostErrno(exception) is not null ? BackupSsh.Unreachable("lost") : NotWritable(path, exception.HResult is 28 or 122 ? "full" : "write");
        }
    }

    /// <summary>The errno of a file error that means the server went away; null for any other.</summary>
    private static int? LostErrno(Exception exception) =>
        exception is IOException && exception.HResult is 5 or 11 or 32 or 100 or 101 or 103 or 104 or 107 or 108 or 110 or 111 or 112 or 113 or 116 ? exception.HResult : null;

    private static PithyxException NotWritable(string path, string reason) =>
        new(ErrorCodes.BackupTargetNotWritable, new Dictionary<string, object?> { ["path"] = path.Length == 0 ? "/" : path, ["reason"] = reason });

    private static string Below(string root, string path) => Path.Combine(root, path.TrimStart('/'));

    private static HashSet<string> Names(string folder)
    {
        try
        {
            return [.. Directory.EnumerateFileSystemEntries(folder).Select(entry => Path.GetFileName(entry))];
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException or UnauthorizedAccessException || (exception is IOException && LostErrno(exception) is null))
        {
            // A file, or a folder this user may not open.
            return [];
        }
    }

    private static TargetSpace? Space(string folder)
    {
        var drive = new DriveInfo(folder);
        return drive.TotalSize > 0 ? new TargetSpace(drive.TotalSize, drive.AvailableFreeSpace) : null;
    }

    private async Task UnmountAsync(string mountpoint)
    {
        CommandResult? result = null;
        try
        {
            result = await commands.RunAsync(new CommandRequest("umount", ["--", mountpoint], MountTimeout), CancellationToken.None);
        }
        catch (TimeoutException)
        {
        }
        if (result is not { ExitCode: 0 })
        {
            LogUnmountFailed(mountpoint, result?.StandardError ?? "timeout");
            await commands.RunAsync(LazyUnmount(mountpoint), CancellationToken.None);
        }
        RemoveMountpoint(mountpoint);
    }

    private static CommandRequest LazyUnmount(string mountpoint) => new("umount", ["--force", "--lazy", "--", mountpoint], MountTimeout);

    /// <summary>Removes the empty folder, never what is in it: with the mount still there that would be the backups.</summary>
    private void RemoveMountpoint(string mountpoint)
    {
        try
        {
            Directory.Delete(mountpoint, recursive: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogMountpointLeft(mountpoint, exception.Message);
        }
    }

    private static void CreatePrivate(string folder)
    {
        if (OperatingSystem.IsLinux())
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        else
        {
            Directory.CreateDirectory(folder);
        }
    }

    [GeneratedRegex(@"mount error\((?<errno>\d+)\)")]
    private static partial Regex MountError();

    [GeneratedRegex(@"^(?!.*retrying after).*/backup-smb/.*: (host is down|input/output error|resource temporarily unavailable|no route to host|network is (down|unreachable)|connection (timed out|refused|reset by peer)|software caused connection abort|transport endpoint is not connected|cannot send after transport endpoint shutdown|broken pipe|stale file handle)", RegexOptions.Multiline)]
    private static partial Regex Lost();

    [GeneratedRegex(@"^(?!.*retrying after).*/backup-smb/.*: (no space left on device|disk quota exceeded)", RegexOptions.Multiline)]
    private static partial Regex Full();

    [GeneratedRegex(@"^(?!.*retrying after).*/backup-smb/.*: (permission denied|operation not permitted|read-only file system)", RegexOptions.Multiline)]
    private static partial Regex Refused();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mounted share {Mountpoint} did not unmount: {Reason}; detaching it")]
    private partial void LogUnmountFailed(string mountpoint, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mountpoint {Mountpoint} could not be removed: {Reason}")]
    private partial void LogMountpointLeft(string mountpoint, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mount root {Root} could not be read: {Reason}")]
    private partial void LogRootUnreadable(string root, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Folder {Path} on an SMB target failed: {Reason}")]
    private partial void LogFileError(string path, string reason);
}
