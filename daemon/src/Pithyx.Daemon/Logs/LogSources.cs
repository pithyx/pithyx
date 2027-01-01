namespace Pithyx.Daemon.Logs;

/// <summary>Source names: the daemon, <c>system/&lt;service&gt;</c> from the journal <c>app/&lt;id&gt;</c> from the SDK and <c>project/&lt;name&gt;</c> from containers.</summary>
public static class LogSources
{
    public const string Daemon = "daemon";
    public const string SystemPrefix = "system/";
    public const string AppPrefix = "app/";
    public const string ProjectPrefix = "project/";
}
