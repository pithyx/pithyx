using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json.Nodes;
using Pithyx.Daemon.Apps.Compose;
using Pithyx.Daemon.Apps.Manifest;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Containers;

/// <summary>A shared folder a project may mount, with the groups that read and write it.</summary>
public sealed record ProjectShare(long Id, string Name, string Path, long? ReadGid, long? WriteGid);

/// <summary>Where a mount of a project's file leads on the box.</summary>
public enum MountPlace
{
    /// <summary>The project's own folder.</summary>
    Project,

    /// <summary>A shared folder.</summary>
    Share,

    /// <summary>A file every container may read: the time zone.</summary>
    Harmless,

    /// <summary>Docker's own socket.</summary>
    DockerSocket,

    /// <summary>Anywhere else on the box.</summary>
    Box,
}

/// <summary>One bind mount of a service.</summary>
/// <param name="Service">The service.</param>
/// <param name="Index">Its place in the service's <c>volumes</c>; -1 for a secret or config.</param>
/// <param name="Source">The path on the box, normalized.</param>
/// <param name="Target">The path in the container.</param>
/// <param name="ReadOnly">The container only reads.</param>
/// <param name="Place">Where it leads.</param>
/// <param name="Share">The shared folder, when it leads into one.</param>
public sealed record ProjectBind(string Service, int Index, string Source, string Target, bool ReadOnly, MountPlace Place, ProjectShare? Share);

/// <summary>
/// What a project's normalized Compose file asks for (#522, D447). Pure: what runs inside the isolation needs nothing;
/// what reaches beyond it is a right an administrator grants, never a refusal (D388).
/// </summary>
public static class ProjectFile
{
    public const string HostNetwork = "host.network";
    public const string HostPid = "host.pid";
    public const string HostIpc = "host.ipc";
    public const string HostUts = "host.uts";
    public const string HostCgroup = "host.cgroup";

    /// <summary>The container's root is the box's root, without the mapping to harmless numbers.</summary>
    public const string HostUsers = "host.users";

    /// <summary><c>privileged</c>: root on the box.</summary>
    public const string HostFull = "host.full";

    /// <summary>A network card of the box handed to a network of the project (macvlan, ipvlan).</summary>
    public const string HostInterface = "host.interface";

    /// <summary><c>device_cgroup_rules</c>: device files by number, also such that are not listed.</summary>
    public const string HostDevices = "host.devices";

    /// <summary>The network, processes, memory or volumes of a container outside the project, by its name.</summary>
    public const string ContainerModePrefix = "container:";

    /// <summary>A network of a store app's backend, which trusts who reaches it there (D323).</summary>
    public const string AppNetworkPrefix = "app.network:";

    /// <summary>A volume for which Docker itself mounts a file system of the box, such as a disk: its type, device and options.</summary>
    public const string MountPrefix = "mount:";

    /// <summary>
    /// The project's own Compose file or <c>.env</c>, writable for a container: it can then change what the project runs and
    /// mounts at its next start, shared folders included.
    /// </summary>
    public const string OwnFiles = "project.files";

    public const string PathPrefix = "path:";
    public const string SecurityPrefix = "security:";

    private static readonly FrozenSet<string> _sockets = FrozenSet.ToFrozenSet(["/run/docker.sock", "/var/run/docker.sock"], StringComparer.Ordinal);
    private static readonly FrozenSet<string> _harmless = FrozenSet.ToFrozenSet(["/etc/localtime", "/etc/timezone", "/usr/share/zoneinfo"], StringComparer.Ordinal);

    // Volumes of these types hold nothing of the box: memory, or a folder of another machine.
    private static readonly FrozenSet<string> _foreignTypes = FrozenSet.ToFrozenSet(["tmpfs", "nfs", "nfs4", "cifs", "smb3"], StringComparer.Ordinal);

    // Whole disks, memory and everything at once: with one of them a container reads and writes past every file system.
    private static readonly string[] _rawDevices = ["/dev/sd", "/dev/nvme", "/dev/hd", "/dev/vd", "/dev/md", "/dev/dm-", "/dev/mapper", "/dev/zd", "/dev/zvol", "/dev/zfs", "/dev/disk", "/dev/loop", "/dev/mmcblk", "/dev/mem", "/dev/kmem", "/dev/port", "/dev/sg"];

