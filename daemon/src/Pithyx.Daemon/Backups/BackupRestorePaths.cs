using System.Text.RegularExpressions;
using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Apps.Manifest;

namespace Pithyx.Daemon.Backups;

/// <summary>A shared folder, home or app now: its id, the name the backup app shows and its folder on the host.</summary>
/// <param name="Id">The shared folder's or home's id; 0 for an app.</param>
/// <param name="Name">Its name, for an app <see cref="BackupRestorePaths.AppName"/>.</param>
/// <param name="Path">Its folder.</param>
/// <param name="AppId">The app's id; null for a shared folder or home.</param>
public sealed record BackupShareRoot(long Id, string Name, string Path, string? AppId = null);

/// <summary>A folder a version holds: as the app shows it and as restic stored it.</summary>
public sealed record BackupVersionSource(string Name, string Path);

/// <summary>
/// Paths of versions (#395), pure. restic stores the live paths on the host; the app shows them as the shared
/// folder's or home's name and the path below it, from the shares as they are now.
/// </summary>
public static partial class BackupRestorePaths
{
    /// <summary>The name in front of every app's id, as the special folder Apps has it (D409).</summary>
    public const string AppsName = AppsShare.Name;

    /// <summary>An app's folder as the backup app shows it.</summary>
    public static string AppName(string appId) => AppsName + "/" + appId;

    /// <summary>
    /// The app whose folder on an app pool holds a stored path, and the path below that folder; null for any other path.
    /// The pool may have another name now, or be another box's.
    /// </summary>
    public static (string AppId, string Relative)? App(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var match = AppFolder().Match(path);
        return match.Success && AppId.IsValid(match.Groups["id"].Value) ? (match.Groups["id"].Value, match.Groups["rest"].Value) : null;
    }

    [GeneratedRegex(@"^(?:/[^/]+)+?/\.pithyx/apps/(?<id>[a-z0-9.-]+)(?:/(?<rest>.*))?$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex AppFolder();

    /// <summary>A stored path as the app shows it; without its slash in front when no share holds it now, as for a deleted share or another box's backup.</summary>
    public static string Name(string path, IReadOnlyList<BackupShareRoot> roots)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Place(path, roots) is { } place ? (place.Root.Name + "/" + place.Relative).TrimEnd('/')
            : App(path) is { } app ? (AppName(app.AppId) + "/" + app.Relative).TrimEnd('/')
            : path.Trim('/');
    }

    /// <summary>The share or app that holds a stored path now and the path below its folder (empty for the folder itself); null when none does.</summary>
    public static (BackupShareRoot Root, string Relative)? Place(string path, IReadOnlyList<BackupShareRoot> roots)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(roots);
        var root = roots
            .Where(root => Below(path, root.Path.TrimEnd('/')))
            .MaxBy(root => root.Path.TrimEnd('/').Length);
        if (root is not null)
        {
            return (root, path[root.Path.TrimEnd('/').Length..].TrimStart('/'));
        }
        return App(path) is { } app && roots.FirstOrDefault(candidate => candidate.AppId == app.AppId) is { } installed ? (installed, app.Relative) : null;
    }

    /// <summary>
    /// The stored path of a path as the app shows it, through the version's folders (one named "" holds every path);
    /// null when no folder of the version holds it or it has an empty, <c>.</c> or <c>..</c> part.
    /// </summary>
    public static string? Stored(string name, IReadOnlyList<BackupVersionSource> sources)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(sources);
        var source = sources.Where(source => Below(name, source.Name)).MaxBy(source => source.Name.Length);
        if (source is null)
        {
            return null;
        }
        var rest = source.Name.Length == 0 ? "/" + name : name[source.Name.Length..];
        if (rest.Length > 0 && rest[1..].Split('/').Any(part => part is "" or "." or ".." || part.Contains('\0', StringComparison.Ordinal)))
        {
            return null;
        }
        return source.Path + rest;
    }

    /// <summary>The path as the app shows it without slashes at either end.</summary>
    public static string Clean(string? name) => (name ?? "").Trim('/');

    /// <summary>The last part of a path.</summary>
    public static string Last(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var trimmed = path.TrimEnd('/');
        return trimmed[(trimmed.LastIndexOf('/') + 1)..];
    }

    private static bool Below(string path, string folder) =>
        folder.Length == 0 || path == folder || (path.StartsWith(folder, StringComparison.Ordinal) && path.Length > folder.Length && (folder.EndsWith('/') || path[folder.Length] == '/'));
}
