namespace Pithyx.Daemon.Backups;

/// <summary>What a restore test brings back in one go.</summary>
/// <param name="Paths">The stored paths of folders or files.</param>
/// <param name="Files">Files in it.</param>
/// <param name="Bytes">Their size.</param>
/// <param name="Stream">One file larger than a portion: read and compared without writing it to the pool.</param>
/// <param name="Modified">The modification time of that file in the version.</param>
public sealed record BackupTestPortion(IReadOnlyList<string> Paths, long Files, long Bytes, bool Stream = false, DateTimeOffset Modified = default);

/// <summary>
/// Splits a version into portions a restore test can write to the pool one after the other (D432), pure. Folders stay
/// whole where they fit, so restic gets few paths. The first listing gives the sizes of the folders; only when a
/// folder is larger than a portion a second one gives the files directly in it.
/// </summary>
public sealed class BackupTestPlan(long portionBytes)
{
    /// <summary>The most paths one portion names: restic compares every entry of the version with each of them.</summary>
    public const int MaxPaths = 2000;

    private readonly Dictionary<string, (long Files, long Bytes)> _folders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _children = new(StringComparer.Ordinal);
    private readonly HashSet<string> _split = new(StringComparer.Ordinal);
    private readonly List<BackupTestPortion> _portions = [];
    private readonly List<ResticNode> _loose = [];

    /// <summary>The version's files and their size.</summary>
    public (long Files, long Bytes) Total => _folders.GetValueOrDefault("");

    /// <summary>Whether a second listing with <see cref="AddLoose"/> is needed.</summary>
    public bool NeedsFiles => _split.Count > 0;

    /// <summary>Adds an entry of the first listing.</summary>
    public void Add(ResticNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Folder)
        {
            _folders.TryAdd(node.Path, (0, 0));
            var parent = Parent(node.Path);
            if (!_children.TryGetValue(parent, out var children))
            {
                _children[parent] = children = [];
            }
            children.Add(node.Path);
            return;
        }
        if (!node.File)
        {
            return;
        }
        for (var folder = Parent(node.Path); ; folder = Parent(folder))
        {
            var (files, bytes) = _folders.GetValueOrDefault(folder);
            _folders[folder] = (files + 1, bytes + node.Size);
            if (folder.Length == 0)
            {
                return;
            }
        }
    }

    /// <summary>After the first listing: plans the folders that fit and finds those that have to be split.</summary>
    public void PlanFolders() => Split("");

    /// <summary>Adds an entry of the second listing: a file directly in a folder that is split.</summary>
    public void AddLoose(ResticNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.File || !_split.Contains(Parent(node.Path)))
        {
            return;
        }
        if (node.Size > portionBytes)
        {
            _portions.Add(new BackupTestPortion([node.Path], 1, node.Size, Stream: true, node.Modified));
            return;
        }
        _loose.Add(node);
    }

    /// <summary>The portions in the order of their paths, so a test with a limit can go on after the last one.</summary>
    public IReadOnlyList<BackupTestPortion> Portions()
    {
        Group(_loose.Select(node => (node.Path, 1L, node.Size)));
        _loose.Clear();
        _portions.Sort((one, other) => string.CompareOrdinal(one.Paths[0], other.Paths[0]));
        return _portions;
    }

    /// <summary>
    /// The portions of a test that restores at most <paramref name="limitBytes"/> (0: all), going on after
    /// <paramref name="position"/>, and the position for the next one; null when it reached the end or tested everything.
    /// A single file larger than the limit is left out: reading it would break the limit every time.
    /// </summary>
    public static (IReadOnlyList<BackupTestPortion> Portions, string? Position) Limit(IReadOnlyList<BackupTestPortion> portions, long limitBytes, string? position)
    {
        ArgumentNullException.ThrowIfNull(portions);
        if (limitBytes <= 0)
        {
            return (portions, null);
        }
        portions = [.. portions.Where(portion => portion.Bytes <= limitBytes)];
        if (portions.Sum(portion => portion.Bytes) <= limitBytes)
        {
            return (portions, null);
        }
        var left = portions.Where(portion => position is null || string.CompareOrdinal(portion.Paths[0], position) > 0).ToList();
        left = left.Count == 0 ? [.. portions] : left;
        var taken = new List<BackupTestPortion>();
        long bytes = 0;
        foreach (var portion in left)
        {
            if (taken.Count > 0 && bytes + portion.Bytes > limitBytes)
            {
                break;
            }
            taken.Add(portion);
            bytes += portion.Bytes;
        }
        return (taken, taken.Count == left.Count ? null : taken[^1].Paths[0]);
    }

    private void Split(string folder)
    {
        var fitting = new List<(string, long, long)>();
        foreach (var child in (_children.GetValueOrDefault(folder) ?? []).Order(StringComparer.Ordinal))
        {
            var (files, bytes) = _folders[child];
            if (bytes <= portionBytes)
            {
                fitting.Add((child, files, bytes));
            }
            else
            {
                Split(child);
            }
        }
        Group(fitting);
        if (folder.Length > 0)
        {
            _split.Add(folder);
        }
    }

    private void Group(IEnumerable<(string Path, long Files, long Bytes)> entries)
    {
        var paths = new List<string>();
        long files = 0, bytes = 0;
        foreach (var entry in entries)
        {
            if (paths.Count > 0 && (bytes + entry.Bytes > portionBytes || paths.Count == MaxPaths))
            {
                _portions.Add(new BackupTestPortion([.. paths], files, bytes));
                paths.Clear();
                (files, bytes) = (0, 0);
            }
            paths.Add(entry.Path);
            files += entry.Files;
            bytes += entry.Bytes;
        }
        if (paths.Count > 0)
        {
            _portions.Add(new BackupTestPortion(paths, files, bytes));
        }
    }

    private static string Parent(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash <= 0 ? "" : path[..slash];
    }
}
