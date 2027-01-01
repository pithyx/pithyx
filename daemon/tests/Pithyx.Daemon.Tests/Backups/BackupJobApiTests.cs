using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Backups;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Jobs;
using Pithyx.Daemon.Permissions;
using Pithyx.Daemon.Storage;
using Pithyx.Daemon.Tests.Apps.Packages;
using Pithyx.Daemon.Tests.Jobs;
using Pithyx.Daemon.Tests.Support;
using Pithyx.Daemon.Users;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Backups;

/// <summary>Backup jobs through the API (#394): repositories, runs from snapshots, retention, checks and their events.</summary>
public sealed class BackupJobApiTests : IAsyncLifetime
{
    private const string AppId = "com.example.notes";
    private const string HostKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl";
    private static readonly CommandResult Ok = new(0, "", "", TimeSpan.Zero);

    private readonly DaemonFactory _factory = new();
    private readonly ScriptedCommandRunner _commands = new();
    private readonly string _root = Directory.CreateTempSubdirectory("pithyx-backup-").FullName;
    // The only host of these tests: the factory's own one would run a second scheduler on the same database.
    private WebApplicationFactory<Program> _daemon = null!;
    private HttpClient _admin = null!;
    private long _targetId;
    private long _shareId;

    private CommandResult _init = Ok;
    private Func<string, string>? _sftp;
    private string? _acl;
    private string? _firstAcl;
    private CommandResult _verify = Ok;
    private CommandResult _check = Ok;
    private CommandResult _backup = Ok;
    private string _snapshots = "";
    private string _versions = "[]";
    private string _forget = "";
    private int _locked;
    private string _restoreErrors = "";
    private bool _unknownBlob;
    private CommandResult _forgotten = Ok;
    private readonly Queue<CommandResult> _lost = [];
    private readonly Queue<CommandResult> _checks = [];
    private string _list = "";
    private string _diff = "";
    private string _tag = "";
    private Action? _onSnapshot;

    // What each version holds below the share's Photos folder, as the mount and a restore serve it.
    private readonly Dictionary<string, Dictionary<string, string>> _stored = [];

