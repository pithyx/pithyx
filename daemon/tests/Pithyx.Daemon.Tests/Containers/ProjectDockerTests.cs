using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Dapper;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Hosting;
using Pithyx.Daemon.Realtime;
using Pithyx.Daemon.Storage;
using Pithyx.Daemon.Storage.Zfs;
using Pithyx.Daemon.Tests.Apps.Docker;
using Pithyx.Daemon.Tests.Storage.Integration;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>
/// A Compose project on Debian's real Docker (#522, D447), only on the dev VM through
/// <c>tools/dev-vm/integration.sh --docker</c>: Compose reads the file without the box's rights, a container with its own
/// user and group writes into a shared folder whose files keep the shared folder's group, named volumes lie in the
/// project's dataset, and the box's own services are out of reach until the project may reach them.
/// </summary>
[Trait("Category", DockerIntegrationTests.Category)]
[Collection(DockerIntegrationTests.Category)]
public sealed class ProjectDockerTests
{
    private const string Name = "projectprobe";
    private const string Image = "localhost/pithyx-probe/project:1";
    private const long Id = 7;
    private const long ShareId = 3;
    private const long ReadGid = 30990;
    private const long WriteGid = 30991;
    private const int Published = 18084;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Compose(string share, string more = "") =>
        $$"""
        x-base: &base
          image: {{Image}}
          restart: always
        services:
          web:
            <<: *base
            user: "1000:1000"
            env_file: ./app.env
            command: ["/bin/sh", "-c", "busybox id > /media/id.txt; echo $$GREETING > /media/made.txt; busybox cat /media/put.txt > /media/copied.txt; exec busybox httpd -f -p 8080 -h /html"]
            ports: ["{{Published}}:8080"]
            volumes:
              - {{share}}:/media
              - ./html:/html:ro
          worker:
            <<: *base
            command: ["/bin/sh", "-c", "echo kept > /data/kept.txt; exec busybox sleep 3600"]
            volumes: ["data:/data", "./html:/html"]
        {{more}}
        volumes:
          data:
        """;

    private static async Task<string> StatAsync(FileVdevs vdevs, string path) => (await vdevs.RunAsync("stat", ["-c", "%u:%g", path])).Trim();

    private static async Task EventuallyAsync(Func<Task<bool>> condition, string what)
    {
        for (var attempt = 0; !await condition(); attempt++)
        {
            Assert.True(attempt < 60, $"Timed out waiting for {what}.");
            await Task.Delay(250, Token);
        }
    }

