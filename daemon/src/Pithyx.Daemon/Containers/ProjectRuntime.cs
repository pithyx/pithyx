using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files;
using Pithyx.Daemon.Jobs;
using Pithyx.Daemon.Shares;
using Pithyx.Daemon.Storage;

namespace Pithyx.Daemon.Containers;

/// <param name="MountRoot">Where the shared folders of running projects are mounted, by project.</param>
public sealed record ProjectRuntimeOptions(string MountRoot);

/// <summary>A project's Compose file as read from its folder, with what it asks for.</summary>
public sealed record ProjectReading(NormalizedCompose Compose, IReadOnlyList<ProjectBind> Binds, IReadOnlyList<ProjectRight> Rights);

/// <summary>
/// Runs projects on Docker (#522, D447). A start reads the file with Compose, checks its rights and shared folders, brings
/// the images in, mounts the shared folders for the containers' groups, writes the rewritten file to <c>run/</c> and runs
/// <c>docker compose up</c>; Compose makes only the containers again that changed. In simulation the containers are made up.
/// </summary>
public sealed partial class ProjectRuntime(
    DockerHost host,
    DockerEngine engine,
    DockerOptions options,
    ProjectRuntimeOptions runtime,
    ICommandRunner commands,
    ComposeConfig compose,
    ProjectStorage storage,
    ContainerStates states,
    ProjectRegistry projects,
    SqliteConnectionFactory connections,
    PoolInventory pools,
    SystemFiles files,
    TimeProvider time,
    ILogger<ProjectRuntime> logger)
{
    public const string ComposeFile = "compose.yaml";
    public const string EnvironmentFile = ".env";

    /// <summary>The rewritten file in <c>run/</c>.</summary>
    public const string RunFile = "compose.json";

    /// <summary>The mounts of shared folders the rewritten file needs, which have to be there before Docker starts.</summary>
    public const string MountsFile = "mounts.json";

    /// <summary>How long a container gets to stop before it is killed.</summary>
    public const int StopSeconds = 30;

    private static readonly TimeSpan _upTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan _stopTimeout = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions _json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const int MaxReason = 500;

    public static string FilesOf(string root) => Path.Combine(root, ProjectRewriter.FilesFolder);

    /// <summary>The shared folders a project may mount without a right: not the homes, which belong to one user, and not the system's own views.</summary>
    public async Task<IReadOnlyList<ProjectShare>> SharesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return [.. await connection.QueryAsync<ProjectShare>(new CommandDefinition(
            "SELECT id AS Id, name AS Name, path AS Path, read_gid AS ReadGid, write_gid AS WriteGid FROM shares WHERE home = 0 AND system IS NULL", cancellationToken: cancellationToken))];
    }

    /// <summary>Reads a file that is not saved yet, with relative paths from the project's folder.</summary>
    public async Task<ProjectReading> ReadAsync(string name, string text, string environment, string folder, CancellationToken cancellationToken)
    {
        var normalized = await compose.ReadAsync(name, text, environment, folder, cancellationToken);
        ProjectFile.RequireRunnable(normalized.Config);
        var binds = ProjectFile.Binds(normalized.Config, folder, await SharesAsync(cancellationToken));
        return new ProjectReading(normalized, binds, ProjectFile.Rights(normalized.Config, binds, folder));
    }

    /// <summary>
    /// The first shared folder among <paramref name="shareIds"/> that cannot be reached now, as the problem of a project that
    /// mounts it; null when all are there.
    /// </summary>
    public async Task<ProjectProblem?> ShareProblemAsync(IReadOnlyList<long> shareIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(shareIds);
        if (shareIds.Count == 0)
        {
            return null;
        }
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<(long Id, string Name, string? Dataset)>(new CommandDefinition(
            "SELECT id, name, dataset FROM shares WHERE id IN @shareIds ORDER BY name", new { shareIds }, cancellationToken: cancellationToken));
        foreach (var (_, name, dataset) in rows)
        {
            if (ShareAvailability.Reason(dataset, pools.Current, pools.Available) is { } reason)
            {
                return new ProjectProblem(ErrorCodes.ContainersProjectShareUnavailable, new Dictionary<string, object?> { ["share"] = name, ["reason"] = reason });
            }
        }
        return null;
    }

    /// <summary>
    /// Starts a project as its files and settings say now, or applies a change to a running one. Returns the shared folders
    /// it mounts.
    /// </summary>
    public async Task<IReadOnlyList<long>> StartAsync(string pool, ContainerProject project, Action<JobProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        storage.RequirePool(pool);
        var root = RequireRoot(pool, project.Name);
        var folder = FilesOf(root);
        var (text, environment) = await ReadFilesAsync(root, cancellationToken);
        var reading = await ReadAsync(project.Name, text, environment, folder, cancellationToken);
        if (ProjectFile.Missing(reading.Rights, project.Rights) is { Count: > 0 } missing)
        {
            throw RightsRequired(missing);
        }
        var shareIds = reading.Binds.Where(bind => bind.Share is not null).Select(bind => bind.Share!.Id).Distinct().Order().ToList();
        if (await ShareProblemAsync(shareIds, cancellationToken) is { } problem)
        {
            throw new PithyxException(problem.Code, problem.Params);
        }
        var config = reading.Compose.Config;
        if (!options.Apply)
        {
            Simulate(project, config);
            return shareIds;
        }
        progress?.Invoke(new JobProgress(0, 3, 0, 0, "docker"));
        await host.EnsureRunningAsync(pool, cancellationToken);
        await ImagesAsync(config, progress, cancellationToken);

        var groups = await GroupsAsync(project, config, reading.Binds, cancellationToken);
        var run = ProjectRewriter.Rewrite(config, reading.Binds, new ProjectHost(project.Id, project.Name, root, MountRootOf(project.Id), groups, project.OutputMb ?? projects.OutputMb));
        await FoldersAsync(root, run, cancellationToken);
        // Secrets and configs are mounted as they are, so a link in them must not lead anywhere else either.
        foreach (var file in reading.Binds.Where(bind => bind is { Index: < 0, Place: MountPlace.Project or MountPlace.Share } && Path.Exists(bind.Source)))
        {
            RequireInside(file.Source, file.Share?.Path ?? folder);
        }
        var folderOfRun = Path.Combine(root, ProjectRewriter.RunFolder);
        await WriteAsync(Path.Combine(folderOfRun, MountsFile), JsonSerializer.Serialize(run.Shares, _json), cancellationToken);
        await WriteAsync(Path.Combine(folderOfRun, RunFile), run.Config.ToJsonString(_json), cancellationToken);
        await MountAsync(run.Shares, cancellationToken);
        await host.AllowBoxAsync(run.Bridges, project.BoxAccess, cancellationToken);

        progress?.Invoke(new JobProgress(2, 3, 0, 0, "start"));
        await ComposeAsync(project.Name, folderOfRun, _upTimeout, ["up", "--detach", "--remove-orphans", "--timeout", StopSeconds.ToString(CultureInfo.InvariantCulture)], cancellationToken);
        // Mounts of an earlier version of the file, which no container has any more.
        await UnmountAsync(project.Id, run.Shares.Select(share => share.Mount).ToHashSet(StringComparer.Ordinal), cancellationToken);
        progress?.Invoke(new JobProgress(3, 3, 0, 0, null));
        await File.WriteAllTextAsync(StartedMark(project.Id), "", cancellationToken);
        LogStarted(project.Name);
        return shareIds;
    }

    /// <summary>Whether the project was started since the box came up and not stopped again; a tmpfs remembers it beyond the daemon.</summary>
    public bool WasStarted(long id) => File.Exists(StartedMark(id));

    /// <summary>Stops a project's containers and takes its mounts away; the containers stay with their output.</summary>
    public async Task StopAsync(string? pool, ContainerProject project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!options.Apply)
        {
            var now = time.GetUtcNow();
            states.Simulate(project.Id, [.. states.Of(project.Id).Select(container => container with { State = "exited", ExitCode = 0, Health = null, FinishedAt = now })]);
            return;
        }
        if (await engine.PingAsync(cancellationToken))
        {
            await ComposeAsync(project.Name, RunFolderOf(pool, project.Name), _stopTimeout, ["stop", "--timeout", StopSeconds.ToString(CultureInfo.InvariantCulture)], cancellationToken);
            LogStopped(project.Name);
        }
        File.Delete(StartedMark(project.Id));
        await UnmountAsync(project.Id, null, cancellationToken);
    }

    /// <summary>Starts, stops or restarts one container; what one of a stopped project mounts is there first.</summary>
    /// <param name="pool">The app pool.</param>
    /// <param name="project">The project the container belongs to, or null.</param>
    /// <param name="container">The container.</param>
    /// <param name="action"><c>start</c>, <c>stop</c> or <c>restart</c>.</param>
    /// <param name="cancellationToken">Ends the wait for Docker.</param>
    public async Task ControlAsync(string? pool, ContainerProject? project, ContainerInfo container, string action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(container);
        if (!options.Apply)
        {
            var now = time.GetUtcNow();
            var next = action == "stop"
                ? container with { State = "exited", ExitCode = 0, Health = null, FinishedAt = now }
                : container with { State = "running", ExitCode = null, StartedAt = now, FinishedAt = null };
            states.Set(true, [.. states.All.Select(known => known.Id == container.Id ? next : known)]);
            return;
        }
        if (action != "stop" && project is not null && pool is not null)
        {
            await PrepareAsync(pool, project, cancellationToken);
        }
        try
        {
            await engine.ControlAsync(container.Id, action == "start" ? action : $"{action}?t={StopSeconds.ToString(CultureInfo.InvariantCulture)}", cancellationToken);
        }
        catch (DockerEngineException exception)
        {
            throw new PithyxException(ErrorCodes.ContainersContainerCommandFailed, new Dictionary<string, object?> { ["name"] = container.Name, ["reason"] = Shorten(exception.Message) });
        }
    }

    /// <summary>Removes a project's containers and networks; its volumes are folders of its dataset, so only their names go.</summary>
    public async Task RemoveAsync(string? pool, ContainerProject project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!options.Apply)
        {
            states.Simulate(project.Id, []);
            return;
        }
        if (await engine.PingAsync(cancellationToken))
        {
            await ComposeAsync(project.Name, RunFolderOf(pool, project.Name), _stopTimeout, ["down", "--volumes", "--remove-orphans", "--timeout", StopSeconds.ToString(CultureInfo.InvariantCulture)], cancellationToken);
        }
        File.Delete(StartedMark(project.Id));
        await UnmountAsync(project.Id, null, cancellationToken);
    }

    /// <summary>
    /// Mounts the shared folders of a project as its last start left them, before Docker brings its containers up by itself.
    /// A shared folder that is not there is left out: Docker then refuses that container instead of writing into an empty folder.
    /// </summary>
    public async Task PrepareAsync(string pool, ContainerProject project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!options.Apply || RunFolderOf(pool, project.Name) is not { } run || !File.Exists(Path.Combine(run, MountsFile)))
        {
            return;
        }
        var mounts = JsonSerializer.Deserialize<List<ShareMount>>(await File.ReadAllTextAsync(Path.Combine(run, MountsFile), cancellationToken), _json) ?? [];
        foreach (var mount in mounts)
        {
            if (await ShareProblemAsync([mount.ShareId], cancellationToken) is not null)
            {
                continue;
            }
            try
            {
                await MountAsync([mount], cancellationToken);
            }
            catch (PithyxException exception)
            {
                LogMountFailed(exception, project.Name, mount.Source);
            }
        }
    }

    /// <summary>
    /// The Compose file and the <c>.env</c> of a project. A container may be able to write there, so a link that leads out of
    /// the folder is refused: the box would read one of its own files into the project.
    /// </summary>
    public static async Task<(string Compose, string Environment)> ReadFilesAsync(string root, CancellationToken cancellationToken)
    {
        var folder = FilesOf(root);
        return (
            await ReadInsideAsync(folder, ComposeFile, cancellationToken) ?? throw new PithyxException(ErrorCodes.ContainersProjectFilesMissing),
            await ReadInsideAsync(folder, EnvironmentFile, cancellationToken) ?? "");
    }

    private static async Task<string?> ReadInsideAsync(string folder, string name, CancellationToken cancellationToken)
    {
        try
        {
            using var root = LinuxFs.OpenRoot(folder);
            using var handle = LinuxFs.OpenBeneath(root, name, LinuxFs.ReadOnly | LinuxFs.NonBlocking);
            if (LinuxFs.Stat(handle, "").Kind != FsKind.File)
            {
                throw Outside(Path.Combine(folder, name));
            }
            if (RandomAccess.GetLength(handle) > 4L * ComposeConfig.MaxCharacters)
            {
                throw ComposeConfig.Invalid($"The file {name} is larger than 1 MB.");
            }
            using var reader = new StreamReader(new FileStream(handle, FileAccess.Read));
            return await reader.ReadToEndAsync(cancellationToken);
        }
        catch (FsError error) when (error.Errno == LinuxFs.ENOENT)
        {
            return null;
        }
        catch (FsError error) when (error.Errno is LinuxFs.EXDEV or LinuxFs.ELOOP)
        {
            throw Outside(Path.Combine(folder, name));
        }
    }

    /// <summary>Writes the Compose file and the <c>.env</c>, readable only for the box and the containers' root.</summary>
    public async Task WriteFilesAsync(string root, string text, string environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var folder = FilesOf(root);
        var file = Path.Combine(folder, ComposeFile);
        var env = Path.Combine(folder, EnvironmentFile);
        await WriteAsync(file, text, cancellationToken);
        var owned = new List<string> { folder, file };
        if (environment.Length > 0)
        {
            await WriteAsync(env, environment, cancellationToken);
            owned.Add(env);
        }
        else
        {
            File.Delete(env);
        }
        await OwnAsync(owned, DockerHost.RemapBase, cancellationToken);
    }

    public static PithyxException RightsRequired(IReadOnlyList<ProjectRight> missing)
    {
        ArgumentNullException.ThrowIfNull(missing);
        return new(ErrorCodes.ContainersProjectRightsRequired, new Dictionary<string, object?> { ["rights"] = string.Join(", ", missing.Select(right => right.Right)) });
    }

    private string RequireRoot(string pool, string name) =>
        storage.RootOf(pool, name) ?? throw new PithyxException(ErrorCodes.ContainersProjectFilesMissing);

    private string? RunFolderOf(string? pool, string name) =>
        pool is not null && storage.RootOf(pool, name) is { } root ? Path.Combine(root, ProjectRewriter.RunFolder) : null;

    private string MountRootOf(long id) => Path.Combine(runtime.MountRoot, id.ToString(CultureInfo.InvariantCulture));

    private string StartedMark(long id) => MountRootOf(id) + ".started";

    /// <summary>Brings in the images that are missing, and those whose service asks for a pull at every start.</summary>
    private async Task ImagesAsync(JsonObject config, Action<JobProgress>? progress, CancellationToken cancellationToken)
    {
        var wanted = ProjectFile.Services(config)
            .Where(entry => ProjectFile.Text(entry.Service["pull_policy"]) != "never")
            .GroupBy(entry => (Image: ProjectFile.Text(entry.Service["image"])!, Platform: ProjectFile.Text(entry.Service["platform"])))
            .Select(group => (group.Key.Image, group.Key.Platform, Always: group.Any(entry => ProjectFile.Text(entry.Service["pull_policy"]) == "always")));
        foreach (var (image, platform, always) in wanted)
        {
            if (!always && await engine.ImageIdAsync(image, cancellationToken) is not null)
            {
                continue;
            }
            progress?.Invoke(new JobProgress(1, 3, 0, 0, image));
            try
            {
                await engine.PullAsync(image, platform, (done, total) => progress?.Invoke(new JobProgress(1, 3, done, total, image)), cancellationToken);
            }
            catch (DockerEngineException exception)
            {
                LogPullFailed(exception, image);
                throw new PithyxException(ErrorCodes.ContainersImagePullFailed, new Dictionary<string, object?> { ["image"] = Shorten(image), ["reason"] = Shorten(exception.Message) });
            }
        }
    }

    private async Task<IReadOnlyDictionary<string, int>> GroupsAsync(ContainerProject project, JsonObject config, IReadOnlyList<ProjectBind> binds, CancellationToken cancellationToken)
    {
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, service) in ProjectFile.Services(config).Where(entry => binds.Any(bind => bind.Service == entry.Name && bind.Share is not null)))
        {
            using var image = await engine.InspectAsync($"images/{Uri.EscapeDataString(ProjectFile.Text(service["image"])!)}/json", cancellationToken);
            var user = image?.RootElement.GetProperty("Config").TryGetProperty("User", out var value) == true ? value.GetString() : null;
            groups[name] = ProjectFile.GroupOf(service, project.Groups.TryGetValue(name, out var chosen) ? chosen : null, user);
        }
        return groups;
    }

    /// <summary>
    /// Makes the folders of new volumes and of relative mounts that are missing, owned by the containers' root, as Docker
    /// does. A path that leads out of the project's folder through a link is refused: a container could have made the link.
    /// </summary>
    private async Task FoldersAsync(string root, ProjectRun run, CancellationToken cancellationToken)
    {
        foreach (var (folder, owner) in run.Volumes)
        {
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
                await OwnAsync([folder], owner, cancellationToken);
            }
        }
        foreach (var path in run.Folders)
        {
            if (!Path.Exists(path))
            {
                var made = new List<string>();
                for (var current = path; !Path.Exists(current); current = Path.GetDirectoryName(current)!)
                {
                    made.Add(current);
                }
                RequireInside(Path.GetDirectoryName(made[^1])!, FilesOf(root));
                Directory.CreateDirectory(path);
                await OwnAsync(made, DockerHost.RemapBase, cancellationToken);
            }
            RequireInside(path, FilesOf(root));
        }
    }

    private static void RequireInside(string path, string folder)
    {
        if (!FsPath.IsSameOrInside(LinuxFs.RealPath(path) ?? "", LinuxFs.RealPath(folder) ?? folder))
        {
            throw Outside(path);
        }
    }

    private static PithyxException Outside(string path) =>
        new(ErrorCodes.ContainersProjectFolderOutside, new Dictionary<string, object?> { ["path"] = path });

    private async Task MountAsync(IReadOnlyList<ShareMount> mounts, CancellationToken cancellationToken)
    {
        if (mounts.Count == 0)
        {
            return;
        }
        var table = MountTable.ParseMountInfo(await File.ReadAllTextAsync(files.MountInfo, cancellationToken));
        var present = table.Select(mount => mount.Target).ToHashSet(StringComparer.Ordinal);
        await using var connection = await connections.OpenAsync(cancellationToken);
        foreach (var mount in mounts.Where(mount => !present.Contains(mount.Mount)))
        {
            var share = await connection.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT path FROM shares WHERE id = @ShareId", new { mount.ShareId }, cancellationToken: cancellationToken));
            if (share is null || !Directory.Exists(mount.Source) && !File.Exists(mount.Source))
            {
                throw new PithyxException(ErrorCodes.ContainersProjectFolderMissing, new Dictionary<string, object?> { ["path"] = mount.Source });
            }
            RequireInside(mount.Source, share);
            if (Directory.Exists(mount.Source))
            {
                Directory.CreateDirectory(mount.Mount);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(mount.Mount)!);
                await File.WriteAllTextAsync(mount.Mount, "", cancellationToken);
            }
            // With the datasets inside the folder, or a container would find them empty. As a slave, or unmounting them here
            // would unmount the originals too.
            var result = await commands.RunAsync(
                new CommandRequest("mount", ["--rbind", "--make-rslave", .. mount.MapOption is { } map ? new[] { "-o", map } : [], "--", mount.Source, mount.Mount]), cancellationToken);
            if (result.ExitCode != 0)
            {
                throw StorageCommandError.Of("mount", result);
            }
        }
    }

    /// <summary>Unmounts a project's shared folders except <paramref name="keep"/>, and removes the empty folders.</summary>
    private async Task UnmountAsync(long id, HashSet<string>? keep, CancellationToken cancellationToken)
    {
        var root = MountRootOf(id);
        if (!Directory.Exists(root))
        {
            return;
        }
        var mounts = MountTable.ParseMountInfo(await File.ReadAllTextAsync(files.MountInfo, cancellationToken));
        foreach (var mount in mounts.Where(mount => mount.Target.StartsWith(root + "/", StringComparison.Ordinal) && keep?.Any(kept => FsPath.IsSameOrInside(mount.Target, kept)) != true).Reverse())
        {
            if ((await commands.RunAsync(new CommandRequest("umount", ["--", mount.Target]), cancellationToken)).ExitCode != 0)
            {
                await commands.RunAsync(new CommandRequest("umount", ["--lazy", "--", mount.Target]), cancellationToken);
            }
        }
        foreach (var entry in Directory.EnumerateFileSystemEntries(root).Where(entry => keep?.Contains(entry) != true))
        {
            try
            {
                // Never recursive: an entry that still shows a shared folder is busy or not empty and stays.
                if (Directory.Exists(entry))
                {
                    Directory.Delete(entry);
                }
                else if (new FileInfo(entry).Length == 0)
                {
                    File.Delete(entry);
                }
            }
            catch (IOException exception)
            {
                LogLeftover(exception, entry);
            }
        }
        if (keep is null && !Directory.EnumerateFileSystemEntries(root).Any())
        {
            Directory.Delete(root);
        }
    }

    private async Task ComposeAsync(string name, string? run, TimeSpan timeout, IReadOnlyList<string> command, CancellationToken cancellationToken)
    {
        var arguments = run is not null && File.Exists(Path.Combine(run, RunFile))
            ? AppBackendRuntime.Compose(name, run, [.. command])
            : ["compose", "--project-name", name, "--env-file", "/dev/null", "--progress", "plain", .. command];
        var result = await commands.RunAsync(new CommandRequest("docker", arguments, timeout), cancellationToken);
        if (result.ExitCode != 0)
        {
            LogComposeFailed(name, command[0], result.ExitCode);
            if (TakenPort(result.StandardError) is { } port)
            {
                throw new PithyxException(ErrorCodes.ContainersPortTaken, new Dictionary<string, object?> { ["port"] = port });
            }
            throw new PithyxException(ErrorCodes.ContainersProjectCommandFailed, new Dictionary<string, object?> { ["exitCode"] = result.ExitCode, ["reason"] = Reason(result.StandardError) });
        }
    }

    /// <summary>
    /// Why Compose failed: its last lines without the progress of the containers, for example
    /// <c>Error response from daemon: driver failed programming external connectivity ... port is already allocated</c>.
    /// </summary>
    public static string Reason(string standardError)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        var lines = standardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("time=", StringComparison.Ordinal)
                && !(line.Split(' ')[0] is "Container" or "Network" or "Volume" && !line.Contains(" Error", StringComparison.Ordinal)))
            .ToList();
        return Shorten(string.Join('\n', lines.TakeLast(3)));
    }

    /// <summary>The port of the box that something else has already, when that is why Docker did not start a container.</summary>
    public static int? TakenPort(string standardError) =>
        PortTaken().Match(standardError) is { Success: true } match ? int.Parse(match.Groups["port"].Value, CultureInfo.InvariantCulture) : null;

    [GeneratedRegex(@"(?:listen (?:tcp|udp)[46]? \S*:(?<port>\d{1,5}): bind: address already in use|Bind for \S*:(?<port>\d{1,5}) failed: port is already allocated)", RegexOptions.CultureInvariant)]
    private static partial Regex PortTaken();

    private async Task OwnAsync(IReadOnlyList<string> paths, long owner, CancellationToken cancellationToken)
    {
        if (!options.Apply)
        {
            return;
        }
        var result = await commands.RunAsync(
            new CommandRequest("chown", ["--no-dereference", string.Create(CultureInfo.InvariantCulture, $"{owner}:{owner}"), "--", .. paths]), cancellationToken);
        if (result.ExitCode != 0)
        {
            throw StorageCommandError.Of("chown", result);
        }
    }

    /// <summary>Writes through a temporary file, readable only for its owner: it may hold passwords.</summary>
    private static async Task WriteAsync(string path, string content, CancellationToken cancellationToken)
    {
        var temporary = path + ".pithyx-new";
        File.Delete(temporary);
        var creation = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (OperatingSystem.IsLinux())
        {
            creation.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        await using (var writer = new StreamWriter(temporary, creation))
        {
            await writer.WriteAsync(content.AsMemory(), cancellationToken);
        }
        File.Move(temporary, path, overwrite: true);
    }

    private void Simulate(ContainerProject project, JsonObject config)
    {
        var now = time.GetUtcNow();
        states.Simulate(project.Id, [.. ProjectFile.Services(config).Select(entry => new ContainerInfo(
            $"{project.Id}-{entry.Name}",
            ProjectFile.Text(entry.Service["container_name"]) ?? $"{project.Name}-{entry.Name}-1",
            ProjectFile.Text(entry.Service["image"])!,
            project.Id,
            entry.Name,
            null,
            "running",
            entry.Service["healthcheck"] is null ? null : "healthy",
            null,
            0,
            now,
            null,
            ProjectFile.Ports(entry.Service),
            now))]);
    }

    private static string Shorten(string value) => value.Length <= MaxReason ? value : value[..MaxReason];

    [LoggerMessage(Level = LogLevel.Information, Message = "Started the project {Project}")]
    private partial void LogStarted(string project);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopped the project {Project}")]
    private partial void LogStopped(string project);

    [LoggerMessage(Level = LogLevel.Warning, Message = "docker compose {Command} for the project {Project} ended with {ExitCode}")]
    private partial void LogComposeFailed(string project, string command, int exitCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Downloading the image {Image} failed")]
    private partial void LogPullFailed(Exception exception, string image);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mounting {Source} for the project {Project} failed")]
    private partial void LogMountFailed(Exception exception, string project, string source);

    [LoggerMessage(Level = LogLevel.Information, Message = "The mount folder {Folder} is still in use and stays for now")]
    private partial void LogLeftover(Exception exception, string folder);
}