    private string SharePath => Path.Combine(_root, "media");
    private string CacheRoot => Path.Combine(_root, "cache");
    private string TestRoot => Path.Combine(_root, "test");
    private string AppRoot => Path.Combine(_factory.DataDirectory, "pools", "pithyxtestm", ".pithyx", "apps", AppId);

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(SharePath, "Photos"));
        Directory.CreateDirectory(CacheRoot);
        Directory.CreateDirectory(TestRoot);
        _backup = new CommandResult(0, Fixture("restic-backup-warning.stdout"), "", TimeSpan.Zero);
        _commands.Handler = Answer;
        _commands.Running = Serve;
        _daemon = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(new BackupSsh(_commands));
            services.AddSingleton(SmbShare.Client(_commands, _factory.DataDirectory));
            services.AddSingleton(provider => new BackupRestic(_commands, provider.GetRequiredService<BackupSmb>()));
            services.AddSingleton(provider => ActivatorUtilities.CreateInstance<BackupBrowser>(provider, (ICommandRunner)_commands));
            // A box whose Docker cannot start, with its files in the test's folder; the rest of the daemon stays without one.
            services.AddSingleton(provider =>
            {
                string At(string name) => Path.Combine(_root, "docker", name);
                var docker = new DockerOptions(Apply: true, At("docker.sock"), At("daemon.json"), At("pithyx.conf"), At("subuid"), At("subgid"));
                var engine = ActivatorUtilities.CreateInstance<DockerEngine>(provider, docker);
                var host = ActivatorUtilities.CreateInstance<DockerHost>(provider, docker, engine);
                return ActivatorUtilities.CreateInstance<BackupApps>(provider, ActivatorUtilities.CreateInstance<AppBackendRuntime>(provider, docker, engine, host));
            });
            services.AddSingleton(provider => ActivatorUtilities.CreateInstance<BackupJobService>(provider, (ICommandRunner)_commands));
        }));
        _admin = _daemon.CreateClient();
        _admin.DefaultRequestHeaders.Add("X-Pithyx-Request", "1");
        await _admin.SetupAdminAsync();
        using (var target = await _admin.PostAsync("/api/backups/targets", new { name = "Box", host = "u1.example.de", user = "u1", path = "backups", hostKey = HostKey }))
        {
            Assert.Equal(HttpStatusCode.Created, target.StatusCode);
            _targetId = (await target.JsonAsync()).GetProperty("id").GetInt64();
        }
        // The simulation's pool pithyxtestm is mounted, so a share on it is available.
        _shareId = await _daemon.ScalarAsync<long>(
            "INSERT INTO shares (name, path, dataset, created_at, updated_at) VALUES ('Media', @path, 'pithyxtestm', 'x', 'x') RETURNING id", new { path = SharePath });
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        await _daemon.DisposeAsync();
        await _factory.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task ANewJobMakesItsRepositoryAndShowsItsKeyOnlyOnce()
    {
        var created = await CreateAsync("Media");

        var key = created.GetProperty("key").GetString()!;
        Assert.True(key.Length >= 40);
        var job = created.GetProperty("job");
        Assert.Equal("backups-media", job.GetProperty("repository").GetString());
        Assert.NotEqual(JsonValueKind.Null, job.GetProperty("nextRunAt").ValueKind);
        var init = Assert.Single(_commands.Calls, call => call.FileName == "env" && call.Arguments.Contains("init"));
        Assert.Contains("sftp:pithyx-target:backups/backups-media", init.Arguments);
        Assert.DoesNotContain(key, string.Join(' ', init.Arguments), StringComparison.Ordinal);
        var list = await _admin.GetStringAsync("/api/backups/jobs", Token);
        Assert.DoesNotContain(key, list, StringComparison.Ordinal);
        Assert.Contains(("backup.job.created", "Media"), await AuditAsync());

        using var again = await _admin.PostAsync("/api/backups/jobs", Request("Other", repository: "backups-media"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(ErrorCodes.BackupRepositoryExists, await again.ErrorCodeAsync());
        using var taken = await _admin.PostAsync("/api/backups/jobs", Request("MEDIA", repository: "other"));
        Assert.Equal(ErrorCodes.BackupJobNameTaken, await taken.ErrorCodeAsync());
    }

    [Fact]
    public async Task AnExistingRepositoryIsConnectedWithItsKeyAndNoKeyIsShown()
    {
        _verify = new CommandResult(12, "", "Fatal: wrong password or no key found\n", TimeSpan.Zero);
        using (var wrong = await _admin.PostAsync("/api/backups/jobs", Request("Media", existingKey: "nope")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
            Assert.Equal(ErrorCodes.BackupRepositoryWrongKey, await wrong.ErrorCodeAsync());
        }
        _verify = Ok;

        using var connected = await _admin.PostAsync("/api/backups/jobs", Request("Media", existingKey: "the old key"));

        Assert.Equal(HttpStatusCode.Created, connected.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await connected.JsonAsync()).GetProperty("key").ValueKind);
        Assert.DoesNotContain(_commands.Calls, call => call.Arguments.Contains("init"));
        Assert.Contains(_commands.Calls, call => call.FileName == "env" && call.Arguments.Contains("cat"));
    }

    [Fact]
    public async Task ABackupOfAnotherBoxIsFoundOnTheTargetAndOpenedWithoutFolders()
    {
        _sftp = script => string.Join('\n', script.Split('\n', StringSplitOptions.RemoveEmptyEntries).SelectMany(line => (string[])["sftp> " + line, .. Listing(line)])) + "\n";
        using var found = await _admin.GetAsync(new Uri($"/api/backups/targets/{_targetId}/repositories", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        var repository = Assert.Single((await found.JsonAsync()).GetProperty("repositories").EnumerateArray().ToList());
        Assert.Equal("old box/photos", repository.GetProperty("repository").GetString());
        Assert.Equal(2, repository.GetProperty("versions").GetInt32());
        Assert.Equal(JsonValueKind.Null, repository.GetProperty("jobId").ValueKind);

        // Only an existing backup that never runs by itself may be without folders.
        using (var enabled = await _admin.PostAsync("/api/backups/jobs", Request("Old", "old box/photos", "the old key", sources: Array.Empty<object>())))
        {
            Assert.Equal("sources", (await enabled.JsonAsync()).GetProperty("params").GetProperty("field").GetString());
        }
        using (var made = await _admin.PostAsync("/api/backups/jobs", Request("Old", "new", sources: Array.Empty<object>(), enabled: false)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, made.StatusCode);
        }
        _versions = Versions((Made, Made, "2026-12-01T03:00:00Z", false), (Older, Older, "2026-11-01T03:00:00Z", false));
        using var opened = await _admin.PostAsync("/api/backups/jobs", Request("Old", "old box/photos", "the old key", sources: Array.Empty<object>(), enabled: false));
        Assert.True(opened.StatusCode == HttpStatusCode.Created, await opened.Content.ReadAsStringAsync(Token));
        var id = (await opened.JsonAsync()).GetProperty("job").GetProperty("id").GetInt64();

        Assert.Equal(2, await _daemon.ScalarAsync<long>("SELECT count(*) FROM backup_versions"));
        using var run = await _admin.PostAsync($"/api/backups/jobs/{id}/run", new { });
        Assert.Equal(HttpStatusCode.BadRequest, run.StatusCode);
        using var again = await _admin.GetAsync(new Uri($"/api/backups/targets/{_targetId}/repositories", UriKind.Relative), Token);
        Assert.Equal(id, (await again.JsonAsync()).GetProperty("repositories")[0].GetProperty("jobId").GetInt64());

        static string[] Listing(string command) => command switch
        {
            "-ls -1 \"backups/\"" => ["backups/notes.txt", "backups/old box", "backups/odd\"name"],
            "-ls -1 \"backups/old box/\"" => ["backups/old box/photos"],
            "-ls -1 \"backups/old box/photos/\"" => ["config", "data", "index", "keys", "locks", "snapshots"],
            "-ls -1 \"backups/old box/photos/snapshots/\"" => ["9f9e", "a0b1"],
            _ => [],
        };
    }

    [Fact]
    public async Task ARepositoryThatIsAlreadyThereIsNotMadeAgain()
    {
        _init = new CommandResult(1, "", "Fatal: create repository at sftp:pithyx-target:backups/x failed: config file already exists\n", TimeSpan.Zero);

        using var response = await _admin.PostAsync("/api/backups/jobs", Request("Media"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCodes.BackupRepositoryExists, await response.ErrorCodeAsync());
        Assert.Equal(0, await _daemon.ScalarAsync<long>("SELECT count(*) FROM backup_jobs"));
    }

    [Fact]
    public async Task InvalidSettingsNameTheirField()
    {
        using var schedule = await _admin.PostAsync("/api/backups/jobs", Request("Media", schedule: "every day"));
        using var sources = await _admin.PostAsync("/api/backups/jobs", Request("Media", sources: new[] { new { shareId = 999, path = "" } }));
        using var path = await _admin.PostAsync("/api/backups/jobs", Request("Media", sources: new[] { new { shareId = _shareId, path = "../etc" } }));
        using var repository = await _admin.PostAsync("/api/backups/jobs", Request("Media", repository: "a/../b"));

        Assert.Equal("schedule", await FieldAsync(schedule));
        Assert.Equal("sources", await FieldAsync(sources));
        Assert.Equal("sources", await FieldAsync(path));
        Assert.Equal("repository", await FieldAsync(repository));
    }

    [Fact]
    public async Task ARunBacksUpTheSnapshotUnderTheLivePathAndAppliesTheRetention()
    {
        var id = await CreateJobAsync("Media", sources: new[] { new { shareId = _shareId, path = "Photos" } });
        _snapshots = "pithyxtestm@pithyx-daily-20261101T000000Z\npithyxtestm@pithyx-backup-20261101T000000Z\n";

        var run = await RunAsync(id);

        Assert.Equal("succeeded", run.GetProperty("state").GetString());
        Assert.Equal(33, run.GetProperty("files").GetInt64());
        Assert.Equal(90_600_000, run.GetProperty("bytes").GetInt64());
        Assert.Equal(64, run.GetProperty("snapshot").GetString()!.Length);
        var snapshot = Assert.Single(_commands.Calls, call => call is { FileName: "zfs", Arguments: ["snapshot", ..] }).Arguments[1];
        Assert.Matches("^pithyxtestm@pithyx-backup-[0-9]{8}T[0-9]{6}Z$", snapshot);
        var backup = Assert.Single(_commands.Calls, call => call.FileName == "unshare");
        Assert.Equal([snapshot, SharePath, "--", "env"], backup.Arguments.Skip(9).Take(4));
        Assert.Equal(Path.Combine(SharePath, "Photos"), backup.Arguments[^1]);
        Assert.Contains(Path.Combine(CacheRoot, id.ToString(System.Globalization.CultureInfo.InvariantCulture)), backup.Arguments);
        var destroyed = _commands.Calls.Where(call => call is { FileName: "zfs", Arguments: ["destroy", ..] }).Select(call => call.Arguments[1]).ToList();
        Assert.Equal(["pithyxtestm@pithyx-backup-20261101T000000Z", snapshot], destroyed);
        var forget = Assert.Single(_commands.Calls, call => call.FileName == "env" && call.Arguments.Contains("forget"));
        Assert.Equal(["--keep-daily", "7", "--keep-weekly", "4", "--keep-monthly", "12"], forget.Arguments.SkipWhile(argument => argument != "--keep-daily"));
        var job = await JobAsync(id);
        Assert.NotEqual(JsonValueKind.Null, job.GetProperty("lastSuccessAt").ValueKind);
        Assert.False(job.GetProperty("overdue").GetBoolean());
        Assert.Equal(0, await NotificationsAsync());
        Assert.Equal(300_310, run.GetProperty("repositoryBytes").GetInt64());
        Assert.Equal(300_310, job.GetProperty("repositoryBytes").GetInt64());
        Assert.Equal(90_600_000, job.GetProperty("protectedBytes").GetInt64());
        var stats = Assert.Single(_commands.Calls, call => call.FileName == "env" && call.Arguments.Contains("stats"));
        Assert.Equal(["stats", "--mode", "raw-data"], stats.Arguments.TakeLast(3));
        var target = JsonDocument.Parse(await _admin.GetStringAsync("/api/backups/targets", Token)).RootElement.GetProperty("targets")[0];
        Assert.Equal(15_718_360L * 1024, target.GetProperty("space").GetProperty("freeBytes").GetInt64());
    }

    [Fact]
    public async Task TheDaysCountTheRunsOfEachDayAndCarriesTheRepositorySizes()
    {
        var media = await CreateJobAsync("Media");
        var other = await CreateJobAsync("Other");
        var first = await RunAsync(media);
        var second = await RunAsync(other);
        _check = new CommandResult(1, "", "Fatal: repository contains errors\n", TimeSpan.Zero);
        await CheckAsync(media, JobState.Failed);
        // A day without runs keeps the sizes of the days before.
        await _daemon.ScalarAsync<long>("UPDATE backup_runs SET started_at = '2026-01-10T12:00:00.000Z' WHERE id = @id RETURNING id", new { id = first.GetProperty("id").GetInt64() });

        var summary = JsonDocument.Parse(await _admin.GetStringAsync("/api/backups/days?from=2026-01-09&to=2026-01-11", Token)).RootElement;
        var days = summary.GetProperty("days").EnumerateArray().ToList();
        var recent = JsonDocument.Parse(await _admin.GetStringAsync("/api/backups/days", Token)).RootElement.GetProperty("days").EnumerateArray().ToList();

        Assert.Equal(TimeZoneInfo.Local.Id, summary.GetProperty("timeZone").GetString());
        Assert.Equal(["2026-01-09", "2026-01-10", "2026-01-11"], days.Select(day => day.GetProperty("date").GetString()));
        Assert.Equal(days[1].GetProperty("start").GetDateTimeOffset(), days[0].GetProperty("end").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, days[0].GetProperty("repositoryBytes").ValueKind);
        Assert.Equal((1, 1, 1, 300_310L), (days[1].GetProperty("succeeded").GetInt32(), days[1].GetProperty("jobs").GetInt32(), days[1].GetProperty("jobsOk").GetInt32(), days[1].GetProperty("repositoryBytes").GetInt64()));
        Assert.Equal(first.GetProperty("addedBytes").GetInt64(), days[1].GetProperty("addedBytes").GetInt64());
        Assert.Equal((0, 300_310L), (days[2].GetProperty("jobs").GetInt32(), days[2].GetProperty("repositoryBytes").GetInt64()));
        Assert.Equal(30, recent.Count);
        var today = recent[^1];
        Assert.Equal((1, 0, 1, 2, 1), (today.GetProperty("succeeded").GetInt32(), today.GetProperty("warnings").GetInt32(), today.GetProperty("failed").GetInt32(), today.GetProperty("jobs").GetInt32(), today.GetProperty("jobsOk").GetInt32()));
        Assert.Equal(second.GetProperty("addedBytes").GetInt64(), today.GetProperty("addedBytes").GetInt64());
        Assert.Equal(2 * 300_310L, today.GetProperty("repositoryBytes").GetInt64());
        foreach (var query in new[] { "?from=2026-01-11&to=2026-01-09", "?from=2026-1-9", "?from=2025-01-01&to=2026-12-31" })
        {
            using var invalid = await _admin.GetAsync("/api/backups/days" + query, Token);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal(ErrorCodes.RequestBodyInvalid, await invalid.ErrorCodeAsync());
        }
    }

    [Fact]
    public async Task UnreadableFilesMakeAWarningAndTellTheAdministrators()
    {
        var id = await CreateJobAsync("Media");
        var locked = Path.Combine(SharePath, "Photos", "locked.db");
        var gone = Path.Combine(SharePath, "Photos", "tmp");
        var errors = string.Concat(
            JsonSerializer.Serialize(new { message_type = "error", error = new { message = $"open {locked}: permission denied" }, during = "archival", item = locked }), "\n",
            JsonSerializer.Serialize(new { message_type = "error", error = new { message = $"lstat {gone}: no such file or directory" }, during = "archival", item = gone }), "\n");
        _backup = new CommandResult(3, Fixture("restic-backup-warning.stdout") + errors, Fixture("restic-backup-warning.stderr"), TimeSpan.Zero);

        var run = await RunAsync(id);

        Assert.Equal("warning", run.GetProperty("state").GetString());
        Assert.Equal(3, run.GetProperty("warnings").GetInt32());
        var unreadable = run.GetProperty("unreadable").EnumerateArray().Select(item => (item.GetProperty("path").GetString(), item.GetProperty("reason").GetString())).ToList();
        // restic writes the fixture's error to stderr, which is read after stdout.
        Assert.Equal([("Media/Photos/locked.db", "permission"), ("Media/Photos/tmp", "missing"), ("/tank/shares/media/src/sub/locked", "permission")], unreadable);
        Assert.Equal(1, await NotificationsAsync(BackupJobService.RunWarningCode));
        Assert.Contains(_commands.Calls, call => call.Arguments.Contains("forget"));
    }

    [Fact]
    public async Task TheHistoryListsTheRunsOfEveryJobNewestFirstAndFilters()
    {
        var media = await CreateJobAsync("Media");
        var other = await CreateJobAsync("Other");
        await RunAsync(media);
        await RunAsync(other);
        _check = new CommandResult(1, "", "Fatal: repository contains errors\n", TimeSpan.Zero);
        await CheckAsync(media, JobState.Failed);

        var all = await HistoryAsync("");
        Assert.Equal([(media, "check"), (other, "backup"), (media, "backup")], all.Select(run => (run.GetProperty("jobId").GetInt64(), run.GetProperty("kind").GetString())));
        Assert.Equal([media, media], (await HistoryAsync($"?jobId={media}")).Select(run => run.GetProperty("jobId").GetInt64()));
        Assert.Equal(["backup", "backup"], (await HistoryAsync("?kind=backup")).Select(run => run.GetProperty("kind").GetString()));
        Assert.Equal(["failed"], (await HistoryAsync("?state=failed")).Select(run => run.GetProperty("state").GetString()));
        Assert.Empty(await HistoryAsync("?since=2999-01-01T00:00:00Z"));
        Assert.Empty(await HistoryAsync("?until=2000-01-01T00:00:00Z"));
        Assert.Equal(3, (await HistoryAsync("?until=2999-01-01T00:00:00Z")).Count);
        using (var unknown = await _admin.GetAsync("/api/backups/runs?kind=Nope", Token))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        }
        Assert.Equal(2, (await HistoryAsync("?kind=Backup")).Count);
        var first = Assert.Single(await HistoryAsync("?limit=1"));
        var next = await HistoryAsync($"?limit=2&before={first.GetProperty("id").GetInt64()}");
        Assert.Equal(all.Skip(1).Select(run => run.GetProperty("id").GetInt64()), next.Select(run => run.GetProperty("id").GetInt64()));
    }

    [Fact]
    public async Task AStaleLockIsRemovedAndTheRetentionRunsAgain()
    {
        var id = await CreateJobAsync("Media");
        _locked = 1;

        Assert.Equal("succeeded", (await RunAsync(id)).GetProperty("state").GetString());

        Assert.Equal(["forget", "unlock", "forget"], Exclusive());
        Assert.All(_commands.Calls.Where(call => call.Arguments.Contains("forget")), call => Assert.Equal("pithyx", call.Arguments[call.Arguments.ToList().IndexOf("--tag") + 1]));
    }

    [Fact]
    public async Task ALockInUseIsReportedAfterOneMoreTry()
    {
        var id = await CreateJobAsync("Media");
        _locked = 2;

        await RunAsync(id);

        Assert.Equal(["forget", "unlock", "forget"], Exclusive());
        Assert.Equal(ErrorCodes.BackupRepositoryLocked, (await JobAsync(id)).GetProperty("lastRun").GetProperty("errorCode").GetString());
    }

    private List<string> Exclusive() =>
        [.. _commands.Calls.Select(call => call.Arguments.FirstOrDefault(argument => argument is "forget" or "unlock")).OfType<string>()];

    [Fact]
    public async Task AFailedRunKeepsTheRepositoryAndTellsTheAdministrators()
    {
        var id = await CreateJobAsync("Media");
        _backup = new CommandResult(1, "", "subprocess ssh: " + Fixture("sftp-hostkey.stderr") + "Fatal: unable to open repository\n", TimeSpan.Zero);

        var run = await RunAsync(id, JobState.Failed);

        Assert.Equal("failed", run.GetProperty("state").GetString());
        Assert.Equal(ErrorCodes.BackupTargetHostKeyChanged, run.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(_commands.Calls, call => call.Arguments.Contains("forget"));
        Assert.Contains(_commands.Calls, call => call is { FileName: "zfs", Arguments: ["destroy", ..] });
        Assert.Equal(1, await NotificationsAsync(BackupJobService.RunFailedCode));
        Assert.Equal(1, await NotificationsAsync(BackupJobService.HostKeyChangedCode));
        var target = JsonDocument.Parse(await _admin.GetStringAsync("/api/backups/targets", Token)).RootElement.GetProperty("targets")[0];
        Assert.Equal(ErrorCodes.BackupTargetHostKeyChanged, target.GetProperty("lastTest").GetProperty("errorCode").GetString());

        await RunAsync(id, JobState.Failed);
        Assert.Equal(1, await NotificationsAsync(BackupJobService.HostKeyChangedCode));
    }

    [Fact]
    public async Task ANewSharedFolderDoesNotTakeThePlaceOfADeletedOne()
    {
        var id = await CreateJobAsync("Media");
        await _daemon.ScalarAsync<long>(
            """
            DELETE FROM shares WHERE id = @shareId;
            INSERT INTO shares (name, path, dataset, created_at, updated_at) VALUES ('Private', @path, 'pithyxtestm', 'x', 'x') RETURNING id;
            """,
            new { shareId = _shareId, path = SharePath });

        var run = await RunAsync(id, JobState.Failed);

        Assert.Equal(ErrorCodes.BackupSourceUnavailable, run.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(_commands.Calls, call => call.FileName == "unshare");
    }

    [Fact]
    public async Task AFolderOutsideAPoolCannotBeBackedUp()
    {
        var plain = await _daemon.ScalarAsync<long>(
            "INSERT INTO shares (name, path, created_at, updated_at) VALUES ('Plain', @path, 'x', 'x') RETURNING id", new { path = _root });
        var id = await CreateJobAsync("Plain", sources: new[] { new { shareId = plain, path = "" } });

        var run = await RunAsync(id, JobState.Failed);

        Assert.Equal(ErrorCodes.BackupSourceUnsupported, run.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(_commands.Calls, call => call.FileName == "unshare");
        var sources = JsonDocument.Parse(await _admin.GetStringAsync("/api/backups/sources", Token)).RootElement.GetProperty("sources");
        Assert.False(sources.EnumerateArray().Single(source => source.GetProperty("name").GetString() == "Plain").GetProperty("supported").GetBoolean());
        Assert.True(sources.EnumerateArray().Single(source => source.GetProperty("name").GetString() == "Media").GetProperty("supported").GetBoolean());
    }

    [Fact]
    public async Task OneRunAtATimeAndACancelledRunDropsItsSnapshot()
    {
        var id = await CreateJobAsync("Media");
        _commands.Hanging.Add("unshare --mount");

        using var started = await _admin.PostAsync($"/api/backups/jobs/{id}/run", new { });
        var boardId = (await started.JsonAsync()).GetProperty("id").GetInt64();
        var jobs = _daemon.Services.GetRequiredService<JobService>();
        await jobs.WaitForStateAsync(boardId, JobState.Running);
        await JobTestSupport.WaitUntilAsync(() => Task.FromResult(_commands.Calls.Any(call => call.FileName == "unshare")), "the backup to start");
        using (var busy = await _admin.PostAsync($"/api/backups/jobs/{id}/check", new { }))
        {
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
            Assert.Equal(ErrorCodes.BackupJobBusy, await busy.ErrorCodeAsync());
        }
        using (var deleted = await _admin.DeleteAsync($"/api/backups/jobs/{id}", Token))
        {
            Assert.Equal(ErrorCodes.BackupJobBusy, await deleted.ErrorCodeAsync());
        }
        using (var inUse = await _admin.DeleteAsync($"/api/backups/targets/{_targetId}", Token))
        {
            Assert.Equal(ErrorCodes.BackupTargetInUse, await inUse.ErrorCodeAsync());
        }

        using var cancel = await _admin.PostAsync($"/api/jobs/{boardId}/cancel", new { });
        await jobs.WaitForStateAsync(boardId, JobState.Cancelled);

        var run = (await RunsAsync(id))[0];
        Assert.Equal("cancelled", run.GetProperty("state").GetString());
        Assert.Contains(_commands.Calls, call => call is { FileName: "zfs", Arguments: ["destroy", ..] });
        Assert.Equal(0, await NotificationsAsync());
        using var free = await _admin.DeleteAsync($"/api/backups/jobs/{id}", Token);
        Assert.Equal(HttpStatusCode.NoContent, free.StatusCode);
    }

    [Fact]
    public async Task ACheckReadsItsShareOfTheDataAndAFailedCheckIsItsOwnEvent()
    {
        var id = await CreateJobAsync("Media", checkSchedule: "0 4 * * 0", checkReadPercent: 5);
        _check = new CommandResult(1, """{"message_type":"summary","num_errors":2}""" + "\n", "", TimeSpan.Zero);

        using var started = await _admin.PostAsync($"/api/backups/jobs/{id}/check", new { });
        var boardId = (await started.JsonAsync()).GetProperty("id").GetInt64();
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(boardId, JobState.Failed);

        var check = Assert.Single(_commands.Calls, call => call.FileName == "env" && call.Arguments.Contains("check"));
        Assert.Contains("--read-data-subset=5%", check.Arguments);
        var job = await JobAsync(id);
        Assert.Equal(ErrorCodes.BackupCheckFailed, job.GetProperty("lastCheck").GetProperty("errorCode").GetString());
        Assert.Equal("check", job.GetProperty("lastCheck").GetProperty("kind").GetString());
        Assert.NotEqual(JsonValueKind.Null, job.GetProperty("nextCheckAt").ValueKind);
        Assert.Equal(1, await NotificationsAsync(BackupJobService.CheckFailedCode));
    }

    [Fact]
    public async Task TheSchedulerStartsARunWhenItIsDueAndOnlyOnce()
    {
        var id = await CreateJobAsync("Media", schedule: "*/5 * * * *");
        var scheduler = _daemon.Services.GetRequiredService<BackupScheduler>();
        var due = await scheduler.TickAsync(Token);
        Assert.Empty(await RunsAsync(id));

        _factory.Time.Advance(due - _factory.Time.GetUtcNow() + TimeSpan.FromSeconds(1));
        await scheduler.TickAsync(Token);
        await JobTestSupport.WaitUntilAsync(async () => (await RunsAsync(id)) is [{ } run] && run.GetProperty("state").GetString() == "succeeded", "the scheduled run");
        await scheduler.TickAsync(Token);

        var runs = await RunsAsync(id);
        Assert.Equal("schedule", Assert.Single(runs).GetProperty("trigger").GetString());
    }

    [Fact]
    public async Task ABackupWhoseTargetIsAwayIsTriedAgainAndToldOnce()
    {
        var id = await CreateJobAsync("Media", schedule: "0 3 * * *");
        var scheduler = _daemon.Services.GetRequiredService<BackupScheduler>();
        _backup = new CommandResult(1, "", "Fatal: unable to save snapshot: connection lost\n", TimeSpan.Zero);
        await scheduler.TickAsync(Token);
        _factory.Time.Advance((await JobAsync(id)).GetProperty("nextRunAt").GetDateTimeOffset() - _factory.Time.GetUtcNow());
        await scheduler.TickAsync(Token);
        await EndedAsync(1, JobState.Failed);
        var next = (await JobAsync(id)).GetProperty("nextRunAt").GetDateTimeOffset();
        Assert.Equal(TimeSpan.FromMinutes(15), next - _factory.Time.GetUtcNow());

        _factory.Time.Advance(TimeSpan.FromMinutes(15));
        await scheduler.TickAsync(Token);
        await EndedAsync(2, JobState.Failed);
        Assert.Equal(1, await NotificationsAsync(BackupJobService.RunFailedCode));

        _backup = new CommandResult(0, Fixture("restic-backup-warning.stdout"), "", TimeSpan.Zero);
        _factory.Time.Advance(TimeSpan.FromMinutes(30));
        await scheduler.TickAsync(Token);
        await EndedAsync(3, JobState.Succeeded);
        var regular = (await JobAsync(id)).GetProperty("nextRunAt").GetDateTimeOffset() - _factory.Time.GetUtcNow();
        Assert.InRange(regular, TimeSpan.FromHours(20), TimeSpan.FromHours(24));

        async Task EndedAsync(int runs, JobState state)
        {
            await JobTestSupport.WaitUntilAsync(async () => (await RunsAsync(id)).Count == runs, $"run {runs}");
            var board = (await RunsAsync(id))[0].GetProperty("boardJobId").GetInt64();
            await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(board, state);
        }
    }

    [Fact]
    public async Task WhatTheBoxMissedWhileItWasOffRunsSoonAfterTheStart()
    {
        var missed = await CreateJobAsync("Media", schedule: "0 0 1 1 *", checkSchedule: "0 0 1 1 *");
        var fresh = await CreateJobAsync("Other", schedule: "0 0 1 1 *");
        await _daemon.ScalarAsync<long>("UPDATE backup_jobs SET updated_at = '2020-06-01T00:00:00.0000000Z' WHERE id = @missed RETURNING id", new { missed });
        using var started = new BackupScheduler(_daemon.Services.GetRequiredService<BackupJobService>(), _factory.Time, NullLogger<BackupScheduler>.Instance);

        Assert.Equal(_factory.Time.GetUtcNow() + BackupRetries.StartDelay, await started.TickAsync(Token));
        Assert.Empty(await RunsAsync(missed));
        _factory.Time.Advance(BackupRetries.StartDelay);
        // The check meets the backup and waits for it.
        Assert.Equal(_factory.Time.GetUtcNow() + BackupScheduler.BusyRetry, await started.TickAsync(Token));

        await JobTestSupport.WaitUntilAsync(async () => (await JobAsync(missed)).GetProperty("lastRun").ValueKind != JsonValueKind.Null, "the missed run");
        Assert.Empty(await RunsAsync(fresh));
    }

    [Fact]
    public async Task AJobWithoutASuccessfulRunIsOverdueOnceUntilItSucceeds()
    {
        var id = await CreateJobAsync("Media", schedule: "0 3 * * *");
        var service = _daemon.Services.GetRequiredService<BackupJobService>();
        Assert.NotNull(await service.NotifyOverdueAsync(Token));
        // The scheduler has to know the job before the time passes, or it takes the run as missed and waits ten minutes.
        var scheduler = _daemon.Services.GetRequiredService<BackupScheduler>();
        await scheduler.TickAsync(Token);

        // The scheduled runs of these days fail, so the job falls behind.
        _backup = new CommandResult(1, "", "Fatal: unexpected\n", TimeSpan.Zero);
        _factory.Time.Advance(TimeSpan.FromDays(3) + TimeSpan.FromHours(1));
        await scheduler.TickAsync(Token);
        List<JsonElement> scheduled = [];
        await JobTestSupport.WaitUntilAsync(async () => (scheduled = await RunsAsync(id)).Count > 0, "the scheduled run");
        // The run's row ends before the backup is free again; its box job ends after that.
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(scheduled[0].GetProperty("boardJobId").GetInt64(), JobState.Failed);
        await service.NotifyOverdueAsync(Token);
        await service.NotifyOverdueAsync(Token);

        Assert.Equal(1, await NotificationsAsync(BackupJobService.OverdueCode));
        Assert.True((await JobAsync(id)).GetProperty("overdue").GetBoolean());
        _backup = new CommandResult(0, Fixture("restic-backup-warning.stdout"), "", TimeSpan.Zero);
        await RunAsync(id);
        Assert.False((await JobAsync(id)).GetProperty("overdue").GetBoolean());
    }

    [Fact]
    public async Task ARunLeftRunningByARestartBecomesInterrupted()
    {
        var id = await CreateJobAsync("Media");
        await _daemon.ScalarAsync<long>(
            "INSERT INTO backup_runs (job_id, kind, trigger, state, started_at) VALUES (@id, 'backup', 'schedule', 'running', '2026-11-01T00:00:00.000Z') RETURNING id", new { id });

        await _daemon.Services.GetRequiredService<BackupJobService>().RecoverAsync(Token);

        var run = Assert.Single(await RunsAsync(id));
        Assert.Equal("interrupted", run.GetProperty("state").GetString());
        Assert.NotEqual(JsonValueKind.Null, run.GetProperty("finishedAt").ValueKind);
    }

    /// <summary>A job on Media/Photos with one version that holds a.txt and sub/b.txt; on the box b.txt changed since.</summary>
    private async Task<long> CreateTestedJobAsync(int limitGib = 0)
    {
        var photos = Path.Combine(SharePath, "Photos");
        var id = await CreateJobAsync("Media", sources: new[] { new { shareId = _shareId, path = "Photos" } }, testLimitGib: limitGib);
        _stored[Made] = new() { ["a.txt"] = "first", ["sub/b.txt"] = "old b" };
        _versions = Versions((Made, Made, "2026-11-23T03:00:00Z", false));
        // restic lists every folder above the backed up one as well.
        var above = photos.Split('/')[1..].Aggregate(new List<string>(), (list, part) => [.. list, list.LastOrDefault() + "/" + part]);
        _list = string.Join('\n', (string[])[
            .. above.Select(folder => Node(folder, "dir", 0)),
            Node(photos + "/a.txt", "file", 5),
            Node(photos + "/sub", "dir", 0),
            Node(photos + "/sub/b.txt", "file", 5),
        ]) + "\n";
        Directory.CreateDirectory(Path.Combine(photos, "sub"));
        File.WriteAllText(Path.Combine(photos, "a.txt"), "first");
        File.SetLastWriteTimeUtc(Path.Combine(photos, "a.txt"), StoredTime);
        File.WriteAllText(Path.Combine(photos, "sub", "b.txt"), "new b");
        await RunAsync(id);
        _commands.ClearCalls();
        return id;
    }

    private static string Node(string path, string type, long size) =>
        JsonSerializer.Serialize(new { name = Path.GetFileName(path), type, path, size, mtime = StoredTime, message_type = "node" });

    private async Task<JsonElement> StartAsync(long id, string kind, JobState state)
    {
        using var started = await _admin.PostAsync($"/api/backups/jobs/{id}/{kind}", new { });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var boardId = (await started.JsonAsync()).GetProperty("id").GetInt64();
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(boardId, state);
        return (await RunsAsync(id))[0];
    }

    [Fact]
    public async Task ARestoreTestBringsTheVersionBackWithoutTheBoxesCacheAndTicksItOff()
    {
        var id = await CreateTestedJobAsync();

        var run = await StartAsync(id, "test", JobState.Succeeded);

        Assert.Equal("test", run.GetProperty("kind").GetString());
        Assert.Equal((2, 10, 1), (run.GetProperty("files").GetInt64(), run.GetProperty("bytes").GetInt64(), run.GetProperty("compared").GetInt64()));
        var restore = Assert.Single(_commands.Calls, call => call.Arguments.Contains("restore")).Arguments.ToList();
        Assert.Equal(Path.Combine(TestRoot, $"{id}", "cache"), restore[restore.IndexOf("--cache-dir") + 1]);
        Assert.Empty(Directory.EnumerateFileSystemEntries(TestRoot));
        Assert.Equal("new b", File.ReadAllText(Path.Combine(SharePath, "Photos", "sub", "b.txt")));
        Assert.NotEqual(JsonValueKind.Null, (await VersionsAsync(id))[0].GetProperty("testedAt").ValueKind);
        var job = await JobAsync(id);
        Assert.Equal("succeeded", job.GetProperty("lastTest").GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("damage").ValueKind);
    }

    [Fact]
    public async Task DamageOnTheTargetIsNamedWarnsEveryBackupAndHealsWithARepair()
    {
        var id = await CreateTestedJobAsync();
        var file = Path.Combine(SharePath, "Photos", "a.txt");
        _restoreErrors = $$"""{"message_type":"error","error":{"message":"decrypting blob <data/cbb774c4> from 62252fbb failed: ciphertext verification failed"},"during":"restore","item":"{{file}}"}""" + "\n";

        var failed = await StartAsync(id, "test", JobState.Failed);

        Assert.Equal(ErrorCodes.BackupTestFailed, failed.GetProperty("errorCode").GetString());
        Assert.Equal("Media/Photos/a.txt", failed.GetProperty("errorParams").GetProperty("files").GetString());
        Assert.Equal(("Media/Photos/a.txt", "damaged"), (failed.GetProperty("unreadable")[0].GetProperty("path").GetString(), failed.GetProperty("unreadable")[0].GetProperty("reason").GetString()));
        Assert.Equal(1, await NotificationsAsync(BackupJobService.TestFailedCode));
        Assert.Equal(JsonValueKind.Null, (await VersionsAsync(id))[0].GetProperty("testedAt").ValueKind);
        Assert.False((await JobAsync(id)).GetProperty("damage").GetProperty("onlyOlder").GetBoolean());

        _backup = new CommandResult(0, Fixture("restic-backup-warning.stdout"), "", TimeSpan.Zero);
        var backup = await RunAsync(id);
        Assert.Equal(("warning", ErrorCodes.BackupRepositoryDamaged), (backup.GetProperty("state").GetString(), backup.GetProperty("errorCode").GetString()));

        // restic sends the file again and says so with an error and its exit code for incomplete backups.
        _backup = new CommandResult(3, Fixture("restic-backup-warning.stdout"), $$"""{"message_type":"error","error":{"message":"parts of {{file}} not found in the repository index; storing the file again"},"during":"archival","item":"{{file}}"}""" + "\n", TimeSpan.Zero);
        _checks.Enqueue(new CommandResult(1, """{"message_type":"summary","num_errors":1,"broken_packs":["62252fbb"]}""" + "\n", "", TimeSpan.Zero));
        _checks.Enqueue(Ok);
        _commands.ClearCalls();
        var repair = await StartAsync(id, "repair", JobState.Succeeded);

        Assert.Equal(("repair", "succeeded"), (repair.GetProperty("kind").GetString(), repair.GetProperty("state").GetString()));
        Assert.Contains(_commands.Calls, call => call.Arguments.TakeLast(4).SequenceEqual(["repair", "packs", "--", "62252fbb"]));
        Assert.Contains(_commands.Calls, call => call.Arguments.TakeLast(2).SequenceEqual(["repair", "index"]));
        var job = await JobAsync(id);
        Assert.Equal(JsonValueKind.Null, job.GetProperty("damage").ValueKind);
        Assert.Equal("repair", job.GetProperty("lastRun").GetProperty("kind").GetString());
        // The failed test is history: the page no longer shows its error.
        Assert.Equal(JsonValueKind.Null, job.GetProperty("lastTest").ValueKind);
    }

    [Fact]
    public async Task ARepairThatCannotHealOlderVersionsSaysSoAndLaterBackupsAreFineAgain()
    {
        var id = await CreateTestedJobAsync();
        _backup = new CommandResult(0, Fixture("restic-backup-warning.stdout"), "", TimeSpan.Zero);
        _checks.Enqueue(Ok);
        _checks.Enqueue(new CommandResult(1, """{"message_type":"summary","num_errors":2}""" + "\n", "Fatal: repository contains errors", TimeSpan.Zero));

        var repair = await StartAsync(id, "repair", JobState.Succeeded);

        Assert.Equal(("warning", ErrorCodes.BackupRepairIncomplete), (repair.GetProperty("state").GetString(), repair.GetProperty("errorCode").GetString()));
        Assert.Equal(2, repair.GetProperty("errorParams").GetProperty("count").GetInt32());
        Assert.True((await JobAsync(id)).GetProperty("damage").GetProperty("onlyOlder").GetBoolean());
        Assert.Equal("succeeded", (await RunAsync(id)).GetProperty("state").GetString());
    }

    // Found on a test box: a single lost block kept restic from restoring older versions and from ever pruning again (#514).
    [Fact]
    public async Task ARepairTakesWhatIsLostOutOfOlderVersionsAndListsIt()
    {
        var id = await CreateTestedJobAsync();
        var photos = Path.Combine(SharePath, "Photos");
        _backup = new CommandResult(0, Fixture("restic-backup-warning.stdout"), "", TimeSpan.Zero);
        _checks.Enqueue(new CommandResult(1, """{"message_type":"summary","num_errors":2}""" + "\n", "", TimeSpan.Zero));
        _checks.Enqueue(Ok);
        _lost.Enqueue(LostIn("87a0dfd8", $"file \"{photos}/old.txt\": removed missing content", $"dir \"{photos}/gone\": replaced with empty directory"));
        _commands.ClearCalls();

        var repair = await StartAsync(id, "repair", JobState.Succeeded);

        Assert.Equal(("warning", ErrorCodes.BackupRepairIncomplete), (repair.GetProperty("state").GetString(), repair.GetProperty("errorCode").GetString()));
        Assert.Equal(("removed", 2), (repair.GetProperty("errorParams").GetProperty("reason").GetString(), repair.GetProperty("errorParams").GetProperty("count").GetInt32()));
        Assert.Equal(
            [("Media/Photos/gone", "damaged"), ("Media/Photos/old.txt", "damaged")],
            repair.GetProperty("unreadable").EnumerateArray().Select(item => (item.GetProperty("path").GetString(), item.GetProperty("reason").GetString())).TakeLast(2));
        var calls = _commands.Calls.Select(call => call.Arguments.ToList()).ToList();
        var rewrite = calls.FindIndex(arguments => arguments.Contains("rewrite"));
        Assert.Equal(["rewrite", "--forget", "--exclude", photos + "/gone", "--exclude", photos + "/old.txt", "--", "87a0dfd8"], calls[rewrite].SkipWhile(argument => argument != "rewrite"));
        // The retention can only free space once no version misses anything.
        Assert.True(calls.FindIndex(arguments => arguments.Contains("--prune")) > rewrite);
        Assert.Equal(JsonValueKind.Null, (await JobAsync(id)).GetProperty("damage").ValueKind);
    }

    [Fact]
    public async Task ARepairTakesNothingOutWhenResticCouldNotReadEverything()
    {
        var id = await CreateTestedJobAsync();
        _backup = new CommandResult(0, Fixture("restic-backup-warning.stdout"), "", TimeSpan.Zero);
        _checks.Enqueue(Ok);
        _checks.Enqueue(new CommandResult(1, """{"message_type":"summary","num_errors":1}""" + "\n", "", TimeSpan.Zero));
        _lost.Enqueue(LostIn("87a0dfd8", "dir \"/\": not readable") with { StandardError = "Load(<data/4b93788a57>, 244, 253) failed: file does not exist\n" });
        _commands.ClearCalls();

        var repair = await StartAsync(id, "repair", JobState.Succeeded);

        Assert.Equal("damaged", repair.GetProperty("errorParams").GetProperty("reason").GetString());
        Assert.DoesNotContain(_commands.Calls, call => call.Arguments.Contains("rewrite") || call.StandardInput?.Contains("damaged-", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task ARestoreLeavesOutWhatIsLostAndNamesIt()
    {
        var id = await CreateTestedJobAsync();
        var photos = Path.Combine(SharePath, "Photos");
        _unknownBlob = true;
        _lost.Enqueue(LostIn(Made[..8], $"file \"{photos}/a.txt\": removed missing content", $"file \"{SharePath}/elsewhere.txt\": removed missing content"));
        _stored[Made].Remove("a.txt");
        using (await _admin.PostAsync($"/api/backups/jobs/{id}/browse", new { }))
        {
        }
        var version = (await VersionsAsync(id))[0].GetProperty("id").GetInt64();
        File.WriteAllText(Path.Combine(photos, "sub", "b.txt"), "changed");
        _commands.ClearCalls();

        using var started = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/restore", new { versionId = version, paths = RestoredFolder, conflict = "overwrite" }, Token);
        var job = await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync((await started.JsonAsync()).GetProperty("id").GetInt64(), JobState.Failed);

        Assert.Equal((ErrorCodes.BackupRestoreFailed, "damaged", "Media/Photos/a.txt"), (job.ErrorCode, job.ErrorParams!["reason"]?.ToString(), job.ErrorParams["files"]?.ToString()));
        Assert.Equal("old b", File.ReadAllText(Path.Combine(photos, "sub", "b.txt")));
        Assert.True(File.Exists(Path.Combine(photos, "a.txt")));
        var restore = _commands.Calls.Last(call => call.Arguments.Contains("restore")).Arguments;
        Assert.Equal(["!" + photos + "/a.txt"], restore.Where(argument => argument.StartsWith('!')));
        Assert.NotEqual(JsonValueKind.Null, (await JobAsync(id)).GetProperty("damage").ValueKind);
    }

    [Fact]
    public async Task ARetentionThatFailsOverMissingDataMarksTheBackupAsDamaged()
    {
        var id = await CreateTestedJobAsync();
        _backup = new CommandResult(0, Fixture("restic-backup-warning.stdout"), "", TimeSpan.Zero);
        _forgotten = new CommandResult(1, "", "Fatal: index is not complete\n", TimeSpan.Zero);

        var run = await RunAsync(id);

        Assert.Equal(("warning", ErrorCodes.BackupRepositoryDamaged), (run.GetProperty("state").GetString(), run.GetProperty("errorCode").GetString()));
        Assert.False((await JobAsync(id)).GetProperty("damage").GetProperty("onlyOlder").GetBoolean());
    }

    private static CommandResult LostIn(string snapshot, params string[] lines) =>
        new(0, $"\nsnapshot {snapshot} of [/x] at 2026-12-31 02:53:30 +0100 CET by box\n" + string.Concat(lines.Select(line => "  " + line + "\n")) + "would save new snapshot\n", "", TimeSpan.Zero);

    [Fact]
    public async Task AKeyTheRepositoryNoLongerTakesIsDamageOnceTheBoxHasOpenedIt()
    {
        var id = await CreateTestedJobAsync();
        _backup = new CommandResult(12, "", "Fatal: wrong password or no key found\n", TimeSpan.Zero);
        Assert.Equal(ErrorCodes.BackupRepositoryWrongKey, (await RunAsync(id, JobState.Failed)).GetProperty("errorCode").GetString());
        Assert.Equal(JsonValueKind.Null, (await JobAsync(id)).GetProperty("damage").ValueKind);

        await _daemon.ScalarAsync<long>("UPDATE backup_jobs SET repository_files = '{}' WHERE id = @id RETURNING id", new { id });

        Assert.Equal(ErrorCodes.BackupRepositoryDamaged, (await RunAsync(id, JobState.Failed)).GetProperty("errorCode").GetString());
        Assert.NotEqual(JsonValueKind.Null, (await JobAsync(id)).GetProperty("damage").ValueKind);
    }

    [Fact]
    public async Task ADamagedFileNeverTakesThePlaceOfTheGoodOneInARestore()
    {
        var id = await CreateTestedJobAsync();
        var file = Path.Combine(SharePath, "Photos", "a.txt");
        _stored[Made]["a.txt"] = "fi\0st";
        _restoreErrors = $$"""{"message_type":"error","error":{"message":"ciphertext verification failed"},"during":"restore","item":"{{file}}"}""" + "\n";
        using (await _admin.PostAsync($"/api/backups/jobs/{id}/browse", new { }))
        {
        }
        var version = (await VersionsAsync(id))[0].GetProperty("id").GetInt64();

        using var started = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/restore", new { versionId = version, paths = RestoredTestFiles, conflict = "overwrite" }, Token);
        var boardId = (await started.JsonAsync()).GetProperty("id").GetInt64();
        var job = await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(boardId, JobState.Failed);

        Assert.Equal(ErrorCodes.BackupRestoreFailed, job.ErrorCode);
        Assert.Equal(("damaged", "Media/Photos/a.txt"), (job.ErrorParams!["reason"]?.ToString(), job.ErrorParams["files"]?.ToString()));
        Assert.Equal("first", File.ReadAllText(file));
        Assert.Equal("fi\0st", File.ReadAllText(Path.Combine(SharePath, "Photos", "a (damaged) (version 2026-11-23 03.00 UTC).txt")));
        Assert.Equal("old b", File.ReadAllText(Path.Combine(SharePath, "Photos", "sub", "b.txt")));
        Assert.NotEqual(JsonValueKind.Null, (await JobAsync(id)).GetProperty("damage").ValueKind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoredFilesWithTheGroupsOfAnotherShareGetTheRightsOfTheFolderTheyGoInto(bool adopted)
    {
        var id = await CreateTestedJobAsync();
        await ShareGroups.AllocateAsync(_daemon.Services.GetRequiredService<SqliteConnectionFactory>(), _factory.Time, Token);
        var read = await _daemon.ScalarAsync<long>("SELECT read_gid FROM shares WHERE id = @id", new { id = _shareId });
        var write = await _daemon.ScalarAsync<long>("SELECT write_gid FROM shares WHERE id = @id", new { id = _shareId });
        _acl = adopted ? "user::rwx\ngroup:39990:r-x\ngroup:39991:rwx\n" : $"user::rwx\ngroup:{read}:r-x\t#effective:r--\ngroup:{write}:rwx\n";
        using (await _admin.PostAsync($"/api/backups/jobs/{id}/browse", new { }))
        {
        }
        var version = (await VersionsAsync(id))[0].GetProperty("id").GetInt64();
        _commands.ClearCalls();

        using var started = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/restore", new { versionId = version, paths = RestoredTestFiles, conflict = "overwrite" }, Token);
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync((await started.JsonAsync()).GetProperty("id").GetInt64(), JobState.Succeeded);

        Assert.Equal(adopted ? 1 : 0, _commands.Calls.Count(call => call.FileName == "chown" && call.Arguments.Contains("-h")));
        Assert.Equal(adopted ? 2 : 0, _commands.Calls.Count(call => call.FileName == "setfacl" && call.Arguments.Contains(ShareAcls.Entries(read, write))));
    }

    // The owner's decision on #518: what this box backed up comes back as it was, also with the rights of another folder of the box.
    [Theory]
    [InlineData("share", true, false, false)]
    [InlineData("group", true, false, false)]
    [InlineData("none", true, false, false)]
    [InlineData("gone", true, false, true)]
    [InlineData("share", false, false, true)]
    [InlineData("none", false, false, true)]
    [InlineData("share", true, true, true)]
    public async Task AVersionOfThisBoxKeepsOwnersAndRightsWhereItWas(string groups, bool own, bool elsewhere, bool adopted)
    {
        var id = await CreateTestedJobAsync();
        await _daemon.ScalarAsync<long>("INSERT INTO shares (name, path, dataset, created_at, updated_at) VALUES ('Other', @path, 'pithyxtestm/other', 'x', 'x') RETURNING id", new { path = SharePath + "-other" });
        await _daemon.ScalarAsync<long>("INSERT INTO id_allocations (id, kind, name, allocated_at) VALUES (39980, 'group', 'family', 'x') RETURNING id");
        await _daemon.ScalarAsync<long>("INSERT INTO groups (id, name, created_at, updated_at) VALUES (39980, 'family', 'x', 'x') RETURNING id");
        await ShareGroups.AllocateAsync(_daemon.Services.GetRequiredService<SqliteConnectionFactory>(), _factory.Time, Token);
        var gid = groups switch
        {
            "share" => await _daemon.ScalarAsync<long>("SELECT write_gid FROM shares WHERE name = 'Other'"),
            "group" => 39980,
            _ => 39990,
        };
        Directory.CreateDirectory(Path.Combine(SharePath, "Restored"));
        _acl = groups == "none" ? "user::rwx\ngroup::r-x\nother::---\n" : $"user::rwx\ngroup::---\ngroup:{gid}:rwx\n";
        if (!own)
        {
            await _daemon.ScalarAsync<long>("DELETE FROM backup_runs RETURNING 1");
            await _daemon.ScalarAsync<long>("UPDATE backup_versions SET own = 0 RETURNING 1");
        }
        using (await _admin.PostAsync($"/api/backups/jobs/{id}/browse", new { }))
        {
        }
        var version = (await VersionsAsync(id))[0].GetProperty("id").GetInt64();
        _commands.ClearCalls();

        await RestoreAsync(id, new { versionId = version, paths = RestoredTestFiles, destination = elsewhere ? new { shareId = _shareId, path = "Restored" } : null, conflict = "overwrite" });

        Assert.Equal(adopted, _commands.Calls.Any(call => call.FileName == "chown" && call.Arguments.Contains("-h")));
    }

    // Found on a test box: one file moved into the share with the rights of another folder took the owner of every file restored with it (#502).
    [Fact]
    public async Task OnlyTheFilesWithTheGroupsOfAnotherShareGetNewRightsWhenOthersHaveTheRightOnes()
    {
        var id = await CreateTestedJobAsync();
        await ShareGroups.AllocateAsync(_daemon.Services.GetRequiredService<SqliteConnectionFactory>(), _factory.Time, Token);
        var write = await _daemon.ScalarAsync<long>("SELECT write_gid FROM shares WHERE id = @id", new { id = _shareId });
        _firstAcl = "user::rwx\ngroup:39990:r-x\ngroup:39991:rwx\n";
        _acl = $"user::rwx\ngroup:{write}:rwx\n";
        using (await _admin.PostAsync($"/api/backups/jobs/{id}/browse", new { }))
        {
        }
        var version = (await VersionsAsync(id))[0].GetProperty("id").GetInt64();
        _commands.ClearCalls();

        using var started = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/restore", new { versionId = version, paths = RestoredTestFiles, conflict = "overwrite" }, Token);
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync((await started.JsonAsync()).GetProperty("id").GetInt64(), JobState.Succeeded);

        var owners = Assert.Single(_commands.Calls, call => call.FileName == "chown" && call.Arguments.Contains("-h"));
        Assert.EndsWith(RestoredTestFiles[0][(RestoredTestFiles[0].LastIndexOf('/') + 1)..], owners.Arguments[^1], StringComparison.Ordinal);
    }

    /// <summary>An installed app with data, and a backup of only it with one version that holds <paramref name="stored"/>.</summary>
    private async Task<(long Id, long Version)> CreateAppJobAsync(IReadOnlyDictionary<string, string> stored)
    {
        var package = TarBuilder.MinimalPackage(AppId, "1.0.0", TarBuilder.Manifest(AppId, "1.0.0", "", "")).End().Gzip();
        using var upload = await _admin.PutAsync("/api/apps/packages", new ByteArrayContent(package), Token);
        var packageId = (await upload.JsonAsync()).GetProperty("packageId").GetString();
        using var install = await _admin.PostAsJsonAsync($"/api/apps/packages/{packageId}/install", new { pool = "pithyxtestm", access = "everybody" }, Token);
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync((await install.JsonAsync()).GetProperty("id").GetInt64(), JobState.Succeeded);
        Directory.CreateDirectory(Path.Combine(AppRoot, "volumes", "db"));
        File.WriteAllText(Path.Combine(AppRoot, "volumes", "db", "notes.db"), "now");
        File.WriteAllText(Path.Combine(AppRoot, "volumes", "later.txt"), "later");
        await _daemon.ScalarAsync<long>("INSERT INTO app_storage (app_id, user_id, key, value, updated_at) SELECT @AppId, id, 'theme', '\"dark\"', 'x' FROM users RETURNING 1", new { AppId });

        using var created = await _admin.PostAsync("/api/backups/jobs", Request("Apps", sources: Array.Empty<object>(), apps: [AppId]));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Token));
        var id = (await created.JsonAsync()).GetProperty("job").GetProperty("id").GetInt64();
        _commands.ClearCalls();
        _stored[Made] = stored.ToDictionary(file => AppRoot + "/" + file.Key, file => file.Value);
        _versions = JsonSerializer.Serialize(new[] { new { id = Made, time = "2026-11-23T03:00:00Z", paths = new[] { AppRoot }, summary = new { files_new = 1 } } }) + "\n";
        await RunAsync(id);
        using (await _admin.PostAsync($"/api/backups/jobs/{id}/browse", new { }))
        {
        }
        return (id, (await VersionsAsync(id))[0].GetProperty("id").GetInt64());
    }

    private async Task<Job> RestoreAppAsync(long id, long version, JobState state)
    {
        using var started = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/restore", new { versionId = version, paths = RestoredApp, conflict = "keepBoth" }, Token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        return await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync((await started.JsonAsync()).GetProperty("id").GetInt64(), state);
    }

    private void AssertAppUntouched()
    {
        Assert.Equal("now", File.ReadAllText(Path.Combine(AppRoot, "volumes", "db", "notes.db")));
        Assert.Equal("later", File.ReadAllText(Path.Combine(AppRoot, "volumes", "later.txt")));
        Assert.Equal(["current", "versions", "volumes"], Directory.EnumerateFileSystemEntries(AppRoot).Select(Path.GetFileName).Where(name => name != "run").Order(StringComparer.Ordinal));
        Assert.False(_daemon.Services.GetRequiredService<AppRegistry>().IsBusy(AppId));
    }

    [Fact]
    public async Task AnAppIsBackedUpWithWhatItKeepsPerUserAndComesBackAsAWhole()
    {
        string? values = null;
        var busy = false;
        _onSnapshot = () =>
        {
            values = File.ReadAllText(Path.Combine(AppRoot, "storage.json"));
            busy = _daemon.Services.GetRequiredService<AppRegistry>().IsBusy(AppId);
        };
        var (id, version) = await CreateAppJobAsync(new Dictionary<string, string>
        {
            ["volumes/db/notes.db"] = "then",
            ["storage.json"] = """{"version":1,"users":{"admin":{"theme":"light"},"gone":{"theme":"dark"}}}""",
        });

        Assert.Equal("""{"version":1,"users":{"admin":{"theme":"dark"}}}""", values);
        Assert.True(busy);
        AssertAppUntouched();
        var backup = Assert.Single(_commands.Calls, call => call.FileName == "unshare");
        Assert.Equal(AppRoot, backup.Arguments[^1]);
        Assert.Contains(AppRoot + "/versions", backup.Arguments);
        Assert.DoesNotContain("*.tmp", backup.Arguments);
        Assert.Equal("Apps/" + AppId, (await FilesAsync(id, version, "")).GetProperty("entries")[0].GetProperty("name").GetString());

        using (var part = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/restore", new { versionId = version, paths = RestoredAppPart, conflict = "overwrite" }, Token))
        {
            Assert.Equal(HttpStatusCode.Conflict, part.StatusCode);
            Assert.Equal(ErrorCodes.BackupAppPartial, await part.ErrorCodeAsync());
        }
        await RestoreAppAsync(id, version, JobState.Succeeded);

        Assert.Equal("then", File.ReadAllText(Path.Combine(AppRoot, "volumes", "db", "notes.db")));
        Assert.False(File.Exists(Path.Combine(AppRoot, "volumes", "later.txt")));
        Assert.Equal("\"light\"", await _daemon.ScalarAsync<string>("SELECT value FROM app_storage WHERE app_id = @AppId", new { AppId }));
        Assert.DoesNotContain(Directory.EnumerateDirectories(AppRoot), folder => Path.GetFileName(folder).StartsWith(".pithyx-restore-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAppThatDoesNotStartWithTheRestoredDataGetsItsOwnBack()
    {
        var (id, version) = await CreateAppJobAsync(new Dictionary<string, string> { ["volumes/db/notes.db"] = "then" });
        const string Backend = """{"compose":"backend/compose.yaml","endpoints":{"api":{"service":"web","port":8080}},"lifecycle":"always"}""";
        await _daemon.ScalarAsync<long>("UPDATE apps SET manifest = json_set(manifest, '$.backend', json(@Backend)) WHERE id = @AppId RETURNING 1", new { Backend, AppId });
        await _daemon.Services.GetRequiredService<AppRegistry>().ReloadAsync(Token);

        var job = await RestoreAppAsync(id, version, JobState.Failed);

        Assert.Equal((ErrorCodes.BackupRestoreFailed, "app_start", AppId), (job.ErrorCode, job.ErrorParams!["reason"]?.ToString(), job.ErrorParams["id"]?.ToString()));
        AssertAppUntouched();
    }

    [Theory]
    [InlineData("ciphertext verification failed", "app_damaged")]
    [InlineData("permission denied", "app_errors")]
    public async Task AnAppKeepsItsDataWhenTheVersionIsNotWhole(string message, string reason)
    {
        var (id, version) = await CreateAppJobAsync(new Dictionary<string, string> { ["volumes/db/notes.db"] = "th\0n" });
        _restoreErrors = $$"""{"message_type":"error","error":{"message":"{{message}}"},"during":"restore","item":"{{AppRoot}}/volumes/db/notes.db"}""" + "\n";

        var job = await RestoreAppAsync(id, version, JobState.Failed);

        Assert.Equal((ErrorCodes.BackupRestoreFailed, reason), (job.ErrorCode, job.ErrorParams!["reason"]?.ToString()));
        AssertAppUntouched();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARestoreOfAnAppCutOffByARestartIsUndone(bool emptied)
    {
        await CreateAppJobAsync(new Dictionary<string, string> { ["volumes/db/notes.db"] = "then" });
        var volumes = Path.Combine(AppRoot, "volumes");
        var old = Path.Combine(AppRoot, ".pithyx-restore-7", "old");
        Directory.CreateDirectory(old);
        Directory.Move(Path.Combine(volumes, "db"), Path.Combine(old, "db"));
        if (emptied)
        {
            // Everything had moved away and the restored state was half in place.
            File.Move(Path.Combine(volumes, "later.txt"), Path.Combine(old, "later.txt"));
            Directory.CreateDirectory(Path.Combine(AppRoot, ".pithyx-restore-7", "emptied"));
            Directory.CreateDirectory(Path.Combine(volumes, "db"));
            File.WriteAllText(Path.Combine(volumes, "db", "notes.db"), "then");
            File.WriteAllText(Path.Combine(volumes, "new.txt"), "new");
        }

        await _daemon.Services.GetRequiredService<BackupApps>().RecoverAsync(Token);

        AssertAppUntouched();
        Assert.False(File.Exists(Path.Combine(volumes, "new.txt")));
    }

    [Fact]
    public async Task ACheckWaitsForARunInsteadOfBeingLost()
    {
        var id = await CreateJobAsync("Media", schedule: "0 0 1 1 *", checkSchedule: "*/5 * * * *");
        var scheduler = _daemon.Services.GetRequiredService<BackupScheduler>();
        await scheduler.TickAsync(Token);
        _commands.Hanging.Add("unshare --mount");
        using var started = await _admin.PostAsync($"/api/backups/jobs/{id}/run", new { });
        var boardId = (await started.JsonAsync()).GetProperty("id").GetInt64();
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(boardId, JobState.Running);

        _factory.Time.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(_factory.Time.GetUtcNow() + BackupScheduler.BusyRetry, await scheduler.TickAsync(Token));
        using var cancel = await _admin.PostAsync($"/api/jobs/{boardId}/cancel", new { });
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(boardId, JobState.Cancelled);
        _factory.Time.Advance(BackupScheduler.BusyRetry);
        await scheduler.TickAsync(Token);

        await JobTestSupport.WaitUntilAsync(async () => (await JobAsync(id)).GetProperty("lastCheck").ValueKind != JsonValueKind.Null, "the check");
    }

    private object Request(
        string name,
        string? repository = null,
        string? existingKey = null,
        string schedule = "0 3 * * *",
        object? sources = null,
        string? checkSchedule = null,
        int checkReadPercent = 0,
        int testLimitGib = 0,
        bool enabled = true,
        IReadOnlyList<string>? apps = null) => new
        {
            targetId = _targetId,
            repository = repository ?? "backups-" + name.ToLowerInvariant(),
            existingKey,
            settings = new
            {
                name,
                sources = sources ?? new[] { new { shareId = _shareId, path = "" } },
                schedule,
                enabled,
                retention = new { last = 0, hourly = 0, daily = 7, weekly = 4, monthly = 12, yearly = 0 },
                excludes = new[] { "*.tmp" },
                checkSchedule,
                checkReadPercent,
                testLimitGib,
                apps = apps ?? [],
            },
        };

    private async Task<JsonElement> CreateAsync(string name, string schedule = "0 3 * * *", object? sources = null, string? checkSchedule = null, int checkReadPercent = 0, int testLimitGib = 0)
    {
        using var response = await _admin.PostAsync("/api/backups/jobs", Request(name, schedule: schedule, sources: sources, checkSchedule: checkSchedule, checkReadPercent: checkReadPercent, testLimitGib: testLimitGib));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await response.JsonAsync();
    }

    private async Task<long> CreateJobAsync(string name, string schedule = "0 3 * * *", object? sources = null, string? checkSchedule = null, int checkReadPercent = 0, int testLimitGib = 0)
    {
        var id = (await CreateAsync(name, schedule, sources, checkSchedule, checkReadPercent, testLimitGib)).GetProperty("job").GetProperty("id").GetInt64();
        _commands.ClearCalls();
        return id;
    }

    [Fact]
    public async Task ARunKeepsTheVersionsWithWhyTheRetentionKeptThemAndWhatChanged()
    {
        var id = await CreateJobAsync("Media", sources: new[] { new { shareId = _shareId, path = "Photos" } });
        var photos = Path.Combine(SharePath, "Photos");
        _versions = Versions((Older, Older, "2026-11-22T03:00:00+01:00", false), (Made, Made, "2026-11-23T03:00:00+01:00", false));
        _forget = $$"""[{"reasons":[{"snapshot":{"id":"{{Made}}"},"matches":["last snapshot","daily snapshot"]},{"snapshot":{"id":"{{Older}}"},"matches":["daily snapshot"]}]}]""" + "\nloading indexes...\n";
        _diff = $$$"""
            {"message_type":"change","path":"{{{photos}}}/","modifier":"M"}
            {"message_type":"change","path":"{{{photos}}}/new.jpg","modifier":"+"}
            {"message_type":"change","path":"{{{photos}}}/old.jpg","modifier":"-"}
            {"message_type":"statistics","changed_files":0,"added":{"files":1},"removed":{"files":1}}
            """;

        await RunAsync(id);

        var versions = await VersionsAsync(id);
        Assert.Equal(2, versions.Count);
        var newest = versions[0];
        Assert.Equal(Made[..8], newest.GetProperty("snapshot").GetString());
        Assert.Equal("2026-11-23T02:00:00+00:00", newest.GetProperty("time").GetString());
        Assert.Equal(["daily", "last"], newest.GetProperty("keep").EnumerateArray().Select(reason => reason.GetString()!).Order());
        Assert.Equal(1, newest.GetProperty("filesRemoved").GetInt64());
        Assert.Equal(
            ["added Media/Photos/new.jpg", "removed Media/Photos/old.jpg"],
            newest.GetProperty("changes").EnumerateArray().Select(change => $"{change.GetProperty("change").GetString()} {change.GetProperty("path").GetString()}"));
        Assert.Equal(JsonValueKind.Null, versions[1].GetProperty("changes").ValueKind);
        // Once for the changes of the version and once for the names a search finds.
        var diffs = _commands.Calls.Where(call => call.Arguments.Contains("diff")).ToList();
        Assert.Equal(2, diffs.Count);
        Assert.All(diffs, diff => Assert.Equal(["diff", "--", Older, Made], diff.Arguments.TakeLast(4)));
        Assert.DoesNotContain(_commands.Calls, call => call.Arguments.Contains("tag"));

        // A version the retention deleted leaves the list; one it kept stays with its id.
        _versions = Versions((Made, Made, "2026-11-23T03:00:00+01:00", false));
        await RunAsync(id);
        var kept = Assert.Single(await VersionsAsync(id));
        Assert.Equal(newest.GetProperty("id").GetInt64(), kept.GetProperty("id").GetInt64());
        Assert.Equal(2, kept.GetProperty("changes").GetArrayLength());
    }

    [Fact]
    public async Task AProtectedVersionGetsResticsTagAndKeepsItsIdUnderItsNewSnapshotId()
    {
        var id = await CreateJobAsync("Media");
        _versions = Versions((Older, Older, "2026-11-22T03:00:00Z", false), (Made, Made, "2026-11-23T03:00:00Z", false));
        await RunAsync(id);
        var older = (await VersionsAsync(id))[1].GetProperty("id").GetInt64();
        const string Tagged = "d22c342de47a8e02374d6f877593c5430a1c80cbe121ec520784b2d95c7877b2";
        _tag = $$"""{"message_type":"changed","old_snapshot_id":"{{Older}}","new_snapshot_id":"{{Tagged}}"}""" + "\n";
        _commands.ClearCalls();

        using (var response = await _admin.PutAsJsonAsync($"/api/backups/jobs/{id}/versions/{older}/protection", new { @protected = true }, Token))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var version = await response.JsonAsync();
            Assert.True(version.GetProperty("protected").GetBoolean());
            Assert.Equal("d22c342d", version.GetProperty("snapshot").GetString());
            Assert.Contains("protected", version.GetProperty("keep").EnumerateArray().Select(reason => reason.GetString()));
        }
        var tag = Assert.Single(_commands.Calls, call => call.Arguments.Contains("tag"));
        Assert.Equal(["tag", "--add", "pithyx-protected", "--", Older], tag.Arguments.TakeLast(5));
        Assert.Contains(("backup.version.protected", "Media"), await AuditAsync());

        // The next run finds it under its new id, made from the old one.
        _versions = Versions((Tagged, Older, "2026-11-22T03:00:00Z", true), (Made, Made, "2026-11-23T03:00:00Z", false));
        await RunAsync(id);
        var again = (await VersionsAsync(id))[1];
        Assert.Equal(older, again.GetProperty("id").GetInt64());
        Assert.True(again.GetProperty("protected").GetBoolean());

        _tag = "";
        using (var released = await _admin.PutAsJsonAsync($"/api/backups/jobs/{id}/versions/{older}/protection", new { @protected = false }, Token))
        {
            Assert.False((await released.JsonAsync()).GetProperty("protected").GetBoolean());
        }
        Assert.Contains(("backup.version.released", "Media"), await AuditAsync());
        using var missing = await _admin.PutAsJsonAsync($"/api/backups/jobs/{id}/versions/999/protection", new { @protected = true }, Token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(ErrorCodes.BackupVersionNotFound, await missing.ErrorCodeAsync());
    }

    [Fact]
    public async Task TheRepositoryKeyIsShownAgainOnlyWithThePassword()
    {
        var created = await CreateAsync("Media");
        var id = created.GetProperty("job").GetProperty("id").GetInt64();

        using (var wrong = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/key", new { password = "wrong" }, Token))
        {
            Assert.Equal("auth.credentials.invalid", await wrong.ErrorCodeAsync());
        }
        using var shown = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/key", new { password = AdminPassword }, Token);

        Assert.Equal(created.GetProperty("key").GetString(), (await shown.JsonAsync()).GetProperty("key").GetString());
        Assert.Contains(("backup.job.key_revealed", "Media"), await AuditAsync());
    }

    [Fact]
    public async Task ADeletedJobTakesItsCacheAlongAndCachesOfJobsLongGoneAreSwept()
    {
        var id = await CreateJobAsync("Media");
        await RunAsync(id);
        var cache = Path.Combine(CacheRoot, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(Directory.Exists(cache));
        Directory.CreateDirectory(Path.Combine(CacheRoot, "999", "data"));
        Directory.CreateDirectory(Path.Combine(CacheRoot, "notes"));
        var other = await CreateJobAsync("Other", sources: new[] { new { shareId = _shareId, path = "Photos" } });
        await RunAsync(other);

        using var deleted = await _admin.DeleteAsync($"/api/backups/jobs/{id}", Token);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.False(Directory.Exists(cache));
        Assert.False(Directory.Exists(Path.Combine(CacheRoot, "999")));
        Assert.True(Directory.Exists(Path.Combine(CacheRoot, "notes")));
        Assert.True(Directory.Exists(Path.Combine(CacheRoot, other.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }

    [Fact]
    public async Task AVersionIsBrowsedThroughItsMountAndRestoredNextToWhatIsThere()
    {
        var id = await CreateJobAsync("Media", sources: new[] { new { shareId = _shareId, path = "Photos" } });
        var photos = Path.Combine(SharePath, "Photos");
        _versions = JsonSerializer.Serialize(new[] { (Older, "2026-11-22T03:00:00Z"), (Made, "2026-11-23T03:00:00Z") }.Select(version => new
        {
            id = version.Item1,
            time = version.Item2,
            paths = new[] { photos },
            summary = new { files_new = 1 },
        })) + "\n";
        _stored[Older] = new() { ["a.txt"] = "first", ["same.txt"] = "same" };
        _stored[Made] = new() { ["a.txt"] = "second!", ["same.txt"] = "same", ["new/b.txt"] = "b" };
        File.WriteAllText(Path.Combine(photos, "a.txt"), "live");
        await RunAsync(id);
        var versions = await VersionsAsync(id);
        var (newest, older) = (versions[0].GetProperty("id").GetInt64(), versions[1].GetProperty("id").GetInt64());

        using (var closed = await _admin.GetAsync($"/api/backups/jobs/{id}/versions/{newest}/files", Token))
        {
            Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
            Assert.Equal(ErrorCodes.BackupBrowseClosed, await closed.ErrorCodeAsync());
        }
        using (var browse = await _admin.PostAsync($"/api/backups/jobs/{id}/browse", null, Token))
        {
            Assert.Equal(HttpStatusCode.NoContent, browse.StatusCode);
        }
        var top = await FilesAsync(id, newest, "");
        Assert.Equal(["Media/Photos"], top.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("name").GetString()));
        var folder = await FilesAsync(id, newest, "Media/Photos");
        Assert.True(folder.GetProperty("compared").GetBoolean());
        Assert.Equal(
            ["new folder added", "a.txt file modified", "same.txt file "],
            folder.GetProperty("entries").EnumerateArray().Select(entry =>
                $"{entry.GetProperty("name").GetString()} {entry.GetProperty("kind").GetString()} {(entry.GetProperty("change").ValueKind == JsonValueKind.Null ? "" : entry.GetProperty("change").GetString())}"));
        Assert.False((await FilesAsync(id, older, "Media/Photos")).GetProperty("compared").GetBoolean());

        var history = JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}/history?path=Media/Photos/a.txt", Token)).RootElement;
        Assert.Equal(4, history.GetProperty("current").GetProperty("size").GetInt64());
        Assert.Equal([7L, 5L], history.GetProperty("versions").EnumerateArray().Select(version => version.GetProperty("size").GetInt64()));
        Assert.Equal("second!", await _admin.GetStringAsync($"/api/backups/jobs/{id}/versions/{newest}/content?path=Media/Photos/a.txt", Token));
        using (var zip = await _admin.GetAsync($"/api/backups/jobs/{id}/versions/{newest}/content?path=Media/Photos/new", Token))
        {
            Assert.Equal("application/zip", zip.Content.Headers.ContentType?.MediaType);
            using var archive = new System.IO.Compression.ZipArchive(await zip.Content.ReadAsStreamAsync(Token));
            Assert.Equal(["new/b.txt"], archive.Entries.Select(entry => entry.FullName).Where(name => !name.EndsWith('/')));
        }
        using (var outside = await _admin.GetAsync($"/api/backups/jobs/{id}/versions/{newest}/files?path=Media/../etc", Token))
        {
            Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
        }
        Assert.Contains(("backup.version.downloaded", "Media"), await AuditAsync());

        using (var none = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/restore", new { versionId = newest, paths = Array.Empty<string>(), conflict = "keepBoth" }, Token))
        {
            Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        }
        await RestoreAsync(id, new { versionId = newest, paths = RestoredTogether, conflict = "keepBoth" });

        Assert.Equal("live", File.ReadAllText(Path.Combine(photos, "a.txt")));
        Assert.Equal("second!", File.ReadAllText(Path.Combine(photos, "a (version 2026-11-23 03.00 UTC).txt")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(photos, "new", "b.txt")));
        Assert.DoesNotContain(Directory.EnumerateDirectories(SharePath), folder => Path.GetFileName(folder).StartsWith(".pithyx-restore-", StringComparison.Ordinal));
        Assert.Contains(("backup.version.restored", "Media"), await AuditAsync());
        var restore = Assert.Single(_commands.Calls, call => call.Arguments.Contains("restore"));
        Assert.Equal(["--include", photos + "/a.txt", "--include", photos + "/new", "--", Made], restore.Arguments.TakeLast(6));

        // Into another folder each entry goes under its name; overwrite replaces the file there.
        Directory.CreateDirectory(Path.Combine(SharePath, "Restored"));
        File.WriteAllText(Path.Combine(SharePath, "Restored", "a.txt"), "old copy");
        await RestoreAsync(id, new { versionId = older, paths = RestoredAlone, destination = new { shareId = _shareId, path = "Restored" }, conflict = "overwrite" });
        Assert.Equal("first", File.ReadAllText(Path.Combine(SharePath, "Restored", "a.txt")));

        // A run closes the session, so its prune is not held off by the mount.
        await RunAsync(id);
        using var after = await _admin.GetAsync($"/api/backups/jobs/{id}/versions/{newest}/files", Token);
        Assert.Equal(ErrorCodes.BackupBrowseClosed, await after.ErrorCodeAsync());
    }

    [Fact]
    public async Task ASearchFindsNamesInEveryVersionWithoutASessionOrTheTarget()
    {
        var id = await CreateJobAsync("Media", sources: new[] { new { shareId = _shareId, path = "Photos" } });
        var photos = Path.Combine(SharePath, "Photos");
        var pools = _daemon.Services.GetRequiredService<PoolInventory>();
        pools.Replace(pools.Current with
        {
            Datasets = [.. pools.Current.Datasets.Where(dataset => dataset.Name != "pithyxtestm/pithyx/backup-cache"),
                new("pithyxtestm/pithyx/backup-cache", "pithyxtestm", "filesystem", 0, 0, 0, CacheRoot, true, "off", null, null, null, null, "lz4", 131072, null, null, 0)],
        });
        Assert.True((await SearchAsync(id, "beach")).GetProperty("complete").GetBoolean());
        string Snapshots(params (string Id, string Time)[] versions) =>
            JsonSerializer.Serialize(versions.Select(version => new { id = version.Id, time = version.Time, paths = new[] { photos }, summary = new { files_new = 1 } }));
        string Lines(params object[] lines) => string.Join('\n', lines.Select(line => JsonSerializer.Serialize(line))) + "\n";
        _list = Lines(
            new { time = "2026-11-22T03:00:00Z", paths = new[] { photos } },
            new { name = "Photos", type = "dir", path = photos },
            new { name = "Trip", type = "dir", path = photos + "/Trip" },
            new { name = "beach.jpg", type = "file", path = photos + "/Trip/beach.jpg" },
            new { name = "beach.txt", type = "file", path = photos + "/beach.txt" });
        _versions = Snapshots((Older, "2026-11-22T03:00:00Z"));
        await RunAsync(id);
        _diff = Lines(
            new { message_type = "change", path = photos + "/Trip/beach.jpg", modifier = "-" },
            new { message_type = "change", path = photos + "/beach.txt", modifier = "M" },
            new { message_type = "change", path = photos + "/Beaches/", modifier = "+" });
        _versions = Snapshots((Older, "2026-11-22T03:00:00Z"), (Made, "2026-11-23T03:00:00Z"));
        await RunAsync(id);
        var calls = _commands.Calls.Count;

        var result = await SearchAsync(id, "BEACH");

        Assert.Equal(calls, _commands.Calls.Count);
        Assert.True(result.GetProperty("complete").GetBoolean());
        var hits = result.GetProperty("hits").EnumerateArray().ToDictionary(hit => hit.GetProperty("path").GetString()!);
        Assert.Equal(["Beaches", "Trip/beach.jpg", "beach.txt"], hits.Keys.Order(StringComparer.Ordinal));
        Assert.All(hits.Values, hit => Assert.Equal("Media/Photos", hit.GetProperty("source").GetString()));
        Assert.Equal(("folder", 1), (hits["Beaches"].GetProperty("kind").GetString(), hits["Beaches"].GetProperty("versions").GetInt32()));
        Assert.Equal((2, JsonValueKind.Null), (hits["beach.txt"].GetProperty("versions").GetInt32(), hits["beach.txt"].GetProperty("goneSince").ValueKind));
        var versions = await VersionsAsync(id);
        var gone = hits["Trip/beach.jpg"];
        Assert.Equal(versions[1].GetProperty("id").GetInt64(), gone.GetProperty("versionId").GetInt64());
        Assert.Equal(DateTimeOffset.Parse("2026-11-23T03:00:00Z", CultureInfo.InvariantCulture), gone.GetProperty("goneSince").GetDateTimeOffset());

        // A folder that is a file now: restic's difference leaves out what it held, so the version is read whole.
        _diff = Lines(new { message_type = "change", path = photos + "/Beaches", modifier = "T" });
        _list = Lines(new { name = "Beaches", type = "file", path = photos + "/Beaches" });
        _versions = Snapshots((Older, "2026-11-22T03:00:00Z"), (Made, "2026-11-23T03:00:00Z"), (new string('d', 64), "2026-11-24T03:00:00Z"));
        await RunAsync(id);
        var last = (await SearchAsync(id, "beach")).GetProperty("hits").EnumerateArray().ToDictionary(hit => hit.GetProperty("path").GetString()!);
        Assert.Equal("file", last["Beaches"].GetProperty("kind").GetString());
        Assert.NotEqual(JsonValueKind.Null, last["beach.txt"].GetProperty("goneSince").ValueKind);

        using var tooLong = await _admin.GetAsync($"/api/backups/jobs/{id}/names?q={new string('x', 201)}", Token);
        Assert.Equal(ErrorCodes.RequestBodyInvalid, await tooLong.ErrorCodeAsync());
    }

    [Fact]
    public async Task APreviewShowsImagesPdfAndTextInlineNeverRunsAFileAndIsLoggedOnce()
    {
        var id = await CreateJobAsync("Media", sources: new[] { new { shareId = _shareId, path = "Photos" } });
        _versions = JsonSerializer.Serialize(new[] { new { id = Made, time = "2026-11-23T03:00:00Z", paths = new[] { Path.Combine(SharePath, "Photos") }, summary = new { files_new = 1 } } });
        _stored[Made] = new()
        {
            ["photo.png"] = "0123456789",
            ["paper.pdf"] = "%PDF-",
            ["page.html"] = "<script>alert(1)</script>",
            ["drawing.svg"] = "<svg/>",
            ["clip.mp4"] = "video",
            ["tool.bin"] = "binary",
        };
        await RunAsync(id);
        var version = (await VersionsAsync(id))[0].GetProperty("id").GetInt64();
        string Content(string name) => $"/api/backups/jobs/{id}/versions/{version}/content?path=Media/Photos/{name}&inline=true";
        using (var closed = await _admin.GetAsync(Content("photo.png"), Token))
        {
            Assert.Equal(ErrorCodes.BackupBrowseClosed, await closed.ErrorCodeAsync());
        }
        (await _admin.PostAsync($"/api/backups/jobs/{id}/browse", null, Token)).Dispose();

        foreach (var (name, type, disposition) in new[]
        {
            ("photo.png", "image/png", "inline"),
            ("paper.pdf", "application/pdf", "inline"),
            ("page.html", "text/plain", "inline"),
            ("drawing.svg", "image/svg+xml", "inline"),
            ("clip.mp4", "application/octet-stream", "attachment"),
            ("tool.bin", "application/octet-stream", "attachment"),
        })
        {
            using var preview = await _admin.GetAsync(Content(name), Token);
            Assert.Equal((name, type, disposition), (name, preview.Content.Headers.ContentType?.MediaType, preview.Content.Headers.ContentDisposition?.DispositionType));
            Assert.StartsWith("sandbox; default-src 'none'", Assert.Single(preview.Headers.GetValues("Content-Security-Policy")), StringComparison.Ordinal);
            Assert.Equal("nosniff", Assert.Single(preview.Headers.GetValues("X-Content-Type-Options")));
            Assert.True(preview.Headers.CacheControl?.NoStore);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Get, Content("photo.png")))
        {
            request.Headers.Range = new RangeHeaderValue(2, 4);
            using var part = await _admin.SendAsync(request, Token);
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal(10, part.Content.Headers.ContentRange?.Length);
            Assert.Equal("234", await part.Content.ReadAsStringAsync(Token));
        }

        Assert.Equal(6, (await AuditAsync()).Count(entry => entry == ("backup.version.previewed", "Media")));
        (await _admin.GetAsync(Content("photo.png").Replace("&inline=true", "", StringComparison.Ordinal), Token)).Dispose();
        Assert.Single(await AuditAsync(), entry => entry == ("backup.version.downloaded", "Media"));
    }

    private async Task<JsonElement> SearchAsync(long id, string query) =>
        JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}/names?q={Uri.EscapeDataString(query)}", Token)).RootElement;

    private async Task<JsonElement> FilesAsync(long id, long versionId, string path) =>
        JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}/versions/{versionId}/files?path={Uri.EscapeDataString(path)}", Token)).RootElement;

    private async Task RestoreAsync(long id, object request)
    {
        using var started = await _admin.PostAsJsonAsync($"/api/backups/jobs/{id}/restore", request, Token);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var boardId = (await started.JsonAsync()).GetProperty("id").GetInt64();
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(boardId, JobState.Succeeded);
    }

    // restic mount: every version under ids/<id>/<stored path>, ready once written, serving until it is stopped.
    private Task<CommandResult>? Serve(CommandRequest request, CancellationToken cancellationToken)
    {
        if (request.FileName != "env" || !request.Arguments.Contains("mount"))
        {
            return null;
        }
        var mountpoint = request.Arguments[^1];
        foreach (var (snapshot, files) in _stored)
        {
            WriteVersion(Path.Combine(mountpoint, "ids", snapshot), snapshot);
        }
        request.OutputLine?.Invoke("Now serving the repository at " + mountpoint);
        return ServeAsync(cancellationToken);

        static async Task<CommandResult> ServeAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return Ok;
        }
    }

    private void WriteVersion(string root, string snapshot, IReadOnlyList<string>? only = null)
    {
        var photos = Path.Combine(SharePath, "Photos");
        foreach (var (name, content) in _stored[snapshot])
        {
            var stored = name.StartsWith('/') ? name : photos + "/" + name;
            if (only is not null && !only.Any(path => stored == path || stored.StartsWith(path + "/", StringComparison.Ordinal)))
            {
                continue;
            }
            var file = root + stored;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
            // restic's mount shows the stored time; files written a moment apart would look modified.
            File.SetLastWriteTimeUtc(file, StoredTime);
        }
    }

    private static readonly DateTime StoredTime = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    private static readonly string[] RestoredApp = ["Apps/" + AppId];
    private static readonly string[] RestoredAppPart = ["Apps/" + AppId + "/volumes/db/notes.db"];
    private static readonly string[] RestoredTogether = ["Media/Photos/a.txt", "Media/Photos/new"];
    private static readonly string[] RestoredTestFiles = ["Media/Photos/a.txt", "Media/Photos/sub/b.txt"];
    private static readonly string[] RestoredFolder = ["Media/Photos"];
    private static readonly string[] RestoredAlone = ["Media/Photos/a.txt"];

    private static readonly string[] ProtectedTags = ["pithyx-protected"];

    private const string Older = "87a0dfd8476bc24184b206c7749be24060391a4e45be004cad25ce7344530962";

    // The run's own version, as restic-backup-warning.stdout reports it.
    private const string Made = "6e42ebcde1709a43f15cd17b0bf6e0c04264ef6ec609fe1ad99641caac92081a";

    private static string Versions(params (string Id, string Origin, string Time, bool Protected)[] versions) =>
        JsonSerializer.Serialize(versions.Select(version => new Dictionary<string, object?>
        {
            ["id"] = version.Id,
            ["original"] = version.Id == version.Origin ? null : version.Origin,
            ["time"] = version.Time,
            ["tags"] = version.Protected ? ProtectedTags : null,
            ["summary"] = new { files_new = 1, files_changed = 2, data_added_packed = 300, total_files_processed = 33, total_bytes_processed = 90_600_000 },
        })) + "\n";

    private async Task<List<JsonElement>> VersionsAsync(long id) =>
        [.. JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}/versions", Token)).RootElement.GetProperty("versions").EnumerateArray()];

    private async Task<JsonElement> RunAsync(long id, JobState state = JobState.Succeeded)
    {
        using var started = await _admin.PostAsync($"/api/backups/jobs/{id}/run", new { });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var boardId = (await started.JsonAsync()).GetProperty("id").GetInt64();
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(boardId, state);
        return (await RunsAsync(id))[0];
    }

    private async Task CheckAsync(long id, JobState state)
    {
        using var started = await _admin.PostAsync($"/api/backups/jobs/{id}/check", new { });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var boardId = (await started.JsonAsync()).GetProperty("id").GetInt64();
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(boardId, state);
    }

    private async Task<List<JsonElement>> HistoryAsync(string query) =>
        [.. JsonDocument.Parse(await _admin.GetStringAsync("/api/backups/runs" + query, Token)).RootElement.GetProperty("runs").EnumerateArray()];

    private async Task<JsonElement> JobAsync(long id) => JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}", Token)).RootElement;

    private async Task<List<JsonElement>> RunsAsync(long id) =>
        [.. JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}/runs", Token)).RootElement.GetProperty("runs").EnumerateArray()];

    private async Task<long> NotificationsAsync(string? code = null) =>
        await _daemon.ScalarAsync<long>("SELECT count(*) FROM notifications WHERE code LIKE 'backup.%' AND (@code IS NULL OR code = @code)", new { code });

    private async Task<List<(string Action, string Target)>> AuditAsync() =>
        [.. await _daemon.QueryAsync<(string, string)>("SELECT action, target FROM audit_log ORDER BY id")];

    private static async Task<string?> FieldAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.JsonAsync()).GetProperty("params").GetProperty("field").GetString();
    }

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(RepositoryFiles.Root, "daemon", "tests", "fixtures", "backups", name));

    private CommandResult? Answer(CommandRequest request)
    {
        var arguments = request.Arguments;
        switch (request.FileName)
        {
            case "ssh-keygen":
                var key = arguments[arguments.ToList().IndexOf("-f") + 1];
                File.WriteAllText(key, "PRIVATE\n");
                File.WriteAllText(key + ".pub", "ssh-ed25519 PUBLIC pithyx-backup@test\n");
                return Ok;
            case "zfs" when arguments is ["snapshot", ..]:
                _onSnapshot?.Invoke();
                return Ok;
            case "zfs" when arguments is ["get", ..]:
                var mounted = arguments[^1].EndsWith("/" + AppId, StringComparison.Ordinal) ? AppRoot : arguments[^1].EndsWith("/backup-cache", StringComparison.Ordinal) ? CacheRoot : arguments[^1].EndsWith("/backup-test", StringComparison.Ordinal) ? TestRoot : SharePath;
                return new CommandResult(0, "yes\n" + mounted + "\n", "", TimeSpan.Zero);
            case "zfs" when arguments is ["list", .., "filesystem"]:
                return new CommandResult(0, $"pithyxtestm\tyes\t/pithyxtestm\npithyxtestm/pithyx/backup-cache\tyes\t{CacheRoot}\n", "", TimeSpan.Zero);
            case "zfs" when arguments is ["list", ..]:
                return new CommandResult(0, _snapshots, "", TimeSpan.Zero);
            case "zfs":
                return Ok;
            case "env" when arguments.Contains("init"):
                return _init;
            case "env" when arguments.Contains("cat"):
                return _verify;
            case "env" when arguments.Contains("unlock"):
                return Ok;
            case "env" when arguments.Contains("forget") && _locked-- > 0:
                return new CommandResult(ResticCommands.Locked, "", "unable to create lock in backend: repository is already locked by PID 1\n", TimeSpan.Zero);
            case "env" when arguments.Contains("rewrite"):
                return Ok;
            case "env" when arguments.Contains("--dry-run"):
                return _lost.TryDequeue(out var lost) ? lost : Ok;
            case "env" when arguments.Contains("forget"):
                return _forgotten with { StandardOutput = _forget };
            case "env" when arguments.Contains("snapshots"):
                return new CommandResult(0, _versions, "", TimeSpan.Zero);
            case "env" when arguments.Contains("ls"):
                return new CommandResult(0, _list, "", TimeSpan.Zero);
            case "env" when arguments.Contains("diff"):
                return new CommandResult(0, _diff, "", TimeSpan.Zero);
            case "env" when arguments.Contains("tag"):
                return new CommandResult(0, _tag, "", TimeSpan.Zero);
            case "env" when arguments.Contains("restore"):
                var list = arguments.ToList();
                var includes = list.Select((argument, index) => (argument, index)).Where(pair => pair.argument == "--include").Select(pair => list[pair.index + 1]).ToList();
                if (_unknownBlob && !includes.Any(include => include.StartsWith('!')))
                {
                    return new CommandResult(1, "", """{"message_type":"exit_error","code":1,"message":"Fatal: Unknown blob <data/cbb774c4>"}""" + "\n", TimeSpan.Zero);
                }
                WriteVersion(list[list.IndexOf("--target") + 1], list[^1], includes);
                return new CommandResult(_restoreErrors.Length > 0 ? 1 : 0, "", _restoreErrors, TimeSpan.Zero);
            case "fusermount3":
                foreach (var entry in Directory.EnumerateFileSystemEntries(arguments[^1]))
                {
                    if (Directory.Exists(entry))
                    {
                        Directory.Delete(entry, recursive: true);
                    }
                }
                return Ok;
            case "env" when arguments.Contains("repair"):
                return Ok;
            case "env" when arguments.Contains("check"):
                return _checks.TryDequeue(out var next) ? next : _check;
            case "env" when arguments.Contains("stats"):
                return new CommandResult(0, Fixture("restic-stats.stdout"), "", TimeSpan.Zero);
            case "getfacl" when _acl is not null:
                // One block per entry; the first may differ from the others.
                return new CommandResult(0, string.Concat(arguments.SkipWhile(argument => argument != "--").Skip(1).Select((_, index) => (index == 0 ? _firstAcl ?? _acl : _acl) + "\n")), "", TimeSpan.Zero);
            case "chown" or "setfacl":
                return Ok;
            case "env" when arguments.Contains("sftp") && _sftp is not null && request.StandardInput?.StartsWith("-ls", StringComparison.Ordinal) == true:
                return new CommandResult(0, _sftp(request.StandardInput), "", TimeSpan.Zero);
            case "env" when arguments.Contains("sftp"):
                return new CommandResult(0, Fixture("sftp-ok.stdout"), "", TimeSpan.Zero);
            case "unshare" when !_commands.Hanging.Contains("unshare --mount"):
                return _backup;
            default:
                return null;
        }
    }
}