    [Fact]
    public async Task AProjectRunsIsolatedAndSharesItsFilesWithTheBox()
    {
        DockerIntegrationTests.RequireEnabled();
        await using var vdevs = FileVdevs.Create(1);
        await vdevs.CreateLayoutPoolAsync();
        var pool = vdevs.PoolName;
        DockerIntegrationTests.OpenFolders(vdevs.AltRoot);
        var commands = vdevs.Commands;
        var pools = new PoolInventory();
        var disks = new DiskInventory();
        var facts = new StorageFacts(disks, pools, DeploymentEnvironment.Prod, SystemFiles.Host);
        var hub = new TopicHub(new TopicRegistry([disks.Definition(), pools.Definition()]), TimeProvider.System, Options.Create(new JsonOptions()), NullLogger<TopicHub>.Instance);
        using var state = new SystemStateService(commands, disks, pools, new ZfsBackend(commands), new DiskProbe(commands), facts, hub, TimeProvider.System, NullLogger<SystemStateService>.Instance);
        var staging = Directory.CreateTempSubdirectory("pithyxci-project-").FullName;
        DockerIntegrationTests.OpenFolders(staging);
        var connections = new SqliteConnectionFactory(Path.Combine(staging, "pithyx.db"));
        await new MigrationRunner(connections, TimeProvider.System, NullLogger<MigrationRunner>.Instance).RunAsync(Migration.Embedded(), Token);

        // A shared folder as the box keeps it: its dataset, and a folder only its groups may enter.
        var dataset = $"{pool}/pithyx/shares/media";
        await vdevs.RunAsync("zfs", ["create", "-p", dataset]);
        await state.RefreshPoolsAsync(Token);
        var media = pools.Current.Datasets.Single(entry => entry.Name == dataset).MountPoint!;
        await vdevs.RunAsync("chown", [$"0:{WriteGid}", media]);
        await vdevs.RunAsync("chmod", ["2770", media]);
        await File.WriteAllTextAsync(Path.Combine(media, "put.txt"), "from the box\n", Token);
        await vdevs.RunAsync("chown", [$"20999:{WriteGid}", Path.Combine(media, "put.txt")]);
        await vdevs.RunAsync("chmod", ["0660", Path.Combine(media, "put.txt")]);
        // A dataset inside the shared folder, as a server backup makes one.
        var inner = Path.Combine(media, "inner");
        await vdevs.RunAsync("zfs", ["create", dataset + "/inner"]);
        await File.WriteAllTextAsync(Path.Combine(inner, "deep.txt"), "deep\n", Token);
        await vdevs.RunAsync("chown", ["-R", $"0:{WriteGid}", inner]);
        await vdevs.RunAsync("chmod", ["-R", "o=,g=rwX", inner]);
        await using (var connection = await connections.OpenAsync(Token))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO id_allocations (id, kind, name, allocated_at) VALUES (@ReadGid, 'group', 'r', ''), (@WriteGid, 'group', 'w', '');
                INSERT INTO shares (id, name, path, dataset, read_gid, write_gid, created_at, updated_at) VALUES (@ShareId, 'Media', @media, @dataset, @ReadGid, @WriteGid, '', '');
                """, new { ReadGid, WriteGid, ShareId, media, dataset });
        }

        var options = new DockerOptions(Apply: true);
        using var engine = new DockerEngine(options);
        using var host = new DockerHost(commands, engine, options, pools, state, TimeProvider.System, NullLogger<DockerHost>.Instance);
        var storageOptions = new AppStorageOptions(UseZfs: true, "/");
        var storage = new ProjectStorage(commands, pools, state, new AppStorage(commands, pools, state, storageOptions, TimeProvider.System), storageOptions);
        var compose = new ComposeConfig(commands, options, new ComposeConfigOptions(Path.Combine(staging, "compose")));
        var mounts = Directory.CreateDirectory(Path.Combine(staging, "mounts")).FullName;
        var states = new ContainerStates();
        var runtime = new ProjectRuntime(host, engine, options, new ProjectRuntimeOptions(mounts), commands, compose, storage, states, new ProjectRegistry(connections), connections, pools, SystemFiles.Host, TimeProvider.System, NullLogger<ProjectRuntime>.Instance);
        using var watcher = new ContainerWatcher(options, host, engine, states, new ProjectRegistry(connections), TimeProvider.System, NullLogger<ContainerWatcher>.Instance);
        var project = new ContainerProject(Id, Name, true, false, [], new Dictionary<string, int>(), [ShareId], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        string? imageId = null;
        using var listener = new TcpListener(IPAddress.Any, 0);
        try
        {
            await host.EnsureRunningAsync(pool, Token);
            imageId = await DockerIntegrationTests.ImportImageAsync(vdevs, staging);
            await vdevs.RunAsync("docker", ["tag", imageId, Image]);

            var root = await storage.EnsureAsync(pool, Name, Token);
            var files = ProjectRuntime.FilesOf(root);
            await runtime.WriteFilesAsync(root, Compose(media), "", Token);
            await File.WriteAllTextAsync(Path.Combine(files, "app.env"), "GREETING=hello\n", Token);
            Assert.Equal($"{DockerHost.RemapBase}:{DockerHost.RemapBase}", await StatAsync(vdevs, Path.Combine(files, "compose.yaml")));

            // Compose never reads with the box's rights: a file cannot pull the box's secrets into itself.
            var stolen = await Assert.ThrowsAsync<PithyxException>(() => runtime.ReadAsync(Name, $"services:\n  a:\n    image: {Image}\n    env_file: /etc/shadow\n", "", files, Token));
            Assert.Equal(ErrorCodes.ContainersComposeInvalid, stolen.Code);
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(staging, "compose")));

            Assert.Equal([ShareId], await runtime.StartAsync(pool, project, null, Token));
            await watcher.RefreshAsync(Token);
            Assert.Equal([$"{Name}-web-1", $"{Name}-worker-1"], states.Of(Id).Select(container => container.Name));
            Assert.Equal(ProjectState.Running, ContainerStates.StateOf(true, false, states.Of(Id)));
            Assert.Equal(Published, Assert.Single(states.Of(Id)[0].Ports).HostPort);

            // The container's own user and group work in the shared folder, whose files keep its group on the disk.
            await EventuallyAsync(() => Task.FromResult(File.Exists(Path.Combine(media, "copied.txt")) && new FileInfo(Path.Combine(media, "copied.txt")).Length > 0), "the container to write");
            Assert.StartsWith("uid=1000 gid=1000", await File.ReadAllTextAsync(Path.Combine(media, "id.txt"), Token), StringComparison.Ordinal);
            Assert.Equal("hello\n", await File.ReadAllTextAsync(Path.Combine(media, "made.txt"), Token));
            Assert.Equal("from the box\n", await File.ReadAllTextAsync(Path.Combine(media, "copied.txt"), Token));
            Assert.Equal($"{DockerHost.RemapBase + 1000}:{WriteGid}", await StatAsync(vdevs, Path.Combine(media, "made.txt")));

            Assert.Equal("deep", (await vdevs.RunAsync("docker", ["exec", "--user", "1000:1000", $"{Name}-web-1", "/bin/sh", "-c", "read line < /media/inner/deep.txt; echo $line"])).Trim());

            // A named volume is a folder of the project's dataset, and the relative folder was made for the container.
            await EventuallyAsync(() => Task.FromResult(File.Exists(Path.Combine(root, "volumes", "data", "kept.txt"))), "the volume's file");
            await vdevs.RunAsync("docker", ["exec", $"{Name}-worker-1", "/bin/sh", "-c", "echo page > /html/index.html"]);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            Assert.Equal("page\n", await http.GetStringAsync(new Uri($"http://127.0.0.1:{Published}/index.html"), Token));

            // The box itself is out of reach, until the project may reach it.
            listener.Start();
            _ = HangUpAsync(listener);
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Assert.Equal("closed", await ReachAsync(vdevs, port));
            var before = states.Of(Id).Select(container => container.Id).ToList();
            await runtime.StartAsync(pool, project with { BoxAccess = true }, null, Token);
            Assert.Equal("open", await ReachAsync(vdevs, port));
            await runtime.StartAsync(pool, project, null, Token);
            Assert.Equal("closed", await ReachAsync(vdevs, port));
            await watcher.RefreshAsync(Token);
            Assert.Equal(before, states.Of(Id).Select(container => container.Id));

            // A stop lets go of the shared folder and keeps the containers; the next start takes the same ones.
            await runtime.StopAsync(pool, project, Token);
            Assert.DoesNotContain(mounts, await File.ReadAllTextAsync("/proc/self/mountinfo", Token), StringComparison.Ordinal);
            Assert.Equal("deep\n", await File.ReadAllTextAsync(Path.Combine(inner, "deep.txt"), Token));
            Assert.False(runtime.WasStarted(Id));
            await runtime.StartAsync(pool, project, null, Token);
            await watcher.RefreshAsync(Token);
            Assert.Equal(before, states.Of(Id).Select(container => container.Id));

            // Docker stops and comes back, as after a restart of the box: its containers need the mounts first.
            await host.StopAsync(Token);
            await UnmountAllAsync(vdevs, mounts);
            host.Preparing = token => runtime.PrepareAsync(pool, project, token);
            await host.EnsureRunningAsync(pool, Token);
            await EventuallyAsync(async () =>
            {
                await watcher.RefreshAsync(Token);
                return states.Of(Id).Count == 2 && states.Of(Id).All(container => container.State == "running");
            }, "the containers to come back");
            await vdevs.RunAsync("docker", ["exec", $"{Name}-web-1", "/bin/sh", "-c", "echo again > /media/again.txt"]);
            Assert.Equal("again\n", await File.ReadAllTextAsync(Path.Combine(media, "again.txt"), Token));
            host.Preparing = null;

            // A link a container made must not lead a mount out of the project's folder.
            await vdevs.RunAsync("docker", ["exec", $"{Name}-worker-1", "/bin/sh", "-c", "busybox ln -s /etc /html/out"]);
            await runtime.WriteFilesAsync(root, Compose(media, $"  spy:\n    image: {Image}\n    volumes: [\"./html/out:/out\"]\n"), "", Token);
            Assert.Equal(ErrorCodes.ContainersProjectFolderOutside, (await Assert.ThrowsAsync<PithyxException>(() => runtime.StartAsync(pool, project, null, Token))).Code);

            // What Docker refuses comes back as its own words.
            await runtime.WriteFilesAsync(root, Compose(media, $"  twin:\n    image: {Image}\n    command: [\"busybox\", \"sleep\", \"60\"]\n    ports: [\"{Published}:80\"]\n"), "", Token);
            var refused = await Assert.ThrowsAsync<PithyxException>(() => runtime.StartAsync(pool, project, null, Token));
            Assert.Equal(ErrorCodes.ContainersProjectCommandFailed, refused.Code);
            Assert.Contains("already allocated", (string)refused.Parameters["reason"]!, StringComparison.Ordinal);

            await runtime.RemoveAsync(pool, project, Token);
            await watcher.RefreshAsync(Token);
            Assert.Empty(states.Of(Id));
            Assert.Empty(Directory.EnumerateFileSystemEntries(mounts));
            Assert.Equal("kept\n", await File.ReadAllTextAsync(Path.Combine(root, "volumes", "data", "kept.txt"), Token));
            Assert.True(File.Exists(Path.Combine(media, "made.txt")));
            await storage.DestroyAsync(pool, Name, Token);
            Assert.Null(storage.RootOf(pool, Name));
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            await vdevs.RunAsync("sh", ["-c", $"docker compose --project-name {Name} down --volumes --timeout 1 >/dev/null 2>&1; docker rmi {Image} >/dev/null 2>&1; true"]);
            await vdevs.RunAsync("systemctl", ["stop", "docker.socket", "docker.service", "containerd.service"]);
            await UnmountAllAsync(vdevs, mounts);
            Directory.Delete(staging, recursive: true);
        }
    }

    /// <summary>Takes every connection and ends it at once, until the listener stops.</summary>
    private static async Task HangUpAsync(TcpListener listener)
    {
        try
        {
            while (true)
            {
                (await listener.AcceptTcpClientAsync(Token)).Dispose();
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // The test is over.
        }
    }

    /// <summary>Whether a container of the project gets a connection to a port of the box at its network's gateway.</summary>
    private static async Task<string> ReachAsync(FileVdevs vdevs, int port)
    {
        var gateway = (await vdevs.RunAsync("docker", ["network", "inspect", "--format", "{{(index .IPAM.Config 0).Gateway}}", $"{Name}_default"])).Trim();
        var script = string.Create(CultureInfo.InvariantCulture, $"busybox nc -w 2 {gateway} {port} </dev/null >/dev/null 2>&1 && echo open || echo closed");
        return (await vdevs.RunAsync("docker", ["exec", $"{Name}-worker-1", "/bin/sh", "-c", script])).Trim();
    }

    /// <summary>Takes the mounts below a folder away, so that removing the folder never reaches a shared folder.</summary>
    private static async Task UnmountAllAsync(FileVdevs vdevs, string folder)
    {
        foreach (var mount in MountTable.ParseMountInfo(await File.ReadAllTextAsync("/proc/self/mountinfo", CancellationToken.None)).Where(mount => mount.Target.StartsWith(folder + "/", StringComparison.Ordinal)).Reverse())
        {
            await vdevs.RunAsync("umount", ["--", mount.Target]);
        }
    }
}
