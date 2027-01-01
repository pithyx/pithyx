using Pithyx.Daemon.Apps.Manifest;

namespace Pithyx.Daemon.Containers;

/// <summary>How a project stands, from its containers and what the administrator wants.</summary>
public enum ProjectState
{
    /// <summary>Every container runs, or ended as planned.</summary>
    Running,

    /// <summary>Some containers run and others do not, or one is unhealthy.</summary>
    Partial,

    /// <summary>It should run and nothing does; <c>problem</c> says why when the box knows.</summary>
    Failed,

    Stopped,

    /// <summary>A start, stop, change or removal is running.</summary>
    Working,
}

/// <summary>Why a project does not run as wanted: an error code with its parameters.</summary>
public sealed record ProjectProblem(string Code, IReadOnlyDictionary<string, object?> Params);

/// <summary>A right a project's file asks for beyond the isolation.</summary>
/// <param name="Right"><c>host.network</c>, <c>device:/dev/dri</c>, <c>path:/srv</c> and the like.</param>
/// <param name="Tier">How much granting it asks for (D388).</param>
/// <param name="Services">The services of the file that ask for it.</param>
public sealed record ProjectRight(string Right, RiskTier Tier, IReadOnlyList<string> Services);

/// <summary>A right an administrator granted a project. One whose tier rose since, because the service now runs as the box's root, has to be granted again.</summary>
public sealed record GrantedRight(string Right, RiskTier Tier);

/// <summary>A folder of a shared folder that a project mounts.</summary>
/// <param name="Service">The service.</param>
/// <param name="ShareId">The shared folder.</param>
/// <param name="Share">Its name.</param>
/// <param name="Path">The folder in it, without a leading slash; empty for the whole shared folder.</param>
/// <param name="Target">Where the container sees it.</param>
/// <param name="ReadOnly">The container only reads.</param>
public sealed record ProjectShareMount(string Service, long ShareId, string Share, string Path, string Target, bool ReadOnly);

/// <summary>A published port of a container or service.</summary>
/// <param name="Port">The port in the container.</param>
/// <param name="Protocol">tcp or udp.</param>
/// <param name="HostPort">The port on the box; null when it is not published.</param>
/// <param name="HostIp">The box's address it listens on; null for every address.</param>
public sealed record ContainerPort(int Port, string Protocol, int? HostPort, string? HostIp);

/// <summary>A service of a project's file.</summary>
public sealed record ProjectServiceInfo(string Name, string Image, IReadOnlyList<ContainerPort> Ports);

/// <summary>What the box read from a Compose file, before anything is saved.</summary>
/// <param name="Services">Its services.</param>
/// <param name="Rights">What it asks for beyond the isolation.</param>
/// <param name="Shares">The shared folders it mounts.</param>
/// <param name="MissingVariables">Variables the file uses without a value or a default; Compose takes an empty text.</param>
public sealed record ProjectCheck(
    IReadOnlyList<ProjectServiceInfo> Services,
    IReadOnlyList<ProjectRight> Rights,
    IReadOnlyList<ProjectShareMount> Shares,
    IReadOnlyList<string> MissingVariables);

/// <param name="Name">The project's name: small letters, digits, <c>-</c> and <c>_</c>, at most 50.</param>
/// <param name="Compose">The Compose file.</param>
/// <param name="Environment">The <c>.env</c> file; empty or null for none.</param>
public sealed record ProjectCheckRequest(string Name, string Compose, string? Environment = null);

/// <param name="Name">The project's name; it stays.</param>
/// <param name="Compose">The Compose file.</param>
/// <param name="Environment">The <c>.env</c> file; empty or null for none.</param>
/// <param name="Rights">The rights the administrator accepted; every one the file asks for and the project does not hold yet must be among them.</param>
/// <param name="ConfirmCritical">The project's name, typed in by the administrator, for a critical right.</param>
/// <param name="BoxAccess">Whether its containers may reach the box's own services.</param>
/// <param name="Groups">The group a service runs with in its container, by service, where the box cannot tell it itself.</param>
/// <param name="Start">Whether it starts right away.</param>
/// <param name="Pool">The app pool, asked for only when the box has none yet.</param>
/// <param name="Password">The administrator's password for the step-up that rights with a high or critical tier need, unless the session holds one.</param>
/// <param name="TotpCode">The code of the second factor, when it is on.</param>
/// <param name="OutputMb">How many megabytes of output each container keeps (1 to 10240); null for the box's default. A service with a <c>logging</c> of its own keeps that.</param>
/// <param name="OutputToLogs">Whether the Log Center takes the output as well, as source <c>project/&lt;name&gt;</c>.</param>
public sealed record CreateProjectRequest(
    string Name,
    string Compose,
    string? Environment = null,
    IReadOnlyList<string>? Rights = null,
    string? ConfirmCritical = null,
    bool BoxAccess = false,
    IReadOnlyDictionary<string, int>? Groups = null,
    bool Start = true,
    string? Pool = null,
    string? Password = null,
    string? TotpCode = null,
    int? OutputMb = null,
    bool OutputToLogs = false);

/// <summary>The same as <see cref="CreateProjectRequest"/> for an existing project; a running one starts again with the change.</summary>
public sealed record UpdateProjectRequest(
    string Compose,
    string? Environment = null,
    IReadOnlyList<string>? Rights = null,
    string? ConfirmCritical = null,
    bool BoxAccess = false,
    IReadOnlyDictionary<string, int>? Groups = null,
    string? Password = null,
    string? TotpCode = null,
    int? OutputMb = null,
    bool OutputToLogs = false);

