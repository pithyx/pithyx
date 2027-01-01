using Microsoft.Extensions.Time.Testing;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Monitoring;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>What containers use, read from files as the kernel writes them (#523).</summary>
public sealed class ContainerUsageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pithyx-usage-").FullName;
    private readonly FakeTimeProvider _time = new();
    private readonly ContainerStates _states = new();
    private readonly ContainerUsageSampler _sampler;

    public ContainerUsageTests()
    {
        _sampler = new ContainerUsageSampler(new ResourceFiles(Path.Combine(_root, "proc"), Path.Combine(_root, "sys")), _states, _time);
        Namespace("1", "net:[1]");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string content)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private void Namespace(string process, string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "proc", process, "ns")).FullName;
        File.CreateSymbolicLink(Path.Combine(folder, "net"), name);
    }

    private void Group(string id, long microseconds, string process)
    {
        var group = $"sys/fs/cgroup/system.slice/docker-{id}.scope";
        Write($"{group}/cpu.stat", $"usage_usec {microseconds}\nuser_usec 5\nsystem_usec 5\n");
        Write($"{group}/memory.current", "5000000\n");
        Write($"{group}/memory.stat", "anon 1000\ninactive_anon 7\ninactive_file 2000000\n");
        Write($"{group}/cgroup.procs", $"{process}\n999\n");
    }

    private static ContainerInfo Container(string id, string state = "running") =>
        new(id, id, "nginx", 1, "web", null, state, null, null, 0, null, null, [], DateTimeOffset.UnixEpoch);

    [Fact]
    public void CpuIsAShareOfTheWholeBoxAndMemoryLeavesTheFileCacheOut()
    {
        _states.Set(true, [Container("a"), Container("gone"), Container("old", "exited")]);
        Group("a", 1_000_000, "42");
        Namespace("42", "net:[7]");
        Write("proc/42/net/dev", "Inter-|   Receive  | Transmit\n face |bytes packets errs drop fifo frame compressed multicast|bytes packets\n    lo: 900 1 0 0 0 0 0 0 900 1 0 0 0 0 0 0\n  eth0: 1200 3 0 0 0 0 0 0 3400 4 0 0 0 0 0 0\n  eth1: 1 3 0 0 0 0 0 0 2 4 0 0 0 0 0 0\n");

        var first = Assert.Single(_sampler.Sample().Containers);
        Assert.Equal(new ContainerUsage("a", null, 3_000_000, 1201, 3402), first);

        // One core busy for the whole second.
        Group("a", 2_000_000, "42");
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(100.0 / Environment.ProcessorCount, Assert.Single(_sampler.Sample().Containers).CpuPercent!.Value, 3);
        Assert.Same(_sampler.Latest, _sampler.Latest);

        _sampler.Reset();
        Assert.Empty(_sampler.Latest.Containers);
        Assert.Null(Assert.Single(_sampler.Sample().Containers).CpuPercent);
    }

    [Fact]
    public void AContainerOnTheBoxNetworkHasNoCountersOfItsOwn()
    {
        _states.Set(true, [Container("a")]);
        Group("a", 1, "42");
        Namespace("42", "net:[1]");
        Write("proc/42/net/dev", "  eth0: 1200 3 0 0 0 0 0 0 3400 4 0 0 0 0 0 0\n");
        var usage = Assert.Single(_sampler.Sample().Containers);
        Assert.Equal((null, null), (usage.ReceivedBytes, usage.SentBytes));
    }
}
