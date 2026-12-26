using Microsoft.Extensions.Logging.Abstractions;
using Pithyx.Daemon.Backups;
using Pithyx.Daemon.Commands;

namespace Pithyx.Daemon.Tests.Backups;

/// <summary>A server's shared folder in a test's folder: <c>mount</c> puts a link to it in the mountpoint's place.</summary>
internal sealed class SmbShare(string folder)
{
    private static readonly CommandResult _ok = new(0, "", "", TimeSpan.Zero);

    public string Folder { get; } = Directory.CreateDirectory(folder).FullName;

    /// <summary>What <c>mount</c> answers instead of mounting.</summary>
    public string? Error { get; set; }

    /// <summary>The credentials file of every mount.</summary>
    public List<string> Credentials { get; } = [];

    public int Mounted { get; private set; }

    public static BackupSmb Client(ICommandRunner commands, string directory) =>
        new(commands, new BackupSmbOptions(Path.Combine(directory, BackupSmb.RootName)), NullLogger<BackupSmb>.Instance);

    public CommandResult? Answer(CommandRequest request)
    {
        var mountpoint = request.Arguments[^1];
        switch (request.FileName)
        {
            case "mount":
                Credentials.Add(File.ReadAllText(request.Arguments[3].Split(',')[0]["credentials=".Length..]));
                if (Error is not null)
                {
                    return new CommandResult(32, "", Error, TimeSpan.Zero);
                }
                Directory.Delete(mountpoint);
                Directory.CreateSymbolicLink(mountpoint, Folder);
                Mounted++;
                return _ok;
            case "umount":
                Directory.Delete(mountpoint);
                Directory.CreateDirectory(mountpoint);
                Mounted--;
                return _ok;
            default:
                return null;
        }
    }
}
