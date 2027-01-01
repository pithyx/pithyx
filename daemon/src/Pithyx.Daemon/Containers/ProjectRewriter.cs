using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Pithyx.Daemon.Apps.Docker;

namespace Pithyx.Daemon.Containers;

/// <summary>
/// A folder of a shared folder as a container sees it: a bind mount the box makes below <c>/run/pithyx/projects</c>, in
/// which the shared folder's group appears as the group of the container's process (D447). Images that switch the user
/// themselves drop every other group, so adding the shared folder's group to the container is not enough; on the disk
/// the files keep the shared folder's group.
/// </summary>
/// <param name="Mount">Where the box mounts it.</param>
/// <param name="Source">The folder of the shared folder.</param>
/// <param name="ShareId">The shared folder.</param>
/// <param name="ShareGroup">The group that may read, or read and write, the shared folder.</param>
/// <param name="ContainerGroup">The box's number of the container's group.</param>
public sealed record ShareMount(string Mount, string Source, long ShareId, long? ShareGroup, long ContainerGroup)
{
    /// <summary>
    /// The option of <c>mount</c> that swaps the two groups and leaves every other owner and group as it is; null when
    /// there is nothing to swap. Each part is <c>&lt;on the disk&gt;:&lt;shown&gt;:&lt;count&gt;</c>.
    /// </summary>
    public string? MapOption
    {
        get
        {
            if (ShareGroup is not { } share || share == ContainerGroup)
            {
                return null;
            }
            const long All = uint.MaxValue;
            var (low, high) = share < ContainerGroup ? (share, ContainerGroup) : (ContainerGroup, share);
            var parts = new List<(long From, long To, long Count)> { (0, 0, low), (low, high, 1), (low + 1, low + 1, high - low - 1), (high, low, 1), (high + 1, high + 1, All - high - 1) };
            var groups = parts.Where(part => part.Count > 0).Select(part => string.Create(CultureInfo.InvariantCulture, $"g:{part.From}:{part.To}:{part.Count}"));
            return $"X-mount.idmap=u:0:0:{All} " + string.Join(' ', groups);
        }
    }
}

/// <summary>What the box decided for a project.</summary>
/// <param name="Id">The project.</param>
/// <param name="Name">Its name, also the Compose project.</param>
/// <param name="Root">Its dataset: <c>files/</c>, <c>volumes/</c> and <c>run/</c>.</param>
/// <param name="MountRoot">Where its shared folders are mounted.</param>
/// <param name="Groups">The group each service's process runs with in its container.</param>
/// <param name="OutputMb">How many megabytes of output each container keeps.</param>
public sealed record ProjectHost(long Id, string Name, string Root, string MountRoot, IReadOnlyDictionary<string, int> Groups, int OutputMb);

/// <summary>The file the box runs for a project, and what has to be there first.</summary>
/// <param name="Config">The rewritten file.</param>
/// <param name="Shares">The mounts of shared folders.</param>
/// <param name="Volumes">The folders of its named volumes, with the owner a new one gets.</param>
/// <param name="Folders">The paths in the project's folder that its services mount.</param>
/// <param name="Bridges">The Linux bridges of its networks.</param>
public sealed record ProjectRun(
    JsonObject Config,
    IReadOnlyList<ShareMount> Shares,
    IReadOnlyDictionary<string, long> Volumes,
    IReadOnlyList<string> Folders,
    IReadOnlyList<string> Bridges);

/// <summary>
/// Turns a project's normalized Compose file into the one the box runs (D447). Pure: the same input always gives the same
/// file, so Compose only makes containers again when something changed. The file keeps everything it says; the box adds
/// its labels, names the bridges for its firewall rules, puts named volumes into the project's dataset, limits the
/// containers' output and mounts shared folders through <see cref="ShareMount"/>.
/// </summary>
public static class ProjectRewriter
{
    public const string FilesFolder = "files";
    public const string VolumesFolder = "volumes";
    public const string RunFolder = "run";

    public const string ProjectLabel = "com.pithyx.project";
    public const string ServiceLabel = "com.pithyx.service";

    /// <summary>What the bridges of every project start with; the firewall rules of <see cref="DockerHost"/> name it.</summary>
    public const string BridgePrefix = "pp-";

