using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Realtime;

namespace Pithyx.Daemon.Containers;

/// <summary>Puts together what the topic <c>containers</c> shows, from memory only.</summary>
public sealed class ContainerOverviews(ContainerStates states, ProjectRegistry projects, AppRegistry apps)
{
    public const string Topic = "containers";

    /// <summary>The topic, for administrators; a starting project changes many containers, so at most two events a second.</summary>
    public TopicDefinition Definition() => new(
        Topic,
        typeof(ContainerOverview),
        typeof(ContainerOverview),
        (_, _) => ValueTask.FromResult<object>(Current()),
        (user, _) => user.IsInRole(SessionAuthenticationHandler.AdminRole),
        MinInterval: TimeSpan.FromMilliseconds(500));

    public ContainerOverview Current() => new(
        states.EngineRunning,
        apps.Pool,
        new ContainerSettings(projects.ShowSystem, projects.OutputMb),
        [.. projects.Projects.Values.OrderBy(project => project.Name, StringComparer.Ordinal).Select(Summary)],
        states.All);

    public ProjectSummary Summary(ContainerProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return new ProjectSummary(
            project.Id,
            project.Name,
            ContainerStates.StateOf(project.Wanted, projects.IsBusy(project.Id), states.Of(project.Id)),
            project.Wanted,
            projects.FailureOf(project.Id),
            project.BoxAccess,
            project.Rights,
            IconOf(project),
            project.CreatedAt,
            project.UpdatedAt,
            project.OutputMb,
            project.OutputToLogs);
    }

    private static ProjectIcon? IconOf(ContainerProject project) =>
        project.IconVersion is { } version ? new ProjectIcon(null, $"/api/containers/projects/{project.Id}/icon?v={version}")
        : project.IconSymbol is { } symbol ? new ProjectIcon(symbol, null)
        : null;
}

/// <summary>Publishes <c>containers</c> when a container, a project or the app pool changes.</summary>
public sealed class ContainerChangePublisher(TopicHub hub, ContainerOverviews overviews, ContainerStates states, ProjectRegistry projects, AppRegistry apps) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        states.Changed += Publish;
        projects.Changed += Publish;
        apps.Changed += Publish;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        states.Changed -= Publish;
        projects.Changed -= Publish;
        apps.Changed -= Publish;
        return Task.CompletedTask;
    }

    private void Publish() => hub.Publish(ContainerOverviews.Topic, overviews.Current());
}
