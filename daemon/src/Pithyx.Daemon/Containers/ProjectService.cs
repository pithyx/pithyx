using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Apps.Manifest;
using Pithyx.Daemon.Audit;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Jobs;

namespace Pithyx.Daemon.Containers;

/// <summary>
/// What administrators do with projects and containers (#522, D447). The checks that need an answer at once (the file, its
/// rights and the consent they ask for) run with the request, everything else as a job. A job holds its project from its
/// start to its end, so a job cancelled while it waited leaves nothing behind.
/// </summary>
public sealed partial class ProjectService(
    ProjectRegistry projects,
    ProjectRuntime runtime,
    ProjectStorage storage,
    ProjectSupervisor supervisor,
    ContainerOverviews overviews,
    ContainerStates states,
    ContainerWatcher watcher,
    AppRegistry apps,
    DockerHost host,
    JobService jobs,
    StepUps stepUps,
    AuditLog audit,
    SqliteConnectionFactory connections,
    TimeProvider time,
    ILogger<ProjectService> logger)
{
    /// <summary>The highest group a container can have inside its user namespace.</summary>
    public const int MaxGroup = 65535;

    // A download of large images must not keep other jobs waiting.
    private static readonly JobOptions _ownSlot = new(OwnSlot: true);

    // Stands in for the app pool in the paths of a check before the box has one.
    private const string NoPool = "pool";

    /// <summary>Reads a file that is not saved yet and says what it asks for.</summary>
    public async Task<ProjectCheck> CheckAsync(ProjectCheckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireName(request.Name);
        var reading = await ReadAsync(apps.Pool ?? NoPool, request.Name, request.Compose, request.Environment, cancellationToken);
        return new ProjectCheck(ProjectFile.Summaries(reading.Compose.Config), reading.Rights, ProjectFile.ShareMounts(reading.Binds), reading.Compose.MissingVariables);
    }

    /// <summary>A project with its files, read from the app pool.</summary>
    public async Task<ProjectDetails> DetailsAsync(long id, CancellationToken cancellationToken)
    {
        var project = Require(id);
        var pool = RequirePool();
        var root = storage.RootOf(pool, project.Name) ?? throw new PithyxException(ErrorCodes.ContainersProjectFilesMissing);
        var (compose, environment) = await ProjectRuntime.ReadFilesAsync(root, cancellationToken);
        await using var connection = await connections.OpenAsync(cancellationToken);
        var shares = await connection.QueryAsync<ProjectShareInfo>(new CommandDefinition(
            "SELECT id AS Id, name AS Name FROM shares WHERE id IN @ids ORDER BY name", new { ids = project.Shares }, cancellationToken: cancellationToken));
        return new ProjectDetails(overviews.Summary(project), compose, environment, project.Groups, ProjectRuntime.FilesOf(root), [.. shares]);
    }

    /// <summary>Creates a project as a job, whose result names its id; one whose start fails stays with the reason.</summary>
    public async Task<Job> CreateAsync(ClaimsPrincipal caller, CreateProjectRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireName(request.Name);
        ProjectRegistry.RequireOutput(request.OutputMb);
        var pool = AppStorage.ChoosePool(apps.Pool, InUse, request.Pool);
        storage.RequirePool(pool);
        if (projects.Projects.Values.Any(project => project.Name == request.Name))
        {
            throw NameTaken(request.Name);
        }
        var reading = await ReadAsync(pool, request.Name, request.Compose, request.Environment, cancellationToken);
        var added = RequireConsent(caller, request.Name, reading.Rights, [], request.Rights, request.ConfirmCritical);
        var groups = Groups(request.Groups, reading);
        return await jobs.StartAsync(CurrentUser.Id(caller), "containers.project.create", new { name = request.Name }, async context =>
        {
            var id = await InsertAsync(pool, request, reading, groups, context.Cancellation);
            if (!projects.TryBegin(id))
            {
                throw new InvalidOperationException($"The new project {id} is busy.");
            }
            try
            {
                try
                {
                    await apps.ReloadAsync(CancellationToken.None);
                    await projects.ReloadAsync(CancellationToken.None);
                    var root = await storage.EnsureAsync(pool, request.Name, context.Cancellation);
                    await runtime.WriteFilesAsync(root, request.Compose, request.Environment ?? "", context.Cancellation);
                }
                catch
                {
                    await DeleteRowAsync(id);
                    throw;
                }
                context.SetResult(new { id });
                LogCreated(request.Name);
                await audit.RecordAsync(caller, AuditLog.ProjectCreated, request.Name, null, CancellationToken.None);
                await RecordRightsAsync(caller, request.Name, added);
                if (request.Start)
                {
                    await SetWantedAsync(id, true);
                    await supervisor.RunAsync(id, context.Report, context.Cancellation);
                }
            }
            finally
            {
                projects.End(id);
            }
        }, cancellationToken, _ownSlot);
    }

    /// <summary>Changes a project's files and settings as a job; one that should run starts again with them.</summary>
    public async Task<Job> UpdateAsync(ClaimsPrincipal caller, long id, UpdateProjectRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ProjectRegistry.RequireOutput(request.OutputMb);
        var project = RequireIdle(id);
        var pool = RequirePool();
        var reading = await ReadAsync(pool, project.Name, request.Compose, request.Environment, cancellationToken);
        var added = RequireConsent(caller, project.Name, reading.Rights, project.Rights, request.Rights, request.ConfirmCritical);
        var groups = Groups(request.Groups, reading);
        return await StartAsync(caller, project, "containers.project.update", async context =>
        {
            var root = await storage.EnsureAsync(pool, project.Name, context.Cancellation);
            await runtime.WriteFilesAsync(root, request.Compose, request.Environment ?? "", context.Cancellation);
            await using (var connection = await connections.OpenAsync(CancellationToken.None))
            {
                await connection.ExecuteAsync(
                    "UPDATE container_projects SET rights = @rights, groups = @groups, shares = @shares, box_access = @boxAccess, output_mb = @outputMb, output_to_logs = @outputToLogs, updated_at = @now WHERE id = @id",
                    new { id, rights = Json(reading.Rights), groups = JsonSerializer.Serialize(groups), shares = Shares(reading), boxAccess = request.BoxAccess ? 1 : 0, outputMb = request.OutputMb, outputToLogs = request.OutputToLogs ? 1 : 0, now = Now() });
            }
            await projects.ReloadAsync(CancellationToken.None);
            LogChanged(project.Name);
            await audit.RecordAsync(caller, AuditLog.ProjectChanged, project.Name, new Dictionary<string, string> { ["boxAccess"] = request.BoxAccess ? "true" : "false" }, CancellationToken.None);
            await RecordRightsAsync(caller, project.Name, added);
            if (projects.Find(id)?.Wanted == true)
            {
                await supervisor.RunAsync(id, context.Report, context.Cancellation);
            }
        }, cancellationToken);
    }

    /// <summary>Starts a project, which also applies what changed in its folder.</summary>
    public async Task<Job> StartProjectAsync(ClaimsPrincipal caller, long id, CancellationToken cancellationToken)
    {
        var project = RequireIdle(id);
        RequirePool();
        return await StartAsync(caller, project, "containers.project.start", async context =>
        {
            await SetWantedAsync(id, true);
            await audit.RecordAsync(caller, AuditLog.ProjectStarted, project.Name, null, CancellationToken.None);
            await supervisor.RunAsync(id, context.Report, context.Cancellation);
        }, cancellationToken);
    }

    /// <summary>Stops a project until somebody starts it again, also across a restart of the box.</summary>
    public async Task<Job> StopProjectAsync(ClaimsPrincipal caller, long id, CancellationToken cancellationToken) =>
        await StartAsync(caller, RequireIdle(id), "containers.project.stop", async context =>
        {
            await SetWantedAsync(id, false);
            await audit.RecordAsync(caller, AuditLog.ProjectStopped, Require(id).Name, null, CancellationToken.None);
            await supervisor.HaltAsync(id, null, context.Cancellation);
        }, cancellationToken);

    /// <summary>Stops a project and starts it again.</summary>
    public async Task<Job> RestartProjectAsync(ClaimsPrincipal caller, long id, CancellationToken cancellationToken)
    {
        var project = RequireIdle(id);
        RequirePool();
        return await StartAsync(caller, project, "containers.project.restart", async context =>
        {
            await SetWantedAsync(id, true);
            await audit.RecordAsync(caller, AuditLog.ProjectRestarted, project.Name, null, CancellationToken.None);
            await supervisor.HaltAsync(id, null, context.Cancellation);
            await supervisor.RunAsync(id, context.Report, context.Cancellation);
        }, cancellationToken);
    }

    /// <summary>
    /// Removes a project with its containers and networks; its folder and volumes stay on the app pool or go with every
    /// snapshot. Keeping them also works while the app pool is away.
    /// </summary>
    public async Task<Job> RemoveAsync(ClaimsPrincipal caller, long id, ProjectDataChoice data, CancellationToken cancellationToken)
    {
        var project = RequireIdle(id);
        var pool = data == ProjectDataChoice.Delete ? RequirePool() : apps.Pool;
        return await StartAsync(caller, project, "containers.project.remove", async context =>
        {
            await runtime.RemoveAsync(pool, project, context.Cancellation);
            await DeleteRowAsync(id);
            supervisor.Forget(id);
            LogRemoved(project.Name, data);
            await audit.RecordAsync(caller, AuditLog.ProjectRemoved, project.Name, new Dictionary<string, string> { ["data"] = data == ProjectDataChoice.Delete ? "delete" : "keep" }, CancellationToken.None);
            if (data == ProjectDataChoice.Delete)
            {
                await storage.DestroyAsync(pool!, project.Name, CancellationToken.None);
            }
            await watcher.RefreshAsync(CancellationToken.None);
            if (projects.Projects.Count == 0 && !apps.Apps.Values.Any(app => BackendApp.Of(app).HasBackend))
            {
                await host.StopAsync(CancellationToken.None);
                await watcher.RefreshAsync(CancellationToken.None);
            }
        }, cancellationToken);
    }

    /// <summary>Starts, stops or restarts one container as a job; a project keeps whether it should run.</summary>
    public async Task<Job> ControlAsync(ClaimsPrincipal caller, string containerId, string action, CancellationToken cancellationToken)
    {
        var container = states.Find(containerId) ?? throw ContainerNotFound(containerId);
        var project = container.ProjectId is { } projectId ? RequireIdle(projectId) : null;
        return await jobs.StartAsync(CurrentUser.Id(caller), "containers.container." + action, new { name = container.Name, project = project?.Name }, async context =>
        {
            if (project is not null)
            {
                Begin(project);
            }
            try
            {
                var current = states.Find(containerId) ?? throw ContainerNotFound(containerId);
                await runtime.ControlAsync(apps.Pool, project, current, action, context.Cancellation);
                await audit.RecordAsync(caller, AuditLog.ContainerPrefix + action, container.Name, null, CancellationToken.None);
            }
            finally
            {
                await watcher.RefreshAsync(CancellationToken.None);
                if (project is not null)
                {
                    projects.End(project.Id);
                }
            }
        }, cancellationToken, _ownSlot);
    }

    /// <summary>Whether something lives on the app pool, which fixes it.</summary>
    private bool InUse => apps.Apps.Count > 0 || projects.Projects.Count > 0;

    private async Task<Job> StartAsync(ClaimsPrincipal caller, ContainerProject project, string kind, Func<JobContext, Task> work, CancellationToken cancellationToken) =>
        await jobs.StartAsync(CurrentUser.Id(caller), kind, new { id = project.Id, name = project.Name }, async context =>
        {
            Begin(project);
            try
            {
                await work(context);
            }
            finally
            {
                projects.End(project.Id);
            }
        }, cancellationToken, _ownSlot);

    private void Begin(ContainerProject project)
    {
        Require(project.Id);
        if (!projects.TryBegin(project.Id))
        {
            throw ProjectSupervisor.Busy(project.Name);
        }
    }

    private async Task<ProjectReading> ReadAsync(string pool, string name, string compose, string? environment, CancellationToken cancellationToken) =>
        await runtime.ReadAsync(name, compose, environment ?? "", ProjectRuntime.FilesOf(storage.FolderOf(pool, name)), cancellationToken);

    /// <summary>
    /// The consent for the rights a file asks for and the project does not hold (D388): each has to be accepted by name,
    /// those of the tiers high and critical need a step-up of the caller's session, and a critical one the project's name
    /// in <paramref name="confirmCritical"/>. Returns the new rights.
    /// </summary>
    private IReadOnlyList<ProjectRight> RequireConsent(
        ClaimsPrincipal caller, string name, IReadOnlyList<ProjectRight> asked, IReadOnlyList<GrantedRight> held, IReadOnlyList<string>? accepted, string? confirmCritical)
    {
        var added = ProjectFile.Missing(asked, held);
        if (added.Where(right => accepted?.Contains(right.Right, StringComparer.Ordinal) != true).ToList() is { Count: > 0 } missing)
        {
            throw ProjectRuntime.RightsRequired(missing);
        }
        if (added.Any(right => right.Tier != RiskTier.Elevated) && !stepUps.Holds(caller))
        {
            throw new PithyxException(ErrorCodes.AuthStepUpRequired);
        }
        if (added.FirstOrDefault(right => right.Tier == RiskTier.Critical) is { } critical && confirmCritical != name)
        {
            throw new PithyxException(ErrorCodes.ContainersProjectConfirmationRequired, new Dictionary<string, object?> { ["right"] = critical.Right });
        }
        return added;
    }

    private async Task RecordRightsAsync(ClaimsPrincipal caller, string name, IReadOnlyList<ProjectRight> added)
    {
        foreach (var right in added)
        {
            await audit.RecordAsync(caller, AuditLog.ProjectRightGranted, name, new Dictionary<string, string> { ["right"] = right.Right }, CancellationToken.None);
        }
    }

    private async Task<long> InsertAsync(string pool, CreateProjectRequest request, ProjectReading reading, IReadOnlyDictionary<string, int> groups, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await AppStorage.FixPoolAsync(connection, transaction, pool);
        try
        {
            var id = await connection.ExecuteScalarAsync<long>(
                """
                INSERT INTO container_projects (name, wanted, box_access, rights, groups, shares, output_mb, output_to_logs, created_at, updated_at)
                VALUES (@name, 0, @boxAccess, @rights, @groups, @shares, @outputMb, @outputToLogs, @now, @now) RETURNING id
                """,
                new { name = request.Name, boxAccess = request.BoxAccess ? 1 : 0, rights = Json(reading.Rights), groups = JsonSerializer.Serialize(groups), shares = Shares(reading), outputMb = request.OutputMb, outputToLogs = request.OutputToLogs ? 1 : 0, now = Now() },
                transaction);
            await transaction.CommitAsync(cancellationToken);
            return id;
        }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == SQLitePCL.raw.SQLITE_CONSTRAINT_UNIQUE)
        {
            throw NameTaken(request.Name);
        }
    }

    private async Task DeleteRowAsync(long id)
    {
        await using (var connection = await connections.OpenAsync(CancellationToken.None))
        {
            await connection.ExecuteAsync("DELETE FROM container_projects WHERE id = @id", new { id });
        }
        await projects.ReloadAsync(CancellationToken.None);
    }

    private async Task SetWantedAsync(long id, bool wanted)
    {
        await using (var connection = await connections.OpenAsync(CancellationToken.None))
        {
            await connection.ExecuteAsync("UPDATE container_projects SET wanted = @wanted WHERE id = @id", new { id, wanted = wanted ? 1 : 0 });
        }
        await projects.ReloadAsync(CancellationToken.None);
    }

    private ContainerProject Require(long id) => projects.Find(id) ?? throw ProjectSupervisor.NotFound(id);

    private ContainerProject RequireIdle(long id)
    {
        var project = Require(id);
        return projects.IsBusy(id) ? throw ProjectSupervisor.Busy(project.Name) : project;
    }

    private string RequirePool()
    {
        var pool = apps.Pool ?? throw new PithyxException(ErrorCodes.AppPoolRequired);
        storage.RequirePool(pool);
        return pool;
    }

    private static void RequireName(string name)
    {
        if (!ProjectStorage.IsName(name))
        {
            throw new PithyxException(ErrorCodes.ContainersProjectNameInvalid, new Dictionary<string, object?> { ["name"] = Shorten(name) });
        }
    }

    private static Dictionary<string, int> Groups(IReadOnlyDictionary<string, int>? groups, ProjectReading reading)
    {
        if (groups?.Values.Any(group => group is < 0 or > MaxGroup) == true)
        {
            throw new PithyxException(ErrorCodes.RequestBodyInvalid);
        }
        var services = ProjectFile.Services(reading.Compose.Config).Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);
        return (groups ?? new Dictionary<string, int>()).Where(entry => services.Contains(entry.Key)).ToDictionary(StringComparer.Ordinal);
    }

    private static string Json(IReadOnlyList<ProjectRight> rights) =>
        JsonSerializer.Serialize(rights.Select(right => new GrantedRight(right.Right, right.Tier)), ProjectRegistry.StoredJson);

    private static string Shares(ProjectReading reading) =>
        JsonSerializer.Serialize(reading.Binds.Where(bind => bind.Share is not null).Select(bind => bind.Share!.Id).Distinct().Order());

    private string Now() => SessionService.Format(time.GetUtcNow());

    private static PithyxException NameTaken(string name) => new(ErrorCodes.ContainersProjectNameTaken, new Dictionary<string, object?> { ["name"] = name });

    private static PithyxException ContainerNotFound(string id) => new(ErrorCodes.ContainersContainerNotFound, new Dictionary<string, object?> { ["id"] = Shorten(id) });

    private static string Shorten(string value) => value.Length > 100 ? value[..100] : value;

    [LoggerMessage(Level = LogLevel.Information, Message = "Created the project {Project}")]
    private partial void LogCreated(string project);

    [LoggerMessage(Level = LogLevel.Information, Message = "Changed the project {Project}")]
    private partial void LogChanged(string project);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed the project {Project}, data: {Data}")]
    private partial void LogRemoved(string project, ProjectDataChoice data);
}
