using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pithyx.Daemon.Backups;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Jobs;
using Pithyx.Daemon.Storage;
using Pithyx.Daemon.Tests.Jobs;
using Pithyx.Daemon.Tests.Support;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Backups;

/// <summary>Server backups through the API (#396, D420): servers, the dataset of each backup, pulls, versions and retention.</summary>
public sealed class BackupPullApiTests : IAsyncLifetime
{
    private const string HostKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl";
    // The simulation's pool pithyxtestm is mounted, so a shared folder at its root is available.
    private const string ShareDataset = "pithyxtestm";
    private const string Dataset = ShareDataset + "/web01";
    private static readonly string[] Edited = ["etc/app.conf", "srv/www"];
    private static readonly string[] OneFile = ["etc/app.conf"];
    private static readonly string[] ThroughLink = ["etc/out/secret"];
    private static readonly string[] WebRoot = ["/var/www"];
    private static readonly CommandResult Ok = new(0, "", "", TimeSpan.Zero);

    private readonly DaemonFactory _factory = new();
    private readonly ScriptedCommandRunner _commands = new();
    private readonly string _root = Directory.CreateTempSubdirectory("pithyx-pull-").FullName;
    private WebApplicationFactory<Program> _daemon = null!;
    private HttpClient _admin = null!;
    private long _serverId;
    private long _shareId;

    // The pull dataset as ZFS would answer: its owner property and its snapshots with their holds.
    private string? _owner;
    private readonly List<(string Name, DateTimeOffset Created, int Holds)> _snapshots = [];
    private CommandResult _rsync = Ok;
    private CommandResult _toServer = Ok;
    // What the next snapshot holds, by path.
    private readonly Dictionary<string, string> _content = [];

    private string SharePath => Path.Combine(_root, "servers");