    /// <summary>The services of a file in their order.</summary>
    public static IEnumerable<(string Name, JsonObject Service)> Services(JsonObject config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return (config["services"] as JsonObject ?? []).Where(entry => entry.Value is JsonObject).Select(entry => (entry.Key, (JsonObject)entry.Value!));
    }

    /// <summary>Refuses what the box cannot run yet or Compose could not either: no service, or one without an image.</summary>
    public static void RequireRunnable(JsonObject config)
    {
        if (!Services(config).Any())
        {
            throw ComposeConfig.Invalid("The file has no services.");
        }
        foreach (var (name, service) in Services(config))
        {
            if (service["build"] is not null)
            {
                throw new PithyxException(ErrorCodes.ContainersProjectBuildUnsupported, new Dictionary<string, object?> { ["service"] = name });
            }
            if (string.IsNullOrEmpty(Text(service["image"])))
            {
                throw ComposeConfig.Invalid($"The service {name} has no image.");
            }
        }
        // A volume becomes a folder of its name; Compose takes these two, which would lead out of it.
        if ((config["volumes"] as JsonObject ?? []).Select(entry => entry.Key).FirstOrDefault(key => key is "." or "..") is { } volume)
        {
            throw ComposeConfig.Invalid($"A volume cannot be named {volume}");
        }
    }

    public static IReadOnlyList<ProjectServiceInfo> Summaries(JsonObject config) =>
        [.. Services(config).Select(entry => new ProjectServiceInfo(entry.Name, Text(entry.Service["image"]) ?? "", Ports(entry.Service)))];

    /// <summary>
    /// The services that run in the box's own user namespace: Docker refuses the host's network, processes and
    /// <c>privileged</c> inside another one, its socket belongs to the box's root, and a service that joins such a service's
    /// namespace has to share it.
    /// </summary>
    public static IReadOnlySet<string> HostUserServices(JsonObject config)
    {
        var services = Services(config).ToList();
        var host = services
            .Where(entry => Flag(entry.Service["privileged"])
                || UsesHostNetwork(config, entry.Service)
                || Text(entry.Service["pid"]) == "host"
                || Text(entry.Service["userns_mode"]) == "host"
                || Mounts(entry.Service).Any(mount => _sockets.Contains(Normalize(mount.Source))))
            .Select(entry => entry.Name)
            .ToHashSet(StringComparer.Ordinal);
        bool grew;
        do
        {
            grew = false;
            foreach (var (name, service) in services.Where(entry => !host.Contains(entry.Name)))
            {
                string?[] modes = [Text(service["network_mode"]), Text(service["pid"]), Text(service["ipc"])];
                if (modes.Any(mode => mode?.StartsWith("service:", StringComparison.Ordinal) == true && host.Contains(mode["service:".Length..])))
                {
                    grew |= host.Add(name);
                }
            }
        }
        while (grew);
        return host;
    }

    /// <summary>Every path of the box the file mounts: bind mounts, volumes that are bind mounts themselves, secrets and configs from files.</summary>
    /// <param name="config">The normalized file.</param>
    /// <param name="folder">The project's folder.</param>
    /// <param name="shares">The shared folders, without the system's own.</param>
    public static IReadOnlyList<ProjectBind> Binds(JsonObject config, string folder, IReadOnlyList<ProjectShare> shares)
    {
        ArgumentNullException.ThrowIfNull(shares);
        var binds = new List<ProjectBind>();
        foreach (var (name, service) in Services(config))
        {
            foreach (var mount in Mounts(service))
            {
                binds.Add(Classify(name, mount.Index, mount.Source, mount.Target, mount.ReadOnly, folder, shares));
            }
            foreach (var (index, volume, target, readOnly) in NamedVolumes(service))
            {
                if (config["volumes"]?[volume] is JsonObject definition && BindDevice(definition) is { } device)
                {
                    binds.Add(Classify(name, index, device, target, readOnly, folder, shares));
                }
            }
            foreach (var kind in new[] { "secrets", "configs" })
            {
                foreach (var reference in (service[kind] as JsonArray ?? []).OfType<JsonObject>())
                {
                    if (Text(reference["source"]) is { } source && Text(config[kind]?[source]?["file"]) is { } file)
                    {
                        binds.Add(Classify(name, -1, file, Text(reference["target"]) ?? source, true, folder, shares));
                    }
                }
            }
        }
        return binds;
    }

