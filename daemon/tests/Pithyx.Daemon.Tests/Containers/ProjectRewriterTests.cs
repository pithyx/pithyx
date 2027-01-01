using System.Text.Json.Nodes;
using Pithyx.Daemon.Containers;
using static Pithyx.Daemon.Tests.Containers.ProjectSamples;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>The file the box runs for a project (#522, D447).</summary>
public sealed class ProjectRewriterTests
{
    private const long Remap = 1_000_000_000;

    private static ProjectRun Run(JsonObject config, IReadOnlyDictionary<string, int>? groups = null) =>
        ProjectRewriter.Rewrite(config, ProjectFile.Binds(config, Folder, AllShares), new ProjectHost(7, "demo", "/pool/.pithyx/projects/demo", "/run/pithyx/projects/7", groups ?? new Dictionary<string, int>(), 50));

    private static JsonObject Service(ProjectRun run, string name = "app") => (JsonObject)run.Config["services"]![name]!;

    [Fact]
    public void TheSameFileAlwaysGivesTheSameResultAndStaysUntouched()
    {
        var config = Wide();
        var before = config.ToJsonString();
        Assert.Equal(Run(config).Config.ToJsonString(), Run(config).Config.ToJsonString());
        Assert.Equal(before, config.ToJsonString());
    }

    [Fact]
    public void EveryServiceGetsTheLabelsAndLimitsOfTheBox()
    {
        var run = Run(Wide());
        Assert.False(run.Config.ContainsKey("x-common"));
        var web = Service(run, "web");
        Assert.Equal("""{"a":"b","com.pithyx.project":"7","com.pithyx.service":"web"}""", web["labels"]!.ToJsonString());
        Assert.Equal("unless-stopped", web["restart"]!.GetValue<string>());
        Assert.Equal("""["no-new-privileges:false"]""", web["security_opt"]!.ToJsonString());
        Assert.Equal("""{"driver":"json-file","options":{"max-size":"10240k","max-file":"5"}}""", web["logging"]!.ToJsonString());
        Assert.Null(web["userns_mode"]);
        var agent = Service(run, "agent");
        Assert.Equal("host", agent["userns_mode"]!.GetValue<string>());
        Assert.Equal("host", Service(run, "sidecar")["userns_mode"]!.GetValue<string>());
        Assert.Equal("""{"driver":"local"}""", agent["logging"]!.ToJsonString());
        Assert.Equal("""["apparmor:unconfined","no-new-privileges:true"]""", agent["security_opt"]!.ToJsonString());
    }

    [Fact]
    public void AFileCannotPoseAsAStoreApp()
    {
        var run = Run(One(""" "labels": { "com.pithyx.app": "org.pithyx.editor", "com.pithyx.project": "1", "mine": "yes" } """));
        Assert.Equal("""{"mine":"yes","com.pithyx.project":"7","com.pithyx.service":"app"}""", Service(run)["labels"]!.ToJsonString());
    }

    [Fact]
    public void EveryOwnNetworkGetsABridgeTheFirewallKnows()
    {
        var run = Run(Wide());
        Assert.Equal(["pp-7-0", "pp-7-1"], run.Bridges);
        Assert.Equal("pp-7-0", run.Config["networks"]!["default"]!["driver_opts"]!["com.docker.network.bridge.name"]!.GetValue<string>());
        // Docker's own bridge does not exist on the box.
        var probe = Service(run, "probe");
        Assert.False(probe.ContainsKey("network_mode"));
        Assert.Equal("""{"default":null}""", probe["networks"]!.ToJsonString());
    }

    [Fact]
    public void AServiceOnDockersBridgeGetsTheDefaultNetworkWhenTheFileHasNone()
    {
        var run = Run(One(""" "network_mode": "bridge" """));
        Assert.Equal("demo_default", run.Config["networks"]!["default"]!["name"]!.GetValue<string>());
        Assert.Equal(["pp-7-0"], run.Bridges);
    }

    [Fact]
    public void NamedVolumesBecomeFoldersOfTheProject()
    {
        var run = Run(Wide());
        Assert.Equal(
            new Dictionary<string, long> { ["/pool/.pithyx/projects/demo/volumes/data"] = Remap, ["/pool/.pithyx/projects/demo/volumes/db"] = Remap },
            run.Volumes);
        Assert.Equal("""{"type":"none","o":"bind","device":"/pool/.pithyx/projects/demo/volumes/db"}""", run.Config["volumes"]!["db"]!["driver_opts"]!.ToJsonString());
        Assert.Equal("/srv/linked", run.Config["volumes"]!["linked"]!["driver_opts"]!["device"]!.GetValue<string>());
        Assert.Equal("volume", Service(run, "db")["volumes"]![1]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void AVolumeOfAServiceWithTheBoxsUsersBelongsToTheBoxsRoot()
    {
        var run = Run(One(""" "privileged": true, "volumes": [{ "type": "volume", "source": "data", "target": "/d" }] """, """, "volumes": { "data": { "name": "demo_data" } } """));
        Assert.Equal(0, Assert.Single(run.Volumes).Value);
    }

    [Fact]
    public void SharedFoldersAreMountedForTheGroupOfTheContainer()
    {
        var run = Run(Wide(), new Dictionary<string, int> { ["web"] = 1000 });
        Assert.Equal(
            [("/tank/media", 1L, 30002L, Remap + 1000), ("/tank/media/films", 2L, 30003L, Remap + 1000)],
            run.Shares.OrderBy(share => share.Source).Select(share => (share.Source, share.ShareId, share.ShareGroup!.Value, share.ContainerGroup)));
        var media = Service(run, "web")["volumes"]![3]!;
        Assert.Equal(run.Shares.Single(share => share.ShareId == 1).Mount, media["source"]!.GetValue<string>());
        Assert.False(media["bind"]!["create_host_path"]!.GetValue<bool>());
        Assert.Equal([Folder + "/html"], run.Folders);
        // A mount without options gets them too: Docker must not make an empty folder in place of a missing one.
        Assert.False(Service(run, "web")["volumes"]![5]!["bind"]!["create_host_path"]!.GetValue<bool>());
    }

    [Fact]
    public void AVolumeThatBindsASharedFolderBecomesSuchAMountToo()
    {
        var run = Run(One(
            """ "volumes": [{ "type": "volume", "source": "films", "target": "/f", "volume": {} }] """,
            """, "volumes": { "films": { "name": "demo_films", "driver_opts": { "type": "none", "o": "bind", "device": "/tank/media/films" } } } """));
        var share = Assert.Single(run.Shares);
        Assert.Equal(
            """{"type":"bind","source":"MOUNT","target":"/f","bind":{"create_host_path":false}}""".Replace("MOUNT", share.Mount, StringComparison.Ordinal),
            Service(run)["volumes"]![0]!.ToJsonString());
    }

    [Theory]
    [InlineData(0, false, Remap)]
    [InlineData(1000, false, Remap + 1000)]
    [InlineData(30002, false, 30002)]
    [InlineData(50000, false, Remap + 50000)]
    [InlineData(1000, true, 1000)]
    public void AGroupHasItsNumberOnTheBox(int group, bool hostUsers, long expected) =>
        Assert.Equal(expected, ProjectRewriter.HostGroup(group, hostUsers));

    [Theory]
    [InlineData(30002L, 30002L, null)]
    [InlineData(null, 1000001000L, null)]
    [InlineData(30002L, 1000001000L, "X-mount.idmap=u:0:0:4294967295 g:0:0:30002 g:30002:1000001000:1 g:30003:30003:999970997 g:1000001000:30002:1 g:1000001001:1000001001:3294966294")]
    [InlineData(5L, 0L, "X-mount.idmap=u:0:0:4294967295 g:0:5:1 g:1:1:4 g:5:0:1 g:6:6:4294967289")]
    [InlineData(6L, 5L, "X-mount.idmap=u:0:0:4294967295 g:0:0:5 g:5:6:1 g:6:5:1 g:7:7:4294967288")]
    public void TheMappingSwapsTwoGroupsAndCoversEveryOther(long? share, long container, string? option) =>
        Assert.Equal(option, new ShareMount("/m", "/s", 1, share, container).MapOption);
}