    private string DatasetPath => Path.Combine(SharePath, "web01");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(SharePath);
        _rsync = new CommandResult(BackupRsync.Partial, Fixture("rsync-pull.stdout"), Fixture("rsync-pull.stderr"), TimeSpan.Zero);
        _commands.Handler = Answer;
        _daemon = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(new BackupSsh(_commands));
            services.AddSingleton(SmbShare.Client(_commands, _factory.DataDirectory));
            services.AddSingleton(provider => new BackupRestic(_commands, provider.GetRequiredService<BackupSmb>()));
            services.AddSingleton(provider => ActivatorUtilities.CreateInstance<BackupBrowser>(provider, (ICommandRunner)_commands));
            services.AddSingleton(provider => ActivatorUtilities.CreateInstance<BackupJobService>(provider, (ICommandRunner)_commands));
        }));
        _admin = _daemon.CreateClient();
        _admin.DefaultRequestHeaders.Add("X-Pithyx-Request", "1");
        await _admin.SetupAdminAsync();
        using (var server = await _admin.PostAsync("/api/backups/targets", new { name = "Web", host = "web01.lan", user = "backup", path = "/", hostKey = HostKey, purpose = "server" }))
        {
            Assert.Equal(HttpStatusCode.Created, server.StatusCode);
            _serverId = (await server.JsonAsync()).GetProperty("id").GetInt64();
        }
        _shareId = await _factory.ScalarAsync<long>(
            "INSERT INTO shares (name, path, dataset, created_at, updated_at) VALUES ('Servers', @path, @dataset, 'x', 'x') RETURNING id",
            new { path = SharePath, dataset = ShareDataset });
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        await _daemon.DisposeAsync();
        await _factory.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task AServerShowsTheLineForItsAuthorizedKeysAndIsTestedWithRsync()
    {
        var server = await TargetAsync(_serverId);
        Assert.Equal("server", server.GetProperty("purpose").GetString());
        Assert.Equal("restrict,command=\"rrsync -ro /\" ssh-ed25519 PUBLIC pithyx-backup@test", server.GetProperty("authorizedKeys").GetString());

        using var tested = await _admin.PostAsync($"/api/backups/targets/{_serverId}/test", new { });

        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        var probe = Assert.Single(_commands.Calls, call => call.FileName == "env" && call.Arguments.Contains("--list-only"));
        Assert.Equal("pithyx-target:/", probe.Arguments[^1]);
        Assert.DoesNotContain(_commands.Calls, call => call.Arguments.Contains("sftp"));
        using var versioned = await _admin.PostAsync("/api/backups/jobs", new
        {
            targetId = _serverId,
            repository = "r",
            settings = new { name = "Media", sources = new[] { new { shareId = _shareId, path = "" } }, schedule = "0 3 * * *", enabled = true, retention = new { last = 1, hourly = 0, daily = 0, weekly = 0, monthly = 0, yearly = 0 } },
        });
        Assert.Equal(ErrorCodes.BackupTargetNotFound, await versioned.ErrorCodeAsync());
    }

    [Fact]
    public async Task ABackupFollowsWhenItsDatasetOrTheOneAboveIsRenamed()
    {
        var id = (await CreateAsync("Web")).GetProperty("id").GetInt64();
        var shares = _daemon.Services.GetRequiredService<Pithyx.Daemon.Shares.ShareService>();
        var parent = Dataset[..Dataset.LastIndexOf('/')];
        async Task<(string, string)> WhereAsync() =>
            Assert.Single(await _factory.QueryAsync<(string, string)>($"SELECT destination_dataset, destination_folder FROM backup_jobs WHERE id = {id}"));

        await shares.MoveDatasetsAsync(parent, parent + "-new", Token);
        Assert.Equal((parent + "-new" + Dataset[parent.Length..], Dataset[(parent.Length + 1)..]), await WhereAsync());

        await shares.MoveDatasetsAsync(parent + "-new" + Dataset[parent.Length..], parent + "-new/renamed", Token);
        Assert.Equal((parent + "-new/renamed", "renamed"), await WhereAsync());
    }

    [Fact]
    public async Task ABackupMakesItsOwnDatasetInTheSharedFolder()
    {
        var job = await CreateAsync("Web");

        Assert.Equal("pull", job.GetProperty("kind").GetString());
        Assert.Equal(Dataset, job.GetProperty("dataset").GetString());
        Assert.Equal(["/srv/www", "/etc"], job.GetProperty("pull").GetProperty("paths").EnumerateArray().Select(path => path.GetString()));
        var id = job.GetProperty("id").GetInt64();
        var create = Assert.Single(_commands.Calls, call => call.FileName == "zfs" && call.Arguments is ["create", ..]);
        Assert.Equal(["create", "-o", "setuid=off", "-o", "devices=off", "-o", $"org.pithyx:backup-job={id}", Dataset], create.Arguments);
        Assert.Contains(_commands.Calls, call => call.FileName == "getfacl" && call.PipeTo?.FileName == "setfacl" && call.PipeTo.Arguments[^1] == DatasetPath);
        Assert.Contains(("backup.job.created", "Web"), await AuditAsync());

        using var again = await _admin.PostAsync("/api/backups/pulls", Request("Other"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(ErrorCodes.BackupDestinationInvalid, await again.ErrorCodeAsync());
        using var noShare = await _admin.PostAsync("/api/backups/pulls", Request("Other", folder: "db01", shareId: 9999));
        Assert.Equal("destination", await FieldAsync(noShare));
        using var target = await _admin.PostAsync("/api/backups/pulls", Request("Other", folder: "db01", serverId: await PlainTargetAsync()));
        Assert.Equal(ErrorCodes.BackupTargetNotFound, await target.ErrorCodeAsync());
        using var badPath = await _admin.PostAsync("/api/backups/pulls", Request("Other", folder: "db01", paths: ["srv"]));
        Assert.Equal("paths", await FieldAsync(badPath));
    }

    [Fact]
    public async Task ARunPullsIntoTheDatasetAndKeepsASnapshotAsItsVersion()
    {
        var id = (await CreateAsync("Web")).GetProperty("id").GetInt64();

        var run = await RunAsync(id);

        Assert.Equal("warning", run.GetProperty("state").GetString());
        Assert.Equal(11, run.GetProperty("files").GetInt64());
        Assert.Equal(300_020, run.GetProperty("bytes").GetInt64());
        Assert.Equal(4096, run.GetProperty("addedBytes").GetInt64());
        Assert.Equal(123_456, run.GetProperty("repositoryBytes").GetInt64());
        Assert.Equal("etc/app/secret", run.GetProperty("unreadable")[0].GetProperty("path").GetString());
        var pull = Assert.Single(_commands.Calls, call => call.FileName == "env" && call.Arguments.Contains("--itemize-changes"));
        Assert.Matches("^/proc/[0-9]+/fd/[0-9]+/$", pull.Arguments[^1]);
        Assert.Equal(["pithyx-target:/srv/www", "pithyx-target:/etc"], pull.Arguments.SkipWhile(argument => argument != "--").Skip(1).SkipLast(1));
        Assert.Contains("-pgoAX", pull.Arguments);
        var version = Assert.Single(await VersionsAsync(id));
        Assert.StartsWith("pithyx-pull-", version.GetProperty("snapshot").GetString(), StringComparison.Ordinal);
        Assert.Equal((1, 1, 1), (version.GetProperty("filesAdded").GetInt64(), version.GetProperty("filesChanged").GetInt64(), version.GetProperty("filesRemoved").GetInt64()));
        Assert.Equal(3, version.GetProperty("changes").GetArrayLength());
        Assert.Equal(id, (await JobAsync(id)).GetProperty("lastRun").GetProperty("jobId").GetInt64());
        // The copy is on this box, so the days count the run and its data but nothing on a target.
        var today = JsonDocument.Parse(await _admin.GetStringAsync("/api/backups/days", Token)).RootElement.GetProperty("days").EnumerateArray().Last();
        Assert.Equal(1, today.GetProperty("warnings").GetInt32());
        Assert.Equal(4096, today.GetProperty("addedBytes").GetInt64());
        Assert.Equal(JsonValueKind.Null, today.GetProperty("repositoryBytes").ValueKind);
    }

    [Fact]
    public async Task TheRetentionDestroysTheVersionsItDoesNotKeepUnlessTheyAreProtected()
    {
        _rsync = Ok;
        var id = (await CreateAsync("Web", last: 2)).GetProperty("id").GetInt64();
        await RunAsync(id);
        _factory.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(id);
        var oldest = (await VersionsAsync(id))[^1];
        using (var protect = await _admin.PutAsJsonAsync($"/api/backups/jobs/{id}/versions/{oldest.GetProperty("id").GetInt64()}/protection", new { @protected = true }, Token))
        {
            Assert.Equal(HttpStatusCode.OK, protect.StatusCode);
        }
        Assert.Contains(_commands.Calls, call => call.FileName == "zfs" && call.Arguments is ["hold", "pithyx", ..]);

        _factory.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(id);
        _factory.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(id);

        var versions = await VersionsAsync(id);
        Assert.Equal(3, versions.Count);
        Assert.True(versions[^1].GetProperty("protected").GetBoolean());
        Assert.Equal(oldest.GetProperty("snapshot").GetString(), versions[^1].GetProperty("snapshot").GetString());
        Assert.Single(_commands.Calls, call => call.FileName == "zfs" && call.Arguments is ["destroy", _]);
        Assert.Equal(3, _snapshots.Count);
    }

    [Fact]
    public async Task WhatOnlyVersionedBackupsHaveIsRefused()
    {
        var id = (await CreateAsync("Web")).GetProperty("id").GetInt64();

        using (var refused = await _admin.PostAsync($"/api/backups/jobs/{id}/check", new { }))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var problem = await refused.JsonAsync();
            Assert.Equal(ErrorCodes.BackupJobUnsupported, problem.GetProperty("code").GetString());
            Assert.Equal("check", problem.GetProperty("params").GetProperty("action").GetString());
        }
        using var edit = await _admin.PutAsJsonAsync($"/api/backups/jobs/{id}", Settings("Web", 1), Token);
        Assert.Equal(ErrorCodes.BackupJobUnsupported, await edit.ErrorCodeAsync());

        using var changed = await _admin.PutAsJsonAsync($"/api/backups/pulls/{id}", new
        {
            settings = Settings("Web server", 3),
            pull = new { shareId = 0, folder = "ignored", paths = WebRoot, delete = false, owners = "box" },
        }, Token);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var job = await changed.JsonAsync();
        Assert.Equal("Web server", job.GetProperty("settings").GetProperty("name").GetString());
        Assert.Equal("web01", job.GetProperty("pull").GetProperty("folder").GetString());
        Assert.Equal("box", job.GetProperty("pull").GetProperty("owners").GetString());
        await RunAsync(id);
        var pull = _commands.Calls.Last(call => call.FileName == "env" && call.Arguments.Contains("--itemize-changes"));
        Assert.DoesNotContain("-pgoAX", pull.Arguments);
        Assert.DoesNotContain("--delete", pull.Arguments);
    }

    [Fact]
    public async Task AVersionIsBrowsedAndRestoredFromItsSnapshotWithoutASession()
    {
        var id = (await CreateAsync("Web", last: 5)).GetProperty("id").GetInt64();
        using (var unread = await _admin.PostAsync($"/api/backups/jobs/{id}/browse", new { }))
        {
            Assert.Equal(ErrorCodes.BackupDestinationUnavailable, await unread.ErrorCodeAsync());
        }
        _content["etc/app.conf"] = "first";
        _content["srv/www/index.html"] = "<h1>one</h1>";
        await RunAsync(id);
        _factory.Time.Advance(TimeSpan.FromHours(1));
        _content["etc/app.conf"] = "second!";
        _content["etc/new.conf"] = "new";
        await RunAsync(id);
        var versions = await VersionsAsync(id);
        // After the clock moved: the simulation reads its own pools again then.
        MountDataset();
        var (newest, older) = (versions[0].GetProperty("id").GetInt64(), versions[1].GetProperty("id").GetInt64());
        using (var open = await _admin.PostAsync($"/api/backups/jobs/{id}/browse", new { }))
        {
            Assert.True(open.IsSuccessStatusCode);
        }

        // The top of a version is the backup's folder itself.
        var top = await FilesAsync(id, newest, "");
        Assert.Equal(["etc", "srv"], top.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("name").GetString()));
        var etc = (await FilesAsync(id, newest, "etc")).GetProperty("entries").EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("name").GetString()!, entry => entry.GetProperty("change").GetString());
        Assert.Equal(("modified", "added"), (etc["app.conf"], etc["new.conf"]));
        var history = JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}/history?path=etc/new.conf", Token)).RootElement;
        Assert.Equal(["file", null], history.GetProperty("versions").EnumerateArray().Select(entry => entry.GetProperty("kind").GetString()));
        Assert.Equal("first", await _admin.GetStringAsync($"/api/backups/jobs/{id}/versions/{older}/content?path=etc/app.conf", Token));

        // Back in the backup's folder on this box: a file in place is replaced, a missing folder comes back.
        Directory.CreateDirectory(Path.Combine(DatasetPath, "etc"));
        File.WriteAllText(Path.Combine(DatasetPath, "etc", "app.conf"), "broken on the box");
        await RestoreAsync(id, new { versionId = older, paths = Edited, conflict = "overwrite" });
        Assert.Equal("first", File.ReadAllText(Path.Combine(DatasetPath, "etc", "app.conf")));
        Assert.Equal("<h1>one</h1>", File.ReadAllText(Path.Combine(DatasetPath, "srv", "www", "index.html")));
        var inPlace = Assert.Single(_commands.Calls, IsRestore);
        Assert.DoesNotContain("--chmod=ug-s", inPlace.Arguments);

        // Into another folder the entry goes under its name, without what a server could make run there.
        Directory.CreateDirectory(Path.Combine(SharePath, "Restored"));
        await RestoreAsync(id, new { versionId = older, paths = OneFile, destination = new { shareId = _shareId, path = "Restored" }, conflict = "skip" });
        Assert.Equal("first", File.ReadAllText(Path.Combine(SharePath, "Restored", "app.conf")));
        var elsewhere = _commands.Calls.Last(IsRestore);
        Assert.Contains("--chmod=ug-s", elsewhere.Arguments);
        Assert.Contains("--filter=-x! user.*", elsewhere.Arguments);
        Assert.Equal(2, (await AuditAsync()).Count(entry => entry == ("backup.version.restored", "Web")));
        foreach (var folder in new[] { SharePath, DatasetPath, Path.Combine(SharePath, "Restored") })
        {
            Assert.DoesNotContain(Directory.EnumerateDirectories(folder), path => Path.GetFileName(path).StartsWith(BackupJobService.StagingPrefix, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task FilesGoBackOntoTheServerWithAPasswordAskedForThatRestore()
    {
        const string Password = "pa ss'$x";
        var id = (await CreateAsync("Web")).GetProperty("id").GetInt64();
        MountDataset();
        _content["etc/app.conf"] = "first";
        await RunAsync(id);
        var version = (await VersionsAsync(id))[0].GetProperty("id").GetInt64();
        object Request(string user = "root", string password = Password, object? destination = null) => new { versionId = version, paths = OneFile, destination, server = new { user, password } };
        _toServer = new CommandResult(0, "<f+++++++++ etc/new.conf\n<f..tp..... etc/app.conf\n.f...p..... etc/other\n", "", TimeSpan.Zero);

        await RestoreAsync(id, Request());

        var call = Assert.Single(_commands.Calls, IsToServer);
        Assert.Equal("pithyx-target:/", call.Arguments[^1]);
        Assert.EndsWith("/./etc/app.conf", call.Arguments[^2], StringComparison.Ordinal);
        Assert.Contains("--backup", call.Arguments);
        Assert.Matches("^--suffix=[.]before-restore-[0-9]{8}-[0-9]{6}$", call.Arguments.Single(argument => argument.StartsWith("--suffix=", StringComparison.Ordinal)));
        Assert.DoesNotContain(call.Arguments, argument => argument.StartsWith("--delete", StringComparison.Ordinal) || argument.Contains(Password, StringComparison.Ordinal));
        var shell = call.Arguments[call.Arguments.ToList().IndexOf("-e") + 1];
        Assert.Contains("User=root", shell, StringComparison.Ordinal);
        Assert.Contains("StrictHostKeyChecking=yes", shell, StringComparison.Ordinal);
        var result = JsonDocument.Parse(await _factory.ScalarAsync<string>("SELECT result FROM jobs WHERE kind = 'backup.restore'")).RootElement;
        Assert.Equal((1, 1), (result.GetProperty("restored").GetInt32(), result.GetProperty("replaced").GetInt32()));
        Assert.DoesNotContain(await _factory.QueryAsync<string>("SELECT coalesce(params, '') FROM audit_log UNION ALL SELECT coalesce(params, '') FROM jobs"), text => text.Contains(Password, StringComparison.Ordinal));

        // Files the user may not write are counted; a wrong password says so.
        _toServer = new CommandResult(BackupRsync.Partial, "", "rsync: [receiver] mkstemp \"/etc/.app.conf.GV2b\" failed: Permission denied (13)\nrsync error: some files/attrs were not transferred (code 23)\n", TimeSpan.Zero);
        Assert.Equal((ErrorCodes.BackupRestoreFailed, "server"), await FailedAsync(Request("backup")));
        _toServer = new CommandResult(255, "", "root@pithyx-target: Permission denied (publickey,password).\nrsync error: unexplained error (code 255)\n", TimeSpan.Zero);
        Assert.Equal((ErrorCodes.BackupTargetPasswordRefused, "wrong"), await FailedAsync(Request()));

        foreach (var (request, code) in new[]
        {
            (Request(password: ""), ErrorCodes.BackupTargetInvalid),
            (Request(user: "-oProxyCommand=x"), ErrorCodes.BackupTargetInvalid),
            (Request(destination: new { shareId = _shareId, path = "" }), ErrorCodes.BackupJobUnsupported),
        })
        {
            using var refused = await _admin.PostAsync($"/api/backups/jobs/{id}/restore", request);
            Assert.Equal(code, await refused.ErrorCodeAsync());
        }

        async Task<(string?, string?)> FailedAsync(object request)
        {
            using var started = await _admin.PostAsync($"/api/backups/jobs/{id}/restore", request);
            var job = await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync((await started.JsonAsync()).GetProperty("id").GetInt64(), JobState.Failed);
            return (job.ErrorCode, JsonSerializer.SerializeToElement(job.ErrorParams).GetProperty("reason").GetString());
        }
    }

    [Fact]
    public async Task ASymlinkFromTheServerLeadsNowhere()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "secret"), "of the box");
        var id = (await CreateAsync("Web")).GetProperty("id").GetInt64();
        MountDataset();
        _content["etc/app.conf"] = "first";
        await RunAsync(id);
        File.CreateSymbolicLink(Path.Combine(DatasetPath, ".zfs", "snapshot", _snapshots[0].Name, "etc", "out"), outside);
        var version = (await VersionsAsync(id))[0].GetProperty("id").GetInt64();

        foreach (var address in new[]
        {
            $"versions/{version}/files?path=etc/out",
            $"versions/{version}/content?path=etc/out",
            $"versions/{version}/content?path=etc/out/secret",
            $"versions/{version}/content?path=etc/../../../../../outside/secret",
        })
        {
            using var refused = await _admin.GetAsync($"/api/backups/jobs/{id}/{address}", Token);
            Assert.False(refused.IsSuccessStatusCode, address);
        }
        using var restore = await _admin.PostAsync($"/api/backups/jobs/{id}/restore", new { versionId = version, paths = ThroughLink, conflict = "skip" });
        Assert.Equal(ErrorCodes.FsEntryNotFound, await restore.ErrorCodeAsync());
        Assert.DoesNotContain(_commands.Calls, IsRestore);
    }

    [Fact]
    public async Task DeletingKeepsTheDatasetUnlessItsDataGoesToo()
    {
        var kept = (await CreateAsync("Web")).GetProperty("id").GetInt64();
        await RunAsync(kept);
        using (var deleted = await _admin.DeleteAsync($"/api/backups/jobs/{kept}", Token))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }
        Assert.DoesNotContain(_commands.Calls, call => call.FileName == "zfs" && call.Arguments is ["destroy", "-r", ..]);

        Directory.Delete(DatasetPath, recursive: true);
        _owner = null;
        _snapshots.Clear();
        var id = (await CreateAsync("Web")).GetProperty("id").GetInt64();
        await RunAsync(id);
        var version = (await VersionsAsync(id))[0].GetProperty("id").GetInt64();
        using (var protect = await _admin.PutAsJsonAsync($"/api/backups/jobs/{id}/versions/{version}/protection", new { @protected = true }, Token))
        {
            Assert.Equal(HttpStatusCode.OK, protect.StatusCode);
        }
        using (var deleted = await _admin.DeleteAsync($"/api/backups/jobs/{id}?data=true", Token))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }
        Assert.Contains(_commands.Calls, call => call.FileName == "zfs" && call.Arguments is ["release", "pithyx", ..]);
        Assert.Contains(_commands.Calls, call => call.FileName == "zfs" && call.Arguments.SequenceEqual(["destroy", "-r", Dataset]));
    }

    [Fact]
    public async Task ADatasetThatIsNotTheBackupsOwnIsNeverWrittenTo()
    {
        var id = (await CreateAsync("Web")).GetProperty("id").GetInt64();
        _owner = "999";

        var run = await RunAsync(id, JobState.Failed);

        Assert.Equal(ErrorCodes.BackupDestinationUnavailable, run.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(_commands.Calls, call => call.FileName == "env" && call.Arguments.Contains("--itemize-changes"));
    }

    private object Request(string name, string folder = "web01", long? shareId = null, long? serverId = null, string[]? paths = null, int last = 0) => new
    {
        serverId = serverId ?? _serverId,
        settings = Settings(name, last),
        pull = new { shareId = shareId ?? _shareId, folder, paths = paths ?? ["/srv/www", "/etc/"], delete = true, owners = "server" },
    };

    private static object Settings(string name, int last) => new
    {
        name,
        sources = Array.Empty<object>(),
        schedule = "0 2 * * *",
        // Off, so the scheduler never starts a run of its own while a test advances the clock past 02:00.
        enabled = false,
        retention = new { last, hourly = 0, daily = last == 0 ? 7 : 0, weekly = 0, monthly = 0, yearly = 0 },
    };

    private async Task<JsonElement> CreateAsync(string name, int last = 0)
    {
        using var response = await _admin.PostAsync("/api/backups/pulls", Request(name, last: last));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var created = await response.JsonAsync();
        Assert.Equal(JsonValueKind.Null, created.GetProperty("key").ValueKind);
        return created.GetProperty("job");
    }

    private async Task<long> PlainTargetAsync()
    {
        using var target = await _admin.PostAsync("/api/backups/targets", new { name = "Box", host = "u1.example.de", user = "u1", path = "backups", hostKey = HostKey });
        return (await target.JsonAsync()).GetProperty("id").GetInt64();
    }

    private async Task<JsonElement> RunAsync(long id, JobState state = JobState.Succeeded)
    {
        using var started = await _admin.PostAsync($"/api/backups/jobs/{id}/run", new { });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var boardId = (await started.JsonAsync()).GetProperty("id").GetInt64();
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync(boardId, state);
        return JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}/runs", Token)).RootElement.GetProperty("runs")[0];
    }

    /// <summary>The box reads its pools again and finds the backup's dataset mounted.</summary>
    private void MountDataset()
    {
        var pools = _daemon.Services.GetRequiredService<PoolInventory>();
        pools.Replace(pools.Current with
        {
            Datasets = [.. pools.Current.Datasets, new(Dataset, ShareDataset, "filesystem", 0, 0, 0, DatasetPath, true, "off", null, null, null, null, "lz4", 131072, null, null, 0)],
        });
    }

    private static bool IsToServer(CommandRequest call) => call.Arguments.Contains("SSH_ASKPASS_REQUIRE=force");

    private static bool IsRestore(CommandRequest call) => call.FileName == "env" && call.Arguments.Any(argument => argument.Contains("/./", StringComparison.Ordinal));

    private async Task RestoreAsync(long id, object request)
    {
        using var started = await _admin.PostAsync($"/api/backups/jobs/{id}/restore", request);
        Assert.True(started.StatusCode == HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync(Token));
        await _daemon.Services.GetRequiredService<JobService>().WaitForStateAsync((await started.JsonAsync()).GetProperty("id").GetInt64(), JobState.Succeeded);
    }

    private async Task<JsonElement> FilesAsync(long id, long versionId, string path) =>
        JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}/versions/{versionId}/files?path={path}", Token)).RootElement;

    /// <summary>Copies like <c>rsync -R</c>: each path below <c>/./</c> with the folders above it.</summary>
    private static CommandResult Copy(IReadOnlyList<string> arguments)
    {
        foreach (var source in arguments.Where(argument => argument.Contains("/./", StringComparison.Ordinal)))
        {
            var (from, path) = (source, source[(source.IndexOf("/./", StringComparison.Ordinal) + 3)..]);
            foreach (var file in File.Exists(from) ? [from] : Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(arguments[^1], path + file[from.Length..]);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }
        }
        return Ok;
    }

    private async Task<List<JsonElement>> VersionsAsync(long id) =>
        [.. JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}/versions", Token)).RootElement.GetProperty("versions").EnumerateArray()];

    private async Task<JsonElement> JobAsync(long id) => JsonDocument.Parse(await _admin.GetStringAsync($"/api/backups/jobs/{id}", Token)).RootElement;

    private async Task<JsonElement> TargetAsync(long id) =>
        JsonDocument.Parse(await _admin.GetStringAsync("/api/backups/targets", Token)).RootElement.GetProperty("targets").EnumerateArray().Single(target => target.GetProperty("id").GetInt64() == id);

    private async Task<List<(string Action, string Target)>> AuditAsync() =>
        [.. await _factory.QueryAsync<(string, string)>("SELECT action, target FROM audit_log ORDER BY id")];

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
            case "zfs" when arguments is ["get", "-H", "-p", "-o", "value", "mounted,mountpoint", var dataset]:
                return dataset switch
                {
                    ShareDataset => new CommandResult(0, $"yes\n{SharePath}\n", "", TimeSpan.Zero),
                    Dataset when Directory.Exists(DatasetPath) => new CommandResult(0, $"yes\n{DatasetPath}\n", "", TimeSpan.Zero),
                    _ => new CommandResult(1, "", "dataset does not exist", TimeSpan.Zero),
                };
            case "zfs" when arguments is ["get", "-H", "-o", "value", "org.pithyx:backup-job", Dataset]:
                return _owner is null ? new CommandResult(1, "", "dataset does not exist", TimeSpan.Zero) : new CommandResult(0, _owner + "\n", "", TimeSpan.Zero);
            case "zfs" when arguments is ["get", "-H", "-p", "-o", "value", "used", Dataset]:
                return new CommandResult(0, "123456\n", "", TimeSpan.Zero);
            case "zfs" when arguments is ["list", "-H", "-o", "name", Dataset]:
                return _owner is null ? new CommandResult(1, "", "dataset does not exist", TimeSpan.Zero) : new CommandResult(0, Dataset + "\n", "", TimeSpan.Zero);
            case "zfs" when arguments is ["list", "-H", "-p", "-o", "name,creation,written,userrefs", "-t", "snapshot", "-d", "1", Dataset]:
                return new CommandResult(0, string.Concat(_snapshots.Select(snapshot =>
                    string.Create(CultureInfo.InvariantCulture, $"{Dataset}@{snapshot.Name}\t{snapshot.Created.ToUnixTimeSeconds()}\t4096\t{snapshot.Holds}\n"))), "", TimeSpan.Zero);
            case "zfs" when arguments is ["create", .., var dataset] && dataset == Dataset:
                _owner = arguments.Single(argument => argument.StartsWith("org.pithyx:backup-job=", StringComparison.Ordinal)).Split('=')[1];
                Directory.CreateDirectory(DatasetPath);
                return Ok;
            case "zfs" when arguments is ["snapshot", var full]:
                _snapshots.Add((full.Split('@')[1], _factory.Time.GetUtcNow(), 0));
                foreach (var (path, text) in _content)
                {
                    var file = Path.Combine(DatasetPath, ".zfs", "snapshot", full.Split('@')[1], path);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, text);
                    File.SetLastWriteTimeUtc(file, new DateTime(2026, 11, 1, 0, 0, text.Length, DateTimeKind.Utc));
                }
                return Ok;
            case "zfs" when arguments is ["destroy", var full] && full.Contains('@', StringComparison.Ordinal):
                _snapshots.RemoveAll(snapshot => snapshot.Name == full.Split('@')[1]);
                return Ok;
            case "zfs" when arguments is ["hold" or "release", _, var full]:
                var index = _snapshots.FindIndex(snapshot => snapshot.Name == full.Split('@')[1]);
                _snapshots[index] = _snapshots[index] with { Holds = arguments[0] == "hold" ? 1 : 0 };
                return Ok;
            case "zfs" when arguments is ["destroy", "-r", Dataset]:
                _owner = null;
                return Ok;
            case "zfs":
                return Ok;
            case "chown" or "chmod" or "getfacl":
                return Ok;
            case "env" when arguments.Contains("--list-only"):
                return new CommandResult(0, "drwxr-xr-x          4,096 2026/11/24 10:00:00 .\n", "", TimeSpan.Zero);
            case "env" when IsToServer(request):
                return _toServer;
            case "env" when IsRestore(request):
                return Copy(arguments);
            case "env" when arguments.Contains("--itemize-changes"):
                return _rsync;
            default:
                return null;
        }
    }
}
