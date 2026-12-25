using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Backups;

/// <summary>
/// Signing in with a password once, to put the box's own key on the server (#439, D426) or to restore onto it (#421,
/// D428). The password reaches ssh only
/// through a file in the <see cref="KeyFolder"/> that a helper prints, so it is in no argument, no environment and no log.
/// </summary>
public sealed partial class BackupSsh
{
    public const int MaxPasswordLength = 1024;

    private const string KeysFolder = ".ssh";

    /// <summary>Where a user of another Pithyx box finds their home over SFTP; the top of what they see takes no files.</summary>
    public const string PithyxHome = "home/";

    /// <summary>An authorized_keys file is a few lines; a larger one is none.</summary>
    private const long MaxKeysFile = 1024 * 1024;

    /// <summary>
    /// Adds <paramref name="line"/> to the user's authorized_keys over SFTP, which every kind of target offers, unless
    /// the file has it. The file is only ever appended to, so a connection that breaks cannot take other keys away.
    /// On another Pithyx box the file is in <see cref="PithyxHome"/>, D433. Returns the folder the user's files go below:
    /// empty, or that one. Throws a connection error, <see cref="ErrorCodes.BackupTargetPasswordRefused"/> or
    /// <see cref="ErrorCodes.BackupTargetNotWritable"/>.
    /// </summary>
    public async Task<string> AuthorizeAsync(SshEndpoint endpoint, string password, string line, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrEmpty(password);
        ArgumentException.ThrowIfNullOrEmpty(line);
        try
        {
            await AddKeyAsync(endpoint, password, line, "", cancellationToken);
            return "";
        }
        catch (PithyxException error) when (error.Code == ErrorCodes.BackupTargetNotWritable)
        {
            try
            {
                await AddKeyAsync(endpoint, password, line, PithyxHome, cancellationToken);
                return PithyxHome;
            }
            catch (PithyxException)
            {
                // No Pithyx box: what the user's own folder said counts.
                throw error;
            }
        }
    }

    private async Task AddKeyAsync(SshEndpoint endpoint, string password, string line, string home, CancellationToken cancellationToken)
    {
        var keysFolder = home + KeysFolder;
        var keysFile = keysFolder + "/authorized_keys";
        using var folder = new KeyFolder();
        var held = Path.Combine(folder.Path, "held");
        var read = await SftpWithPasswordAsync(folder, endpoint, password, $"-mkdir \"{keysFolder}\"\n-chmod 700 \"{keysFolder}\"\n-get \"{keysFile}\" \"{held}\"\n", cancellationToken);
        var exists = File.Exists(held);
        if (!exists && !read.StandardError.Contains("not found", StringComparison.Ordinal) && !read.StandardError.Contains("No such file", StringComparison.Ordinal))
        {
            throw KeysNotWritable("path");
        }
        if (exists && new FileInfo(held).Length > MaxKeysFile)
        {
            throw KeysNotWritable("write");
        }
        var before = exists ? await File.ReadAllTextAsync(held, cancellationToken) : "";
        if (before.Split('\n').Any(entry => entry.Trim() == line))
        {
            return;
        }
        if (exists)
        {
            await File.AppendAllTextAsync(held, (before.Length > 0 && !before.EndsWith('\n') ? "\n" : "") + line + "\n", cancellationToken);
        }
        else
        {
            folder.Write("held", line + "\n");
        }
        // -a goes on where the server's file ends: only the new line is sent.
        await SftpWithPasswordAsync(folder, endpoint, password, exists ? $"put -a \"{held}\" \"{keysFile}\"\n" : $"put \"{held}\" \"{keysFile}\"\n-chmod 600 \"{keysFile}\"\n", cancellationToken);
    }

    private async Task<CommandResult> SftpWithPasswordAsync(KeyFolder folder, SshEndpoint endpoint, string password, string script, CancellationToken cancellationToken)
    {
        CommandResult result;
        try
        {
            result = await commands.RunAsync(
                new CommandRequest(
                    "env",
                    [.. PasswordEnvironment(folder, password), "sftp", .. PasswordOptions(folder, endpoint), "-b", "-", Alias],
                    ProbeTimeout,
                    StandardInput: script),
                cancellationToken);
        }
        catch (TimeoutException)
        {
            throw Unreachable("timeout");
        }
        if (result.ExitCode == 0)
        {
            return result;
        }
        throw ProbeOutcome(result, "~/.ssh") is { Code: not ErrorCodes.BackupTargetAuthFailed } error ? error : PasswordRefused(result.StandardError);
    }

    /// <summary>What a refused sign-in with a password means, from ssh's message.</summary>
    public static PithyxException PasswordRefused(string standardError)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        return new PithyxException(ErrorCodes.BackupTargetPasswordRefused, new Dictionary<string, object?>
        {
            // ssh names what the server offers: "Permission denied (publickey)." means it takes no passwords at all.
            ["reason"] = standardError.Contains("password", StringComparison.Ordinal) || standardError.Contains("keyboard-interactive", StringComparison.Ordinal) ? "wrong" : "off",
        });
    }

    /// <summary><c>env</c>'s arguments with which ssh reads the password from a file in <paramref name="folder"/>, through a helper there.</summary>
    public static IReadOnlyList<string> PasswordEnvironment(KeyFolder folder, string password)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var secret = folder.Write("password", password + "\n");
        var helper = folder.Write("askpass", $"#!/bin/sh\nexec cat \"{secret}\"\n");
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(helper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return [.. CleanEnvironment(), "SSH_ASKPASS=" + helper, "SSH_ASKPASS_REQUIRE=force"];
    }

    /// <summary>The options of <see cref="Options"/> without the box's key, asking for the password once.</summary>
    public static IReadOnlyList<string> PasswordOptions(KeyFolder folder, SshEndpoint endpoint)
    {
        var options = Options(folder, endpoint).ToList();
        options.RemoveRange(options.IndexOf("-i"), 2);
        // Before sftp's -b, which turns it on: with it ssh would not ask.
        options[options.IndexOf("BatchMode=yes")] = "BatchMode=no";
        options.AddRange(["-o", "PubkeyAuthentication=no", "-o", "PreferredAuthentications=password,keyboard-interactive", "-o", "NumberOfPasswordPrompts=1"]);
        return options;
    }

    private static PithyxException KeysNotWritable(string reason) =>
        new(ErrorCodes.BackupTargetNotWritable, new Dictionary<string, object?> { ["reason"] = reason, ["path"] = "~/.ssh" });
}
