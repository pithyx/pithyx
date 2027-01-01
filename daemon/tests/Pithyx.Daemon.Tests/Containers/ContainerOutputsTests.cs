using System.Buffers.Binary;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Logs;
using Pithyx.Daemon.Realtime;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>The output of containers against an Engine that only knows their logs, on a Unix socket as the real one.</summary>
public sealed class ContainerOutputsTests : IAsyncLifetime
{
    private static readonly DateTimeOffset _start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("pithyx-output-").FullName;
    private readonly List<(DateTimeOffset At, string Text)> _log = [];
    private readonly List<string> _queries = [];
    private readonly SemaphoreSlim _follows = new(0);
    private readonly ContainerStates _states = new();
    private TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private System.Threading.Channels.Channel<string> _live = System.Threading.Channels.Channel.CreateUnbounded<string>();
    private WebApplication? _engineHost;
    private DockerEngine? _engine;
    private ContainerOutputs? _outputs;
    private SqliteConnectionFactory? _connections;
    private ProjectRegistry? _projects;
    private LogStore? _logs;
    private TopicHub? _hub;
    private bool _unreadable;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ContainerOutputs Outputs => _outputs!;

    public async ValueTask InitializeAsync()
    {
        var options = new DockerOptions(Apply: true, SocketPath: Path.Combine(_folder, "docker.sock"));
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenUnixSocket(options.SocketPath));
        _engineHost = builder.Build();
        _engineHost.MapGet("/{version}/containers/{id}/json", () => Results.Text("""{"Config":{"Tty":false}}""", "application/json"));
        _engineHost.MapGet("/{version}/containers/{id}/logs", LogsAsync);
        await _engineHost.StartAsync(Token);
        _engine = new DockerEngine(options);
        _hub = new TopicHub(new TopicRegistry([ContainerOutputs.Definition]), TimeProvider.System, Options.Create(new JsonOptions()), NullLogger<TopicHub>.Instance);
        _connections = new SqliteConnectionFactory(Path.Combine(_folder, "pithyx.db"));
        await new MigrationRunner(_connections, TimeProvider.System, NullLogger<MigrationRunner>.Instance).RunAsync(Migration.Embedded(), Token);
        _projects = new ProjectRegistry(_connections);
        _logs = new LogStore(_folder);
        _outputs = NewOutputs(options);
        _states.Set(true, [Container("running")]);
    }

    public async ValueTask DisposeAsync()
    {
        _live.Writer.TryComplete();
        if (_outputs is not null)
        {
            await _outputs.StopAsync(CancellationToken.None);
            _outputs.Dispose();
        }
        _logs?.Dispose();
        _engine?.Dispose();
        if (_engineHost is not null)
        {
            await _engineHost.DisposeAsync();
        }
        _follows.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task APageIsTheNewestLinesAndTheNextOneGoesOnBeforeIt()
    {
        Fill(10);

        var newest = await Outputs.PageAsync("c1", null, null, null, 4, Token);
        var older = await Outputs.PageAsync("c1", newest.Lines[0].At, null, null, 4, Token);
        var oldest = await Outputs.PageAsync("c1", older.Lines[0].At, null, null, 4, Token);

        Assert.Equal(["line 7", "line 8", "line 9", "line 10"], newest.Lines.Select(line => line.Text));
        Assert.Equal(["line 3", "line 4", "line 5", "line 6"], older.Lines.Select(line => line.Text));
        Assert.Equal(["line 1", "line 2"], oldest.Lines.Select(line => line.Text));
        Assert.Equal([true, true, false], [newest.More, older.More, oldest.More]);
        // The newest page reads only its own lines from Docker, not the whole log.
        Assert.Contains("tail=5", _queries[0], StringComparison.Ordinal);
        Assert.DoesNotContain("tail", _queries[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASearchAndLevelsLookThroughTheWholeOutput()
    {
        Fill(300);
        _log[4] = (_log[4].At, "ERROR the Disk is full");
        _log[9] = (_log[9].At, "WARN disk slow");

        var search = await Outputs.PageAsync("c1", null, "DISK", null, 100, Token);
        var errors = await Outputs.PageAsync("c1", null, "disk", new HashSet<LogLevelName> { LogLevelName.Error }, 100, Token);

        Assert.Equal(["ERROR the Disk is full", "WARN disk slow"], search.Lines.Select(line => line.Text));
        Assert.Equal("ERROR the Disk is full", Assert.Single(errors.Lines).Text);
        Assert.False(search.More);
    }

    [Fact]
    public async Task TheFileHasEveryLineWithItsTime()
    {
        Fill(2);
        using var stream = new MemoryStream();

        await Outputs.WriteTextAsync("c1", stream, Token);

        Assert.Equal("2027-01-01T12:00:01.000Z line 1\n2027-01-01T12:00:02.000Z line 2\n", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public async Task ContainersThatAreGoneOrKeepNoOutputSaySo()
    {
        var gone = await Assert.ThrowsAsync<PithyxException>(() => Outputs.PageAsync("other", null, null, null, 10, Token));
        _unreadable = true;
        var unreadable = await Assert.ThrowsAsync<PithyxException>(() => Outputs.PageAsync("c1", null, null, null, 10, Token));

        Assert.Equal(ErrorCodes.ContainersContainerNotFound, gone.Code);
        Assert.Equal(ErrorCodes.ContainersOutputUnreadable, unreadable.Code);
    }

    [Fact]
    public async Task LinesArriveLiveWhileSomebodyLooksAndAfterARestart()
    {
        await Outputs.StartAsync(Token);
        var connection = Connect();
        await _hub!.SubscribeAsync(connection, "s", ContainerOutputs.TopicOf("c1"), Token);
        await FollowedAsync();

        _live.Writer.TryWrite("first");
        Assert.Equal(["first"], await NextAsync(connection));

        // The container restarts: Docker ends the answer, and the box asks again.
        var before = _live;
        _live = System.Threading.Channels.Channel.CreateUnbounded<string>();
        before.Writer.Complete();
        await FollowedAsync();
        _live.Writer.TryWrite("second");
        Assert.Equal(["second"], await NextAsync(connection));

        // Nobody looks any more: the box lets go of Docker's answer.
        _hub.Unsubscribe(connection, "u", ContainerOutputs.TopicOf("c1"));
        await _ended.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);

        // And again for the next one who looks.
        await _hub.SubscribeAsync(connection, "s2", ContainerOutputs.TopicOf("c1"), Token);
        await FollowedAsync();
        _live.Writer.TryWrite("third");
        Assert.Equal(["third"], await NextAsync(connection));
    }

    [Fact]
    public async Task AFloodKeepsTheNewestLinesAndCountsTheRest()
    {
        await Outputs.StartAsync(Token);
        var connection = Connect();
        for (var line = 1; line <= 700; line++)
        {
            _live.Writer.TryWrite("line " + line.ToString(CultureInfo.InvariantCulture));
        }
        await _hub!.SubscribeAsync(connection, "s", ContainerOutputs.TopicOf("c1"), Token);

        var (lines, skipped) = (new List<string>(), 0);
        while (lines.Count + skipped < 700)
        {
            var added = await EventAsync(connection);
            lines.AddRange(Texts(added));
            skipped += added.GetProperty("skipped").GetInt32();
        }

        Assert.Equal("line 700", lines[^1]);
        Assert.Equal(700, lines.Count + skipped);
    }

    [Fact]
    public void OnlyAdministratorsSubscribeAndOnlyToOneContainer()
    {
        Assert.True(ContainerOutputs.Definition.ExactOnly);
        Assert.True(ContainerOutputs.Definition.IsAllowed(Admin(), ContainerOutputs.TopicOf("c1")));
        Assert.False(ContainerOutputs.Definition.IsAllowed(new ClaimsPrincipal(new ClaimsIdentity("test")), ContainerOutputs.TopicOf("c1")));
    }

    [Fact]
    public async Task ClearedOutputStaysHiddenAlsoAfterARestartOfTheDaemon()
    {
        Fill(3);
        await Outputs.ClearAsync("c1", Token);
        _log.Add((DateTimeOffset.UtcNow.AddSeconds(1), "after"));

        Assert.Equal(["after"], (await Outputs.PageAsync("c1", null, null, null, 10, Token)).Lines.Select(line => line.Text));
        using var restarted = NewOutputs(new DockerOptions(Apply: true, SocketPath: Path.Combine(_folder, "docker.sock")));
        Assert.Equal(["after"], (await restarted.PageAsync("c1", null, null, null, 10, Token)).Lines.Select(line => line.Text));
    }

    [Fact]
    public async Task TheLogCenterTakesTheOutputOnlyOfProjectsThatWantIt()
    {
        await using (var connection = await _connections!.OpenAsync(Token))
        {
            await connection.ExecuteAsync("INSERT INTO container_projects (id, name, wanted, output_to_logs, created_at, updated_at) VALUES (1, 'media', 1, 0, '2027-01-01T00:00:00Z', '2027-01-01T00:00:00Z')");
        }
        await _projects!.ReloadAsync(Token);
        await Outputs.StartAsync(Token);
        Assert.False(await _follows.WaitAsync(TimeSpan.FromMilliseconds(300), Token));

        await using (var connection = await _connections.OpenAsync(Token))
        {
            await connection.ExecuteAsync("UPDATE container_projects SET output_to_logs = 1");
        }
        await _projects.ReloadAsync(Token);
        await FollowedAsync();
        for (var line = 1; line <= 150; line++)
        {
            _live.Writer.TryWrite("ERROR line " + line.ToString(CultureInfo.InvariantCulture));
        }

        var entries = new List<PendingLogEntry>();
        while (entries.Count == 0 || entries[^1].Message != "ERROR line 150")
        {
            entries.Add(await _logs!.Pending.ReadAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token));
        }
        Assert.All(entries, entry => Assert.Equal("project/media", entry.Source));
        Assert.All(entries, entry => Assert.Equal("web-1", entry.Data!["container"]));
        // What was too much at once is counted, never lost in silence.
        var left = entries.Where(entry => entry.Level == LogLevelName.Warn).Sum(entry => int.Parse(entry.Message.Split(' ')[0], CultureInfo.InvariantCulture));
        Assert.Equal(150, left + entries.Count(entry => entry.Level == LogLevelName.Error));
    }

    private ContainerOutputs NewOutputs(DockerOptions options) =>
        new(options, _engine!, _states, _projects!, _connections!, _logs!, _hub!, TimeProvider.System, NullLogger<ContainerOutputs>.Instance);

    private static ContainerInfo Container(string state) =>
        new("c1", "web-1", "web:1", 1, "web", null, state, null, null, 0, _start, null, [], _start);

    private static ClaimsPrincipal Admin() => new(new ClaimsIdentity([new Claim(ClaimTypes.Role, SessionAuthenticationHandler.AdminRole)], "test", ClaimTypes.Name, ClaimTypes.Role));

    private static List<string> Texts(JsonElement added) => [.. added.GetProperty("lines").EnumerateArray().Select(line => line.GetProperty("text").GetString()!)];

    private TopicHub.Connection Connect() => _hub!.Connect(Admin(), "session");

    private async Task FollowedAsync() => Assert.True(await _follows.WaitAsync(TimeSpan.FromSeconds(10), Token));

    private static async Task<List<string>> NextAsync(TopicHub.Connection connection) => Texts(await EventAsync(connection));

    /// <summary>The next event with lines; snapshots and answers are passed over.</summary>
    private static async Task<JsonElement> EventAsync(TopicHub.Connection connection)
    {
        while (true)
        {
            var message = await connection.Outbox.Reader.ReadAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token);
            using var document = JsonDocument.Parse(message);
            if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("lines", out var lines) && lines.GetArrayLength() > 0)
            {
                return data.Clone();
            }
        }
    }

    private void Fill(int count)
    {
        for (var line = 1; line <= count; line++)
        {
            _log.Add((_start.AddSeconds(line), "line " + line.ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>As Docker answers: a tail counts from the end of the whole log, and only then since and until apply.</summary>
    private async Task LogsAsync(HttpContext context)
    {
        if (_unreadable)
        {
            context.Response.StatusCode = 501;
            await context.Response.WriteAsJsonAsync(new { message = "configured logging driver does not support reading" });
            return;
        }
        var query = context.Request.Query;
        _queries.Add(context.Request.QueryString.Value ?? "");
        context.Response.ContentType = "application/vnd.docker.multiplexed-stream";
        await context.Response.StartAsync();
        if (query["follow"] == "1")
        {
            var live = _live;
            _ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await context.Response.Body.FlushAsync();
            _follows.Release();
            try
            {
                await foreach (var text in live.Reader.ReadAllAsync(context.RequestAborted))
                {
                    await FrameAsync(context, DateTimeOffset.UtcNow, text);
                }
            }
            catch (OperationCanceledException)
            {
                _ended.TrySetResult();
            }
            return;
        }
        var tail = query["tail"].Count == 0 ? int.MaxValue : int.Parse(query["tail"]!, CultureInfo.InvariantCulture);
        var until = query["until"].Count == 0 ? DateTimeOffset.MaxValue : _start.AddTicks((long)((decimal.Parse(query["until"]!, CultureInfo.InvariantCulture) - _start.ToUnixTimeSeconds()) * TimeSpan.TicksPerSecond));
        var since = query["since"].Count == 0 ? DateTimeOffset.MinValue : _start.AddTicks((long)((decimal.Parse(query["since"]!, CultureInfo.InvariantCulture) - _start.ToUnixTimeSeconds()) * TimeSpan.TicksPerSecond));
        foreach (var (at, text) in _log.TakeLast(tail).Where(line => line.At >= since && line.At <= until))
        {
            await FrameAsync(context, at, text);
        }
    }

    private static async Task FrameAsync(HttpContext context, DateTimeOffset at, string text)
    {
        var line = Encoding.UTF8.GetBytes(at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'00Z '", CultureInfo.InvariantCulture) + text + "\n");
        var header = new byte[8];
        header[0] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)line.Length);
        await context.Response.Body.WriteAsync(header);
        await context.Response.Body.WriteAsync(line);
        await context.Response.Body.FlushAsync();
    }
}