    /// <summary>In how many files Docker keeps the output: the oldest goes when a new one begins, so at most a fifth is lost at once.</summary>
    public const int LogFiles = 5;

    public static ProjectRun Rewrite(JsonObject normalized, IReadOnlyList<ProjectBind> binds, ProjectHost host)
    {
        ArgumentNullException.ThrowIfNull(normalized);
        ArgumentNullException.ThrowIfNull(binds);
        ArgumentNullException.ThrowIfNull(host);
        var config = (JsonObject)normalized.DeepClone();
        foreach (var extension in config.Select(entry => entry.Key).Where(key => key.StartsWith("x-", StringComparison.Ordinal)).ToList())
        {
            config.Remove(extension);
        }
        config["name"] = host.Name;
        var hostUsers = ProjectFile.HostUserServices(normalized);
        var shares = new Dictionary<string, ShareMount>(StringComparer.Ordinal);
        var needsDefault = false;
        foreach (var (name, service) in ProjectFile.Services(config))
        {
            needsDefault |= Service(name, service, hostUsers.Contains(name), host);
            foreach (var bind in binds.Where(bind => bind.Service == name && bind.Index >= 0))
            {
                var mount = (JsonObject)((JsonArray)service["volumes"]!)[bind.Index]!;
                if (ProjectFile.Text(mount["type"]) == "volume")
                {
                    if (bind.Share is null)
                    {
                        continue;
                    }
                    // A volume that binds a shared folder becomes a plain bind mount, which can show each service its own group.
                    mount["type"] = "bind";
                    mount.Remove("volume");
                }
                // A folder that is missing stops the start; Docker would make an empty one that hides what is wrong.
                var options = mount["bind"] as JsonObject ?? [];
                options["create_host_path"] = false;
                mount["bind"] = options.Parent is null ? options : options.DeepClone();
                if (bind.Share is { } share)
                {
                    var shareMount = Mount(bind, share, HostGroup(host.Groups.GetValueOrDefault(name), hostUsers.Contains(name)), host.MountRoot);
                    shares[shareMount.Mount] = shareMount;
                    mount["source"] = shareMount.Mount;
                }
            }
        }
        if (needsDefault && config["networks"]?["default"] is null)
        {
            var networks = config["networks"] as JsonObject ?? [];
            networks["default"] = new JsonObject { ["name"] = host.Name + "_default" };
            if (networks.Parent is null)
            {
                config["networks"] = networks;
            }
        }
        var bridges = Networks(config, host);
        var volumes = Volumes(config, hostUsers, host);
        var folders = binds.Where(bind => bind.Index >= 0 && bind.Place == MountPlace.Project).Select(bind => bind.Source).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return new ProjectRun(config, [.. shares.Values.OrderBy(share => share.Mount, StringComparer.Ordinal)], volumes, folders, bridges);
    }

    /// <summary>The box's number of a container's group: outside the identity window of <see cref="DockerHost.SubgidLines"/> it is shifted.</summary>
    public static long HostGroup(int group, bool hostUsers) => hostUsers || group is >= 30000 and < 50000 ? group : DockerHost.RemapBase + group;

    /// <summary>
    /// The mount of a shared folder's folder for one group. Its name comes from what it shows: another folder or group is
    /// another path, so Compose makes the container again, and services with the same view share one mount.
    /// </summary>
    private static ShareMount Mount(ProjectBind bind, ProjectShare share, long containerGroup, string mountRoot)
    {
        var shareGroup = bind.ReadOnly ? share.ReadGid : share.WriteGid;
        var key = string.Create(CultureInfo.InvariantCulture, $"{bind.Source}\0{shareGroup}\0{containerGroup}");
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        return new ShareMount(Path.Combine(mountRoot, name), bind.Source, share.Id, shareGroup, containerGroup);
    }

