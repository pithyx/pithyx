using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Apps.Manifest;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Backups;

/// <summary>What an administrator may set on a backup job. Throws <see cref="ErrorCodes.BackupJobInvalid"/> with the field.</summary>
public static class BackupJobRules
{
    public const int MaxNameLength = 64;
    public const int MaxSources = 32;
    public const int MaxApps = 100;
    public const int MaxExcludes = 100;
    public const int MaxExcludeLength = 500;
    public const int MaxKeep = 10_000;
    public const int MaxLimitKib = 100_000_000;
    public const int MaxOverdueHours = 24 * 366;
    public const int MaxTestLimitGib = 1_000_000;
    public const int MaxRepositoryLength = 200;
    public const int MaxKeyLength = 1024;

    /// <summary>The overdue limit without a setting: three times the interval, but at least this.</summary>
    public static readonly TimeSpan MinimumOverdue = TimeSpan.FromDays(2);

    public const int MaxServerPaths = 32;
    public const int MaxServerPathLength = 1000;

    /// <summary>The settings of a server backup: as a versioned backup's, without sources, check schedule and upload limit.</summary>
    public static BackupJobSettings CheckPull(BackupJobSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Sources is { Count: > 0 })
        {
            throw Invalid("sources");
        }
        if (!string.IsNullOrWhiteSpace(settings.CheckSchedule) || settings.CheckReadPercent != 0)
        {
            throw Invalid("checkSchedule");
        }
        CheckNoTest(settings);
        CheckNoApps(settings);
        if (settings.UploadLimitKib != 0)
        {
            throw Invalid("uploadLimitKib");
        }
        return CheckAll(settings, withoutSources: true);
    }

    /// <summary>The settings of a mirror: as a versioned backup's, without retention (it keeps no versions), a share to read back, restore tests and a download limit.</summary>
    public static BackupJobSettings CheckMirror(BackupJobSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Retention is { KeepsAll: false })
        {
            throw Invalid("retention");
        }
        if (settings.CheckReadPercent != 0)
        {
            throw Invalid("checkReadPercent");
        }
        CheckNoTest(settings);
        CheckNoApps(settings);
        if (settings.DownloadLimitKib != 0)
        {
            throw Invalid("downloadLimitKib");
        }
        return CheckAll(settings, withoutSources: false);
    }

    /// <summary>Only a versioned backup has restore tests: the files of the others are plain files.</summary>
    private static void CheckNoTest(BackupJobSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.TestSchedule) || settings.TestLimitGib != 0)
        {
            throw Invalid("testSchedule");
        }
    }

    /// <summary>Only a versioned backup holds apps: a mirror's half-written copy of a database would be the only one.</summary>
    private static void CheckNoApps(BackupJobSettings settings)
    {
        if (settings.Apps is { Count: > 0 })
        {
            throw Invalid("apps");
        }
    }

    /// <summary>
    /// What a server backup pulls: 1 to 32 absolute paths below the folder the server's key may read, without
    /// <c>.</c>, <c>..</c>, empty parts or wildcards (rsync would expand them); the folder's name is checked when the
    /// backup is made.
    /// </summary>
    public static BackupPullSettings CheckPullSettings(BackupPullSettings pull)
    {
        ArgumentNullException.ThrowIfNull(pull);
        if (pull.Paths is not { Count: > 0 and <= MaxServerPaths })
        {
            throw Invalid("paths");
        }
        var paths = new List<string>();
        foreach (var input in pull.Paths)
        {
            var path = (input ?? "").Trim();
            if (!path.StartsWith('/') || path.Length > MaxServerPathLength
                || path.Any(character => char.IsControl(character) || character is '*' or '?' or '[' or '\\'))
            {
                throw Invalid("paths");
            }
            path = path.Length == 1 ? path : "/" + path.Trim('/');
            if (path != "/" && path[1..].Split('/').Any(part => part is "" or "." or ".."))
            {
                throw Invalid("paths");
            }
            if (!paths.Contains(path, StringComparer.Ordinal))
            {
                paths.Add(path);
            }
        }
        if (!Enum.IsDefined(pull.Owners))
        {
            throw Invalid("owners");
        }
        return pull with { Folder = (pull.Folder ?? "").Trim(), Paths = paths };
    }

    /// <summary>The name of the folder a server backup gets in its shared folder: one dataset name without spaces.</summary>
    public static string CheckFolder(string? input)
    {
        var folder = (input ?? "").Trim();
        return Storage.Zfs.ZfsPlans.IsDatasetName(folder) && folder is not ("." or "..") ? folder : throw Invalid("folder");
    }

    /// <summary>
    /// The settings of a versioned backup. With <paramref name="opened"/> it is one of another box, opened to restore from
    /// it: without folders and apps it only never runs by itself.
    /// </summary>
    public static BackupJobSettings Check(BackupJobSettings settings, bool opened = false) =>
        CheckAll(settings, withoutSources: opened && settings is { IsEmpty: true, Enabled: false });

    private static BackupJobSettings CheckAll(BackupJobSettings settings, bool withoutSources)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var name = (settings.Name ?? "").Trim();
        if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
        {
            throw Invalid("name");
        }
        var apps = CheckApps(settings.Apps);
        var sources = withoutSources || (apps.Count > 0 && settings.Sources is null or { Count: 0 }) ? [] : CheckSources(settings.Sources);
        var schedule = CheckCron(settings.Schedule, "schedule");
        var retention = settings.Retention ?? throw Invalid("retention");
        int[] keeps = [retention.Last, retention.Hourly, retention.Daily, retention.Weekly, retention.Monthly, retention.Yearly];
        if (keeps.Any(keep => keep is < 0 or > MaxKeep))
        {
            throw Invalid("retention");
        }
        var excludes = (settings.Excludes ?? []).Select(pattern => (pattern ?? "").Trim()).Where(pattern => pattern.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (excludes.Count > MaxExcludes || excludes.Any(pattern => pattern.Length > MaxExcludeLength || pattern.Any(char.IsControl)))
        {
            throw Invalid("excludes");
        }
        var checkSchedule = string.IsNullOrWhiteSpace(settings.CheckSchedule) ? null : CheckCron(settings.CheckSchedule, "checkSchedule");
        if (settings.CheckReadPercent is < 0 or > 100)
        {
            throw Invalid("checkReadPercent");
        }
        var testSchedule = string.IsNullOrWhiteSpace(settings.TestSchedule) ? null : CheckCron(settings.TestSchedule, "testSchedule");
        if (settings.TestLimitGib is < 0 or > MaxTestLimitGib)
        {
            throw Invalid("testLimitGib");
        }
        if (settings.UploadLimitKib is < 0 or > MaxLimitKib)
        {
            throw Invalid("uploadLimitKib");
        }
        if (settings.DownloadLimitKib is < 0 or > MaxLimitKib)
        {
            throw Invalid("downloadLimitKib");
        }
        if (settings.OverdueHours is < 1 or > MaxOverdueHours)
        {
            throw Invalid("overdueHours");
        }
        return settings with
        {
            Name = name,
            Sources = sources,
            Schedule = schedule,
            Excludes = excludes,
            CheckSchedule = checkSchedule,
            TestSchedule = testSchedule,
            Apps = apps,
        };
    }

    /// <summary>
    /// The repository's folder below the target's path: relative, with <c>/</c> between its parts, no quotes,
    /// backslashes, control characters, colons, empty parts, <c>.</c> or <c>..</c>.
    /// </summary>
    public static string CheckRepository(string? input)
    {
        var repository = (input ?? "").Trim().Trim('/');
        if (repository.Length is 0 or > MaxRepositoryLength
            || repository.Any(character => char.IsControl(character) || character is '"' or '\\' or ':')
            || repository.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw Invalid("repository");
        }
        return repository;
    }

    /// <summary>The key of an existing repository, as the administrator pasted it.</summary>
    public static string CheckKey(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var key = input.Trim();
        if (key.Length is 0 or > MaxKeyLength || key.Any(char.IsControl))
        {
            throw Invalid("existingKey");
        }
        return key;
    }

    /// <summary>Where the repository is on the server: the target's path and the job's folder.</summary>
    public static string RemotePath(string targetPath, string repository) => targetPath switch
    {
        "" => repository,
        "/" => "/" + repository,
        _ => targetPath + "/" + repository,
    };

    /// <summary>
    /// How long a job may go without a successful run: the setting, or three times the time between two runs of its
    /// schedule, at least <see cref="MinimumOverdue"/>.
    /// </summary>
    public static TimeSpan OverdueLimit(string schedule, int? overdueHours, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (overdueHours is { } hours)
        {
            return TimeSpan.FromHours(hours);
        }
        var cron = CronSchedule.Parse(schedule);
        if (cron.Next(now, zone) is not { } first || cron.Next(first, zone) is not { } second)
        {
            return MinimumOverdue;
        }
        var interval = second - first;
        return interval * 3 > MinimumOverdue ? interval * 3 : MinimumOverdue;
    }

    /// <summary>A folder below a shared folder: relative, with <c>/</c> between its parts; empty for the whole folder.</summary>
    public static string CheckSourcePath(string? input)
    {
        var path = (input ?? "").Trim().Trim('/');
        if (path.Length == 0)
        {
            return "";
        }
        if (path.Length > 1000 || path.Any(char.IsControl) || path.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw Invalid("sources");
        }
        return path;
    }

    /// <summary>
    /// The datasets below <paramref name="dataset"/> that hold a part of the folder <paramref name="path"/>, from
    /// <c>zfs list -H -o name,mounted,mountpoint,canmount -t filesystem</c>: mounted in the folder or above it. One that
    /// should be mounted there and is not comes with <c>Mounted</c> false.
    /// </summary>
    public static IReadOnlyList<(string Name, string Mountpoint, bool Mounted)> DatasetsBelow(string standardOutput, string dataset, string path)
    {
        ArgumentNullException.ThrowIfNull(standardOutput);
        ArgumentNullException.ThrowIfNull(path);
        var result = new List<(string, string, bool)>();
        foreach (var line in standardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split('\t');
            if (fields.Length == 4 && fields[0].StartsWith(dataset + "/", StringComparison.Ordinal) && fields[2].StartsWith('/')
                && (Within(fields[2], path) || Within(path, fields[2])) && (fields[1] == "yes" || fields[3] == "on"))
            {
                result.Add((fields[0], fields[2], fields[1] == "yes"));
            }
        }
        return result;
    }

    private static bool Within(string path, string folder) =>
        path == folder || path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);

    /// <summary>The mounted backup caches of <c>zfs list -H -o name,mounted,mountpoint -t filesystem</c>.</summary>
    public static IReadOnlyList<string> CacheRoots(string standardOutput)
    {
        ArgumentNullException.ThrowIfNull(standardOutput);
        var result = new List<string>();
        foreach (var line in standardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split('\t');
            if (fields.Length == 3 && fields[0].EndsWith("/pithyx/backup-cache", StringComparison.Ordinal) && fields[0].Count(c => c == '/') == 2
                && fields[1] == "yes" && fields[2].StartsWith('/'))
            {
                result.Add(fields[2]);
            }
        }
        return result;
    }

    public static PithyxException Invalid(string field) =>
        new(ErrorCodes.BackupJobInvalid, new Dictionary<string, object?> { ["field"] = field });

    private static List<BackupSource> CheckSources(IReadOnlyList<BackupSource>? sources)
    {
        if (sources is not { Count: > 0 and <= MaxSources })
        {
            throw Invalid("sources");
        }
        var result = new List<BackupSource>();
        foreach (var source in sources)
        {
            if (source is null || source.ShareId <= 0)
            {
                throw Invalid("sources");
            }
            var checkedSource = new BackupSource(source.ShareId, CheckSourcePath(source.Path));
            if (result.Contains(checkedSource))
            {
                continue;
            }
            result.Add(checkedSource);
        }
        return result;
    }

    private static List<string> CheckApps(IReadOnlyList<string>? apps)
    {
        var result = (apps ?? []).Distinct(StringComparer.Ordinal).ToList();
        return result.Count <= MaxApps && result.All(AppId.IsValid) ? result : throw Invalid("apps");
    }

    /// <summary>A path as a restic pattern that matches only it.</summary>
    public static string EscapePattern(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return string.Concat(path.Select(character => character is '*' or '?' or '[' or '\\' ? "\\" + character : character.ToString()));
    }

    /// <summary>
    /// The excludes of a backup that also holds apps, bound to its folders: a pattern such as <c>*.log</c> would
    /// otherwise take files out of an app's database.
    /// </summary>
    public static IEnumerable<string> FolderExcludes(IReadOnlyList<string> patterns, IReadOnlyList<string> folders)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(folders);
        foreach (var pattern in patterns)
        {
            var negated = pattern.StartsWith('!');
            var rest = negated ? pattern[1..] : pattern;
            if (rest.StartsWith('/'))
            {
                yield return pattern;
                continue;
            }
            rest = rest.StartsWith("**/", StringComparison.Ordinal) ? rest[3..] : rest;
            foreach (var folder in folders)
            {
                yield return (negated ? "!" : "") + EscapePattern(folder.TrimEnd('/')) + "/**/" + rest;
            }
        }
    }

    private static string CheckCron(string? cron, string field)
    {
        var value = (cron ?? "").Trim();
        return CronSyntax.IsValid(value) ? value : throw Invalid(field);
    }
}
