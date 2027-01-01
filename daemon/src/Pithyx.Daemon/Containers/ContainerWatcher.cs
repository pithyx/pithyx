using System.Collections.Concurrent;
using System.Text.Json;
using Pithyx.Daemon.Apps.Docker;

namespace Pithyx.Daemon.Containers;

/// <summary>
/// Keeps <see cref="ContainerStates"/> true: it follows the Engine's container events while Docker runs, and reads the
/// list again after them, the details only of containers that changed. Nothing polls; while Docker is off it waits for
/// the next start (<see cref="DockerHost.Started"/>). A project's container that ends with an error is a warning in the
/// daemon's log, at most one per container in ten minutes, so a restart loop does not flood the Log Center.
/// </summary>
public sealed partial class ContainerWatcher(
    DockerOptions options,
    DockerHost host,
    DockerEngine engine,
    ContainerStates states,
    ProjectRegistry projects,
    TimeProvider time,
    ILogger<ContainerWatcher> logger) : BackgroundService
{
    /// <summary>Events closer together than this cause one reading, such as the many of a project that starts.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    public static readonly TimeSpan CrashNoticeInterval = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan _retry = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _started = new(0, 1);
    private readonly SemaphoreSlim _reading = new(1, 1);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _crashes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Key, ContainerInfo Info)> _known = new(StringComparer.Ordinal);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        host.Started += OnStarted;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        host.Started -= OnStarted;
        return base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _started.Dispose();
        _reading.Dispose();
        base.Dispose();
    }

    /// <summary>Reads the containers now, after the box changed some itself.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (!options.Apply)
        {
            return;
        }
        await _reading.WaitAsync(cancellationToken);
        try
        {
            if (!await engine.PingAsync(cancellationToken))
            {
                _known.Clear();
                states.Set(false, []);
                return;
            }
            using var list = await engine.InspectAsync("containers/json?all=1", cancellationToken);
            var containers = new List<ContainerInfo>();
            foreach (var item in list!.RootElement.EnumerateArray())
            {
                var id = item.GetProperty("Id").GetString()!;
                // The status text has the health and the exit code, but also a running time that changes by itself.
                var key = item.GetProperty("State").GetString() + Health(item.GetProperty("Status").GetString() ?? "") + item.GetProperty("Names").GetRawText() + item.GetProperty("Ports").GetRawText();
                if (!_known.TryGetValue(id, out var known) || known.Key != key || known.Info.State != "running")
                {
                    using var details = await engine.InspectAsync($"containers/{id}/json", cancellationToken);
                    if (details is null)
                    {
                        // Gone between the two requests.
                        continue;
                    }
                    known = (key, ContainerStates.Parse(item, details.RootElement));
                    _known[id] = known;
                }
                containers.Add(known.Info);
            }
            foreach (var gone in _known.Keys.Except(containers.Select(container => container.Id), StringComparer.Ordinal).ToList())
            {
                _known.Remove(gone);
                _crashes.TryRemove(gone, out _);
            }
            states.Set(true, containers);
        }
        finally
        {
            _reading.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Apply)
        {
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(stoppingToken);
                if (!states.EngineRunning)
                {
                    await _started.WaitAsync(stoppingToken);
                    continue;
                }
                await FollowAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // Docker stopped, restarted or refused; the loop asks it again.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogEventsEnded(exception);
                await Task.Delay(_retry, time, stoppingToken);
            }
        }
    }

    private async Task FollowAsync(CancellationToken stoppingToken)
    {
        using var following = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var changed = new SemaphoreSlim(0, 1);
        // One reading after the stream is open: what happened in between has no event.
        changed.Release();
        var reading = ReadAfterEventsAsync(changed, following.Token);
        try
        {
            await foreach (var item in engine.ContainerEventsAsync(stoppingToken))
            {
                OnEvent(item);
                if (changed.CurrentCount == 0)
                {
                    changed.Release();
                }
            }
        }
        finally
        {
            await following.CancelAsync();
            await reading.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ReadAfterEventsAsync(SemaphoreSlim changed, CancellationToken cancellationToken)
    {
        while (true)
        {
            await changed.WaitAsync(cancellationToken);
            await Task.Delay(Settle, time, cancellationToken);
            try
            {
                await RefreshAsync(cancellationToken);
            }
#pragma warning disable CA1031 // The next event reads again; an Engine that is gone ends the stream.
            catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogEventsEnded(exception);
            }
        }
    }

    private void OnEvent(ContainerEvent item)
    {
        if (item.Action is not ("die" or "oom") || item.ExitCode is 0 || item.ProjectId is not { } id || projects.Find(id) is not { } project || projects.IsBusy(id))
        {
            return;
        }
        // SIGTERM and SIGKILL after an administrator's stop are no fault.
        if (item.Action == "die" && item.ExitCode is 143 or 137 && !project.Wanted)
        {
            return;
        }
        var now = time.GetUtcNow();
        if (_crashes.TryGetValue(item.ContainerId, out var last) && now - last < CrashNoticeInterval)
        {
            return;
        }
        _crashes[item.ContainerId] = now;
        LogContainerEnded(item.Name, project.Name, item.Action, item.ExitCode);
    }

    /// <summary>The part of a status text in brackets, for example <c>(healthy)</c> or <c>(1)</c>.</summary>
    private static string Health(string status)
    {
        var open = status.IndexOf('(', StringComparison.Ordinal);
        var close = open < 0 ? -1 : status.IndexOf(')', open);
        return close < 0 ? "" : status[open..close];
    }

    private void OnStarted()
    {
        try
        {
            _started.Release();
        }
        catch (Exception exception) when (exception is SemaphoreFullException or ObjectDisposedException)
        {
            // A signal is pending already, or the daemon stops.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Following Docker's container events ended")]
    private partial void LogEventsEnded(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The container {Container} of the project {Project} ended ({Action}, exit code {ExitCode})")]
    private partial void LogContainerEnded(string container, string project, string action, int? exitCode);
}
