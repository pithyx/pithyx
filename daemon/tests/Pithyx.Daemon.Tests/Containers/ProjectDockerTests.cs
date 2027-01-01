using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using Dapper;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Hosting;
using Pithyx.Daemon.Logs;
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
/// project's dataset, and the box's own services are out of reach until the project may reach them. The output and a
/// terminal of its containers work (#524).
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

    /// <summary>A service that writes what programs write, and one with a terminal of its own.</summary>
    private const string Writers =
        $$"""
          writer:
            image: {{Image}}
            command:
              - /bin/sh
              - -c
              - |
                echo started
                echo '{"level":"warning","msg":"slow disk"}'
                echo 'ERROR: broken' >&2
                busybox printf 'gr\303\274n\n'
                busybox head -c 40000 /dev/zero | busybox tr '\000' x
                echo
                busybox seq 1 30
                while busybox sleep 1; do echo tick; done
          screen:
            image: {{Image}}
            tty: true
            command: ["/bin/sh", "-c", "busybox printf '\\033[32mgreen\\033[0m\\n'; exec busybox sleep 3600"]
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

            // env_file: .env reads the variables given with the file, not those the project has on the disk or none.
            const string OwnEnv = $"services:\n  a:\n    image: {Image}\n    env_file: .env\n    volumes: [\"./html:/html\", \"../next:/next\"]\n";
            await File.WriteAllTextAsync(Path.Combine(files, ".env"), "GREETING=old\n", Token);
            foreach (var folder in new[] { files, Path.Combine(Path.GetDirectoryName(root)!, "not-there", "files") })
            {
                var (config, _) = await compose.ReadAsync(Name, OwnEnv, "GREETING=new\n", folder, Token);
                Assert.Equal("new", config["services"]!["a"]!["environment"]!["GREETING"]!.GetValue<string>());
                Assert.Equal(
                    [folder + "/html", Path.GetDirectoryName(folder) + "/next"],
                    config["services"]!["a"]!["volumes"]!.AsArray().Select(volume => volume!["source"]!.GetValue<string>()));
            }
            File.Delete(Path.Combine(files, ".env"));
            var missing = await Assert.ThrowsAsync<PithyxException>(() => compose.ReadAsync(Name, OwnEnv.Replace(".env", "other.env", StringComparison.Ordinal), "", files, Token));
            Assert.Equal((ErrorCodes.ContainersComposeEnvFileMissing, "other.env"), (missing.Code, missing.Parameters["file"]));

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

            await runtime.WriteFilesAsync(root, Compose(media, Writers), "", Token);
            await runtime.StartAsync(pool, project, null, Token);
            await watcher.RefreshAsync(Token);
            Assert.Equal(before, states.Of(Id).Where(container => container.Service is "web" or "worker").Select(container => container.Id));
            await CheckOutputAsync(engine, options, states, connections, staging);
            await CheckTerminalAsync(engine, states.Of(Id).Single(container => container.Service == "worker").Id);

            // A link a container made must not lead a mount out of the project's folder.
            await vdevs.RunAsync("docker", ["exec", $"{Name}-worker-1", "/bin/sh", "-c", "busybox ln -s /etc /html/out"]);
            await runtime.WriteFilesAsync(root, Compose(media, $"  spy:\n    image: {Image}\n    volumes: [\"./html/out:/out\"]\n"), "", Token);
            Assert.Equal(ErrorCodes.ContainersProjectFolderOutside, (await Assert.ThrowsAsync<PithyxException>(() => runtime.StartAsync(pool, project, null, Token))).Code);

            // A port somebody else has is named.
            await runtime.WriteFilesAsync(root, Compose(media, $"  twin:\n    image: {Image}\n    command: [\"busybox\", \"sleep\", \"60\"]\n    ports: [\"{Published}:80\"]\n"), "", Token);
            var refused = await Assert.ThrowsAsync<PithyxException>(() => runtime.StartAsync(pool, project, null, Token));
            Assert.Equal((ErrorCodes.ContainersPortTaken, Published), (refused.Code, refused.Parameters["port"]));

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

    /// <summary>The output of real containers: lines, levels, pages, the size Docker keeps, live lines and clearing (#524).</summary>
    private static async Task CheckOutputAsync(DockerEngine engine, DockerOptions options, ContainerStates states, SqliteConnectionFactory connections, string staging)
    {
        var hub = new TopicHub(new TopicRegistry([ContainerOutputs.Definition]), TimeProvider.System, Options.Create(new JsonOptions()), NullLogger<TopicHub>.Instance);
        using var logs = new LogStore(staging);
        using var outputs = new ContainerOutputs(options, engine, states, new ProjectRegistry(connections), connections, logs, hub, TimeProvider.System, NullLogger<ContainerOutputs>.Instance);
        var writer = states.Of(Id).Single(container => container.Service == "writer").Id;
        var screen = states.Of(Id).Single(container => container.Service == "screen").Id;

        await EventuallyAsync(async () => (await outputs.PageAsync(writer, null, "tick", null, 10, Token)).Lines.Count > 1, "the writer's lines");
        var all = (await outputs.PageAsync(writer, null, null, null, 2000, Token)).Lines;
        Assert.Equal(LogLevelName.Warn, all.Single(line => line.Text.Contains("slow disk", StringComparison.Ordinal)).Level);
        Assert.Equal(LogLevelName.Error, all.Single(line => line.Text == "ERROR: broken").Level);
        Assert.Contains(all, line => line.Text == "grün");
        Assert.Equal(ContainerOutput.MaxLineCharacters + 1, all.Single(line => line.Text.StartsWith("xxx", StringComparison.Ordinal)).Text.Length);
        Assert.Equal(Enumerable.Range(1, 30).Select(number => number.ToString(CultureInfo.InvariantCulture)), all.Where(line => int.TryParse(line.Text, out _)).Select(line => line.Text));
        var newest = await outputs.PageAsync(writer, null, null, null, 5, Token);
        var older = await outputs.PageAsync(writer, newest.Lines[0].At, null, null, 2000, Token);
        Assert.True(newest.More);
        Assert.Equal(all.Where(line => line.At < newest.Lines[0].At), older.Lines);
        Assert.Equal("green", Assert.Single((await outputs.PageAsync(screen, null, null, null, 10, Token)).Lines).Text);
        using (var details = await engine.InspectAsync($"containers/{writer}/json", Token))
        {
            Assert.Equal("""{"max-file":"5","max-size":"10240k"}""", details!.RootElement.GetProperty("HostConfig").GetProperty("LogConfig").GetProperty("Config").GetRawText());
        }

        await outputs.StartAsync(Token);
        try
        {
            var admin = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, SessionAuthenticationHandler.AdminRole)], "test", null, ClaimTypes.Role));
            var connection = hub.Connect(admin, "session");
            await hub.SubscribeAsync(connection, "1", ContainerOutputs.TopicOf(writer), Token);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            while (!Encoding.UTF8.GetString((await connection.Outbox.Reader.ReadAsync(limit.Token)).Span).Contains("tick", StringComparison.Ordinal))
            {
            }
            hub.Disconnect(connection);
        }
        finally
        {
            await outputs.StopAsync(CancellationToken.None);
        }

        await outputs.ClearAsync(writer, Token);
        await EventuallyAsync(async () => (await outputs.PageAsync(writer, null, null, null, 10, Token)).Lines.Count > 0, "lines after clearing");
        Assert.All((await outputs.PageAsync(writer, null, null, null, 2000, Token)).Lines, line => Assert.Equal("tick", line.Text));
    }

    /// <summary>A shell in a real container: its size, keys, output and exit code (#524).</summary>
    private static async Task CheckTerminalAsync(DockerEngine engine, string container)
    {
        var exec = await engine.CreateTerminalAsync(container, ["/bin/sh"], null, Token);
        using var response = await engine.StartTerminalAsync(exec, 91, 27, Token);
        await using var stream = await response.Content.ReadAsStreamAsync(Token);
        await TypeAsync("busybox stty size\n");
        await ReadUntilAsync("27 91");
        await engine.ResizeTerminalAsync(exec, 120, 40, Token);
        await TypeAsync("busybox stty size; busybox id -u\n");
        await ReadUntilAsync("40 120\r\n0\r\n");
        await TypeAsync("exit 3\n");
        await ReadUntilAsync(null);
        using var details = await engine.InspectAsync($"exec/{exec}/json", Token);
        Assert.Equal(3, details!.RootElement.GetProperty("ExitCode").GetInt32());

        async Task TypeAsync(string keys)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(keys), Token);
            await stream.FlushAsync(Token);
        }

        async Task ReadUntilAsync(string? text)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            var seen = new StringBuilder();
            var buffer = new byte[4096];
            int read;
            while ((read = await stream.ReadAsync(buffer, limit.Token)) > 0)
            {
                seen.Append(Encoding.UTF8.GetString(buffer, 0, read));
                if (text is not null && seen.ToString().Contains(text, StringComparison.Ordinal))
                {
                    return;
                }
            }
            Assert.True(text is null, $"The shell ended before {text}: {seen}");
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
