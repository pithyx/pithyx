using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Containers;

/// <summary>A Compose file as Compose itself reads it, and the variables it uses without a value.</summary>
public sealed record NormalizedCompose(JsonObject Config, IReadOnlyList<string> MissingVariables);

/// <param name="WorkFolder">Where a file is put while Compose reads it, on a tmpfs: it may hold passwords.</param>
public sealed record ComposeConfigOptions(string WorkFolder);

/// <summary>
/// Reads the Compose files of projects with <c>docker compose config</c>, so the whole format works: variables, anchors,
/// <c>extends</c>, <c>include</c>, <c>env_file</c> and every short form come back as plain data. Compose runs as the
/// remapped root of the containers, not as root: a file could otherwise pull a secret of the box into itself through
/// <c>env_file</c> or <c>include</c>. It reads in a copy of the project's folder that links to what lies there but has the
/// given Compose file and <c>.env</c>: <c>env_file: .env</c> works before the project exists, and never gives the values
/// from before a change. In simulation <see cref="SimulatedCompose"/> reads the common forms.
/// </summary>
public sealed partial class ComposeConfig(ICommandRunner commands, DockerOptions docker, ComposeConfigOptions options)
{
    /// <summary>The largest Compose or <c>.env</c> file the box takes.</summary>
    public const int MaxCharacters = 1024 * 1024;

    private const int MaxReason = 600;

    /// <param name="project">The project's name.</param>
    /// <param name="compose">The Compose file.</param>
    /// <param name="environment">The <c>.env</c> file.</param>
    /// <param name="folder">The project's folder, which relative paths start from; it may not exist yet.</param>
    /// <param name="cancellationToken">Ends Compose.</param>
    public async Task<NormalizedCompose> ReadAsync(string project, string compose, string environment, string folder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(compose);
        ArgumentNullException.ThrowIfNull(environment);
        if (compose.Length > MaxCharacters || environment.Length > MaxCharacters)
        {
            throw Invalid("The file is larger than 1 MB.");
        }
        if (!docker.Apply)
        {
            return SimulatedCompose.Read(project, compose, environment, folder);
        }
        var work = Path.Combine(options.WorkFolder, "check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var mirror = Mirror(work, folder);
            var file = Path.Combine(mirror, ProjectRuntime.ComposeFile);
            var env = Path.Combine(mirror, ProjectRuntime.EnvironmentFile);
            await File.WriteAllTextAsync(file, compose, cancellationToken);
            await File.WriteAllTextAsync(env, environment, cancellationToken);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(work, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            var root = DockerHost.RemapBase.ToString(CultureInfo.InvariantCulture);
            var owned = await commands.RunAsync(new CommandRequest("chown", ["-R", "--no-dereference", $"{root}:{root}", work]), cancellationToken);
            if (owned.ExitCode != 0)
            {
                throw Storage.StorageCommandError.Of("chown", owned);
            }
            var result = await commands.RunAsync(
                new CommandRequest(
                    "setpriv",
                    [
                        $"--reuid={root}", $"--regid={root}", "--clear-groups", "--no-new-privs", "--",
                        "env", "-i", "HOME=/nonexistent", "PATH=/usr/bin:/bin", "LC_ALL=C.UTF-8",
                        "docker", "compose", "--project-name", project, "--project-directory", mirror, "--file", file, "--env-file", env, "config", "--format", "json",
                    ],
                    TimeSpan.FromSeconds(30),
                    SecretOutput: true),
                cancellationToken);
            if (result.ExitCode != 0)
            {
                var reason = Reason(result.StandardError, mirror);
                throw MissingEnvironmentFile(reason) is { } missing
                    ? new PithyxException(ErrorCodes.ContainersComposeEnvFileMissing, new Dictionary<string, object?> { ["file"] = missing })
                    : Invalid(reason);
            }
            var config = Parse(result.StandardOutput);
            Relocate(config, mirror, folder);
            return new NormalizedCompose(config, Missing(result.StandardError));
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>
    /// A folder that looks like the project's: links to its entries, without the Compose file and the <c>.env</c>. It lies
    /// below the work folder under the project's full path.
    /// </summary>
    public static string Mirror(string work, string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var mirror = Path.Combine(work, folder.TrimStart('/'));
        Directory.CreateDirectory(mirror);
        if (Directory.Exists(folder))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                var name = Path.GetFileName(entry);
                if (name is not (ProjectRuntime.ComposeFile or ProjectRuntime.EnvironmentFile))
                {
                    File.CreateSymbolicLink(Path.Combine(mirror, name), entry);
                }
            }
        }
        return mirror;
    }

    /// <summary>Turns the paths below the copy back into those of the project's folder.</summary>
    public static void Relocate(JsonNode? node, string mirror, string folder)
    {
        ArgumentNullException.ThrowIfNull(mirror);
        ArgumentNullException.ThrowIfNull(folder);
        // ../data starts next to the project's folder, so everything below the work folder moves, not only the copy.
        var work = mirror[..^folder.Length];
        switch (node)
        {
            case JsonObject map:
                foreach (var (name, value) in map.ToList())
                {
                    if (Moved(value) is { } path)
                    {
                        map[name] = path;
                    }
                    else
                    {
                        Relocate(value, mirror, folder);
                    }
                }
                break;
            case JsonArray list:
                for (var index = 0; index < list.Count; index++)
                {
                    if (Moved(list[index]) is { } path)
                    {
                        list[index] = path;
                    }
                    else
                    {
                        Relocate(list[index], mirror, folder);
                    }
                }
                break;
        }

        string? Moved(JsonNode? value) =>
            value is JsonValue text && text.TryGetValue<string>(out var path) && path.StartsWith(work + "/", StringComparison.Ordinal) ? path[work.Length..] : null;
    }

    /// <summary>The file of an <c>env_file</c> that does not exist, from Compose's <c>env file (path) not found</c>.</summary>
    public static string? MissingEnvironmentFile(string reason) =>
        MissingFile().Match(reason) is { Success: true } match ? match.Groups[1].Value : null;

    public static PithyxException Invalid(string reason) =>
        new(ErrorCodes.ContainersComposeInvalid, new Dictionary<string, object?> { ["reason"] = reason });

    /// <summary>The variables Compose warned about: <c>The "TAG" variable is not set. Defaulting to a blank string.</c></summary>
    public static IReadOnlyList<string> Missing(string standardError) =>
        [.. MissingVariable().Matches(standardError).Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>What Compose said went wrong: its output without the warnings and without the temporary folder's path.</summary>
    public static string Reason(string standardError, string work)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        var lines = standardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("time=", StringComparison.Ordinal))
            .Select(line => line.Replace(work + "/", "", StringComparison.Ordinal));
        var text = string.Join('\n', lines);
        return text.Length <= MaxReason ? text : text[..MaxReason];
    }

    private static JsonObject Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? throw Invalid("Compose gave no object.");
        }
        catch (JsonException)
        {
            throw Invalid("Compose gave no valid answer.");
        }
    }

    [GeneratedRegex("^env file (.+?) not found: ", RegexOptions.CultureInvariant)]
    private static partial Regex MissingFile();

    // logfmt escapes the quotes around the name.
    [GeneratedRegex(@"The \\?""([^""\\]+)\\?"" variable is not set", RegexOptions.CultureInvariant)]
    private static partial Regex MissingVariable();
}
