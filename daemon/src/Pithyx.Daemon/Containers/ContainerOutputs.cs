using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using Dapper;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Logs;
using Pithyx.Daemon.Realtime;

namespace Pithyx.Daemon.Containers;

/// <summary>A page of a container's output.</summary>
/// <param name="Lines">The newest lines that match, oldest first.</param>
/// <param name="More">Whether older lines match too; ask with the time of the first line as <c>before</c>.</param>
public sealed record ContainerOutputPage(IReadOnlyList<ContainerLine> Lines, bool More);

/// <summary>
/// An event of <c>containers/output/&lt;id&gt;</c>: what the container wrote since the event before. The snapshot has no
/// lines; the ones before it are read over the API. The first event may repeat lines of the last seconds, so a client
/// leaves out those up to the newest time it has.
/// </summary>
/// <param name="Lines">The new lines, oldest first, at most 500.</param>
/// <param name="Skipped">How many older lines were left out because the container wrote too many at once.</param>
public sealed record ContainerOutputAdded(IReadOnlyList<ContainerLine> Lines, int Skipped)
{
    public const int MaxLines = 500;

    public static ContainerOutputAdded None { get; } = new([], 0);
}

/// <summary>
/// The output of the containers (#524): pages with search over the Engine's log API, and the live lines of those an
/// administrator looks at. Docker holds the output, within the project's limit; the box only remembers from when on it is
/// shown, and copies it into the Log Center for the projects that want that.
/// </summary>
public sealed partial class ContainerOutputs(
    DockerOptions options,
    DockerEngine engine,
    ContainerStates states,
    ProjectRegistry projects,
    SqliteConnectionFactory connections,
    LogStore logs,
    TopicHub hub,
    TimeProvider time,
    ILogger<ContainerOutputs> logger) : BackgroundService
{
    public const string Pattern = "containers/output/+";
    public const int MaxPage = 2000;

    /// <summary>How long new lines are collected for one event.</summary>
    public static readonly TimeSpan BatchInterval = TimeSpan.FromMilliseconds(400);

    /// <summary>How far back the live lines begin, so that none is lost between the page read first and them.</summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromSeconds(5);

    /// <summary>At most this many lines of a batch go into the Log Center, so a container that floods does not push out the rest.</summary>
    private const int MaxLogged = 100;

    private static readonly TimeSpan AfterEnd = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(15);

    private const string TopicPrefix = "containers/output/";

    private readonly ConcurrentDictionary<string, Following> _following = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _changed = new(0, 1);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _logged = new(StringComparer.Ordinal);
    private readonly Lock _marksLock = new();
    private Dictionary<string, DateTimeOffset>? _marks;

    /// <summary>The live lines of one container; only an exact subscription takes them.</summary>
    public static TopicDefinition Definition { get; } = new(
        Pattern,
        typeof(ContainerOutputAdded),
        typeof(ContainerOutputAdded),
        (_, _) => ValueTask.FromResult<object>(ContainerOutputAdded.None),
        (user, _) => user.IsInRole(SessionAuthenticationHandler.AdminRole),
        ExactOnly: true);

    public static string TopicOf(string id) => TopicPrefix + id;

    /// <summary>The newest lines of a container before a time that match, oldest first.</summary>
    public async Task<ContainerOutputPage> PageAsync(string id, DateTimeOffset? before, string? search, IReadOnlySet<LogLevelName>? levels, int limit, CancellationToken cancellationToken)
    {
        limit = Math.Clamp(limit, 1, MaxPage);
        var all = string.IsNullOrEmpty(search) && levels is null;
        var kept = new Queue<ContainerLine>();
        // Docker counts a tail from the end of the log and only then drops what is newer than until, so it fits the newest page alone.
        await foreach (var line in ReadAsync(id, before, all && before is null ? limit + 1 : null, cancellationToken))
        {
            if ((before is null || line.At < before)
                && (levels is null || levels.Contains(line.Level))
                && (string.IsNullOrEmpty(search) || line.Text.Contains(search, StringComparison.OrdinalIgnoreCase)))
            {
                kept.Enqueue(line);
                if (kept.Count > limit + 1)
                {
                    kept.Dequeue();
                }
            }
        }
        var more = kept.Count > limit;
        return new ContainerOutputPage([.. more ? kept.Skip(1) : kept], more);
    }

    /// <summary>Hides what a container wrote up to now.</summary>
    public async Task ClearAsync(string id, CancellationToken cancellationToken)
    {
        _ = states.Find(id) ?? throw NotFound(id);
        var now = time.GetUtcNow();
        await using var connection = await connections.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO container_output_marks (container_id, cleared_at) VALUES (@id, @now) ON CONFLICT (container_id) DO UPDATE SET cleared_at = excluded.cleared_at",
            new { id, now = now.ToString("O", CultureInfo.InvariantCulture) },
            cancellationToken: cancellationToken));
        if (states.EngineRunning)
        {
            // Containers that are gone need no mark; while Docker is off the box knows none.
            await connection.ExecuteAsync(new CommandDefinition(
                "DELETE FROM container_output_marks WHERE container_id NOT IN @ids", new { ids = states.All.Select(container => container.Id).Append(id).Distinct() }, cancellationToken: cancellationToken));
        }
        lock (_marksLock)
        {
            _marks = null;
        }
    }

    /// <summary>Writes the whole output of a container as text, a line with its time each.</summary>
    public async Task WriteTextAsync(string id, Stream stream, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        await foreach (var line in ReadAsync(id, null, null, cancellationToken))
        {
            await writer.WriteAsync(line.At.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z' ", CultureInfo.InvariantCulture));
            await writer.WriteLineAsync(line.Text.AsMemory(), cancellationToken);
        }
    }

    /// <summary>The output of a container up to a time or now, oldest first.</summary>
    public async IAsyncEnumerable<ContainerLine> ReadAsync(string id, DateTimeOffset? until, int? tail, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var container = states.Find(id) ?? throw NotFound(id);
        if (!options.Apply)
        {
            foreach (var line in Simulated(container).Where(line => (until is null || line.At <= until) && (MarkOf(id) is not { } cleared || line.At > cleared)).TakeLast(tail ?? int.MaxValue))
            {
                yield return line;
            }
            yield break;
        }
        var terminal = await HasTerminalAsync(id, cancellationToken);
        using var response = await OpenAsync(container, until, tail, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await foreach (var line in ContainerOutput.ReadAsync(stream, terminal, cancellationToken))
        {
            yield return line;
        }
    }

    public override void Dispose()
    {
        _changed.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Apply)
        {
            return;
        }
        hub.SubscribersAdded += Signal;
        hub.SubscribersRemoved += Signal;
        states.Changed += Signal;
        projects.Changed += Signal;
        // This runs next to the start of the daemon: somebody may look or a container may run already.
        Signal();
        try
        {
            while (true)
            {
                await _changed.WaitAsync(stoppingToken);
                Reconcile(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        finally
        {
            hub.SubscribersAdded -= Signal;
            hub.SubscribersRemoved -= Signal;
            states.Changed -= Signal;
            projects.Changed -= Signal;
            foreach (var following in _following.Values)
            {
                await following.EndAsync();
            }
        }
    }

    /// <summary>Follows every running container somebody looks at or the Log Center takes, and no other.</summary>
    private void Reconcile(CancellationToken stoppingToken)
    {
        var watched = states.All.Where(container => container.State == "running" && IsWatched(container.Id)).Select(container => container.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (id, following) in _following)
        {
            if (!IsWatched(id))
            {
                following.Stop();
            }
        }
        foreach (var id in watched.Where(id => !_following.ContainsKey(id)))
        {
            var following = new Following(stoppingToken);
            _following[id] = following;
            following.Task = FollowAsync(id, following);
        }
    }

    private async Task FollowAsync(string id, Following following)
    {
        var token = following.Token;
        var since = time.GetUtcNow() - Overlap;
        var retry = AfterEnd;
        await Task.Yield();
        try
        {
            var terminal = await HasTerminalAsync(id, token);
            using var response = await engine.OutputAsync(id, since, null, null, follow: true, token);
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            await PublishAsync(id, ContainerOutput.ReadAsync(stream, terminal, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Nobody looks any more.
        }
#pragma warning disable CA1031 // The container or Docker went away; the next change of the containers follows it again.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogFollowEnded(exception, id);
            retry = AfterFailure;
        }
        // It ended or restarted, and one that runs again is followed again, but never in a tight loop.
        await Task.Delay(retry, time, token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _following.TryRemove(id, out _);
        following.Dispose();
        Signal();
    }

    /// <summary>Publishes the lines in batches: the first one opens a batch, and what comes until it closes goes along.</summary>
    private async Task PublishAsync(string id, IAsyncEnumerable<ContainerLine> source, CancellationToken token)
    {
        await using var lines = source.GetAsyncEnumerator(token);
        var next = lines.MoveNextAsync().AsTask();
        try
        {
            while (await next)
            {
                var batch = new Queue<ContainerLine>();
                var skipped = 0;
                var close = Task.Delay(BatchInterval, time, token);
                do
                {
                    batch.Enqueue(lines.Current);
                    if (batch.Count > ContainerOutputAdded.MaxLines)
                    {
                        batch.Dequeue();
                        skipped++;
                    }
                    next = lines.MoveNextAsync().AsTask();
                }
                while (await Task.WhenAny(next, close) == next && await next);
                await close;
                hub.Publish(TopicOf(id), new ContainerOutputAdded([.. batch], skipped));
                Log(id, batch, skipped);
            }
        }
        finally
        {
            // The reader cannot be given back while it still reads; a cancelled token ends that at once.
            await ((Task)next).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private bool IsWatched(string id) => hub.HasSubscribers(TopicOf(id)) || LoggedProject(id) is not null;

    /// <summary>The project of a container whose output goes into the Log Center, or null.</summary>
    private ContainerProject? LoggedProject(string id) =>
        states.Find(id)?.ProjectId is { } project && projects.Find(project) is { OutputToLogs: true } found ? found : null;

    private void Log(string id, IReadOnlyCollection<ContainerLine> lines, int skipped)
    {
        if (LoggedProject(id) is not { } project || states.Find(id) is not { } container)
        {
            return;
        }
        // A stream that was opened again begins a little earlier than it ended.
        var last = _logged.GetValueOrDefault(id);
        var fresh = lines.Where(line => line.At > last).ToList();
        if (fresh.Count == 0)
        {
            return;
        }
        _logged[id] = fresh[^1].At;
        var source = LogSources.ProjectPrefix + project.Name;
        var data = new Dictionary<string, string> { ["container"] = container.Name };
        var left = skipped + Math.Max(fresh.Count - MaxLogged, 0);
        if (left > 0)
        {
            logs.Enqueue(new PendingLogEntry(fresh[0].At, LogLevelName.Warn, source, string.Create(CultureInfo.InvariantCulture, $"{left} lines were left out because the container wrote too much at once"), Data: data));
        }
        foreach (var line in fresh.TakeLast(MaxLogged))
        {
            logs.Enqueue(new PendingLogEntry(line.At, line.Level, source, line.Text, Data: data));
        }
    }

    /// <summary>From when on the output of a container is shown, or null for all of it.</summary>
    private DateTimeOffset? MarkOf(string id)
    {
        lock (_marksLock)
        {
            if (_marks is null)
            {
                using var connection = connections.Open();
                _marks = connection.Query<(string Id, string At)>("SELECT container_id, cleared_at FROM container_output_marks")
                    .ToDictionary(row => row.Id, row => DateTimeOffset.Parse(row.At, CultureInfo.InvariantCulture), StringComparer.Ordinal);
            }
            return _marks.TryGetValue(id, out var cleared) ? cleared : null;
        }
    }

    private async Task<bool> HasTerminalAsync(string id, CancellationToken cancellationToken)
    {
        using var details = await engine.InspectAsync($"containers/{Uri.EscapeDataString(id)}/json", cancellationToken) ?? throw NotFound(id);
        return details.RootElement.GetProperty("Config").GetProperty("Tty").GetBoolean();
    }

    private async Task<HttpResponseMessage> OpenAsync(ContainerInfo container, DateTimeOffset? until, int? tail, CancellationToken cancellationToken)
    {
        try
        {
            return await engine.OutputAsync(container.Id, MarkOf(container.Id), until, tail, follow: false, cancellationToken);
        }
        catch (DockerEngineException exception)
        {
            // For example a log driver that sends the output away and cannot read it back.
            throw new PithyxException(ErrorCodes.ContainersOutputUnreadable, new Dictionary<string, object?> { ["name"] = container.Name, ["reason"] = exception.Message });
        }
    }

    internal static PithyxException NotFound(string id) =>
        new(ErrorCodes.ContainersContainerNotFound, new Dictionary<string, object?> { ["id"] = id });

    /// <summary>Invented lines for simulation: a start and a line a minute since then.</summary>
    private IEnumerable<ContainerLine> Simulated(ContainerInfo container)
    {
        if (container.StartedAt is not { } started)
        {
            yield break;
        }
        var end = container.FinishedAt ?? time.GetUtcNow();
        yield return Line(started, "INFO starting " + (container.Service ?? container.Name));
        for (var minute = 1; minute <= 500 && started.AddMinutes(minute) <= end; minute++)
        {
            yield return Line(started.AddMinutes(minute), minute % 10 == 0 ? "WARN slow answer" : string.Create(CultureInfo.InvariantCulture, $"INFO request {minute} done"));
        }
        static ContainerLine Line(DateTimeOffset at, string text) => new(at, ContainerOutput.LevelOf(text), text);
    }

    private void Signal()
    {
        try
        {
            _changed.Release();
        }
        catch (Exception exception) when (exception is SemaphoreFullException or ObjectDisposedException)
        {
            // A signal is pending already, or the daemon stops.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Following the output of the container {Container} ended")]
    private partial void LogFollowEnded(Exception exception, string container);

    private sealed class Following(CancellationToken stoppingToken) : IDisposable
    {
        private readonly CancellationTokenSource _end = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        public CancellationToken Token => _end.Token;

        public Task Task { get; set; } = Task.CompletedTask;

        public void Stop()
        {
            try
            {
                _end.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // It ended by itself in the meantime.
            }
        }

        public async Task EndAsync()
        {
            Stop();
            await Task;
        }

        public void Dispose() => _end.Dispose();
    }
}
