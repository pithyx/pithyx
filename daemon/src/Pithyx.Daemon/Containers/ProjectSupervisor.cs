using System.Text.Json;
using Dapper;
using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files;
using Pithyx.Daemon.Storage;

namespace Pithyx.Daemon.Containers;

/// <summary>
/// Keeps the projects that should run running (#522, D447). It decides whenever the projects or the pools change, or a
/// retry is due; nothing polls.
/// <list type="bullet">
/// <item>After a restart of the box it starts Docker and every wanted project; after a restart of only the daemon it
/// takes over those that run already.</item>
/// <item>A project whose shared folder goes (its pool is locked, exported or missing) is stopped and starts again when the
/// folder is back. When the app pool goes, Docker stops, its data gone.</item>
/// <item>A start that failed for a reason that may pass, such as a registry out of reach, is tried again after 1, 5 and
/// 15 minutes. Containers that end later are up to the <c>restart</c> of their service, which Docker follows.</item>
/// </list>
/// Whoever calls <see cref="RunAsync"/> or <see cref="HaltAsync"/> holds the project with <see cref="ProjectRegistry.TryBegin"/>.
/// </summary>
public sealed partial class ProjectSupervisor(
    DockerOptions options,
    DockerHost host,
    DockerEngine engine,
    ProjectRuntime runtime,
    ProjectStorage storage,
    ProjectRegistry projects,
    AppRegistry apps,
    ContainerStates states,
    ContainerWatcher watcher,
    PoolInventory pools,
    SqliteConnectionFactory connections,
    TimeProvider time,
    ILogger<ProjectSupervisor> logger) : BackgroundService
{
    /// <summary>The pauses after a failed start; after the last one the box leaves it to the administrator.</summary>
    public static readonly IReadOnlyList<TimeSpan> Retries = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    private static readonly TimeSpan _dockerRetry = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<long, Standing> _standings = [];
    private readonly Dictionary<long, int> _held = [];
    private readonly SemaphoreSlim _evaluate = new(0, 1);
    // After a restart of the box every project starts; two at a time keep a small one usable.
    private readonly SemaphoreSlim _starts = new(2, 2);
    private ITimer? _timer;
    private bool _ensured;

    /// <summary>What the supervisor remembers about one project.</summary>
    /// <param name="Up">Its last start went through and nothing stopped it since.</param>
    /// <param name="Failures">How many starts failed in a row.</param>
    /// <param name="RetryAt">When the next start is due; null for now.</param>
    private sealed record Standing(bool Up, int Failures, DateTimeOffset? RetryAt)
    {
        public static Standing Fresh { get; } = new(false, 0, null);

        public bool GaveUp => Failures > Retries.Count;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        host.Preparing = PrepareAsync;
        pools.Changed += Signal;
        projects.Changed += Signal;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        pools.Changed -= Signal;
        projects.Changed -= Signal;
        return base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        lock (_lock)
        {
            _timer?.Dispose();
        }
        _evaluate.Dispose();
        _starts.Dispose();
        base.Dispose();
    }

    /// <summary>Starts a project, or applies its changed files and settings, and remembers how it went.</summary>
    public async Task RunAsync(long id, Action<Jobs.JobProgress>? progress, CancellationToken cancellationToken)
    {
        var project = projects.Find(id) ?? throw NotFound(id);
        if (IsHeld(id))
        {
            throw Busy(project.Name);
        }
        try
        {
            var shares = await runtime.StartAsync(apps.Pool ?? throw new PithyxException(ErrorCodes.AppPoolRequired), project, progress, cancellationToken);
            Remember(id, new Standing(true, 0, null));
            if (!shares.SequenceEqual(project.Shares))
            {
                await using (var connection = await connections.OpenAsync(CancellationToken.None))
                {
                    await connection.ExecuteAsync("UPDATE container_projects SET shares = @shares WHERE id = @id", new { id, shares = JsonSerializer.Serialize(shares) });
                }
                await projects.ReloadAsync(CancellationToken.None);
            }
            projects.SetFailure(id, null);
        }
        catch (OperationCanceledException)
        {
            // Somebody cancelled the start, so the box does not try again by itself.
            Remember(id, new Standing(false, Retries.Count + 1, null));
            throw;
        }
        catch (Exception exception)
        {
            var failures = MayPass(exception) ? StandingOf(id).Failures + 1 : Retries.Count + 1;
            Remember(id, new Standing(false, failures, failures <= Retries.Count ? time.GetUtcNow() + Retries[failures - 1] : null));
            projects.SetFailure(id, ProblemOf(exception));
            throw;
        }
        finally
        {
            await RefreshQuietlyAsync();
        }
    }

    /// <summary>Stops a project's containers; <paramref name="problem"/> says why when nobody asked for it.</summary>
    public async Task HaltAsync(long id, ProjectProblem? problem, CancellationToken cancellationToken)
    {
        var project = projects.Find(id) ?? throw NotFound(id);
        try
        {
            await runtime.StopAsync(apps.Pool, project, cancellationToken);
            Remember(id, Standing.Fresh);
            projects.SetFailure(id, problem);
        }
        finally
        {
            await RefreshQuietlyAsync();
        }
    }

    /// <summary>Forgets a removed project.</summary>
    public void Forget(long id)
    {
        lock (_lock)
        {
            _standings.Remove(id);
        }
        projects.SetFailure(id, null);
    }

    public bool IsHeld(long id)
    {
        lock (_lock)
        {
            return _held.ContainsKey(id);
        }
    }

    /// <summary>
    /// Stops the projects that mount a shared folder at or below <paramref name="paths"/>, which a storage plan is about to
    /// destroy, rename or export, or with one of them inside, or that live there themselves, and keeps them stopped until
    /// the result is disposed.
    /// </summary>
    public async Task<IAsyncDisposable> HoldBelowAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var shares = (await runtime.SharesAsync(cancellationToken)).Where(share => paths.Any(path => FsPath.IsSameOrInside(share.Path, path) || FsPath.IsSameOrInside(path, share.Path))).Select(share => share.Id).ToHashSet();
        var affected = projects.Projects.Values
            .Where(project => project.Shares.Any(shares.Contains) || apps.Pool is { } pool && paths.Any(path => FsPath.IsSameOrInside(storage.FolderOf(pool, project.Name), path)))
            .ToList();
        lock (_lock)
        {
            foreach (var project in affected)
            {
                _held[project.Id] = _held.GetValueOrDefault(project.Id) + 1;
            }
        }
        var hold = new Hold(this, [.. affected.Select(project => project.Id)]);
        try
        {
            foreach (var project in affected.Where(project => StandingOf(project.Id).Up || states.Of(project.Id).Any(container => container.State == "running")))
            {
                if (!projects.TryBegin(project.Id))
                {
                    throw Busy(project.Name);
                }
                try
                {
                    LogHeld(project.Name);
                    await HaltAsync(project.Id, null, cancellationToken);
                }
                finally
                {
                    projects.End(project.Id);
                }
            }
        }
        catch
        {
            await hold.DisposeAsync();
            throw;
        }
        return hold;
    }

    public static PithyxException NotFound(long id) => new(ErrorCodes.ContainersProjectNotFound, new Dictionary<string, object?> { ["id"] = id });

    public static PithyxException Busy(string name) => new(ErrorCodes.ContainersProjectBusy, new Dictionary<string, object?> { ["name"] = name });

    /// <summary>Whether a start that failed this way may go through later without anybody changing the project.</summary>
    public static bool MayPass(Exception exception) =>
        exception is not PithyxException { Code: not (ErrorCodes.ContainersImagePullFailed or ErrorCodes.ContainersProjectCommandFailed or ErrorCodes.ContainersPortTaken or ErrorCodes.AppDockerUnavailable) };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WhenPoolsReadAsync(stoppingToken);
            await AdoptAsync(stoppingToken);
            while (true)
            {
                try
                {
                    await EvaluateAsync(stoppingToken);
                }
#pragma warning disable CA1031 // The projects must go on whatever one round met.
                catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    LogRoundFailed(exception);
                    SetTimer(time.GetUtcNow() + _dockerRetry);
                }
                await _evaluate.WaitAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down; the containers keep running and are taken over at the next start.
        }
    }

    /// <summary>After a restart of only the daemon: projects it had started, whose containers Docker still has, run on as they are.</summary>
    private async Task AdoptAsync(CancellationToken stoppingToken)
    {
        if (!options.Apply || !await engine.PingAsync(stoppingToken))
        {
            return;
        }
        await watcher.RefreshAsync(stoppingToken);
        foreach (var project in projects.Projects.Values.Where(project => project.Wanted && runtime.WasStarted(project.Id) && states.Of(project.Id).Count > 0))
        {
            Remember(project.Id, new Standing(true, 0, null));
            LogAdopted(project.Name);
        }
    }

    private async Task EvaluateAsync(CancellationToken stoppingToken)
    {
        var all = projects.Projects.Values.ToList();
        if (all.Count == 0 || apps.Pool is not { } pool)
        {
            SetTimer(null);
            return;
        }
        if (storage.Unavailable(pool) is { } reason)
        {
            await PoolGoneAsync(all, pool, reason, stoppingToken);
            return;
        }
        if (options.Apply && (!_ensured || !await engine.PingAsync(stoppingToken)))
        {
            await host.EnsureRunningAsync(pool, stoppingToken);
            _ensured = true;
            await RemoveOrphansAsync(stoppingToken);
        }
        DateTimeOffset? next = null;
        var now = time.GetUtcNow();
        foreach (var project in all.Where(project => project.Wanted && !projects.IsBusy(project.Id) && !IsHeld(project.Id)))
        {
            var standing = StandingOf(project.Id);
            if (await runtime.ShareProblemAsync(project.Shares, stoppingToken) is { } problem)
            {
                if (standing.Up && projects.TryBegin(project.Id))
                {
                    LogShareGone(project.Name);
                    _ = InBackgroundAsync(project, () => HaltAsync(project.Id, problem, stoppingToken), cancellationToken: stoppingToken);
                    continue;
                }
                Remember(project.Id, Standing.Fresh);
                projects.SetFailure(project.Id, problem);
                continue;
            }
            if (projects.FailureOf(project.Id) is { Code: ErrorCodes.ContainersProjectShareUnavailable or ErrorCodes.AppPoolUnavailable })
            {
                // What was missing is back.
                standing = Standing.Fresh;
            }
            if (standing.Up || standing.GaveUp)
            {
                continue;
            }
            if (standing.RetryAt is { } retry && retry > now)
            {
                next = next is { } earlier && earlier < retry ? earlier : retry;
                continue;
            }
            if (projects.TryBegin(project.Id))
            {
                _ = InBackgroundAsync(project, () => RunAsync(project.Id, null, stoppingToken), _starts, stoppingToken);
            }
        }
        SetTimer(next);
    }

    /// <summary>The app pool is gone: Docker stops before its data disappears for good, and the shared folders are let go.</summary>
    private async Task PoolGoneAsync(List<ContainerProject> all, string pool, string reason, CancellationToken stoppingToken)
    {
        _ensured = false;
        SetTimer(null);
        if (options.Apply && await engine.PingAsync(stoppingToken))
        {
            LogPoolGone(pool);
            await host.StopAsync(stoppingToken);
        }
        foreach (var project in all.Where(project => !projects.IsBusy(project.Id)))
        {
            if (StandingOf(project.Id).Up)
            {
                // Docker is off, so this only lets go of the shared folders.
                await runtime.StopAsync(null, project, stoppingToken);
            }
            Remember(project.Id, Standing.Fresh);
            projects.SetFailure(
                project.Id,
                project.Wanted ? new ProjectProblem(ErrorCodes.AppPoolUnavailable, new Dictionary<string, object?> { ["pool"] = pool, ["reason"] = reason }) : null);
        }
        await RefreshQuietlyAsync();
    }

    /// <summary>Containers of a project that was removed while its pool was away: Docker brings them back with the pool.</summary>
    private async Task RemoveOrphansAsync(CancellationToken stoppingToken)
    {
        await watcher.RefreshAsync(stoppingToken);
        foreach (var container in states.All.Where(container => container.ProjectId is { } id && projects.Find(id) is null))
        {
            LogOrphan(container.Name);
            await engine.RemoveContainerAsync(container.Id, stoppingToken);
        }
    }

    /// <summary>Runs before Docker starts: what its containers mount is there then.</summary>
    private async Task PrepareAsync(CancellationToken cancellationToken)
    {
        if (apps.Pool is not { } pool)
        {
            return;
        }
        foreach (var project in projects.Projects.Values.Where(project => project.Wanted && !IsHeld(project.Id)))
        {
            await runtime.PrepareAsync(pool, project, cancellationToken);
        }
    }

    private async Task InBackgroundAsync(ContainerProject project, Func<Task> work, SemaphoreSlim? slots = null, CancellationToken cancellationToken = default)
    {
        try
        {
            if (slots is not null)
            {
                await slots.WaitAsync(cancellationToken);
            }
            try
            {
                await work();
            }
            finally
            {
                slots?.Release();
            }
        }
#pragma warning disable CA1031 // The project shows why; the others and the daemon go on.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            if (exception is not OperationCanceledException)
            {
                LogFailed(exception, project.Name);
            }
        }
        finally
        {
            projects.End(project.Id);
        }
    }

    private static ProjectProblem ProblemOf(Exception exception) => exception is PithyxException known
        ? new ProjectProblem(known.Code, known.Parameters)
        : new ProjectProblem(ErrorCodes.SystemInternalUnexpected, new Dictionary<string, object?>());

    private async Task RefreshQuietlyAsync()
    {
        try
        {
            await watcher.RefreshAsync(CancellationToken.None);
        }
#pragma warning disable CA1031 // The next event reads the containers again.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogRefreshFailed(exception);
        }
    }

    private async Task WhenPoolsReadAsync(CancellationToken stoppingToken)
    {
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged()
        {
            if (pools.Available)
            {
                read.TrySetResult();
            }
        }
        pools.Changed += OnChanged;
        try
        {
            OnChanged();
            await read.Task.WaitAsync(stoppingToken);
        }
        finally
        {
            pools.Changed -= OnChanged;
        }
    }

    private Standing StandingOf(long id)
    {
        lock (_lock)
        {
            return _standings.GetValueOrDefault(id, Standing.Fresh);
        }
    }

    private void Remember(long id, Standing standing)
    {
        lock (_lock)
        {
            _standings[id] = standing;
        }
    }

    private void SetTimer(DateTimeOffset? at)
    {
        lock (_lock)
        {
            _timer?.Dispose();
            var now = time.GetUtcNow();
            _timer = at is { } due ? time.CreateTimer(_ => Signal(), null, due > now ? due - now : TimeSpan.Zero, Timeout.InfiniteTimeSpan) : null;
        }
    }

    private void Signal()
    {
        try
        {
            _evaluate.Release();
        }
        catch (Exception exception) when (exception is SemaphoreFullException or ObjectDisposedException)
        {
            // A signal is pending already, or the daemon stops.
        }
    }

    private sealed class Hold(ProjectSupervisor supervisor, IReadOnlyList<long> ids) : IAsyncDisposable
    {
        private bool _ended;

        public ValueTask DisposeAsync()
        {
            if (!_ended)
            {
                _ended = true;
                lock (supervisor._lock)
                {
                    foreach (var id in ids)
                    {
                        if (--supervisor._held[id] == 0)
                        {
                            supervisor._held.Remove(id);
                        }
                    }
                }
                supervisor.Signal();
            }
            return ValueTask.CompletedTask;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Took over the running project {Project}")]
    private partial void LogAdopted(string project);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A shared folder of the project {Project} is not reachable any more; stopping it")]
    private partial void LogShareGone(string project);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopping the project {Project} while the storage it uses changes")]
    private partial void LogHeld(string project);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Starting or stopping the project {Project} failed")]
    private partial void LogFailed(Exception exception, string project);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Looking after the projects failed; trying again in a minute")]
    private partial void LogRoundFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The app pool {Pool} is not reachable any more; stopping Docker")]
    private partial void LogPoolGone(string pool);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removing the container {Container} of a project that is gone")]
    private partial void LogOrphan(string container);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reading the containers failed")]
    private partial void LogRefreshFailed(Exception exception);
}
