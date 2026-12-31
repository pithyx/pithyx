using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Storage;

/// <summary>Makes <c>storage.command.failed</c> with what the command said, which the desktop shows below the message (#495).</summary>
internal static class StorageCommandError
{
    private const int MaxStderrLength = 500;

    public static PithyxException Of(string command, CommandResult result)
    {
        var stderr = result.StandardError.Trim();
        return new PithyxException(
            ErrorCodes.StorageCommandFailed,
            new Dictionary<string, object?>
            {
                ["command"] = command,
                ["exitCode"] = result.ExitCode,
                ["stderr"] = stderr.Length <= MaxStderrLength ? stderr : stderr[..MaxStderrLength],
            });
    }
}
