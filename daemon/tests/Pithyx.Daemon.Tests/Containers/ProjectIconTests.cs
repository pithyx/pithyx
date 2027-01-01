using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Jobs;
using Pithyx.Daemon.Tests.Auth;
using Pithyx.Daemon.Tests.Jobs;
using Pithyx.Daemon.Tests.Support;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>The icons of projects: symbols, uploads and the one of the project's web interface (#523).</summary>
public sealed class ProjectIconTests : IAsyncLifetime
{
    private static readonly byte[] _png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] _svg = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!DOCTYPE svg><svg xmlns=\"http://www.w3.org/2000/svg\"/>");

    private readonly DaemonFactory _factory = new() { KeepDataDirectory = true };
    private HttpClient _admin = null!;

    public async ValueTask InitializeAsync()
    {
        _admin = _factory.CreateApiClient();
        await _admin.SetupAdminAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        await _factory.DisposeAsync();
        Directory.Delete(_factory.DataDirectory, recursive: true);
    }

    private async Task<long> ProjectAsync(int port)
    {
        using var response = await _admin.PostAsJsonAsync("/api/containers/projects", new { name = "demo", compose = $"services:\n  web:\n    image: nginx\n    ports: [\"{port}:80\"]\n", pool = "pithyxtestm" }, Token);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var job = (await response.JsonAsync()).GetProperty("id").GetInt64();
        var jobs = _factory.Services.GetRequiredService<JobService>();
        await JobTestSupport.WaitUntilAsync(async () => (await jobs.GetAsync(JobTestSupport.Principal(0, admin: true), job, Token)).State == JobState.Succeeded, "the project");
        return Assert.Single(_factory.Services.GetRequiredService<ProjectRegistry>().Projects.Keys);
    }

    private async Task<JsonElement> IconAsync() =>
        (await _admin.GetFromJsonAsync<JsonElement>("/api/containers", Token)).GetProperty("projects")[0].GetProperty("icon");

    private async Task<HttpResponseMessage> UploadAsync(long id, byte[] data)
    {
        using var content = new ByteArrayContent(data);
        return await _admin.PutAsync($"/api/containers/projects/{id}/icon", content, Token);
    }

    private static async Task ExpectAsync(HttpResponseMessage response, string? code)
    {
        using (response)
        {
            if (code is null)
            {
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            }
            else
            {
                Assert.Equal(code, await response.ErrorCodeAsync());
            }
        }
    }

    [Fact]
    public async Task AProjectShowsASymbolOrAPictureAndNeverBoth()
    {
        var id = await ProjectAsync(8080);
        Assert.Equal(JsonValueKind.Null, (await IconAsync()).ValueKind);

        await ExpectAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}/icon/symbol", new { symbol = "photo" }, Token), null);
        Assert.Equal("photo", (await IconAsync()).GetProperty("symbol").GetString());
        await ExpectAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}/icon/symbol", new { symbol = "../x" }, Token), ErrorCodes.RequestBodyInvalid);

        await ExpectAsync(await UploadAsync(id, _svg), null);
        var icon = await IconAsync();
        Assert.Equal(JsonValueKind.Null, icon.GetProperty("symbol").ValueKind);
        using (var picture = await _admin.GetAsync(icon.GetProperty("url").GetString(), Token))
        {
            Assert.Equal(_svg, await picture.Content.ReadAsByteArrayAsync(Token));
            Assert.Equal("image/svg+xml", picture.Content.Headers.ContentType?.MediaType);
            Assert.Contains("sandbox", Assert.Single(picture.Headers.GetValues("Content-Security-Policy")), StringComparison.Ordinal);
        }

        await ExpectAsync(await UploadAsync(id, "<html></html>"u8.ToArray()), ErrorCodes.ContainersIconInvalid);
        await ExpectAsync(await UploadAsync(id, [.. _png, .. new byte[ProjectIcons.MaxBytes]]), ErrorCodes.ContainersIconInvalid);
        await ExpectAsync(await UploadAsync(99, _png), ErrorCodes.ContainersProjectNotFound);

        await ExpectAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}/icon/symbol", new { symbol = (string?)null }, Token), null);
        Assert.Equal(JsonValueKind.Null, (await IconAsync()).ValueKind);
        await ExpectAsync(await _admin.GetAsync($"/api/containers/projects/{id}/icon", Token), ErrorCodes.ContainersIconNotFound);
    }

    [Fact]
    public async Task TheWebInterfaceOffersItsOwnIconAndLeadsNowhereElse()
    {
        var page = "<link rel=icon href=/small.png sizes=16x16><link href='http://192.0.2.1/other.svg' rel='icon'><link rel=\"apple-touch-icon\" href=\"assets/big.png\">";
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var web = builder.Build();
        web.MapGet("/", () => Results.Redirect("/app/"));
        web.MapGet("/app/", () => Results.Content(page, "text/html"));
        web.MapGet("/app/assets/big.png", () => Results.Bytes(_png, "text/plain"));
        web.MapGet("/small.png", () => Results.Bytes(_svg));
        await web.StartAsync(Token);

        var id = await ProjectAsync(new Uri(web.Urls.Single()).Port);
        await ExpectAsync(await _admin.PostAsync($"/api/containers/projects/{id}/icon/fetch", null, Token), null);
        Assert.Equal(_png, await _admin.GetByteArrayAsync((await IconAsync()).GetProperty("url").GetString(), Token));

        await web.StopAsync(Token);
        await ExpectAsync(await _admin.PostAsync($"/api/containers/projects/{id}/icon/fetch", null, Token), ErrorCodes.ContainersIconNotFound);
    }

    [Fact]
    public async Task AWebInterfaceThatNeverFinishesEndsTheSearch()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var web = builder.Build();
        web.MapGet("/", async (HttpContext context) =>
        {
            while (!context.RequestAborted.IsCancellationRequested)
            {
                await context.Response.WriteAsync(" ", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                await Task.Delay(100, context.RequestAborted);
            }
        });
        await web.StartAsync(Token);
        var id = await ProjectAsync(new Uri(web.Urls.Single()).Port);
        var asked = _admin.PostAsync($"/api/containers/projects/{id}/icon/fetch", null, Token);
        await ExpectAsync(await asked.WaitAsync(TimeSpan.FromSeconds(30), Token), ErrorCodes.ContainersIconNotFound);
    }

    [Theory]
    [InlineData("<link ")]
    [InlineData("<link rel=icon href=")]
    [InlineData("a")]
    public void APageMadeToKeepTheBoxBusyHasNoIcons(string part) =>
        Assert.Empty(ProjectIcons.IconLinks("<link " + string.Concat(Enumerable.Repeat(part, 1024 * 1024 / part.Length))));

    [Fact]
    public void DrawingsComeBeforeTheLargestPicture() =>
        Assert.Equal(
            ["a.svg?v=1&x=2", "touch.png", "b.png", "c.ico"],
            ProjectIcons.IconLinks("""
                <LINK REL="shortcut icon" HREF="c.ico"><link rel="stylesheet" href="x.css">
                <link rel="icon" sizes="32x32 96x96" href="b.png"><link rel="apple-touch-icon" href="touch.png">
                <link rel='icon' type="image/svg+xml" href='a.svg?v=1&amp;x=2'>
                """));

    [Fact]
    public async Task TheSettingForTheContainersOfTheSystemIsKept()
    {
        async Task<bool> ShownAsync() => (await _admin.GetFromJsonAsync<JsonElement>("/api/containers", Token)).GetProperty("settings").GetProperty("showSystem").GetBoolean();
        Assert.False(await ShownAsync());
        await ExpectAsync(await _admin.PutAsJsonAsync("/api/containers/settings", new { showSystem = true }, Token), null);
        Assert.True(await ShownAsync());
        Assert.Equal("true", await _factory.ScalarAsync<string>("SELECT value FROM settings WHERE key = 'containers.show_system'"));
        Assert.Equal("50", await _factory.ScalarAsync<string>("SELECT value FROM settings WHERE key = 'containers.output_mb'"));
    }
}
