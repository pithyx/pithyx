using System.Text.Json.Nodes;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>What Compose 2.26 says about a file, and its stand-in of the simulation (#522).</summary>
public sealed class ComposeConfigTests
{
    private const string Warning = "time=\"2027-01-01T20:14:31+01:00\" level=warning msg=\"The \\\"TAG\\\" variable is not set. Defaulting to a blank string.\"\n";

    [Fact]
    public void VariablesWithoutAValueAreNamedOnce()
    {
        Assert.Equal(["A_B", "TAG"], ComposeConfig.Missing(Warning + Warning + Warning.Replace("TAG", "A_B", StringComparison.Ordinal)));
        Assert.Empty(ComposeConfig.Missing(""));
    }

    [Theory]
    [InlineData("validating /run/pithyx/compose/check-1/compose.yaml: services.a Additional property bogus is not allowed\n", "validating compose.yaml: services.a Additional property bogus is not allowed")]
    [InlineData("yaml: line 2: did not find expected node content\n", "yaml: line 2: did not find expected node content")]
    public void TheReasonLeavesOutWarningsAndTheWorkFolder(string output, string reason) =>
        Assert.Equal(reason, ComposeConfig.Reason(Warning + output, "/run/pithyx/compose/check-1"));

    [Fact]
    public void TheSimulationReadsTheCommonFormsLikeCompose()
    {
        const string File = """
            services:
              web:
                image: nginx:${TAG}
                container_name: demo-web
                environment:
                  PGID: "1000"
                  TZ: ${TZ:-Europe/Berlin}
                ports:
                  - "8080:80"
                  - "127.0.0.1:8443:443/tcp"
                  - "5353:53/udp"
                labels: ["a=b"]
                volumes:
                  - ./html:/usr/share/nginx/html:ro
                  - data:/data
                  - /tank/media:/media
              db:
                image: postgres:16
                environment:
                  - POSTGRES_PASSWORD=pa$$word
                  - EMPTY
                networks: [inside]
            networks:
              inside:
            volumes:
              data:
            """;
        var read = SimulatedCompose.Read("demo", File, "TZ=Europe/Vienna\n# TAG=no\n", ProjectSamples.Folder);
        Assert.Equal(["TAG"], read.MissingVariables);
        var real = ProjectSamples.Wide();
        foreach (var (service, key) in new[] { ("web", "image"), ("web", "container_name"), ("web", "environment"), ("web", "labels"), ("web", "networks"), ("db", "environment"), ("db", "networks") })
        {
            Assert.True(JsonNode.DeepEquals(real["services"]![service]![key], read.Config["services"]![service]![key]), $"{service}.{key}");
        }
        Assert.Equal(ProjectFile.Ports((JsonObject)real["services"]!["web"]!).Take(3), ProjectFile.Ports((JsonObject)read.Config["services"]!["web"]!));
        Assert.Equal(
            [("bind", ProjectSamples.Folder + "/html"), ("volume", "data"), ("bind", "/tank/media")],
            ((JsonArray)read.Config["services"]!["web"]!["volumes"]!).Select(volume => (volume!["type"]!.GetValue<string>(), volume["source"]!.GetValue<string>())));
    }

    [Theory]
    [InlineData("")]
    [InlineData("services: [")]
    [InlineData("services:\n  web: text")]
    [InlineData("services:\n  web:\n    image: a\n    ports: [\"x:80\"]")]
    public void TheSimulationRefusesWhatComposeRefuses(string file) =>
        Assert.Equal(ErrorCodes.ContainersComposeInvalid, Assert.Throws<PithyxException>(() => SimulatedCompose.Read("demo", file, "", "/p")).Code);
}
