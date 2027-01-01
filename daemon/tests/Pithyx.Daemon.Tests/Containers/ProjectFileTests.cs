using System.Text.Json.Nodes;
using Pithyx.Daemon.Apps.Manifest;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Errors;
using static Pithyx.Daemon.Tests.Containers.ProjectSamples;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>What a Compose file asks for beyond the isolation (#522, D447).</summary>
public sealed class ProjectFileTests
{
    [Fact]
    public void AWideFileAsksForEveryRightThatLeavesTheIsolation()
    {
        var rights = Rights(Wide()).ToDictionary(right => right.Right, right => (right.Tier, string.Join(",", right.Services)));
        Assert.Equal(
            new Dictionary<string, (RiskTier, string)>
            {
                ["host.full"] = (RiskTier.Critical, "agent"),
                ["host.devices"] = (RiskTier.Critical, "agent"),
                ["docker.socket.raw"] = (RiskTier.Critical, "agent"),
                ["device:/dev/sdb"] = (RiskTier.Critical, "agent"),
                ["capability:NET_ADMIN"] = (RiskTier.High, "agent"),
                ["capability:SYS_PTRACE"] = (RiskTier.High, "agent"),
                ["path:/etc"] = (RiskTier.Critical, "agent"),
                ["path:/opt/conf"] = (RiskTier.Critical, "agent"),
                ["path:/root"] = (RiskTier.Critical, "sidecar"),
                ["host.network"] = (RiskTier.High, "agent"),
                ["host.pid"] = (RiskTier.High, "agent"),
                ["security:apparmor:unconfined"] = (RiskTier.High, "agent"),
                ["path:/srv/linked"] = (RiskTier.High, "db"),
                ["path:/srv/other"] = (RiskTier.High, "web"),
                ["device:/dev/dri"] = (RiskTier.Elevated, "agent"),
                ["device:/dev/kmsg"] = (RiskTier.High, "agent"),
            },
            rights);
    }

    [Fact]
    public void TheRiskiestRightsComeFirst()
    {
        var tiers = Rights(Wide()).Select(right => right.Tier).ToList();
        Assert.Equal(tiers.OrderByDescending(tier => tier), tiers);
    }

    [Fact]
    public void EveryMountIsSortedByWhereItLeads()
    {
        var binds = ProjectFile.Binds(Wide(), Folder, AllShares).Where(bind => bind.Service == "web").ToList();
        Assert.Equal(
            [
                (0, MountPlace.Project, null),
                (2, MountPlace.Share, "Films"),
                (3, MountPlace.Share, "Media"),
                (4, MountPlace.Harmless, null),
                (5, MountPlace.Box, null),
            ],
            binds.Select(bind => (bind.Index, bind.Place, bind.Share?.Name)));
        Assert.Equal(
            [("Films", "", "/films", true), ("Media", "", "/media", false)],
            ProjectFile.ShareMounts(binds).Select(mount => (mount.Share, mount.Path, mount.Target, mount.ReadOnly)));
    }

    [Theory]
    [InlineData("/tank/media/../../etc", MountPlace.Box)]
    [InlineData("/tank/mediathek", MountPlace.Box)]
    [InlineData("/tank/media/", MountPlace.Share)]
    [InlineData("/pool/.pithyx/projects/demo/files/../../other/files", MountPlace.Box)]
    [InlineData("/run/docker.sock", MountPlace.DockerSocket)]
    [InlineData("/run", MountPlace.Box)]
    [InlineData("/etc/localtime", MountPlace.Box)]
    [InlineData("/", MountPlace.Box)]
    public void APathCountsByWhereItReallyLeads(string path, MountPlace place)
    {
        var config = One($$""" "volumes": [{ "type": "bind", "source": "{{path}}", "target": "/x" }] """);
        Assert.Equal(place, Assert.Single(ProjectFile.Binds(config, Folder, AllShares)).Place);
    }

    [Fact]
    public void AVolumeThatBindsASharedFolderCountsAsTheSharedFolder()
    {
        var config = One(
            """ "volumes": [{ "type": "volume", "source": "films", "target": "/f" }] """,
            """, "volumes": { "films": { "name": "demo_films", "driver": "local", "driver_opts": { "type": "none", "o": "rw,bind", "device": "/tank/media/films/old" } } } """);
        var bind = Assert.Single(ProjectFile.Binds(config, Folder, AllShares));
        Assert.Equal((0, "Films", "/tank/media/films/old"), (bind.Index, bind.Share?.Name, bind.Source));
        Assert.Empty(Rights(config));
    }

    [Theory]
    [InlineData(""" "network_mode": "container:pithyx-com_example_chat-server-1" """, "container:pithyx-com_example_chat-server-1")]
    [InlineData(""" "pid": "container:other" """, "container:other")]
    [InlineData(""" "volumes_from": ["container:other:ro"] """, "container:other")]
    [InlineData(""" "network_mode": "pithyx-com_example_chat_default" """, "app.network:pithyx-com_example_chat_default")]
    [InlineData(""" "userns_mode": "host" """, "host.users")]
    [InlineData(""" "ipc": "host" """, "host.ipc")]
    [InlineData(""" "uts": "host" """, "host.uts")]
    [InlineData(""" "cgroup": "host" """, "host.cgroup")]
    public void JoiningSomethingOutsideTheProjectIsAHighRight(string service, string right)
    {
        var asked = Assert.Single(Rights(One(service)));
        Assert.Equal((right, RiskTier.High), (asked.Right, asked.Tier));
    }

    [Fact]
    public void NetworksOfAppsAndOfTheBoxAreHighRightsAndOthersNone()
    {
        var config = One(
            """ "networks": { "app": null, "lan": null, "proxy": null } """,
            """, "networks": { "app": { "name": "pithyx-com_example_chat_default", "external": true }, "lan": { "name": "demo_lan", "driver": "macvlan" }, "proxy": { "name": "proxy", "external": true } } """);
        Assert.Equal(
            [("app.network:pithyx-com_example_chat_default", RiskTier.High), ("host.interface", RiskTier.High)],
            Rights(config).Select(right => (right.Right, right.Tier)));
    }

    [Theory]
    [InlineData(""" "name": "host", "external": true """)]
    [InlineData(""" "name": "demo_box", "driver": "host" """)]
    public void DockersHostNetworkIsTheBoxsNetworkUnderAnyName(string network)
    {
        var config = One(""" "networks": { "box": null } """, $$""", "networks": { "box": { {{network}} } } """);
        Assert.Equal(("host.network", RiskTier.High), Assert.Single(Rights(config).Select(right => (right.Right, right.Tier))));
        Assert.Equal(["app"], ProjectFile.HostUserServices(config));
    }

    [Theory]
    [InlineData(""" "type": "ext4", "device": "/dev/sda2" """, "mount:ext4 /dev/sda2", RiskTier.Critical)]
    [InlineData(""" "type": "overlay", "device": "overlay", "o": "lowerdir=/etc,upperdir=/a,workdir=/b" """, "mount:overlay overlay lowerdir=/etc,upperdir=/a,workdir=/b", RiskTier.Critical)]
    [InlineData(""" "type": "none", "o": "rw,bind", "device": "etc" """, "path:/etc", RiskTier.High)]
    [InlineData(""" "type": "nfs", "o": "bind", "device": "/etc" """, "path:/etc", RiskTier.High)]
    [InlineData(""" "type": "nfs", "o": "addr=192.168.1.5,rw", "device": ":/films" """, null, null)]
    [InlineData(""" "type": "tmpfs", "device": "tmpfs", "o": "size=100m" """, null, null)]
    public void AVolumeThatMountsSomethingOfTheBoxIsARight(string options, string? right, RiskTier? tier)
    {
        var config = One(
            """ "volumes": [{ "type": "volume", "source": "data", "target": "/d" }] """,
            $$""", "volumes": { "data": { "name": "demo_data", "driver_opts": { {{options}} } } } """);
        var asked = Rights(config).SingleOrDefault();
        Assert.Equal((right, tier), (asked?.Right, asked?.Tier));
    }

    [Theory]
    [InlineData("", false, true)]
    [InlineData("/compose.yaml", false, true)]
    [InlineData("/.env", false, true)]
    [InlineData("", true, false)]
    [InlineData("/data", false, false)]
    public void WritingTheProjectsOwnFilesIsARight(string path, bool readOnly, bool asked)
    {
        var config = One($$""" "volumes": [{ "type": "bind", "source": "{{Folder}}{{path}}", "target": "/x", "read_only": {{(readOnly ? "true" : "false")}} }] """);
        Assert.Equal(asked ? [("project.files", RiskTier.High)] : [], Rights(config).Select(right => (right.Right, right.Tier)));
    }

    [Fact]
    public void ACapabilityWeighsLessInsideItsOwnUsers()
    {
        Assert.Equal(RiskTier.High, Assert.Single(Rights(One(""" "cap_add": ["sys_admin"] """))).Tier);
        Assert.Equal(RiskTier.Elevated, Assert.Single(Rights(One(""" "cap_add": ["CAP_NET_RAW"] """))).Tier);
    }

    [Fact]
    public void ServicesThatJoinAHostServiceRunAsTheBoxsUsersToo()
    {
        Assert.Equal(["agent", "sidecar"], ProjectFile.HostUserServices(Wide()).Order());
    }

    [Fact]
    public void ARightIsMissingUntilItIsGrantedForItsRisk()
    {
        ProjectRight[] asked = [new("path:/srv", RiskTier.Critical, ["app"]), new("host.pid", RiskTier.High, ["app"]), new("host.ipc", RiskTier.High, ["app"])];
        GrantedRight[] granted = [new("path:/srv", RiskTier.High), new("host.pid", RiskTier.High)];
        Assert.Equal(["path:/srv", "host.ipc"], ProjectFile.Missing(asked, granted).Select(right => right.Right));
    }

    [Theory]
    [InlineData(""" "user": "999:998", "environment": { "PGID": "1000" } """, 5, "1:2", 5)]
    [InlineData(""" "user": "999:998", "environment": { "PGID": "1000" } """, null, "1:2", 998)]
    [InlineData(""" "environment": { "PGID": "1000" } """, null, "1:2", 1000)]
    [InlineData(""" "user": "999" """, null, "1:2", 2)]
    [InlineData(""" "environment": { "PGID": null } """, null, "node", 0)]
    [InlineData(""" "environment": {} """, null, null, 0)]
    public void TheGroupOfAServiceComesFromTheClosestSource(string service, int? chosen, string? image, int group)
    {
        Assert.Equal(group, ProjectFile.GroupOf((JsonObject)One(service)["services"]!["app"]!, chosen, image));
    }

    [Fact]
    public void AFileNeedsServicesWithImages()
    {
        ProjectFile.RequireRunnable(Wide());
        Assert.Equal(ErrorCodes.ContainersProjectBuildUnsupported, Code(One(""" "build": { "context": "." } """)));
        Assert.Equal(ErrorCodes.ContainersComposeInvalid, Code(new JsonObject { ["services"] = new JsonObject() }));
        Assert.Equal(ErrorCodes.ContainersComposeInvalid, Code(One(""" "command": null """, """, "volumes": { "..": null } """)));
        Assert.Equal(ErrorCodes.ContainersComposeInvalid, Code(new JsonObject { ["services"] = new JsonObject { ["app"] = new JsonObject() } }));

        static string Code(JsonObject config) => Assert.Throws<PithyxException>(() => ProjectFile.RequireRunnable(config)).Code;
    }

    [Fact]
    public void PortsKeepTheirAddressAndProtocol()
    {
        var web = ProjectFile.Summaries(Wide()).Single(service => service.Name == "web");
        Assert.Equal(
            [new ContainerPort(80, "tcp", 8080, null), new ContainerPort(443, "tcp", 8443, "127.0.0.1"), new ContainerPort(53, "udp", 5353, null), new ContainerPort(7000, "tcp", 7000, null), new ContainerPort(7001, "tcp", 7001, null)],
            web.Ports);
    }
}
