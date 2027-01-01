using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Apps.Manifest;
using Pithyx.Daemon.Audit;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Realtime;

namespace Pithyx.Daemon.Containers;

/// <summary>A terminal in a container.</summary>
/// <param name="User">A user (or <c>user:group</c>) of the container by name or number; null for the one the container runs with.</param>
/// <param name="Shell">The program to run, for example <c>/bin/ash</c>; null for bash where the container has it, else sh.</param>
/// <param name="Columns">The width in characters.</param>
/// <param name="Rows">The height in lines.</param>
/// <param name="Password">The administrator's password for the step-up, where one is needed and none was made lately.</param>
/// <param name="TotpCode">The current authenticator code with two-factor sign-in.</param>
public sealed record OpenTerminalRequest(string? User = null, string? Shell = null, int Columns = 80, int Rows = 24, string? Password = null, string? TotpCode = null);

/// <summary>Opens one WebSocket to a terminal, once, within 30 seconds.</summary>
public sealed record TerminalTicket(string Ticket, DateTimeOffset ExpiresAt);

/// <summary>
/// Terminals in containers (#524, D448). Each has a WebSocket of its own, since keys and output are a stream and no topic.
/// It ends with its window, the session or the administrator's right; the box then ends the shell too, which Docker
/// would leave running.
/// </summary>
public sealed partial class ContainerTerminals(
    DockerOptions options,
    DockerEngine engine,
    ContainerStates states,
    ProjectRegistry projects,
    StepUps stepUps,
    SessionService sessions,
    AuditLog audit,
    TopicHub hub,
    TimeProvider time,
    ILogger<ContainerTerminals> logger)
{
    public const string Path = "/ws/containers/terminal";
    public const int MaxOpen = 32;

    public static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(30);

    private const int SignalHangup = 1;
    private const int SignalKill = 9;
    private const int MaxMessageBytes = 64 * 1024;

    private static readonly TimeSpan _hangupGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _closeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>A plain sh finds bash itself, so one exec is enough for both.</summary>
    private static readonly string[] _defaultShell = ["/bin/sh", "-c", "command -v bash >/dev/null 2>&1 && exec bash; exec sh"];

    private readonly ConcurrentDictionary<string, Prepared> _prepared = new(StringComparer.Ordinal);
    private int _open;

    /// <summary>Checks who may open what and hands out the ticket for the WebSocket.</summary>
    public async Task<TerminalTicket> PrepareAsync(HttpContext context, string containerId, OpenTerminalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var container = states.Find(containerId) ?? throw ContainerOutputs.NotFound(containerId);
        var user = string.IsNullOrWhiteSpace(request.User) ? null : request.User.Trim();
        var shell = string.IsNullOrWhiteSpace(request.Shell) ? null : request.Shell.Trim();
        if ((user is not null && !UserPattern().IsMatch(user)) || (shell is not null && !ShellPattern().IsMatch(shell)))
        {
            throw new PithyxException(ErrorCodes.ContainersTerminalInvalid);
        }
        if (NeedsStepUp(container) || !string.IsNullOrEmpty(request.Password))
        {
            await stepUps.EnsureAsync(context, request.Password, request.TotpCode, cancellationToken);
        }
        if (container.State != "running")
        {
            throw NotRunning(container);
        }
        if (Volatile.Read(ref _open) >= MaxOpen)
        {
            throw new PithyxException(ErrorCodes.ContainersTerminalTooMany, new Dictionary<string, object?> { ["max"] = MaxOpen });
        }
        var now = time.GetUtcNow();
        foreach (var (key, old) in _prepared)
        {
            if (old.ExpiresAt <= now)
            {
                _prepared.TryRemove(key, out _);
            }
        }
        var ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var session = context.User.FindFirstValue(SessionAuthenticationHandler.SessionIdClaim) ?? throw new PithyxException(ErrorCodes.AuthSessionExpired);
        _prepared[ticket] = new Prepared(container.Id, user, shell, Columns(request.Columns), Rows(request.Rows), session, now + TicketLifetime);
        return new TerminalTicket(ticket, now + TicketLifetime);
    }

    /// <summary>Serves the WebSocket of a prepared terminal until either side ends it.</summary>
    public async Task HandleAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.WebSockets.IsWebSocketRequest)
        {
            throw new PithyxException(ErrorCodes.RealtimeUpgradeRequired);
        }
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var session = context.User.FindFirstValue(SessionAuthenticationHandler.SessionIdClaim);
        if (!WebSocketEndpoint.IsSameOrigin(context.Request))
        {
            await WebSocketEndpoint.RejectAsync(socket, WebSocketCloseCode.Forbidden, context.RequestAborted);
            return;
        }
        if (context.User.Identity?.IsAuthenticated != true || session is null)
        {
            await WebSocketEndpoint.RejectAsync(socket, WebSocketCloseCode.SessionEnded, context.RequestAborted);
            return;
        }
        var ticket = context.Request.Query[Apps.Proxy.AppProxy.TicketParameter].ToString();
        if (!context.User.IsInRole(SessionAuthenticationHandler.AdminRole) || !_prepared.TryRemove(ticket, out var prepared)
            || prepared.Session != session || prepared.ExpiresAt <= time.GetUtcNow() || states.Find(prepared.ContainerId) is not { } container)
        {
            await WebSocketEndpoint.RejectAsync(socket, WebSocketCloseCode.Forbidden, context.RequestAborted);
            return;
        }
        // The hub knows when the session ends, the user's rights change or the daemon stops.
        var connection = hub.Connect(context.User, session);
        void EndWithoutRight()
        {
            if (!connection.User.IsInRole(SessionAuthenticationHandler.AdminRole))
            {
                connection.Close(WebSocketCloseCode.Forbidden);
            }
        }
        hub.SubscribersRemoved += EndWithoutRight;
        Interlocked.Increment(ref _open);
        var watch = WebSocketEndpoint.WatchSessionAsync(connection, sessions, time, connection.Closing.Token);
        try
        {
            await audit.RecordAsync(context.User, AuditLog.TerminalOpened, container.Name, Details(container, prepared), CancellationToken.None);
            await ServeAsync(socket, prepared, container, connection);
        }
        catch (DockerEngineException exception)
        {
            LogFailed(exception, container.Name);
            await SendAsync(socket, new { type = "error", message = exception.Message });
            await CloseAsync(socket, WebSocketCloseCode.NormalClosure);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or IOException)
        {
            LogFailed(exception, container.Name);
            await CloseAsync(socket, connection.CloseCode ?? WebSocketCloseCode.NormalClosure);
        }
        finally
        {
            hub.SubscribersRemoved -= EndWithoutRight;
            Interlocked.Decrement(ref _open);
            connection.Close(WebSocketCloseCode.NormalClosure);
            hub.Disconnect(connection);
            await watch;
        }
    }

    /// <summary>
    /// Whether the password is asked for: a shell in the container can do what the container can, so one that reaches
    /// beyond itself needs the step-up its rights needed, and so do the containers the box runs for the store apps.
    /// </summary>
    internal bool NeedsStepUp(ContainerInfo container) =>
        container.AppId is not null || container.ProjectId is not { } id || projects.Find(id) is not { } project || project.Rights.Any(right => right.Tier >= RiskTier.High);

    internal static int Columns(int value) => Math.Clamp(value, 2, 1000);

    internal static int Rows(int value) => Math.Clamp(value, 1, 1000);

    /// <summary>The size a text message of the client asks for, or null when it is none.</summary>
    internal static (int Columns, int Rows)? SizeOf(ReadOnlySpan<byte> message)
    {
        try
        {
            var reader = new Utf8JsonReader(message);
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "resize"
                && root.TryGetProperty("columns", out var columns) && columns.TryGetInt32(out var width) && root.TryGetProperty("rows", out var rows) && rows.TryGetInt32(out var height)
                ? (Columns(width), Rows(height))
                : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Connects the socket with a shell until one of them ends. A receive is never cancelled, since that would tear the
    /// connection down before the client learns why it ends; the close handshake ends it.
    /// </summary>
    private async Task ServeAsync(WebSocket socket, Prepared prepared, ContainerInfo container, TopicHub.Connection connection)
    {
        await using var shell = options.Apply ? await StartAsync(prepared, connection.Closing.Token) : Simulate(container);
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(connection.Closing.Token);
        var output = OutputAsync(shell.Output, socket, ending.Token);
        var input = InputAsync(socket, shell);
        var closed = Task.Delay(Timeout.InfiniteTimeSpan, connection.Closing.Token);
        try
        {
            if (await Task.WhenAny(output, input, closed) == output && output.IsCompletedSuccessfully)
            {
                await SendAsync(socket, new { type = "exit", exitCode = await shell.ExitCode() });
            }
            await ending.CancelAsync();
            await output.WaitAsync(_closeTimeout).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await CloseAsync(socket, connection.CloseCode ?? WebSocketCloseCode.NormalClosure);
            await input.WaitAsync(_closeTimeout).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        finally
        {
            await ending.CancelAsync();
            socket.Abort();
            await Task.WhenAll(output, input).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Starts a shell in the container through the Engine.</summary>
    private async Task<Shell> StartAsync(Prepared prepared, CancellationToken cancellationToken)
    {
        var exec = await engine.CreateTerminalAsync(prepared.ContainerId, prepared.Shell is { } program ? [program] : _defaultShell, prepared.User, cancellationToken);
        var response = await engine.StartTerminalAsync(exec, prepared.Columns, prepared.Rows, cancellationToken);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return new Shell(stream, stream, (columns, rows) => ResizeAsync(exec, columns, rows), () => ExitCodeAsync(exec), async () =>
        {
            await EndAsync(exec);
            await stream.DisposeAsync();
            response.Dispose();
        });
    }

    private static async Task OutputAsync(Stream stream, WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await socket.SendAsync(buffer.AsMemory(0, read), WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
        }
    }

    /// <summary>Passes keys on until the client closes; a message may come in parts.</summary>
    private static async Task InputAsync(WebSocket socket, Shell shell)
    {
        var buffer = new byte[16 * 1024];
        var text = new MemoryStream();
        while (true)
        {
            var received = await socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
            if (received.MessageType == WebSocketMessageType.Close)
            {
                return;
            }
            if (received.MessageType == WebSocketMessageType.Binary)
            {
                await shell.Input.WriteAsync(buffer.AsMemory(0, received.Count));
                await shell.Input.FlushAsync();
                continue;
            }
            text.Write(buffer, 0, received.Count);
            if (text.Length > MaxMessageBytes)
            {
                return;
            }
            if (received.EndOfMessage)
            {
                if (SizeOf(text.GetBuffer().AsSpan(0, (int)text.Length)) is var (columns, rows))
                {
                    await shell.Resize(columns, rows);
                }
                text.SetLength(0);
            }
        }
    }

    private async Task ResizeAsync(string exec, int columns, int rows)
    {
        try
        {
            await engine.ResizeTerminalAsync(exec, columns, rows, CancellationToken.None);
        }
        catch (Exception exception) when (exception is DockerEngineException or HttpRequestException)
        {
            // The shell ended in this moment; its output ends too.
        }
    }

    private async Task<int?> ExitCodeAsync(string exec)
    {
        using var details = await engine.InspectAsync($"exec/{exec}/json", CancellationToken.None);
        return details is not null && details.RootElement.TryGetProperty("ExitCode", out var code) && code.ValueKind == JsonValueKind.Number ? code.GetInt32() : null;
    }

    /// <summary>Hangs up on the shell as a closed terminal does, and kills it when it stays.</summary>
    private async Task EndAsync(string exec)
    {
        try
        {
            if (await PidAsync(exec) is not { } pid)
            {
                return;
            }
            ProcessCommandRunner.Signal(pid, SignalHangup);
            await Task.Delay(_hangupGrace, time);
            if (await PidAsync(exec) == pid)
            {
                ProcessCommandRunner.Signal(pid, SignalKill);
            }
        }
#pragma warning disable CA1031 // Docker or the container is gone, and the shell with it.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogFailed(exception, exec);
        }
    }

    /// <summary>The process of a command on the box while it runs.</summary>
    private async Task<int?> PidAsync(string exec)
    {
        using var details = await engine.InspectAsync($"exec/{exec}/json", CancellationToken.None);
        return details is not null && details.RootElement.GetProperty("Running").GetBoolean() && details.RootElement.GetProperty("Pid").GetInt32() is > 1 and var pid ? pid : null;
    }

    /// <summary>A shell for simulation that knows <c>exit</c> and repeats everything else.</summary>
    private static Shell Simulate(ContainerInfo container)
    {
        var keys = new Pipe();
        var screen = new Pipe();
        var prompt = $"{container.Service ?? container.Name}:/# ";
        var running = RunAsync();
        return new Shell(screen.Reader.AsStream(), keys.Writer.AsStream(), (_, _) => Task.CompletedTask, async () => await running, async () =>
        {
            await keys.Writer.CompleteAsync();
            await running;
        });

        async Task<int?> RunAsync()
        {
            var line = new StringBuilder();
            var buffer = new byte[4096];
            await using var input = keys.Reader.AsStream();
            await using var output = screen.Writer.AsStream();
            await WriteAsync(prompt);
            int read;
            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                foreach (var key in Encoding.UTF8.GetString(buffer, 0, read))
                {
                    if (key == '\r')
                    {
                        var command = line.ToString().Trim();
                        line.Clear();
                        if (command == "exit")
                        {
                            await WriteAsync("\r\n");
                            return 0;
                        }
                        await WriteAsync(command.Length == 0 ? "\r\n" + prompt : $"\r\n{command}\r\n{prompt}");
                    }
                    else if (key == '\u007f' && line.Length > 0)
                    {
                        line.Length--;
                        await WriteAsync("\b \b");
                    }
                    else if (!char.IsControl(key))
                    {
                        line.Append(key);
                        await WriteAsync(key.ToString());
                    }
                }
            }
            return null;
            async Task WriteAsync(string text) => await output.WriteAsync(Encoding.UTF8.GetBytes(text));
        }
    }

    private static async Task SendAsync(WebSocket socket, object message)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var timeout = new CancellationTokenSource(_closeTimeout);
            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message).AsMemory(), WebSocketMessageType.Text, endOfMessage: true, timeout.Token);
        }
    }

    private static async Task CloseAsync(WebSocket socket, WebSocketCloseCode code)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }
        using var timeout = new CancellationTokenSource(_closeTimeout);
        try
        {
            await socket.CloseOutputAsync((WebSocketCloseStatus)code, null, timeout.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
            // The client is gone already.
        }
    }

    private Dictionary<string, string> Details(ContainerInfo container, Prepared prepared)
    {
        var details = new Dictionary<string, string>();
        if (container.ProjectId is { } id && projects.Find(id) is { } project)
        {
            details["project"] = project.Name;
        }
        if (container.AppId is { } app)
        {
            details["app"] = app;
        }
        if (prepared.User is { } user)
        {
            details["user"] = user;
        }
        if (prepared.Shell is { } shell)
        {
            details["shell"] = shell;
        }
        return details;
    }

    private static PithyxException NotRunning(ContainerInfo container) =>
        new(ErrorCodes.ContainersContainerNotRunning, new Dictionary<string, object?> { ["name"] = container.Name });

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}(:[A-Za-z0-9_][A-Za-z0-9_.-]{0,63})?\z")]
    private static partial Regex UserPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_./+-]{1,200}\z")]
    private static partial Regex ShellPattern();

    [LoggerMessage(Level = LogLevel.Information, Message = "The terminal {Terminal} ended early")]
    private partial void LogFailed(Exception exception, string terminal);

    /// <summary>A running shell: a process in a container, or the one of the simulation.</summary>
    private sealed record Shell(Stream Output, Stream Input, Func<int, int, Task> Resize, Func<Task<int?>> ExitCode, Func<Task> End) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await End();
    }

    private sealed record Prepared(string ContainerId, string? User, string? Shell, int Columns, int Rows, string Session, DateTimeOffset ExpiresAt);
}
