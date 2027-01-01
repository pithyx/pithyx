using System.Globalization;
using System.Text.Json;

namespace Pithyx.Daemon.Containers;

/// <summary>An Engine event about a container.</summary>
/// <param name="Action"><c>start</c>, <c>die</c>, <c>oom</c>, <c>health_status</c> and the like, without the detail after a colon.</param>
/// <param name="ContainerId">The container.</param>
/// <param name="Name">Its name.</param>
/// <param name="ProjectId">The project its label names.</param>
/// <param name="ExitCode">The exit code of a <c>die</c>.</param>
public sealed record ContainerEvent(string Action, string ContainerId, string Name, long? ProjectId, int? ExitCode);

/// <summary>
/// The containers on the box as last read from the Engine, kept in memory: a request never asks Docker. Only
/// <see cref="ContainerWatcher"/> (and the simulation) writes it.
/// </summary>
public sealed class ContainerStates
{
    private readonly Lock _lock = new();
    private (bool Running, IReadOnlyList<ContainerInfo> Containers) _state = (false, []);

    /// <summary>Raised after the containers or the Engine changed.</summary>
    public event Action? Changed;

    public bool EngineRunning
    {
        get
        {
            lock (_lock)
            {
                return _state.Running;
            }
        }
    }

    public IReadOnlyList<ContainerInfo> All
    {
        get
        {
            lock (_lock)
            {
                return _state.Containers;
            }
        }
    }

    public IReadOnlyList<ContainerInfo> Of(long projectId) => [.. All.Where(container => container.ProjectId == projectId)];

    public ContainerInfo? Find(string id) => All.FirstOrDefault(container => container.Id == id);

    public void Set(bool running, IReadOnlyList<ContainerInfo> containers)
    {
        lock (_lock)
        {
            _state = (running, [.. containers.OrderBy(container => container.Name, StringComparer.Ordinal)]);
        }
        Changed?.Invoke();
    }

    /// <summary>Replaces the containers of one project, in simulation.</summary>
    public void Simulate(long projectId, IReadOnlyList<ContainerInfo> containers) =>
        Set(true, [.. All.Where(container => container.ProjectId != projectId), .. containers]);

    /// <summary>How a project stands from its containers.</summary>
    public static ProjectState StateOf(bool wanted, bool busy, IReadOnlyList<ContainerInfo> containers)
    {
        ArgumentNullException.ThrowIfNull(containers);
        if (busy)
        {
            return ProjectState.Working;
        }
        var running = containers.Count(container => container.State == "running" && container.Health != "unhealthy");
        if (running == 0 && containers.All(container => container.State != "running"))
        {
            return wanted ? ProjectState.Failed : ProjectState.Stopped;
        }
        // A service that did its work and ended, such as a migration, is no fault.
        return containers.All(container => container is { State: "running", Health: not "unhealthy" } or { State: "exited", ExitCode: 0 })
            ? ProjectState.Running
            : ProjectState.Partial;
    }

    /// <summary>A container from the Engine's list and its details (<c>GET /containers/&lt;id&gt;/json</c>).</summary>
    public static ContainerInfo Parse(JsonElement item, JsonElement details)
    {
        string? Label(string name) =>
            item.TryGetProperty("Labels", out var labels) && labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty(name, out var value) ? value.GetString() : null;
        var state = details.GetProperty("State");
        var status = state.GetProperty("Status").GetString() ?? "";
        var ended = status is "exited" or "dead";
        return new ContainerInfo(
            item.GetProperty("Id").GetString()!,
            details.GetProperty("Name").GetString()!.TrimStart('/'),
            details.GetProperty("Config").GetProperty("Image").GetString() ?? "",
            long.TryParse(Label(ProjectRewriter.ProjectLabel), NumberStyles.None, CultureInfo.InvariantCulture, out var project) ? project : null,
            Label(ProjectRewriter.ServiceLabel) ?? Label("com.docker.compose.service"),
            Label("com.pithyx.app") ?? Label(Apps.Docker.DockerApiFilter.SpawnedLabel),
            status,
            status == "running" && state.TryGetProperty("Health", out var health) && health.ValueKind == JsonValueKind.Object && health.GetProperty("Status").GetString() is { } text and not "none" ? text : null,
            ended ? state.GetProperty("ExitCode").GetInt32() : null,
            details.TryGetProperty("RestartCount", out var restarts) ? restarts.GetInt32() : 0,
            Time(state, "StartedAt"),
            ended ? Time(state, "FinishedAt") : null,
            Ports(item),
            Time(details, "Created") ?? DateTimeOffset.UnixEpoch);
    }

    private static List<ContainerPort> Ports(JsonElement item)
    {
        if (!item.TryGetProperty("Ports", out var ports) || ports.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return [.. ports.EnumerateArray()
            .Select(port => new ContainerPort(
                port.GetProperty("PrivatePort").GetInt32(),
                port.GetProperty("Type").GetString() ?? "tcp",
                port.TryGetProperty("PublicPort", out var published) ? published.GetInt32() : null,
                port.TryGetProperty("IP", out var address) && address.GetString() is { Length: > 0 } ip and not ("0.0.0.0" or "::") ? ip : null))
            // Docker lists a port once for IPv4 and once for IPv6.
            .Distinct()
            .OrderBy(port => port.Port)
            .ThenBy(port => port.Protocol, StringComparer.Ordinal)
            .ThenBy(port => port.HostPort)];
    }

    // The Engine writes year 1 for "never".
    private static DateTimeOffset? Time(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value)
        && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) && time.Year > 1
            ? time.ToUniversalTime()
            : null;
}
