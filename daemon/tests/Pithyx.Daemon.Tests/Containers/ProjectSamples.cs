using System.Text.Json.Nodes;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Tests.Support;

namespace Pithyx.Daemon.Tests.Containers;

internal static class ProjectSamples
{
    public const string Folder = "/pool/.pithyx/projects/demo/files";

    public static IReadOnlyList<ProjectShare> AllShares { get; } =
    [
        new(1, "Media", "/tank/media", 30001, 30002),
        new(2, "Films", "/tank/media/films", 30003, 30004),
    ];

    /// <summary>What Compose 2.26 made of <c>wide.compose.yaml</c> with <c>TZ=Europe/Vienna</c> in <c>.env</c>.</summary>
    public static JsonObject Wide() => (JsonObject)JsonNode.Parse(
        File.ReadAllText(Path.Combine(RepositoryFiles.Root, "daemon", "tests", "fixtures", "containers", "wide.config.json")))!;

    /// <summary>A file with one service <c>app</c>, as Compose gives it.</summary>
    public static JsonObject One(string service, string rest = "") =>
        (JsonObject)JsonNode.Parse($$"""{ "name": "demo", "services": { "app": { "image": "alpine", {{service}} } } {{rest}} }""")!;

    public static IReadOnlyList<ProjectRight> Rights(JsonObject config) => ProjectFile.Rights(config, ProjectFile.Binds(config, Folder, AllShares), Folder);
}
