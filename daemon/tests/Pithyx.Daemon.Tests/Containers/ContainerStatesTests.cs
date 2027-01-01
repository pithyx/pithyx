using System.Text.Json;
using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Tests.Support;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>Containers and events as the Engine 26.1 gives them, and the state of a project from them (#522).</summary>
public sealed class ContainerStatesTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(RepositoryFiles.Root, "daemon", "tests", "fixtures", "docker", name));

    private static ContainerInfo Container(string state, int? exitCode = null, string? health = null) =>
        new("id", "name", "image", 1, "app", null, state, health, exitCode, 0, null, null, [], DateTimeOffset.UnixEpoch);

    private static ContainerInfo Parse(string details)
    {
        using var list = JsonDocument.Parse(Fixture("containers.json"));
        using var inspected = JsonDocument.Parse(Fixture(details));
        var id = inspected.RootElement.GetProperty("Id").GetString();
        return ContainerStates.Parse(list.RootElement.EnumerateArray().Single(item => item.GetProperty("Id").GetString() == id), inspected.RootElement);
    }

    [Fact]
    public void AContainerOfAStoreAppIsReadWithItsApp()
    {
        var web = Parse("container-web.json");
        Assert.Equal(("pithyx-org_pithyx_spike-web-1", "org.pithyx.spike", "web", "running", null, null), (web.Name, web.AppId, web.Service, web.State, web.ProjectId, web.ExitCode));
        Assert.NotNull(web.StartedAt);
        Assert.Null(web.FinishedAt);
    }

    [Fact]
    public void AContainerThatEndedKeepsItsExitCodeAndTime()
    {
        var oom = Parse("container-oom.json");
        Assert.Equal(("exited", 137), (oom.State, oom.ExitCode));
        Assert.NotNull(oom.FinishedAt);
    }

    [Fact]
    public void APortIsListedOnceForBothAddressFamilies()
    {
        using var item = JsonDocument.Parse("""
            { "Id": "a", "Labels": { "com.pithyx.project": "7", "com.pithyx.service": "web" }, "Ports": [
              { "IP": "0.0.0.0", "PrivatePort": 80, "PublicPort": 8080, "Type": "tcp" }, { "IP": "::", "PrivatePort": 80, "PublicPort": 8080, "Type": "tcp" },
              { "IP": "127.0.0.1", "PrivatePort": 443, "PublicPort": 8443, "Type": "tcp" }, { "PrivatePort": 53, "Type": "udp" } ] }
            """);
        using var details = JsonDocument.Parse("""
            { "Name": "/demo-web", "Created": "2027-01-01T10:00:00.5Z", "RestartCount": 3, "Config": { "Image": "nginx" },
              "State": { "Status": "running", "ExitCode": 0, "StartedAt": "2027-01-01T10:00:01Z", "FinishedAt": "0001-01-01T00:00:00Z", "Health": { "Status": "starting" } } }
            """);
        var web = ContainerStates.Parse(item.RootElement, details.RootElement);
        Assert.Equal((7L, "demo-web", "starting", 3), (web.ProjectId!.Value, web.Name, web.Health, web.RestartCount));
        Assert.Null(web.FinishedAt);
        Assert.Equal([new ContainerPort(53, "udp", null, null), new ContainerPort(80, "tcp", 8080, null), new ContainerPort(443, "tcp", 8443, "127.0.0.1")], web.Ports);
    }

    [Fact]
    public void AProjectStandsAsItsContainersDo()
    {
        var running = Container("running");
        var done = Container("exited", 0);
        var failed = Container("exited", 1);
        Assert.Equal(ProjectState.Working, ContainerStates.StateOf(true, true, [running]));
        Assert.Equal(ProjectState.Running, ContainerStates.StateOf(true, false, [running, done]));
        Assert.Equal(ProjectState.Partial, ContainerStates.StateOf(true, false, [running, failed]));
        Assert.Equal(ProjectState.Partial, ContainerStates.StateOf(true, false, [Container("running", health: "unhealthy")]));
        Assert.Equal(ProjectState.Partial, ContainerStates.StateOf(true, false, [running, Container("restarting")]));
        Assert.Equal(ProjectState.Failed, ContainerStates.StateOf(true, false, []));
        Assert.Equal(ProjectState.Failed, ContainerStates.StateOf(true, false, [failed]));
        Assert.Equal(ProjectState.Stopped, ContainerStates.StateOf(false, false, [done, failed]));
    }

    [Fact]
    public void OnlyContainerEventsCount()
    {
        var events = Fixture("events.jsonl").Split('\n').Select(DockerResponses.ContainerEvent).OfType<ContainerEvent>().ToList();
        Assert.Contains(events, entry => entry is { Action: "die", ExitCode: not null, ProjectId: null });
        Assert.DoesNotContain(events, entry => entry.ContainerId.Length != 64);
        Assert.Equal(
            new ContainerEvent("health_status", "a", "demo-web", 7, null),
            DockerResponses.ContainerEvent("""{"Type":"container","Action":"health_status: healthy","Actor":{"ID":"a","Attributes":{"name":"demo-web","com.pithyx.project":"7"}}}"""));
        Assert.Null(DockerResponses.ContainerEvent("{"));
        Assert.Null(DockerResponses.ContainerEvent(""));
    }

    [Fact]
    public void OnlyTheDownloadOfALayerCountsAsProgress()
    {
        Assert.Equal(("4f4fb700ef54", 32L, 3623807L), DockerResponses.LayerProgress("""{"status":"Downloading","progressDetail":{"current":32,"total":3623807},"progress":"[>  ]","id":"4f4fb700ef54"}"""));
        Assert.Null(DockerResponses.LayerProgress("""{"status":"Extracting","progressDetail":{"current":32,"total":3623807},"id":"4f4fb700ef54"}"""));
        Assert.Null(DockerResponses.LayerProgress("""{"status":"Pulling fs layer","progressDetail":{},"id":"4f4fb700ef54"}"""));
        Assert.Null(DockerResponses.LayerProgress("""{"status":"Pulling from library/alpine","id":"3.20"}"""));
    }

    [Fact]
    public void TheReasonOfAFailedStartIsWhatDockerSaid()
    {
        const string Output =
            " Network demo_default  Creating\n Network demo_default  Created\n Container demo-web  Created\n Container demo-web  Starting\n"
            + "Error response from daemon: driver failed programming external connectivity on endpoint demo-web: Bind for 0.0.0.0:8080 failed: port is already allocated\n";
        Assert.Equal(
            "Error response from daemon: driver failed programming external connectivity on endpoint demo-web: Bind for 0.0.0.0:8080 failed: port is already allocated",
            ProjectRuntime.Reason(Output));
    }

    [Fact]
    public void TheBoxIsReachableOnlyFromTheBridgesThatMay()
    {
        Assert.Equal("add element inet pithyx projects-box { \"pp-1-0\" }\n", DockerHost.BoxAccessRules(["pp-1-0"], true));
        Assert.Equal("add element inet pithyx projects-box { \"pp-1-0\" }\ndelete element inet pithyx projects-box { \"pp-1-0\" }\n", DockerHost.BoxAccessRules(["pp-1-0"], false));
    }

    [Fact]
    public void TheAppPoolStaysOnceSomethingLivesOnIt()
    {
        Assert.Equal("tank", AppStorage.ChoosePool(null, false, "tank"));
        Assert.Equal("tank", AppStorage.ChoosePool("tank", true, null));
        Assert.Equal("fast", AppStorage.ChoosePool("tank", false, "fast"));
        Assert.Equal(ErrorCodes.AppPoolFixed, Assert.Throws<PithyxException>(() => AppStorage.ChoosePool("tank", true, "fast")).Code);
        Assert.Equal(ErrorCodes.AppPoolRequired, Assert.Throws<PithyxException>(() => AppStorage.ChoosePool(null, false, null)).Code);
    }
}
