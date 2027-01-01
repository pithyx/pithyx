using System.Text.RegularExpressions;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Storage.Zfs;

/// <summary>Builds the commands of ZFS plans. Only this class names destructive ZFS commands.</summary>
public static partial class ZfsPlans
{
    /// <summary>Layouts with the number of disks they need: <c>single</c> exactly one, the others at least the minimum.</summary>
    public static readonly IReadOnlyDictionary<string, int> MinimumDisks = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["single"] = 1,
        ["stripe"] = 2,
        ["mirror"] = 2,
        ["mirrors"] = 4,
        ["raidz1"] = 3,
        ["raidz2"] = 4,
        ["raidz3"] = 5,
    };

    /// <summary>Pool properties (<c>-o</c>) and root dataset properties (<c>-O</c>) every new pool gets.</summary>
    public static readonly IReadOnlyList<string> CreateOptions =
    [
        "-o", "ashift=12",
        "-O", "compression=lz4",
        "-O", "xattr=sa",
        "-O", "acltype=posixacl",
        "-O", "atime=off",
        "-O", "normalization=formD",
        // The pool root holds no data (D100); Pithyx datasets live below <pool>/pithyx.
        "-O", "canmount=off",
    ];

    private static readonly HashSet<string> _reservedNames = ["mirror", "raidz", "raidz1", "raidz2", "raidz3", "draid", "spare", "log", "cache", "special", "dedup", "pithyx"];

    public static void ValidateName(string name, IEnumerable<string> existing)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!PoolName().IsMatch(name) || _reservedNames.Contains(name) || name.StartsWith("c0", StringComparison.Ordinal))
        {
            throw new PithyxException(ErrorCodes.StoragePoolNameInvalid, new Dictionary<string, object?> { ["name"] = name });
        }
        if (existing.Contains(name, StringComparer.Ordinal))
        {
            throw new PithyxException(ErrorCodes.StoragePoolNameTaken, new Dictionary<string, object?> { ["name"] = name });
        }
    }

    public static void ValidateLayout(string layout, int diskCount)
    {
        if (!MinimumDisks.TryGetValue(layout, out var minimum))
        {
            throw new PithyxException(ErrorCodes.StoragePoolLayoutInvalid, new Dictionary<string, object?> { ["layout"] = layout });
        }
        if (diskCount < minimum || (layout == "single" && diskCount != 1) || (layout == "mirrors" && diskCount % 2 != 0))
        {
            throw new PithyxException(
                ErrorCodes.StoragePoolDiskCount,
                new Dictionary<string, object?> { ["layout"] = layout, ["min"] = minimum, ["count"] = diskCount });
        }
    }

    /// <summary>
    /// The steps to create a pool with the Pithyx dataset layout. Disks that are not empty (confirmed by serial) are
    /// cleared first. Devices are named by their <c>/dev/disk/by-id</c> links, which survive a change of kernel names.
    /// With <paramref name="hexKey"/>, <c>&lt;pool&gt;/pithyx</c> becomes the encryption root and gets the key on stdin
    /// (D384), so everything Pithyx stores on the pool is encrypted with it.
    /// </summary>
    public static IReadOnlyList<PlanStep> CreatePool(string name, string layout, IReadOnlyList<GuardDisk> disks, string? hexKey = null)
    {
        ArgumentNullException.ThrowIfNull(disks);
        var steps = Clear(disks).ToList();
        var paths = disks.Select(disk => StablePath(disk.Device)).ToList();
        var vdevs = layout switch
        {
            "single" or "stripe" => paths.AsEnumerable(),
            // Pairs in the order chosen: mirror a b mirror c d.
            "mirrors" => paths.Chunk(2).SelectMany(pair => pair.Prepend("mirror")),
            _ => paths.Prepend(layout),
        };
        steps.Add(new PlanStep(
            new CommandRequest("zpool", ["create", .. CreateOptions, name, .. vdevs], TimeSpan.FromMinutes(5)),
            [.. disks.Select(disk => disk.Disk.Id)]));
        steps.AddRange(Datasets(name, encrypted: hexKey is not null).Select((arguments, index) => new PlanStep(
            new CommandRequest("zfs", ["create", .. arguments], StandardInput: index == 0 && hexKey is not null ? EncryptionCommands.Input(hexKey) : null),
            [])));
        return steps;
    }

    /// <summary>
    /// The dataset layout of D100 below a new pool's root, which holds no data: everything Pithyx stores lives in
    /// <c>&lt;pool&gt;/pithyx</c>, the encryption root of an encrypted pool (D106, D384). Shares mount at
    /// <c>/&lt;pool&gt;/&lt;share&gt;</c>, homes at <c>/&lt;pool&gt;/homes/&lt;user&gt;</c>, apps, system data and the cache
    /// below <c>/&lt;pool&gt;/.pithyx</c>. Children inherit the encryption of <c>&lt;pool&gt;/pithyx</c>.
    /// </summary>
    public static IReadOnlyList<string[]> Datasets(string pool, bool encrypted = false) =>
    [
        [.. encrypted ? EncryptionCommands.RootOptions : [], "-o", "canmount=off", "-o", "mountpoint=none", EncryptionCommands.Root(pool)],
        ["-o", "canmount=off", "-o", $"mountpoint=/{pool}", $"{pool}/pithyx/shares"],
        ["-o", $"mountpoint=/{pool}/homes", $"{pool}/pithyx/homes"],
        ["-o", "canmount=off", "-o", $"mountpoint=/{pool}/.pithyx/apps", $"{pool}/pithyx/apps"],
        ["-o", $"mountpoint=/{pool}/.pithyx/system", $"{pool}/pithyx/system"],
        CacheDataset(pool),
    ];

    /// <summary>
    /// The pool's cache for derived data such as thumbnails (D255): never shown, never snapshotted, no compression for
    /// data that is compressed already, and a quota above the cache's own 2 GB limit as a backstop. <c>-p</c> succeeds
    /// when the dataset exists already: a running daemon's <see cref="Files.Thumbnails.ThumbnailCacheProvisioner"/> may
    /// create it between the steps of a new pool's layout.
    /// </summary>
    public static string[] CacheDataset(string pool) =>
    [
        "-p", "-o", $"mountpoint=/{pool}/.pithyx/cache", "-o", "compression=off", "-o", "atime=off", "-o", "quota=2560M",
        "-o", "com.sun:auto-snapshot=false", $"{pool}/pithyx/cache",
    ];

    /// <summary>A user's home below the pool's <c>homes</c> (D105), mounted at <c>/&lt;pool&gt;/homes/&lt;user&gt;</c> through it.</summary>
    public static CommandRequest CreateHomeDataset(string pool, string username) => new("zfs", ["create", $"{pool}/pithyx/homes/{username}"]);

    /// <summary>
    /// An app's dataset (D301) below the pool's <c>apps</c>, mounted at <c>/&lt;pool&gt;/.pithyx/apps/&lt;id&gt;</c> through it.
    /// The id is checked by <see cref="Apps.Manifest.AppId"/>, so it never names another dataset.
    /// </summary>
    public static CommandRequest CreateAppDataset(string pool, string appId) => new("zfs", ["create", AppDataset(pool, appId)]);

    /// <summary>
    /// Docker's data root on the app pool (D309, D324): mounted at <c>/&lt;pool&gt;/.pithyx/docker</c>, without automatic
    /// snapshots, since its layers come again from the packages and registries.
    /// </summary>
    public static CommandRequest CreateDockerDataset(string pool)
    {
        if (!DatasetName().IsMatch(pool))
        {
            throw new ArgumentException($"Not a pool name: {pool}.", nameof(pool));
        }
        return new("zfs", ["create", "-p", "-o", $"mountpoint=/{pool}/.pithyx/docker", "-o", "com.sun:auto-snapshot=false", $"{pool}/pithyx/docker"]);
    }

    /// <summary>Destroys an app's dataset with its snapshots, when an administrator removes the app with its data.</summary>
    public static CommandRequest DestroyAppDataset(string pool, string appId) => new("zfs", ["destroy", "-r", AppDataset(pool, appId)], TimeSpan.FromMinutes(10));

    /// <summary>The user property that names the server backup a dataset belongs to (#396, D420).</summary>
    public const string BackupJobProperty = "org.pithyx:backup-job";

    /// <summary>
    /// A server backup's dataset (#396, D420) as a folder of a shared folder's dataset, mounted below it: no setuid
    /// programs and no device files from a server, and the job's id in <see cref="BackupJobProperty"/>, which the box
    /// checks before it writes to the dataset or destroys it.
    /// </summary>
    public static CommandRequest CreatePullDataset(string parent, string folder, long jobId) =>
        new("zfs", ["create", "-o", "setuid=off", "-o", "devices=off", "-o", $"{BackupJobProperty}={jobId.ToString(System.Globalization.CultureInfo.InvariantCulture)}", PullDataset(parent, folder)]);

    /// <summary>Destroys a server backup's dataset with its versions, when an administrator deletes the backup with its data.</summary>
    public static CommandRequest DestroyPullDataset(string dataset)
    {
        var at = dataset.LastIndexOf('/');
        return new("zfs", ["destroy", "-r", PullDataset(at > 0 ? dataset[..at] : "", at > 0 ? dataset[(at + 1)..] : dataset)], TimeSpan.FromMinutes(10));
    }

    /// <summary>A dataset below <paramref name="parent"/>; both checked so the name never reaches another dataset or a snapshot.</summary>
    public static string PullDataset(string parent, string folder)
    {
        if (string.IsNullOrEmpty(parent) || !parent.Split('/').All(DatasetName().IsMatch) || !DatasetName().IsMatch(folder ?? ""))
        {
            throw new ArgumentException($"Not a server backup dataset: {parent}/{folder}.", nameof(folder));
        }
        return $"{parent}/{folder}";
    }

    public static string AppDataset(string pool, string appId)
    {
        if (!Apps.Manifest.AppId.IsValid(appId) || !DatasetName().IsMatch(pool))
        {
            throw new ArgumentException($"Not an app dataset: {pool}/pithyx/apps/{appId}.", nameof(appId));
        }
        return $"{pool}/pithyx/apps/{appId}";
    }

    /// <summary>
    /// A project's dataset (D447), mounted at <c>/&lt;pool&gt;/.pithyx/projects/&lt;name&gt;</c>: no device files, which a
    /// container gets only from Docker. <c>-p</c> makes the folder dataset of a pool that had no project yet.
    /// </summary>
    public static CommandRequest CreateProjectDataset(string pool, string name) =>
        new("zfs", ["create", "-p", "-o", $"mountpoint=/{pool}/.pithyx/projects/{name}", "-o", "devices=off", ProjectDataset(pool, name)]);

    /// <summary>Destroys a project's dataset with its snapshots, when an administrator removes the project with its data.</summary>
    public static CommandRequest DestroyProjectDataset(string pool, string name) => new("zfs", ["destroy", "-r", ProjectDataset(pool, name)], TimeSpan.FromMinutes(10));

    /// <summary>The project's dataset; both names are checked, so it never names another one or a snapshot.</summary>
    public static string ProjectDataset(string pool, string name)
    {
        RequirePoolName(pool);
        if (!Containers.ProjectStorage.IsName(name))
        {
            throw new ArgumentException($"Not a project dataset: {pool}/pithyx/projects/{name}.", nameof(name));
        }
        return $"{pool}/pithyx/projects/{name}";
    }

    /// <summary>
    /// restic's caches of the backup jobs (D415) on a pool, mounted at <c>/&lt;pool&gt;/.pithyx/backup-cache</c>: never
    /// shown, never snapshotted, no quota (a cache grows with its repository), rebuildable. <c>-p</c> succeeds when it
    /// exists already.
    /// </summary>
    public static CommandRequest CreateBackupCacheDataset(string pool)
    {
        RequirePoolName(pool);
        return new("zfs",
        [
            "create", "-p", "-o", $"mountpoint=/{pool}/.pithyx/backup-cache", "-o", "compression=off", "-o", "atime=off",
            "-o", "com.sun:auto-snapshot=false", $"{pool}/pithyx/backup-cache",
        ]);
    }

    /// <summary>
    /// Where restore tests (D432) put the portion they compare, mounted at <c>/&lt;pool&gt;/.pithyx/backup-test</c>:
    /// compressed, so a file with holes takes only its data, with ACLs like a shared folder, never snapshotted.
    /// </summary>
    public static CommandRequest CreateBackupTestDataset(string pool)
    {
        RequirePoolName(pool);
        return new("zfs",
        [
            "create", "-p", "-o", $"mountpoint=/{pool}/.pithyx/backup-test", "-o", "compression=lz4", "-o", "atime=off",
            "-o", "acltype=posixacl", "-o", "xattr=sa", "-o", "setuid=off", "-o", "devices=off", "-o", "exec=off",
            "-o", "com.sun:auto-snapshot=false", $"{pool}/pithyx/backup-test",
        ]);
    }

    private static void RequirePoolName(string pool)
    {
        if (!DatasetName().IsMatch(pool))
        {
            throw new ArgumentException($"Not a pool name: {pool}.", nameof(pool));
        }
    }

    /// <summary>The cache dataset for a pool set up before it existed (<see cref="Files.Thumbnails.ThumbnailCacheProvisioner"/>).</summary>
    public static CommandRequest CreateCacheDataset(string pool) => new("zfs", ["create", .. CacheDataset(pool)]);

    /// <summary>Replaces a device (named by its GUID, so a missing one works too) with a new disk; ZFS resilvers onto it.</summary>
    public static IReadOnlyList<PlanStep> Replace(string pool, string vdevGuid, GuardDisk disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return [.. Clear([disk]), new PlanStep(new CommandRequest("zpool", ["replace", pool, vdevGuid, StablePath(disk.Device)]), [disk.Disk.Id])];
    }

    /// <summary>Adds a hot spare that ZFS uses when a device fails.</summary>
    public static IReadOnlyList<PlanStep> AddSpare(string pool, GuardDisk disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return [.. Clear([disk]), new PlanStep(new CommandRequest("zpool", ["add", pool, "spare", StablePath(disk.Device)]), [disk.Disk.Id])];
    }

    public static IReadOnlyList<PlanStep> RemoveSpare(string pool, string vdevGuid) =>
        [new PlanStep(new CommandRequest("zpool", ["remove", pool, vdevGuid]), [])];

    /// <summary>
    /// The only pool commands the daemon runs without a plan the user saw (D204): they bring back a pool's own disk after
    /// it was unplugged and connected again (<see cref="PoolHealth.Reconnects"/>). <c>zpool online</c> reopens the leaf's
    /// own device path, and ZFS refuses a disk whose label is not that leaf's; ZFS resilvers what it missed.
    /// </summary>
    public static CommandRequest Reconnect(string pool, string vdevGuid) => new("zpool", ["online", pool, vdevGuid], Timeout: ReconnectTimeout);

    /// <summary>Resumes a suspended pool once its disks are back (<c>zpool clear</c> retries the waiting I/O); see <see cref="Reconnect"/>.</summary>
    public static CommandRequest Resume(string pool) => new("zpool", ["clear", pool], Timeout: ReconnectTimeout);

    /// <summary>A reconnect that waits longer waits in the kernel; the daemon gives up on it and reads the pools on.</summary>
    public static readonly TimeSpan ReconnectTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A dataset for a share, mounted at <c>/&lt;pool&gt;/&lt;name&gt;</c> through the <c>shares</c> dataset.</summary>
    public static IReadOnlyList<PlanStep> CreateShareDataset(string pool, string name)
    {
        if (!DatasetName().IsMatch(name))
        {
            throw new PithyxException(ErrorCodes.StorageDatasetNameInvalid, new Dictionary<string, object?> { ["name"] = name });
        }
        return [new PlanStep(new CommandRequest("zfs", ["create", $"{pool}/pithyx/shares/{name}"]), [])];
    }

    private static readonly string[] _allowReplicationMismatch = ["--allow-replication-mismatch"];

    /// <summary>Layouts of a data vdev that can be added to a pool.</summary>
    public static readonly IReadOnlyList<string> AddLayouts = ["single", "mirror", "raidz1", "raidz2", "raidz3"];

    /// <summary>
    /// Adds a data vdev. Disks that are not empty (confirmed by serial) are cleared first. <c>zpool add</c> refuses a vdev
    /// whose replication differs from the pool's; <c>--allow-replication-mismatch</c> overrides only that check (not
    /// disks in use, not a different sector size, unlike <c>-f</c>) and is passed only with the typed pool name.
    /// </summary>
    public static IReadOnlyList<PlanStep> AddVdev(string pool, string layout, IReadOnlyList<GuardDisk> disks, TypedName? allowReplicationMismatch)
    {
        ArgumentNullException.ThrowIfNull(disks);
        var steps = Clear(disks).ToList();
        var paths = disks.Select(disk => StablePath(disk.Device));
        steps.Add(new PlanStep(
            new CommandRequest(
                "zpool",
                ["add", .. allowReplicationMismatch is null ? [] : _allowReplicationMismatch, pool, .. layout == "single" ? paths : paths.Prepend(layout)],
                TimeSpan.FromMinutes(5)),
            [.. disks.Select(disk => disk.Disk.Id)]));
        return steps;
    }

    /// <summary>
    /// Attaches a disk to a raidz vdev (OpenZFS 2.3 RAID-Z expansion), over which ZFS then spreads the data, or to a
    /// single disk or a disk of a mirror, which ZFS then copies onto it. The vdev is named by its GUID, which
    /// <c>zpool attach</c> accepts like its name <c>raidz1-0</c>.
    /// </summary>
    public static IReadOnlyList<PlanStep> Attach(string pool, string vdevGuid, GuardDisk disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return [.. Clear([disk]), new PlanStep(new CommandRequest("zpool", ["attach", pool, vdevGuid, StablePath(disk.Device)], TimeSpan.FromMinutes(5)), [disk.Disk.Id])];
    }

    /// <summary>Destroys a pool; never forced, so ZFS refuses while a dataset is busy. Only while all its vdevs are reachable.</summary>
    public static IReadOnlyList<PlanStep> DestroyPool(string pool) =>
        [new PlanStep(new CommandRequest("zpool", ["destroy", pool], TimeSpan.FromMinutes(5)), [], ReachablePool: pool)];

    /// <summary>
    /// Clears the disks that are not empty (the user confirmed them by serial), the way <c>tools/dev-vm/testpool.sh wipe</c>
    /// does: ZFS labels, then the signatures of every partition, then the disk. The system assembles software RAIDs of
    /// another system by itself, also incomplete ones, and they hold their partitions, so they are stopped first (#489).
    /// </summary>
    private static IEnumerable<PlanStep> Clear(IReadOnlyList<GuardDisk> disks)
    {
        // An array on several of the disks is below each of them.
        var arrays = disks
            .SelectMany(disk => disk.Device.SelfAndDescendants().Where(IsArray).Select(array => (array.Path, disk.Disk.Id)))
            .GroupBy(array => array.Path, array => array.Id, StringComparer.Ordinal);
        foreach (var array in arrays)
        {
            yield return new PlanStep(new CommandRequest("mdadm", ["--stop", array.Key]), [.. array.Distinct(StringComparer.Ordinal)]);
        }
        foreach (var step in disks.SelectMany(ClearSignatures))
        {
            yield return step;
        }
    }

    private static IEnumerable<PlanStep> ClearSignatures(GuardDisk disk)
    {
        var id = new[] { disk.Disk.Id };
        // What is on an array is gone once it is stopped.
        var descendants = OutsideArrays(disk.Device).Skip(1).ToList();
        foreach (var member in descendants.Where(device => device.FileSystem == "zfs_member"))
        {
            yield return new PlanStep(new CommandRequest("zpool", ["labelclear", "-f", StablePath(member)]), id);
        }
        if (disk.Device.FileSystem == "zfs_member" || disk.Signatures?.Types.Contains("zfs_member") == true)
        {
            yield return new PlanStep(new CommandRequest("zpool", ["labelclear", "-f", StablePath(disk.Device)]), id);
        }
        if (descendants.Count > 0 || disk.Device.FileSystem is not null || disk.Signatures is not { Types.Count: 0 })
        {
            yield return new PlanStep(new CommandRequest("wipefs", ["--all", .. descendants.Where(d => d.Type == "part").Select(StablePath), StablePath(disk.Device)]), id);
        }
    }

    /// <summary>A software RAID: lsblk names its level (<c>raid1</c>, <c>linear</c>), or <c>md</c> while it is incomplete and not started.</summary>
    private static bool IsArray(BlockDevice device) =>
        device.Type is "md" or "linear" || device.Type.StartsWith("raid", StringComparison.Ordinal);

    private static IEnumerable<BlockDevice> OutsideArrays(BlockDevice device) =>
        device.Children.Where(child => !IsArray(child)).SelectMany(OutsideArrays).Prepend(device);

    /// <summary>One component of a dataset name that Pithyx creates or renames to.</summary>
    public static bool IsDatasetName(string name) => name is not null && DatasetName().IsMatch(name);

    private static string StablePath(BlockDevice device) => device.IdLink is { } link ? $"/dev/disk/by-id/{link}" : device.Path;

    [GeneratedRegex("^[a-z][a-z0-9_-]{0,31}$")]
    private static partial Regex PoolName();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$")]
    private static partial Regex DatasetName();
}
