using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Jobs;
using Pithyx.Daemon.Tests.Auth;
using Pithyx.Daemon.Tests.Jobs;
using Pithyx.Daemon.Tests.Support;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Containers;

/// <summary>Projects over the API in simulation: checking, consent, the life of a project and who may do it (#522, D447).</summary>
public sealed class ContainerApiTests : IAsyncLifetime
{
    private const string Pool = "pithyxtestm";
    private const string Web = "services:\n  web:\n    image: nginx\n    ports: [\"8080:80\"]\n  db:\n    image: postgres\n";
    private const string HostNetwork = "services:\n  web:\n    image: nginx\n    network_mode: host\n";
    private const string Privileged = "services:\n  web:\n    image: nginx\n    privileged: true\n";
    private const string Capability = "services:\n  web:\n    image: nginx\n    cap_add: [NET_RAW]\n";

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

    private static async Task<Job> FinishAsync(DaemonFactory factory, HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Token));
            var id = (await response.JsonAsync()).GetProperty("id").GetInt64();
            var jobs = factory.Services.GetRequiredService<JobService>();
            Job? job = null;
            await JobTestSupport.WaitUntilAsync(async () => (job = await jobs.GetAsync(JobTestSupport.Principal(0, admin: true), id, Token)).State is not (JobState.Queued or JobState.Running), $"job {id}");
            return job!;
        }
    }

    private async Task SucceedAsync(HttpResponseMessage response) => Assert.Equal(JobState.Succeeded, (await FinishAsync(_factory, response)).State);

    private static async Task RefusedAsync(HttpResponseMessage response, string code)
    {
        using (response)
        {
            Assert.Equal(code, await response.ErrorCodeAsync());
        }
    }

    private Task<HttpResponseMessage> CreateAsync(object request) => _admin.PostAsJsonAsync("/api/containers/projects", request, Token);

    private async Task<JsonElement> OverviewAsync() => await _admin.GetFromJsonAsync<JsonElement>("/api/containers", Token);

    private async Task<JsonElement> ProjectAsync(string name = "demo") =>
        (await OverviewAsync()).GetProperty("projects").EnumerateArray().Single(project => project.GetProperty("name").GetString() == name);

    private async Task<long> DemoAsync(string compose = Web)
    {
        await SucceedAsync(await CreateAsync(new { name = "demo", compose, environment = "", pool = Pool }));
        return (await ProjectAsync()).GetProperty("id").GetInt64();
    }

    private static string[] Accept(params string[] rights) => rights;

    private ProjectStorage Storage => _factory.Services.GetRequiredService<ProjectStorage>();

    [Fact]
    public async Task ACheckSavesNothing()
    {
        using var response = await _admin.PostAsJsonAsync("/api/containers/projects/check", new { name = "demo", compose = Privileged + "    environment: { A: \"${MISSING}\" }\n", environment = "" }, Token);
        var check = await response.JsonAsync();
        Assert.Equal("web", check.GetProperty("services")[0].GetProperty("name").GetString());
        Assert.Equal(("host.full", "critical"), (check.GetProperty("rights")[0].GetProperty("right").GetString(), check.GetProperty("rights")[0].GetProperty("tier").GetString()));
        Assert.Equal("MISSING", check.GetProperty("missingVariables")[0].GetString());
        var overview = await OverviewAsync();
        Assert.Equal(0, overview.GetProperty("projects").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, overview.GetProperty("pool").ValueKind);
    }

    [Fact]
    public async Task AProjectLivesFromItsCreationToItsRemoval()
    {
        var id = await DemoAsync();
        var project = await ProjectAsync();
        Assert.Equal(("running", true), (project.GetProperty("state").GetString(), project.GetProperty("wanted").GetBoolean()));
        var overview = await OverviewAsync();
        Assert.Equal(Pool, overview.GetProperty("pool").GetString());
        Assert.Equal(["demo-db-1", "demo-web-1"], overview.GetProperty("containers").EnumerateArray().Select(container => container.GetProperty("name").GetString()));

        await SucceedAsync(await _admin.PostAsync($"/api/containers/projects/{id}/stop", null, Token));
        Assert.Equal(("stopped", false), ((await ProjectAsync()).GetProperty("state").GetString(), (await ProjectAsync()).GetProperty("wanted").GetBoolean()));

        const string Changed = "services:\n  web:\n    image: caddy\n";
        await SucceedAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}", new { compose = Changed, environment = "A=1" }, Token));
        Assert.Equal("stopped", (await ProjectAsync()).GetProperty("state").GetString());
        var details = await _admin.GetFromJsonAsync<JsonElement>($"/api/containers/projects/{id}", Token);
        Assert.Equal((Changed, "A=1"), (details.GetProperty("compose").GetString(), details.GetProperty("environment").GetString()));

        await SucceedAsync(await _admin.PostAsync($"/api/containers/projects/{id}/start", null, Token));
        Assert.Equal("caddy", Assert.Single((await OverviewAsync()).GetProperty("containers").EnumerateArray()).GetProperty("image").GetString());

        await SucceedAsync(await _admin.DeleteAsync($"/api/containers/projects/{id}?data=delete", Token));
        overview = await OverviewAsync();
        Assert.Equal((0, 0), (overview.GetProperty("projects").GetArrayLength(), overview.GetProperty("containers").GetArrayLength()));
        Assert.Null(Storage.RootOf(Pool, "demo"));
        await RefusedAsync(await _admin.PostAsync($"/api/containers/projects/{id}/start", null, Token), ErrorCodes.ContainersProjectNotFound);
        Assert.Equal(
            ["containers.project.created", "containers.project.stopped", "containers.project.changed", "containers.project.started", "containers.project.removed"],
            await _factory.QueryAsync<string>("SELECT action FROM audit_log WHERE action LIKE 'containers.%' ORDER BY id"));
    }

    [Fact]
    public async Task KeptDataWaitsForTheNextProjectOfTheNameAndIdsAreNeverGivenOutAgain()
    {
        var id = await DemoAsync();
        var marker = Path.Combine(Storage.RootOf(Pool, "demo")!, ProjectRewriter.VolumesFolder, "marker");
        await File.WriteAllTextAsync(marker, "", Token);
        await SucceedAsync(await _admin.DeleteAsync($"/api/containers/projects/{id}?data=keep", Token));
        Assert.True(File.Exists(marker));
        Assert.True(await DemoAsync() > id);
        Assert.True(File.Exists(marker));
        await RefusedAsync(await _admin.DeleteAsync($"/api/containers/projects/{id}?data=all", Token), ErrorCodes.RequestBodyInvalid);
    }

    [Fact]
    public async Task EveryRightNeedsTheConsentItsRiskAsksFor()
    {
        await RefusedAsync(await CreateAsync(new { name = "demo", compose = Capability, pool = Pool }), ErrorCodes.ContainersProjectRightsRequired);
        await SucceedAsync(await CreateAsync(new { name = "raw", compose = Capability, pool = Pool, rights = Accept("capability:NET_RAW") }));

        await RefusedAsync(await CreateAsync(new { name = "demo", compose = Privileged, rights = Accept("host.full"), confirmCritical = "demo" }), ErrorCodes.AuthStepUpRequired);
        await RefusedAsync(await CreateAsync(new { name = "demo", compose = Privileged, rights = Accept("host.full"), confirmCritical = "other", password = AdminPassword }), ErrorCodes.ContainersProjectConfirmationRequired);
        await SucceedAsync(await CreateAsync(new { name = "demo", compose = Privileged, rights = Accept("host.full"), confirmCritical = "demo", password = AdminPassword }));
        Assert.Equal("critical", (await ProjectAsync()).GetProperty("rights")[0].GetProperty("tier").GetString());
        Assert.Equal(2, await _factory.ScalarAsync<long>("SELECT count(*) FROM audit_log WHERE action = 'containers.right.granted'"));
    }

    [Fact]
    public async Task AChangeAsksOnlyForNewRightsAndDropsThoseItNoLongerNeeds()
    {
        var id = await DemoAsync();
        await RefusedAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}", new { compose = HostNetwork }, Token), ErrorCodes.ContainersProjectRightsRequired);
        await SucceedAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}", new { compose = HostNetwork, rights = Accept("host.network"), password = AdminPassword }, Token));
        await SucceedAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}", new { compose = HostNetwork + "  # same rights\n" }, Token));
        await SucceedAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}", new { compose = Web }, Token));
        Assert.Equal(0, (await ProjectAsync()).GetProperty("rights").GetArrayLength());
    }

    [Fact]
    public async Task AFileChangedInItsFolderStartsOnlyWithTheGrantedRights()
    {
        var id = await DemoAsync();
        var file = Path.Combine(ProjectRuntime.FilesOf(Storage.RootOf(Pool, "demo")!), ProjectRuntime.ComposeFile);
        await File.WriteAllTextAsync(file, Privileged, Token);
        var job = await FinishAsync(_factory, await _admin.PostAsync($"/api/containers/projects/{id}/restart", null, Token));
        Assert.Equal((JobState.Failed, ErrorCodes.ContainersProjectRightsRequired), (job.State, job.ErrorCode));
        var project = await ProjectAsync();
        Assert.Equal(("failed", ErrorCodes.ContainersProjectRightsRequired), (project.GetProperty("state").GetString(), project.GetProperty("problem").GetProperty("code").GetString()));
    }

    [Theory]
    [InlineData(ProjectRuntime.ComposeFile)]
    [InlineData(ProjectRuntime.EnvironmentFile)]
    public async Task ALinkInPlaceOfAProjectsFileNeverReadsAFileOfTheBox(string name)
    {
        var id = await DemoAsync();
        var file = Path.Combine(ProjectRuntime.FilesOf(Storage.RootOf(Pool, "demo")!), name);
        File.Delete(file);
        File.CreateSymbolicLink(file, "/etc/hostname");
        await RefusedAsync(await _admin.GetAsync($"/api/containers/projects/{id}", Token), ErrorCodes.ContainersProjectFolderOutside);
        var job = await FinishAsync(_factory, await _admin.PostAsync($"/api/containers/projects/{id}/restart", null, Token));
        Assert.Equal((JobState.Failed, ErrorCodes.ContainersProjectFolderOutside), (job.State, job.ErrorCode));
    }

    [Theory]
    [InlineData("", ErrorCodes.ContainersProjectNameInvalid)]
    [InlineData("Demo", ErrorCodes.ContainersProjectNameInvalid)]
    [InlineData("../demo", ErrorCodes.ContainersProjectNameInvalid)]
    [InlineData("pithyx-com_example_chat", ErrorCodes.ContainersProjectNameInvalid)]
    public async Task ANameOutsideTheRulesIsRefused(string name, string code) =>
        await RefusedAsync(await CreateAsync(new { name, compose = Web, pool = Pool }), code);

    [Fact]
    public async Task WhatCannotBecomeAProjectIsRefusedBeforeAJobStarts()
    {
        await RefusedAsync(await CreateAsync(new { name = "demo", compose = Web }), ErrorCodes.AppPoolRequired);
        await RefusedAsync(await CreateAsync(new { name = "demo", compose = Web, pool = "nowhere" }), ErrorCodes.AppPoolUnavailable);
        await RefusedAsync(await CreateAsync(new { name = "demo", compose = "services: [", pool = Pool }), ErrorCodes.ContainersComposeInvalid);
        await RefusedAsync(await CreateAsync(new { name = "demo", compose = "services:\n  web:\n    build: .\n", pool = Pool }), ErrorCodes.ContainersProjectBuildUnsupported);
        await RefusedAsync(await CreateAsync(new { name = "demo", compose = Web, pool = Pool, groups = new { web = 70000 } }), ErrorCodes.RequestBodyInvalid);
        await DemoAsync();
        await RefusedAsync(await CreateAsync(new { name = "demo", compose = Web }), ErrorCodes.ContainersProjectNameTaken);
        await RefusedAsync(await CreateAsync(new { name = "next", compose = Web, pool = "other" }), ErrorCodes.AppPoolFixed);
    }

    [Fact]
    public async Task TheOutputToKeepIsSetForTheBoxAndForAProject()
    {
        static (int?, bool) Of(JsonElement project) =>
            (project.GetProperty("outputMb") is { ValueKind: JsonValueKind.Number } size ? size.GetInt32() : null, project.GetProperty("outputToLogs").GetBoolean());
        await SucceedAsync(await CreateAsync(new { name = "demo", compose = Web, environment = "", pool = Pool, outputMb = 5, outputToLogs = true }));
        var project = await ProjectAsync();
        Assert.Equal((5, true), Of(project));
        var id = project.GetProperty("id").GetInt64();
        await SucceedAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}", new { compose = Web }, Token));
        Assert.Equal((null, false), Of(await ProjectAsync()));

        await RefusedAsync(await _admin.PutAsJsonAsync($"/api/containers/projects/{id}", new { compose = Web, outputMb = 0 }, Token), ErrorCodes.ContainersOutputSizeInvalid);
        await RefusedAsync(await _admin.PutAsJsonAsync("/api/containers/settings", new { showSystem = false, outputMb = 20000 }, Token), ErrorCodes.ContainersOutputSizeInvalid);
        using (var saved = await _admin.PutAsJsonAsync("/api/containers/settings", new { showSystem = false, outputMb = 200 }, Token))
        {
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        }
        Assert.Equal(200, (await OverviewAsync()).GetProperty("settings").GetProperty("outputMb").GetInt32());
    }

    [Fact]
    public async Task ABusyProjectTakesNoSecondJob()
    {
        var id = await DemoAsync();
        var projects = _factory.Services.GetRequiredService<ProjectRegistry>();
        Assert.True(projects.TryBegin(id));
        Assert.Equal("working", (await ProjectAsync()).GetProperty("state").GetString());
        await RefusedAsync(await _admin.PostAsync($"/api/containers/projects/{id}/stop", null, Token), ErrorCodes.ContainersProjectBusy);
        projects.End(id);
        await SucceedAsync(await _admin.PostAsync($"/api/containers/projects/{id}/stop", null, Token));
    }

    [Fact]
    public async Task OneContainerStopsAndStartsWhileItsProjectStaysWanted()
    {
        await DemoAsync();
        var container = (await OverviewAsync()).GetProperty("containers").EnumerateArray().Single(entry => entry.GetProperty("service").GetString() == "db").GetProperty("id").GetString();
        await SucceedAsync(await _admin.PostAsync($"/api/containers/{container}/stop", null, Token));
        Assert.True((await ProjectAsync()).GetProperty("wanted").GetBoolean());
        await SucceedAsync(await _admin.PostAsync($"/api/containers/{container}/start", null, Token));
        Assert.Equal("running", (await ProjectAsync()).GetProperty("state").GetString());
        await RefusedAsync(await _admin.PostAsync("/api/containers/none/start", null, Token), ErrorCodes.ContainersContainerNotFound);
    }

    [Fact]
    public async Task AfterARestartOfTheBoxOnlyWantedProjectsRun()
    {
        await DemoAsync();
        await SucceedAsync(await CreateAsync(new { name = "idle", compose = Web, start = false }));
        await _factory.DisposeAsync();
        await using var next = new DaemonFactory { DataDirectory = _factory.DataDirectory, KeepDataDirectory = true };
        using var client = next.CreateApiClient();
        using var login = await client.LoginAsync("admin", AdminPassword);
        var states = new Dictionary<string, string?>();
        await JobTestSupport.WaitUntilAsync(async () =>
        {
            states = (await client.GetFromJsonAsync<JsonElement>("/api/containers", Token)).GetProperty("projects").EnumerateArray()
                .ToDictionary(project => project.GetProperty("name").GetString()!, project => project.GetProperty("state").GetString());
            return states["demo"] == "running";
        }, "the wanted project to run");
        Assert.Equal("stopped", states["idle"]);
    }

    [Fact]
    public async Task ASharedFolderIsMountedAndHeldWhileStorageChanges()
    {
        var share = (await _admin.GetFromJsonAsync<JsonElement>("/api/shares/details", Token)).EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "Shared");
        var path = share.GetProperty("path").GetString()!;
        var id = await DemoAsync($"services:\n  web:\n    image: nginx\n    volumes: [\"{path}:/data\"]\n");
        Assert.Equal(0, (await ProjectAsync()).GetProperty("rights").GetArrayLength());
        Assert.Equal([share.GetProperty("id").GetInt64()], _factory.Services.GetRequiredService<ProjectRegistry>().Find(id)!.Shares);

        var supervisor = _factory.Services.GetRequiredService<ProjectSupervisor>();
        await using (await supervisor.HoldBelowAsync([path], Token))
        {
            Assert.True(supervisor.IsHeld(id));
            Assert.NotEqual("running", (await ProjectAsync()).GetProperty("state").GetString());
            var job = await FinishAsync(_factory, await _admin.PostAsync($"/api/containers/projects/{id}/start", null, Token));
            Assert.Equal(ErrorCodes.ContainersProjectBusy, job.ErrorCode);
        }
        await using (await supervisor.HoldBelowAsync([Path.Combine(path, "inner")], Token))
        {
            Assert.True(supervisor.IsHeld(id));
        }
        await JobTestSupport.WaitUntilAsync(async () => (await ProjectAsync()).GetProperty("state").GetString() == "running", "the project to run again");
    }

    [Fact]
    public async Task ContainersAreForAdministratorsOnly()
    {
        await DemoAsync();
        using var user = _factory.ClientWithCookie(await _factory.SessionCookieAsync(await _factory.InsertUserAsync("user")));
        using var list = await user.GetAsync("/api/containers", Token);
        using var start = await user.PostAsync("/api/containers/projects/1/start", null, Token);
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (list.StatusCode, start.StatusCode));
    }

    [Theory]
    [InlineData(ErrorCodes.ContainersImagePullFailed, true)]
    [InlineData(ErrorCodes.ContainersProjectCommandFailed, true)]
    [InlineData(ErrorCodes.AppDockerUnavailable, true)]
    [InlineData(ErrorCodes.ContainersProjectRightsRequired, false)]
    [InlineData(ErrorCodes.ContainersComposeInvalid, false)]
    public void OnlyAFailureThatMayPassIsTriedAgain(string code, bool again)
    {
        Assert.Equal(again, ProjectSupervisor.MayPass(new PithyxException(code)));
        Assert.True(ProjectSupervisor.MayPass(new IOException()));
    }
}