/// <summary>How a project is shown: with one of the desktop's symbols or with a picture of its own.</summary>
/// <param name="Symbol">The name of the symbol; the desktop shows its default for one it does not know.</param>
/// <param name="Url">Where the picture is.</param>
public sealed record ProjectIcon(string? Symbol, string? Url);

/// <param name="Symbol">The name of the symbol: small letters, digits and <c>-</c>, at most 40; null for the default.</param>
public sealed record ProjectSymbolRequest(string? Symbol);

/// <summary>A shared folder a project uses.</summary>
public sealed record ProjectShareInfo(long Id, string Name);

/// <param name="ShowSystem">Whether the app also shows the containers the box runs by itself, those of the store apps.</param>
/// <param name="OutputMb">How many megabytes of output a container keeps whose project says nothing about it (1 to 10240); a running project takes a change at its next start.</param>
public sealed record ContainerSettings(bool ShowSystem, int OutputMb = ProjectRegistry.DefaultOutputMb);

/// <summary>A project in the list.</summary>
/// <param name="Id">Its number, never given out again.</param>
/// <param name="Name">Its name.</param>
/// <param name="State">How it stands.</param>
/// <param name="Wanted">Whether it should run.</param>
/// <param name="Problem">Why it does not run as wanted, when the box knows.</param>
/// <param name="BoxAccess">Whether its containers may reach the box's own services.</param>
/// <param name="Rights">The granted rights.</param>
/// <param name="Icon">Its icon; null for the default.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When its file or settings changed last.</param>
/// <param name="OutputMb">How many megabytes of output each container keeps; null for the box's default.</param>
/// <param name="OutputToLogs">Whether the Log Center takes the output as well.</param>
public sealed record ProjectSummary(
    long Id,
    string Name,
    ProjectState State,
    bool Wanted,
    ProjectProblem? Problem,
    bool BoxAccess,
    IReadOnlyList<GrantedRight> Rights,
    ProjectIcon? Icon,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int? OutputMb,
    bool OutputToLogs);

/// <summary>A project with its files.</summary>
/// <param name="Project">The project.</param>
/// <param name="Compose">Its Compose file.</param>
/// <param name="Environment">Its <c>.env</c> file.</param>
/// <param name="Groups">The groups an administrator set for its services.</param>
/// <param name="Folder">The project's folder on the box, which relative paths of the file start from.</param>
/// <param name="Shares">The shared folders it used at its last save or start.</param>
public sealed record ProjectDetails(
    ProjectSummary Project, string Compose, string Environment, IReadOnlyDictionary<string, int> Groups, string Folder, IReadOnlyList<ProjectShareInfo> Shares);

/// <summary>A container on the box.</summary>
/// <param name="Id">The Engine's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Image">The image as the container names it.</param>
/// <param name="ProjectId">The project it belongs to.</param>
/// <param name="Service">The service of the project, or of the app's backend.</param>
/// <param name="AppId">The store app whose backend it is: a container of the system, which the box runs by itself.</param>
/// <param name="State"><c>running</c>, <c>exited</c>, <c>created</c>, <c>restarting</c>, <c>paused</c>, <c>removing</c> or <c>dead</c>.</param>
/// <param name="Health"><c>healthy</c>, <c>unhealthy</c> or <c>starting</c>; null without a health check.</param>
/// <param name="ExitCode">The exit code of a container that ended.</param>
/// <param name="RestartCount">How often Docker started it again after it ended.</param>
/// <param name="StartedAt">When it started last.</param>
/// <param name="FinishedAt">When it ended last.</param>
/// <param name="Ports">Its ports.</param>
/// <param name="CreatedAt">When it was created.</param>
public sealed record ContainerInfo(
    string Id,
    string Name,
    string Image,
    long? ProjectId,
    string? Service,
    string? AppId,
    string State,
    string? Health,
    int? ExitCode,
    int RestartCount,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<ContainerPort> Ports,
    DateTimeOffset CreatedAt);

/// <summary>Everything the topic <c>containers</c> shows.</summary>
/// <param name="EngineRunning">Whether Docker runs; it does only while an app or a project needs it.</param>
/// <param name="Pool">The app pool; null before the first app or project.</param>
/// <param name="Settings">The settings of the app.</param>
/// <param name="Projects">The projects by name.</param>
/// <param name="Containers">Every container by name.</param>
public sealed record ContainerOverview(bool EngineRunning, string? Pool, ContainerSettings Settings, IReadOnlyList<ProjectSummary> Projects, IReadOnlyList<ContainerInfo> Containers);

/// <summary>What happens with the data of a removed project.</summary>
public enum ProjectDataChoice
{
    /// <summary>Its files and volumes stay on the app pool; a new project with the name takes them over.</summary>
    Keep,

    /// <summary>Its dataset goes with its snapshots. Shared folders are never touched.</summary>
    Delete,
}

/// <summary>What a running container uses.</summary>
/// <param name="Id">The Engine's id.</param>
/// <param name="CpuPercent">Its share of all cores of the box since the sample before; null in its first sample.</param>
/// <param name="MemoryBytes">Its memory without the file cache the box can take back at any time.</param>
/// <param name="ReceivedBytes">What it received since its start; null for a container on the box's own network.</param>
/// <param name="SentBytes">What it sent since its start; null for a container on the box's own network.</param>
public sealed record ContainerUsage(string Id, double? CpuPercent, long MemoryBytes, long? ReceivedBytes, long? SentBytes);

/// <summary>One sample of the topic <c>containers/usage</c>.</summary>
/// <param name="At">When it was taken; null before the first one.</param>
/// <param name="Containers">The running containers.</param>
public sealed record ContainerUsageSample(DateTimeOffset? At, IReadOnlyList<ContainerUsage> Containers);
