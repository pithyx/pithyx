using System.Globalization;
using Pithyx.Daemon.Monitoring;
using Pithyx.Daemon.Realtime;

namespace Pithyx.Daemon.Containers;

/// <summary>
/// Reads what the running containers use from their control groups and network namespaces: only files, no process and no
/// question to Docker.
/// </summary>
public sealed class ContainerUsageSampler(ResourceFiles files, ContainerStates states, TimeProvider time)
{
    private readonly Lock _lock = new();
    private Dictionary<string, long> _previousCpu = new(StringComparer.Ordinal);
    private long? _previousAt;
    private ContainerUsageSample _latest = new(null, []);

    /// <summary>The last sample, for a new subscriber; empty while nobody was looking.</summary>
    public ContainerUsageSample Latest
    {
        get
        {
            lock (_lock)
            {
                return _latest;
            }
        }
    }

    /// <summary>Starts over: the next sample has no CPU share, and no old values are shown until then.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _previousCpu = new(StringComparer.Ordinal);
            _previousAt = null;
            _latest = new(null, []);
        }
    }

    public ContainerUsageSample Sample()
    {
        lock (_lock)
        {
            var at = time.GetTimestamp();
            var microseconds = _previousAt is { } previous ? time.GetElapsedTime(previous, at).TotalMicroseconds : 0;
            var cpu = new Dictionary<string, long>(StringComparer.Ordinal);
            var usages = new List<ContainerUsage>();
            foreach (var container in states.All.Where(container => container.State is "running" or "paused"))
            {
                if (Read(container.Id, microseconds, cpu) is { } usage)
                {
                    usages.Add(usage);
                }
            }
            _previousCpu = cpu;
            _previousAt = at;
            return _latest = new ContainerUsageSample(time.GetUtcNow(), usages);
        }
    }

    private ContainerUsage? Read(string id, double microseconds, Dictionary<string, long> cpu)
    {
        // Docker's groups with systemd as the cgroup driver, as the box sets it up.
        var group = Path.Combine(files.Sys, "fs", "cgroup", "system.slice", $"docker-{id}.scope");
        try
        {
            var used = Value(File.ReadAllText(Path.Combine(group, "cpu.stat")), "usage_usec");
            cpu[id] = used;
            var memory = long.Parse(File.ReadAllText(Path.Combine(group, "memory.current")), NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture);
            var cache = Value(File.ReadAllText(Path.Combine(group, "memory.stat")), "inactive_file");
            var (received, sent) = Network(group);
            return new ContainerUsage(
                id,
                microseconds > 0 && _previousCpu.TryGetValue(id, out var before) ? Math.Clamp((used - before) * 100 / (microseconds * Environment.ProcessorCount), 0, 100) : null,
                Math.Max(0, memory - cache),
                received,
                sent);
        }
        catch (IOException)
        {
            // It ended between the list and the read.
            return null;
        }
    }

    /// <summary>What the container's own interfaces counted; none for one on the box's network, whose counters are the box's.</summary>
    private (long? Received, long? Sent) Network(string group)
    {
        var process = File.ReadLines(Path.Combine(group, "cgroup.procs")).FirstOrDefault();
        if (process is null || NetworkOf(process) is not { } network || network == NetworkOf("1"))
        {
            return (null, null);
        }
        var interfaces = ResourceParsers.ParseNetworkDevices(File.ReadAllText(Path.Combine(files.Proc, process, "net", "dev"))).Where(device => device.Name != "lo").ToList();
        return (interfaces.Sum(device => device.ReceivedBytes), interfaces.Sum(device => device.SentBytes));
    }

    private string? NetworkOf(string process) => new FileInfo(Path.Combine(files.Proc, process, "ns", "net")).LinkTarget;

    /// <summary>A value of a flat keyed file such as <c>cpu.stat</c>; 0 when the key is missing.</summary>
    private static long Value(string content, string key)
    {
        foreach (var line in content.AsSpan().EnumerateLines())
        {
            if (line.StartsWith(key, StringComparison.Ordinal) && line.Length > key.Length && line[key.Length] == ' ')
            {
                return long.Parse(line[(key.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture);
            }
        }
        return 0;
    }
}

/// <summary>Publishes <c>containers/usage</c> every two seconds while an administrator looks; otherwise nothing is measured.</summary>
public sealed class ContainerUsageMonitor(TopicHub hub, ContainerUsageSampler sampler, TimeProvider time) : BackgroundService
{
    public const string Topic = "containers/usage";
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    public static TopicDefinition Definition(ContainerUsageSampler sampler)
    {
        ArgumentNullException.ThrowIfNull(sampler);
        return new(
            Topic,
            typeof(ContainerUsageSample),
            typeof(ContainerUsageSample),
            (_, _) => ValueTask.FromResult<object>(sampler.Latest),
            ResourceMonitor.AdministratorsOnly,
            MinInterval: TimeSpan.FromSeconds(1));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await hub.WaitForSubscribersAsync(Topic, stoppingToken);
            sampler.Reset();
            hub.Publish(Topic, sampler.Sample());
            using var timer = new PeriodicTimer(Interval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken) && hub.HasSubscribers(Topic))
            {
                hub.Publish(Topic, sampler.Sample());
            }
        }
    }
}
