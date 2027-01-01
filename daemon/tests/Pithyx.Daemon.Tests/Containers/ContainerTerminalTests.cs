using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Realtime;
using Pithyx.Daemon.Tests.Auth;
using Pithyx.Daemon.Tests.Jobs;
using Pithyx.Daemon.Tests.Support;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>Terminals in containers (#524, D448) over the API and the real WebSocket, with the shell of the simulation.</summary>
public sealed class ContainerTerminalTests : IAsyncLifetime
{
    private const string Web = "services:\n  web:\n    image: nginx\n";
    private const string HostNetwork = "services:\n  web:\n    image: nginx\n    network_mode: host\n";

    private readonly DaemonFactory _factory = new() { KeepDataDirectory = true };
    private HttpClient _setup = null!;
    private HttpClient _admin = null!;
    private string _cookie = null!;
    private long _adminId;

    public async ValueTask InitializeAsync()
    {
        _setup = _factory.CreateApiClient();
        await _setup.SetupAdminAsync();
        _adminId = (await _setup.GetFromJsonAsync<JsonElement>("/api/users", Token))[0].GetProperty("id").GetInt64();
        _cookie = await _factory.SessionCookieAsync(_adminId);
        _admin = _factory.ClientWithCookie(_cookie);
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        _setup.Dispose();
        await _factory.DisposeAsync();
        Directory.Delete(_factory.DataDirectory, recursive: true);
    }

    [Fact]
    public async Task ATerminalEchoesKeysTakesSizesAndSaysHowTheShellEnded()
    {
        var container = await ProjectAsync(Web);
        using var socket = await ConnectAsync(await TicketAsync(container));

        Assert.Equal("web:/# ", await ScreenAsync(socket, "# "));
        await TextAsync(socket, """{"type":"resize","columns":120,"rows":40}""");
        await KeysAsync(socket, "hello\r");
        Assert.EndsWith("hello\r\nhello\r\nweb:/# ", await ScreenAsync(socket, "# "), StringComparison.Ordinal);
        await KeysAsync(socket, "exit\r");

        var end = await TextMessageAsync(socket);
        Assert.Equal("exit", end.GetProperty("type").GetString());
        Assert.Equal(0, end.GetProperty("exitCode").GetInt32());
        Assert.Equal(WebSocketCloseStatus.NormalClosure, await CloseAsync(socket));
    }

    [Fact]
    public async Task ATicketOpensOneTerminalForItsOwnSessionOnly()
    {
        var container = await ProjectAsync(Web);
        var ticket = await TicketAsync(container);

        // Another session of the same administrator does not get in, and the attempt uses the ticket up.
        using (var other = await ConnectAsync(ticket, await _factory.SessionCookieAsync(_adminId)))
        {
            Assert.Equal((WebSocketCloseStatus)WebSocketCloseCode.Forbidden, await CloseAsync(other));
        }
        using (var used = await ConnectAsync(ticket))
        {
            Assert.Equal((WebSocketCloseStatus)WebSocketCloseCode.Forbidden, await CloseAsync(used));
        }
        using var foreign = await ConnectAsync(await TicketAsync(container), origin: "https://evil.example");
        Assert.Equal((WebSocketCloseStatus)WebSocketCloseCode.Forbidden, await CloseAsync(foreign));
    }

    [Fact]
    public async Task ATerminalEndsWithTheSessionAndWithTheRight()
    {
        var container = await ProjectAsync(Web);
        var hub = _factory.Services.GetRequiredService<TopicHub>();
        using var revoked = await ConnectAsync(await TicketAsync(container));
        await ScreenAsync(revoked, "# ");

        hub.Reauthorize(user => new ClaimsPrincipal(new ClaimsIdentity(user.Claims.Where(claim => claim.Type != ClaimTypes.Role), "test", ClaimTypes.Name, ClaimTypes.Role)));
        Assert.Equal((WebSocketCloseStatus)WebSocketCloseCode.Forbidden, await CloseAsync(revoked));

        using var signedOut = await ConnectAsync(await TicketAsync(container));
        await ScreenAsync(signedOut, "# ");
        using (var logout = await _admin.PostAsync("/api/auth/logout", null, Token))
        {
            Assert.True(logout.IsSuccessStatusCode);
        }
        Assert.Equal((WebSocketCloseStatus)WebSocketCloseCode.SessionEnded, await CloseAsync(signedOut));
    }

    [Fact]
    public async Task AProjectThatReachesBeyondItselfAsksForThePassword()
    {
        var container = await ProjectAsync(HostNetwork, "host.network");

        // The session that made the project holds its step-up; a new one does not.
        await TicketAsync(container);
        using var later = _factory.ClientWithCookie(await _factory.SessionCookieAsync(_adminId));
        await RefusedAsync(await OpenAsync(later, container, new { }), ErrorCodes.AuthStepUpRequired);
        await RefusedAsync(await OpenAsync(later, container, new { password = "wrong password" }), ErrorCodes.AuthCredentialsInvalid);
        using var opened = await OpenAsync(later, container, new { password = AdminPassword });
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
    }

    [Fact]
    public async Task WrongUsersShellsAndStoppedContainersAreRefused()
    {
        var container = await ProjectAsync(Web);

        await RefusedAsync(await OpenAsync(_admin, container, new { user = "root; id" }), ErrorCodes.ContainersTerminalInvalid);
        await RefusedAsync(await OpenAsync(_admin, container, new { shell = "sh -c id" }), ErrorCodes.ContainersTerminalInvalid);
        await RefusedAsync(await OpenAsync(_admin, "0123456789ab", new { }), ErrorCodes.ContainersContainerNotFound);
        using (var named = await OpenAsync(_admin, container, new { user = "www-data:1000", shell = "/bin/ash" }))
        {
            Assert.Equal(HttpStatusCode.OK, named.StatusCode);
        }
        var states = _factory.Services.GetRequiredService<ContainerStates>();
        states.Set(true, [.. states.All.Select(item => item with { State = "exited", ExitCode = 0 })]);
        await RefusedAsync(await OpenAsync(_admin, container, new { }), ErrorCodes.ContainersContainerNotRunning);
    }

    [Theory]
    [InlineData("""{"type":"resize","columns":100,"rows":30}""", 100, 30)]
    [InlineData("""{"type":"resize","columns":0,"rows":99999}""", 2, 1000)]
    public void ASizeIsReadAndKeptInBounds(string message, int columns, int rows) =>
        Assert.Equal((columns, rows), ContainerTerminals.SizeOf(Encoding.UTF8.GetBytes(message)));

    [Theory]
    [InlineData("""{"type":"other","columns":100,"rows":30}""")]
    [InlineData("""{"type":"resize","columns":"100","rows":30}""")]
    [InlineData("[1]")]
    [InlineData("resize")]
    [InlineData("")]
    public void OtherMessagesAreNoSize(string message) => Assert.Null(ContainerTerminals.SizeOf(Encoding.UTF8.GetBytes(message)));

    private async Task<string> ProjectAsync(string compose, params string[] rights)
    {
        using (var created = await _admin.PostAsJsonAsync("/api/containers/projects", new { name = "demo", compose, environment = "", pool = "pithyxtestm", rights, password = rights.Length == 0 ? null : AdminPassword }, Token))
        {
            Assert.True(created.StatusCode == HttpStatusCode.Accepted, await created.Content.ReadAsStringAsync(Token));
        }
        var states = _factory.Services.GetRequiredService<ContainerStates>();
        await JobTestSupport.WaitUntilAsync(() => Task.FromResult(states.All.Any(container => container is { Service: "web", State: "running" })), "the container of the project");
        return states.All.Single(container => container.Service == "web").Id;
    }

    private static Task<HttpResponseMessage> OpenAsync(HttpClient client, string container, object request) =>
        client.PostAsJsonAsync($"/api/containers/{container}/terminals", request, Token);

    private async Task<string> TicketAsync(string container)
    {
        using var response = await OpenAsync(_admin, container, new { columns = 80, rows = 24 });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
        return (await response.JsonAsync()).GetProperty("ticket").GetString()!;
    }

    private static async Task RefusedAsync(HttpResponseMessage response, string code)
    {
        using (response)
        {
            Assert.Equal(code, await response.ErrorCodeAsync());
        }
    }

    private async Task<WebSocket> ConnectAsync(string ticket, string? cookie = null, string origin = "http://localhost")
    {
        var client = _factory.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Cookie = cookie ?? _cookie;
            request.Headers.Origin = origin;
        };
        return await client.ConnectAsync(new Uri("ws://localhost" + ContainerTerminals.Path + "?pithyx-ticket=" + ticket), Token);
    }

    private static Task KeysAsync(WebSocket socket, string keys) => socket.SendAsync(Encoding.UTF8.GetBytes(keys), WebSocketMessageType.Binary, true, Token);

    private static Task TextAsync(WebSocket socket, string text) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, Token);

    /// <summary>What the terminal writes until it ends with a text.</summary>
    private static async Task<string> ScreenAsync(WebSocket socket, string end)
    {
        var screen = new StringBuilder();
        do
        {
            var (type, data) = await ReceiveAsync(socket);
            Assert.Equal(WebSocketMessageType.Binary, type);
            screen.Append(Encoding.UTF8.GetString(data));
        }
        while (!screen.ToString().EndsWith(end, StringComparison.Ordinal));
        return screen.ToString();
    }

    private static async Task<JsonElement> TextMessageAsync(WebSocket socket)
    {
        while (true)
        {
            var (type, data) = await ReceiveAsync(socket);
            Assert.NotEqual(WebSocketMessageType.Close, type);
            if (type == WebSocketMessageType.Text)
            {
                using var document = JsonDocument.Parse(data);
                return document.RootElement.Clone();
            }
        }
    }

    private static async Task<WebSocketCloseStatus?> CloseAsync(WebSocket socket)
    {
        while ((await ReceiveAsync(socket)).Type != WebSocketMessageType.Close)
        {
            // What was on its way before the end.
        }
        var status = socket.CloseStatus;
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, Token);
        return status;
    }

    private static async Task<(WebSocketMessageType Type, byte[] Data)> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[16 * 1024];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var received = await socket.ReceiveAsync(buffer, timeout.Token);
        return (received.MessageType, buffer[..received.Count]);
    }
}