    /// <summary>Completes one service; returns whether it joins the project's default network in place of Docker's own.</summary>
    private static bool Service(string name, JsonObject service, bool hostUsers, ProjectHost host)
    {
        var labels = service["labels"] as JsonObject ?? [];
        // The box tells by its labels which containers belong to a store app; a file cannot claim that.
        foreach (var claimed in labels.Select(label => label.Key).Where(key => key.StartsWith("com.pithyx.", StringComparison.Ordinal)).ToList())
        {
            labels.Remove(claimed);
        }
        labels[ProjectLabel] = host.Id.ToString(CultureInfo.InvariantCulture);
        labels[ServiceLabel] = name;
        if (labels.Parent is null)
        {
            service["labels"] = labels;
        }
        // "always" would also bring back a stopped project whenever Docker starts.
        if (ProjectFile.Text(service["restart"]) == "always")
        {
            service["restart"] = "unless-stopped";
        }
        if (hostUsers)
        {
            service["userns_mode"] = "host";
        }
        if (!ProjectFile.Texts(service["security_opt"]).Any(ProjectFile.IsNoNewPrivileges))
        {
            // The box's Docker forbids it for the store apps; an image made for any Docker may rely on it.
            var options = service["security_opt"] as JsonArray ?? [];
            options.Add("no-new-privileges:false");
            if (options.Parent is null)
            {
                service["security_opt"] = options;
            }
        }
        if (service["logging"] is null)
        {
            service["logging"] = new JsonObject
            {
                ["driver"] = "json-file",
                ["options"] = new JsonObject { ["max-size"] = string.Create(CultureInfo.InvariantCulture, $"{host.OutputMb * 1024 / LogFiles}k"), ["max-file"] = LogFiles.ToString(CultureInfo.InvariantCulture) },
            };
        }
        if (service["oom_score_adj"] is null)
        {
            service["oom_score_adj"] = Apps.Compose.ComposeRewriter.OomScoreAdjust;
        }
        // The box's Docker has no docker0; the project's own network is what the file means.
        if (ProjectFile.Text(service["network_mode"]) is "bridge" or "default")
        {
            service.Remove("network_mode");
            service["networks"] = new JsonObject { ["default"] = null };
            return true;
        }
        return false;
    }

    private static List<string> Networks(JsonObject config, ProjectHost host)
    {
        var bridges = new List<string>();
        foreach (var (key, node) in (config["networks"] as JsonObject ?? []).OrderBy(entry => entry.Key, StringComparer.Ordinal).ToList())
        {
            var network = node as JsonObject ?? [];
            if (ProjectFile.Flag(network["external"]) || ProjectFile.Text(network["driver"]) is not (null or "bridge"))
            {
                continue;
            }
            network["driver"] = "bridge";
            var options = network["driver_opts"] as JsonObject ?? [];
            var bridge = string.Create(CultureInfo.InvariantCulture, $"{BridgePrefix}{host.Id}-{bridges.Count}");
            options["com.docker.network.bridge.name"] = bridge;
            if (options.Parent is null)
            {
                network["driver_opts"] = options;
            }
            if (network.Parent is null)
            {
                config["networks"]![key] = network;
            }
            bridges.Add(bridge);
        }
        return bridges;
    }

    /// <summary>
    /// Named volumes as folders of the project's dataset, so a snapshot or a backup of the project has them. Docker still
    /// fills a new one with what the image has at that place. Volumes of another driver, with options or from outside stay.
    /// </summary>
    private static SortedDictionary<string, long> Volumes(JsonObject config, IReadOnlySet<string> hostUsers, ProjectHost host)
    {
        var folders = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var (key, node) in (config["volumes"] as JsonObject ?? []).ToList())
        {
            var volume = node as JsonObject ?? [];
            if (ProjectFile.Flag(volume["external"]) || ProjectFile.Text(volume["driver"]) is not (null or "local") || volume["driver_opts"] is JsonObject { Count: > 0 })
            {
                continue;
            }
            var folder = Path.Combine(host.Root, VolumesFolder, key);
            volume["driver"] = "local";
            volume["driver_opts"] = new JsonObject { ["type"] = "none", ["o"] = "bind", ["device"] = folder.Replace("$", "$$", StringComparison.Ordinal) };
            if (volume.Parent is null)
            {
                config["volumes"]![key] = volume;
            }
            var users = ProjectFile.Services(config)
                .Where(entry => (entry.Service["volumes"] as JsonArray ?? []).OfType<JsonObject>().Any(mount => ProjectFile.Text(mount["type"]) == "volume" && ProjectFile.Text(mount["source"]) == key))
                .Select(entry => entry.Name)
                .ToList();
            folders[folder] = users.Count > 0 && users.All(hostUsers.Contains) ? 0 : DockerHost.RemapBase;
        }
        return folders;
    }
}