    /// <summary>Everything the file asks for beyond the isolation, the riskiest first.</summary>
    /// <param name="config">The normalized file.</param>
    /// <param name="binds">Its mounts, from <see cref="Binds"/>.</param>
    /// <param name="folder">The project's folder.</param>
    public static IReadOnlyList<ProjectRight> Rights(JsonObject config, IReadOnlyList<ProjectBind> binds, string folder)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(binds);
        var hostUsers = HostUserServices(config);
        var found = new Dictionary<string, (RiskTier Tier, List<string> Services)>(StringComparer.Ordinal);
        void Add(string right, RiskTier tier, string service)
        {
            if (!found.TryGetValue(right, out var entry))
            {
                found[right] = entry = (tier, []);
            }
            if (tier > entry.Tier)
            {
                found[right] = (tier, entry.Services);
            }
            if (!entry.Services.Contains(service))
            {
                entry.Services.Add(service);
            }
        }
        foreach (var (name, service) in Services(config))
        {
            var asRoot = hostUsers.Contains(name);
            if (Flag(service["privileged"]))
            {
                Add(HostFull, RiskTier.Critical, name);
            }
            if (UsesHostNetwork(config, service))
            {
                Add(HostNetwork, RiskTier.High, name);
            }
            if (Text(service["network_mode"]) is { } joinedNetwork && IsAppNetwork(joinedNetwork))
            {
                Add(AppNetworkPrefix + joinedNetwork, RiskTier.High, name);
            }
            foreach (var (key, right) in new[] { ("pid", HostPid), ("ipc", HostIpc), ("uts", HostUts), ("cgroup", HostCgroup), ("userns_mode", HostUsers) })
            {
                if (Text(service[key]) == "host")
                {
                    Add(right, RiskTier.High, name);
                }
            }
            string?[] joined = [Text(service["network_mode"]), Text(service["pid"]), Text(service["ipc"]), .. Texts(service["volumes_from"])];
            foreach (var mode in joined.OfType<string>().Where(mode => mode.StartsWith(ContainerModePrefix, StringComparison.Ordinal)))
            {
                Add(ContainerModePrefix + mode.Split(':')[1], RiskTier.High, name);
            }
            foreach (var capability in Texts(service["cap_add"]).Select(CapabilityName))
            {
                var powerful = ComposeValidator.Rules.BlockedCapabilities.Contains(capability);
                // Inside its own user namespace a capability only reaches what belongs to the container.
                Add(ManifestValidator.CapabilityPrefix + capability, asRoot ? powerful ? RiskTier.Critical : RiskTier.High : powerful ? RiskTier.High : RiskTier.Elevated, name);
            }
            foreach (var device in (service["devices"] as JsonArray ?? []).OfType<JsonObject>().Select(device => Text(device["source"])).OfType<string>())
            {
                var right = ManifestValidator.DevicePrefix + Normalize(device);
                Add(right, IsRawDevice(Normalize(device)) ? RiskTier.Critical : ElevatedRights.TierOf(right), name);
            }
            if (service["device_cgroup_rules"] is JsonArray { Count: > 0 })
            {
                Add(HostDevices, RiskTier.Critical, name);
            }
            foreach (var option in Texts(service["security_opt"]).Where(option => !IsNoNewPrivileges(option)))
            {
                Add(SecurityPrefix + option, RiskTier.High, name);
            }
            foreach (var network in (service["networks"] as JsonObject ?? []).Select(entry => entry.Key))
            {
                if (Text(config["networks"]?[network]?["driver"]) is "macvlan" or "ipvlan")
                {
                    Add(HostInterface, RiskTier.High, name);
                }
                if (Text(config["networks"]?[network]?["name"]) is { } existing && IsAppNetwork(existing))
                {
                    Add(AppNetworkPrefix + existing, RiskTier.High, name);
                }
            }
            foreach (var volume in NamedVolumes(service).Select(mount => config["volumes"]?[mount.Volume]).OfType<JsonObject>())
            {
                if (BoxMount(volume) is { } mount)
                {
                    Add(MountPrefix + mount, RiskTier.Critical, name);
                }
            }
        }
        foreach (var bind in binds)
        {
            if (bind.Place == MountPlace.DockerSocket)
            {
                Add(ManifestValidator.DockerSocketRaw, RiskTier.Critical, bind.Service);
            }
            else if (bind.Place == MountPlace.Box)
            {
                Add(PathPrefix + bind.Source, hostUsers.Contains(bind.Service) ? RiskTier.Critical : RiskTier.High, bind.Service);
            }
            else if (bind is { Place: MountPlace.Project, ReadOnly: false } && IsOwnFile(bind.Source, folder))
            {
                Add(OwnFiles, RiskTier.High, bind.Service);
            }
        }
        return [.. found
            .Select(entry => new ProjectRight(entry.Key, entry.Value.Tier, entry.Value.Services))
            .OrderByDescending(right => right.Tier)
            .ThenBy(right => right.Right, StringComparer.Ordinal)];
    }

    /// <summary>The rights of a file nobody granted yet, or only for less risk: a path is worth more once its service runs as the box's root.</summary>
    public static IReadOnlyList<ProjectRight> Missing(IReadOnlyList<ProjectRight> asked, IReadOnlyList<GrantedRight> granted)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(granted);
        return [.. asked.Where(right => !granted.Any(held => held.Right == right.Right && held.Tier >= right.Tier))];
    }

    /// <summary>The shared folders among the binds, for the administrator to read.</summary>
    public static IReadOnlyList<ProjectShareMount> ShareMounts(IReadOnlyList<ProjectBind> binds) =>
        [.. binds.Where(bind => bind.Share is not null).Select(bind => new ProjectShareMount(
            bind.Service, bind.Share!.Id, bind.Share.Name, bind.Source.Length > bind.Share.Path.Length ? bind.Source[(bind.Share.Path.TrimEnd('/').Length + 1)..] : "", bind.Target, bind.ReadOnly))];

    /// <summary>
    /// The group a service's process runs with in its container, which the shared folders are shown to: what an
    /// administrator set, the group of <c>user</c>, the variable images take it from (<c>PGID</c> and its relatives), the
    /// image's own <c>USER</c>, or root's.
    /// </summary>
    public static int GroupOf(JsonObject service, int? chosen, string? imageUser)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (chosen is { } set)
        {
            return set;
        }
        if (Group(Text(service["user"])) is { } user)
        {
            return user;
        }
        foreach (var variable in new[] { "PGID", "GROUP_ID", "GID", "USERMAP_GID", "USER_GID", "APP_GID" })
        {
            if (Number(Text(service["environment"]?[variable])) is { } group)
            {
                return group;
            }
        }
        return Group(imageUser) ?? 0;
    }

    public static IReadOnlyList<ContainerPort> Ports(JsonObject service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return [.. (service["ports"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(port => Number(port["target"]?.ToString()) is not null)
            .Select(port => new ContainerPort(Number(port["target"]!.ToString())!.Value, Text(port["protocol"]) ?? "tcp", Number(Text(port["published"])), Text(port["host_ip"])))];
    }

    internal static string Normalize(string path) => path.StartsWith('/') ? TrimEnd(Path.GetFullPath(path)) : path;

    internal static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    internal static bool Flag(JsonNode? node) => node is JsonValue value && ((value.TryGetValue<bool>(out var flag) && flag) || (value.TryGetValue<string>(out var text) && text == "true"));

    internal static IEnumerable<string> Texts(JsonNode? node) => (node as JsonArray ?? []).Select(Text).OfType<string>();

    internal static bool IsNoNewPrivileges(string option) => option.StartsWith("no-new-privileges", StringComparison.Ordinal);

    /// <summary>The path a local volume binds, for a volume that is a bind mount itself (<c>driver_opts</c> with <c>o: bind</c>).</summary>
    internal static string? BindDevice(JsonObject volume) =>
        Text(volume["driver"]) is null or "local"
        && volume["driver_opts"] is JsonObject options
        && Text(options["device"]) is { Length: > 0 } device
        && (Text(options["o"]) ?? "").Split(',').Any(option => option is "bind" or "rbind")
            // Docker runs in the root folder, so that is where a relative path starts.
            ? device.StartsWith('/') ? device : "/" + device
            : null;

    /// <summary>What Docker mounts for a local volume with a file system of the box (a disk, an overlay), or null.</summary>
    private static string? BoxMount(JsonObject volume)
    {
        if (Text(volume["driver"]) is not (null or "local") || volume["driver_opts"] is not JsonObject options || BindDevice(volume) is not null)
        {
            return null;
        }
        var type = Text(options["type"]);
        string?[] parts = [type, Text(options["device"]), Text(options["o"])];
        return type is not null && _foreignTypes.Contains(type) || parts[..2].All(string.IsNullOrEmpty)
            ? null
            : string.Join(' ', parts.Where(part => !string.IsNullOrEmpty(part)));
    }

    /// <summary>The box's network by its mode, or as a network of the file that is Docker's network <c>host</c>.</summary>
    private static bool UsesHostNetwork(JsonObject config, JsonObject service) =>
        Text(service["network_mode"]) == "host"
        || (service["networks"] as JsonObject ?? []).Any(entry => Text(config["networks"]?[entry.Key]?["name"]) == "host" || Text(config["networks"]?[entry.Key]?["driver"]) == "host");

    private static bool IsAppNetwork(string name) => name.StartsWith("pithyx-", StringComparison.Ordinal);

    private static bool IsOwnFile(string path, string folder) =>
        path == TrimEnd(folder) || path == Path.Combine(folder, ProjectRuntime.ComposeFile) || path == Path.Combine(folder, ProjectRuntime.EnvironmentFile);

    private static IEnumerable<(int Index, string Source, string Target, bool ReadOnly)> Mounts(JsonObject service) =>
        (service["volumes"] as JsonArray ?? [])
            .Select((mount, index) => (Mount: mount as JsonObject, Index: index))
            .Where(entry => Text(entry.Mount?["type"]) == "bind" && Text(entry.Mount?["source"]) is not null)
            .Select(entry => (entry.Index, Text(entry.Mount!["source"])!, Text(entry.Mount["target"]) ?? "", Flag(entry.Mount["read_only"])));

    private static IEnumerable<(int Index, string Volume, string Target, bool ReadOnly)> NamedVolumes(JsonObject service) =>
        (service["volumes"] as JsonArray ?? [])
            .Select((mount, index) => (Mount: mount as JsonObject, Index: index))
            .Where(entry => Text(entry.Mount?["type"]) == "volume" && Text(entry.Mount?["source"]) is not null)
            .Select(entry => (entry.Index, Text(entry.Mount!["source"])!, Text(entry.Mount["target"]) ?? "", Flag(entry.Mount["read_only"])));

    private static ProjectBind Classify(string service, int index, string source, string target, bool readOnly, string folder, IReadOnlyList<ProjectShare> shares)
    {
        // Compose writes a dollar sign twice, so the file it gives reads the same again.
        var path = Normalize(source.Replace("$$", "$", StringComparison.Ordinal));
        var share = shares.Where(candidate => Inside(path, candidate.Path)).MaxBy(candidate => candidate.Path.Length);
        var place = Inside(path, folder) ? MountPlace.Project
            : share is not null ? MountPlace.Share
            : _sockets.Contains(path) ? MountPlace.DockerSocket
            : readOnly && _harmless.Contains(path) ? MountPlace.Harmless
            : MountPlace.Box;
        return new ProjectBind(service, index, path, target, readOnly, place, place == MountPlace.Share ? share : null);
    }

    private static bool Inside(string path, string folder) =>
        path == TrimEnd(folder) || path.StartsWith(TrimEnd(folder) + "/", StringComparison.Ordinal);

    private static string TrimEnd(string path) => path.Length > 1 ? path.TrimEnd('/') : path;

    private static bool IsRawDevice(string path) =>
        path == "/dev" || _rawDevices.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal));

    private static string CapabilityName(string capability)
    {
        var name = capability.ToUpperInvariant();
        return name.StartsWith("CAP_", StringComparison.Ordinal) ? name[4..] : name;
    }

    private static int? Group(string? user) =>
        user?.Split(':') is [_, var group] ? Number(group) : null;

    private static int? Number(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
}
