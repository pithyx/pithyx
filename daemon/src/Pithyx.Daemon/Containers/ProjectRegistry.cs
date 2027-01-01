using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Pithyx.Daemon.Database;

namespace Pithyx.Daemon.Containers;

/// <summary>A project as the database has it.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Name">Its name, folder and Compose project.</param>
/// <param name="Wanted">Whether it should run.</param>
/// <param name="BoxAccess">Whether its networks may reach the box's own services.</param>
/// <param name="Rights">The rights an administrator granted.</param>
/// <param name="Groups">The groups an administrator set for its services.</param>
/// <param name="Shares">The ids of the shared folders it mounts.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When its file or settings changed last.</param>
public sealed record ContainerProject(
    long Id,
    string Name,
    bool Wanted,
    bool BoxAccess,
    IReadOnlyList<GrantedRight> Rights,
    IReadOnlyDictionary<string, int> Groups,
    IReadOnlyList<long> Shares,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    /// <summary>The desktop symbol it is shown with, or null.</summary>
    public string? IconSymbol { get; init; }

    /// <summary>The version of its picture, or null when it has none.</summary>
    public string? IconVersion { get; init; }
}

/// <summary>
/// The projects of <c>container_projects</c> in memory, which of them have a job running and why one could not run last.
/// A state holder without dependencies on Docker; everything that changes a project calls <see cref="ReloadAsync"/>.
/// </summary>
public sealed class ProjectRegistry(SqliteConnectionFactory connections)
{
    public const string ShowSystemSetting = "containers.show_system";

    /// <summary>How rights are written into <c>container_projects.rights</c>.</summary>
    public static JsonSerializerOptions StoredJson { get; } = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    private readonly Lock _lock = new();
    private readonly ConcurrentDictionary<long, bool> _busy = new();
    private readonly ConcurrentDictionary<long, ProjectProblem> _failures = new();
    private IReadOnlyDictionary<long, ContainerProject>? _projects;
    private bool? _showSystem;

    /// <summary>Raised after a project changed, became busy or idle, or failed.</summary>
    public event Action? Changed;

    public IReadOnlyDictionary<long, ContainerProject> Projects
    {
        get
        {
            lock (_lock)
            {
                if (_projects is { } loaded)
                {
                    return loaded;
                }
            }
            using var connection = connections.Open();
            var projects = Load(connection.Query<Row>(Select));
            lock (_lock)
            {
                return _projects ??= projects;
            }
        }
    }

    /// <summary>Whether the app shows the containers the box runs by itself, those of the store apps.</summary>
    public bool ShowSystem
    {
        get
        {
            lock (_lock)
            {
                if (_showSystem is { } known)
                {
                    return known;
                }
            }
            using var connection = connections.Open();
            var show = connection.ExecuteScalar<string?>("SELECT value FROM settings WHERE key = @key", new { key = ShowSystemSetting }) == "true";
            lock (_lock)
            {
                return _showSystem ??= show;
            }
        }
    }

    public async Task SetShowSystemAsync(bool show, CancellationToken cancellationToken)
    {
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO settings (key, value) VALUES (@key, @value) ON CONFLICT (key) DO UPDATE SET value = excluded.value",
                new { key = ShowSystemSetting, value = show ? "true" : "false" },
                cancellationToken: cancellationToken));
        }
        lock (_lock)
        {
            _showSystem = show;
        }
        Changed?.Invoke();
    }

    /// <summary>Whether Docker has to run for the projects: also for stopped ones, whose containers and output it keeps.</summary>
    public bool NeedEngine => !_busy.IsEmpty || Projects.Count > 0;

    public ContainerProject? Find(long id) => Projects.GetValueOrDefault(id);

    public bool IsBusy(long id) => _busy.ContainsKey(id);

    /// <summary>Marks a project busy for a job; false when it is busy already.</summary>
    public bool TryBegin(long id)
    {
        var begun = _busy.TryAdd(id, true);
        if (begun)
        {
            Changed?.Invoke();
        }
        return begun;
    }

    public void End(long id)
    {
        _busy.TryRemove(id, out _);
        Changed?.Invoke();
    }

    /// <summary>Why the last start of the project failed, or null.</summary>
    public ProjectProblem? FailureOf(long id) => _failures.GetValueOrDefault(id);

    /// <summary>Remembers why a project did not start, or with null that it did.</summary>
    public void SetFailure(long id, ProjectProblem? problem)
    {
        var before = _failures.GetValueOrDefault(id);
        if (before?.Code == problem?.Code && (problem is null || before!.Params.OrderBy(entry => entry.Key, StringComparer.Ordinal).SequenceEqual(problem.Params.OrderBy(entry => entry.Key, StringComparer.Ordinal))))
        {
            return;
        }
        if (problem is null)
        {
            _failures.TryRemove(id, out _);
        }
        else
        {
            _failures[id] = problem;
        }
        Changed?.Invoke();
    }

    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var projects = Load(await connection.QueryAsync<Row>(new CommandDefinition(Select, cancellationToken: cancellationToken)));
        lock (_lock)
        {
            _projects = projects;
        }
        Changed?.Invoke();
    }

    private const string Select =
        """
        SELECT id AS Id, name AS Name, wanted AS Wanted, box_access AS BoxAccess, rights AS Rights, groups AS Groups, shares AS Shares,
            created_at AS CreatedAt, updated_at AS UpdatedAt, icon_symbol AS IconSymbol, icon_version AS IconVersion
        FROM container_projects ORDER BY name
        """;

    private static Dictionary<long, ContainerProject> Load(IEnumerable<Row> rows) => rows.ToDictionary(
        row => row.Id,
        row => new ContainerProject(
            row.Id,
            row.Name,
            row.Wanted == 1,
            row.BoxAccess == 1,
            JsonSerializer.Deserialize<List<GrantedRight>>(row.Rights, StoredJson)!,
            JsonSerializer.Deserialize<Dictionary<string, int>>(row.Groups)!,
            JsonSerializer.Deserialize<List<long>>(row.Shares)!,
            DateTimeOffset.Parse(row.CreatedAt, CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(row.UpdatedAt, CultureInfo.InvariantCulture))
        {
            IconSymbol = row.IconSymbol,
            IconVersion = row.IconVersion,
        });

    private sealed class Row
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public long Wanted { get; init; }
        public long BoxAccess { get; init; }
        public string Rights { get; init; } = "[]";
        public string Groups { get; init; } = "{}";
        public string Shares { get; init; } = "[]";
        public string CreatedAt { get; init; } = "";
        public string UpdatedAt { get; init; } = "";
        public string? IconSymbol { get; init; }
        public string? IconVersion { get; init; }
    }
}
