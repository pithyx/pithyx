using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pithyx.Daemon.Backups;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Tests.Jobs;
using Pithyx.Daemon.Tests.Support;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Backups;

/// <summary>Backup targets over SMB (#398, D437), with messages <c>mount.cifs</c> 7.4 and restic 0.18 printed.</summary>
public sealed class BackupSmbTests : IAsyncLifetime
{
    private const string Password = "pä ss,w\"o;rd=1";
    private const string Pack = "/run/pithyx/backup-smb/0f3a/q/data/d9/d955743538131dd5b2d6c6ec6b93eece6cd8314128f3279b6a4c05fb6b6ab869-tmp-2719106255";

    private readonly DaemonFactory _factory = new();
    private readonly ScriptedCommandRunner _commands = new();
    private SmbShare _share = null!;
    private WebApplicationFactory<Program> _daemon = null!;
    private HttpClient _admin = null!;

    public async ValueTask InitializeAsync()
    {
        _share = new SmbShare(Path.Combine(_factory.DataDirectory, "server"));
        _commands.Handler = _share.Answer;
        _daemon = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton(SmbShare.Client(_commands, _factory.DataDirectory))));
        _admin = _daemon.CreateClient();
        _admin.DefaultRequestHeaders.Add("X-Pithyx-Request", "1");
        await _admin.SetupAdminAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        await _daemon.DisposeAsync();
        await _factory.DisposeAsync();
    }

    private BackupSmb Smb => _daemon.Services.GetRequiredService<BackupSmb>();

    private string[] Mountpoints => Directory.GetFileSystemEntries(Path.Combine(_factory.DataDirectory, BackupSmb.RootName));

    [Fact]
    public void AShareIsMountedForRootOnlyWithThePasswordInAFile()
    {
        var command = BackupSmb.MountCommand(new SmbEndpoint("nas.lan", 445, "Backup NAS", "HOME\\anna", Password), "/tmp/k/credentials", "/run/pithyx/backup-smb/1");

        Assert.Equal("mount", command.FileName);
        Assert.Equal(["-t", "cifs", "-o"], command.Arguments.Take(3));
        Assert.StartsWith("credentials=/tmp/k/credentials,port=445,nosharesock,soft,", command.Arguments[3], StringComparison.Ordinal);
        Assert.Equal(["--", "//nas.lan/Backup NAS", "/run/pithyx/backup-smb/1"], command.Arguments.Skip(4));
        Assert.Equal($"username=anna\npassword={Password}\ndomain=HOME\n", BackupSmb.Credentials(new SmbEndpoint("nas.lan", 445, "b", "HOME\\anna", Password)));
        Assert.Equal("username=anna@home\npassword=x\n", BackupSmb.Credentials(new SmbEndpoint("nas.lan", 445, "b", "anna@home", "x")));
    }

    [Theory]
    [InlineData("mount error(13): Permission denied\nRefer to the mount.cifs(8) manual page (e.g. man mount.cifs) and kernel log messages (dmesg)\n", ErrorCodes.BackupTargetPasswordRefused, "share")]
    [InlineData("mount error(2): No such file or directory\nRefer to the mount.cifs(8) manual page\n", ErrorCodes.BackupTargetShareNotFound, null)]
    [InlineData("mount error(111): could not connect to 127.0.0.1Unable to find suitable address.\n", ErrorCodes.BackupTargetUnreachable, "refused")]
    [InlineData("mount error(115): could not connect to 192.0.2.1Unable to find suitable address.\n", ErrorCodes.BackupTargetUnreachable, "timeout")]
    [InlineData("mount error(95): Operation not supported\n", ErrorCodes.BackupTargetUnreachable, "protocol")]
    [InlineData("mount error: could not resolve address for nas.lan: Unknown error\n", ErrorCodes.BackupTargetUnreachable, "dns")]
    public void AFailedMountNamesItsReason(string standardError, string code, string? reason)
    {
        var error = BackupTargetAccess.ConnectionFailure(standardError);

        Assert.Equal(code, error?.Code);
        Assert.Equal(reason, error!.Parameters.GetValueOrDefault("reason"));
        // restic's callers read a failed mount like a failed run of restic.
        Assert.Equal(code, ResticOutput.Failure(32, standardError, "q")?.Code);
    }

    [Fact]
    public void OnlyTheLastTryOfResticTellsThatTheServerIsGone()
    {
        var retried = $"Save(<data/d955743538>) returned error, retrying after 762.307117ms: open {Pack}: host is down\nSave(<data/d955743538>) operation successful after 1 retries\n";
        var gone = $"{{\"message_type\":\"exit_error\",\"code\":1,\"message\":\"Fatal: unable to save snapshot: open {Pack}: host is down\"}}\n";

        Assert.Null(BackupTargetAccess.ConnectionFailure(retried));
        Assert.Equal("lost", BackupTargetAccess.ConnectionFailure(retried + gone)?.Parameters["reason"]);
        // A folder of the box that cannot be read says nothing about the target.
        Assert.Null(BackupTargetAccess.ConnectionFailure("{\"message_type\":\"error\",\"error\":{\"message\":\"read /tank/a: input/output error\"}}\n"));
    }

    [Theory]
    [InlineData("no space left on device", "full")]
    [InlineData("disk quota exceeded", "full")]
    [InlineData("permission denied", "write")]
    public void AShareThatTakesNoMoreFilesSaysWhy(string message, string reason)
    {
        var error = ResticOutput.Failure(1, $"{{\"message_type\":\"exit_error\",\"code\":1,\"message\":\"Fatal: unable to save snapshot: sync {Pack}: {message}\"}}\n", "Pithyx/media");

        Assert.Equal(ErrorCodes.BackupTargetNotWritable, error?.Code);
        Assert.Equal(("Pithyx/media", reason), (error!.Parameters["path"], error.Parameters["reason"]));
    }

    [Fact]
    public void AFolderInAShareMayBePastedWithBackslashes()
    {
        var target = BackupTargetRules.Check(Request(path: "\\Backups\\Pithyx\\", user: "HOME\\anna", share: " Backup NAS$ "));

        Assert.Equal(("Backups/Pithyx", "HOME\\anna", "Backup NAS$", 445), (target.Path, target.User, target.Share, target.Port));
        Assert.Equal("", BackupTargetRules.Check(Request(path: "/")).Path);
    }

    [Theory]
    [InlineData("share", "a/b", "", "anna")]
    [InlineData("share", "a,uid=0", "", "anna")]
    [InlineData("share", "", "", "anna")]
    [InlineData("path", "b", "a/../b", "anna")]
    [InlineData("path", "b", "a:b", "anna")]
    [InlineData("path", "b", "a./b", "anna")]
    [InlineData("user", "b", "", "anna,domain=x")]
    [InlineData("user", "b", "", "a\\b\\c")]
    [InlineData("user", "b", "", "\\anna")]
    [InlineData("user", "b", "", "two\nlines")]
    public void WhatWouldReachMountAsAnotherOptionIsRefused(string field, string share, string path, string user)
    {
        var error = Assert.Throws<PithyxException>(() => BackupTargetRules.Check(Request(path: path, user: user, share: share)));

        Assert.Equal((ErrorCodes.BackupTargetInvalid, field), (error.Code, error.Parameters["field"]));
    }

    [Fact]
    public async Task ATargetIsSavedAfterATestThatPassedAndNeverShowsItsPassword()
    {
        _share.Error = "mount error(13): Permission denied\n";
        using (var refused = await _admin.PostAsync("/api/backups/targets", Request()))
        {
            Assert.Equal(ErrorCodes.BackupTargetPasswordRefused, await refused.ErrorCodeAsync());
        }
        _share.Error = null;
        using (var empty = await _admin.PostAsync("/api/backups/targets", Request(password: null)))
        {
            Assert.Equal("password", (await empty.JsonAsync()).GetProperty("params").GetProperty("field").GetString());
        }
        Assert.Empty((await ListAsync()).EnumerateArray());

        var target = await CreateAsync();

        Assert.Equal(("smb", "Backup", 445), (target.GetProperty("kind").GetString(), target.GetProperty("share").GetString(), target.GetProperty("port").GetInt32()));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (target.GetProperty("hostKey").ValueKind, target.GetProperty("publicKey").ValueKind));
        Assert.True(target.GetProperty("lastTest").GetProperty("succeeded").GetBoolean());
        Assert.True(target.GetProperty("space").GetProperty("totalBytes").GetInt64() > 0);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_share.Folder, "Backups", "Pithyx")));
        Assert.Contains($"password={Password}\n", _share.Credentials[^1], StringComparison.Ordinal);
        Assert.DoesNotContain("rd=1", (await ListAsync()).GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("password", target.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_commands.Calls, call => call.Arguments.Any(argument => argument.Contains(Password, StringComparison.Ordinal)));
        await using var connection = await _daemon.Services.GetRequiredService<SqliteConnectionFactory>().OpenAsync(Token);
        Assert.DoesNotContain(await connection.QueryAsync<string>("SELECT coalesce(params, '') FROM audit_log"), details => details.Contains("rd=1", StringComparison.Ordinal));
        Assert.Equal(0, _share.Mounted);
        Assert.Empty(Mountpoints);
    }

    [Fact]
    public async Task TheStoredPasswordNeverGoesToAnotherServer()
    {
        var id = (await CreateAsync()).GetProperty("id").GetInt64();

        using (var renamed = await PutAsync(id, Request(name: "Renamed", password: null)))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            Assert.NotEqual(JsonValueKind.Null, (await renamed.JsonAsync()).GetProperty("lastTest").ValueKind);
        }
        using (var moved = await PutAsync(id, Request(host: "other.lan", password: null)))
        {
            Assert.Equal("password", (await moved.JsonAsync()).GetProperty("params").GetProperty("field").GetString());
        }
        using (var another = await PutAsync(id, Request(user: "ben", password: null)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, another.StatusCode);
        }
        using (var moved = await PutAsync(id, Request(host: "other.lan", password: "new")))
        {
            Assert.Equal(JsonValueKind.Null, (await moved.JsonAsync()).GetProperty("lastTest").ValueKind);
        }
        using var tested = await _admin.PostAsync($"/api/backups/targets/{id}/test", new { });
        Assert.True((await tested.JsonAsync()).GetProperty("lastTest").GetProperty("succeeded").GetBoolean());
        Assert.Contains("password=new\n", _share.Credentials[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANewPasswordReplacesTheOldOneOnlyWhenItWorks()
    {
        var id = (await CreateAsync()).GetProperty("id").GetInt64();

        _share.Error = "mount error(13): Permission denied\n";
        using (var refused = await _admin.PostAsync($"/api/backups/targets/{id}/authorize", new { password = "wrong" }))
        {
            Assert.Equal(ErrorCodes.BackupTargetPasswordRefused, await refused.ErrorCodeAsync());
        }
        _share.Error = null;
        using (var tested = await _admin.PostAsync($"/api/backups/targets/{id}/test", new { }))
        {
            Assert.Contains($"password={Password}\n", _share.Credentials[^1], StringComparison.Ordinal);
        }
        using var changed = await _admin.PostAsync($"/api/backups/targets/{id}/authorize", new { password = "next" });

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Contains("password=next\n", _share.Credentials[^1], StringComparison.Ordinal);
        using var hostKey = await _admin.PutAsJsonAsync($"/api/backups/targets/{id}/host-key", new { hostKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl" }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, hostKey.StatusCode);
    }

    [Fact]
    public async Task AFolderThatCannotBeMadeIsNamed()
    {
        await File.WriteAllTextAsync(Path.Combine(_share.Folder, "Backups"), "a file", Token);

        using var response = await _admin.PostAsync("/api/backups/targets", Request());

        var problem = await response.JsonAsync();
        Assert.Equal(ErrorCodes.BackupTargetNotWritable, problem.GetProperty("code").GetString());
        Assert.Equal(("Backups/Pithyx", "path"), (problem.GetProperty("params").GetProperty("path").GetString(), problem.GetProperty("params").GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task RepositoriesAreFoundReadAndRepairedOnTheShare()
    {
        var endpoint = new SmbEndpoint("nas.lan", 445, "Backup", "anna", Password);
        var repository = Path.Combine(_share.Folder, "Backups", "media");
        foreach (var folder in (string[])["keys", "snapshots", "data"])
        {
            Directory.CreateDirectory(Path.Combine(repository, folder));
        }
        await File.WriteAllTextAsync(Path.Combine(repository, "config"), "config", Token);
        await File.WriteAllTextAsync(Path.Combine(repository, "keys", "abc"), "key", Token);
        await File.WriteAllTextAsync(Path.Combine(repository, "snapshots", "0123456789abcdef"), "version", Token);
        Directory.CreateDirectory(Path.Combine(_share.Folder, "Backups", "Photos", "2026"));

        Assert.Equal([("media", 1)], await Smb.FindRepositoriesAsync(endpoint, "Backups", Token));
        Assert.Equal([("Backups/media", 1)], await Smb.FindRepositoriesAsync(endpoint, "", Token));
        var files = await Smb.GetRepositoryFilesAsync(endpoint, "Backups/media", Token);
        Assert.Equal(["config", "keys/abc"], files.Keys.Order(StringComparer.Ordinal));

        File.Delete(Path.Combine(repository, "keys", "abc"));
        File.SetAttributes(Path.Combine(repository, "config"), FileAttributes.ReadOnly);
        await Smb.PutFilesAsync(endpoint, "Backups/media", new Dictionary<string, byte[]> { ["config"] = "again"u8.ToArray(), ["keys/abc"] = files["keys/abc"] }, Token);
        Assert.Equal(("again", "key"), (await File.ReadAllTextAsync(Path.Combine(repository, "config"), Token), await File.ReadAllTextAsync(Path.Combine(repository, "keys", "abc"), Token)));

        Assert.False(await Smb.MoveVersionAwayAsync(endpoint, "Backups/media", "ffff", Token));
        Assert.True(await Smb.MoveVersionAwayAsync(endpoint, "Backups/media", "01234567", Token));
        Assert.True(File.Exists(Path.Combine(repository, "damaged-0123456789abcdef")));
        Assert.Equal(0, _share.Mounted);
        Assert.Empty(Mountpoints);
    }

    [Fact]
    public async Task ResticWorksInTheMountedShareWhichIsGoneAfterwards()
    {
        var location = new ResticRepository(new SmbEndpoint("nas.lan", 445, "Backup", "anna", Password), "Backups/media", "KEY");
        var restic = new BackupRestic(_commands, Smb);
        CommandRequest? run = null;
        _commands.Handler = request =>
        {
            if (request.FileName != "env")
            {
                return _share.Answer(request);
            }
            run = request;
            Assert.Equal(1, _share.Mounted);
            return new CommandResult(0, "[]", "", TimeSpan.Zero);
        };

        await restic.SnapshotsAsync(location, Token);

        var arguments = run!.Arguments.ToList();
        Assert.Matches("/backup-smb/[0-9a-f]{32}/Backups/media$", arguments[arguments.IndexOf("-r") + 1]);
        Assert.Contains("GODEBUG=asyncpreemptoff=1", arguments);
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("sftp.command", StringComparison.Ordinal));
        Assert.Equal(0, _share.Mounted);

        run = null;
        _share.Error = "mount error(111): could not connect to 192.0.2.1\n";
        var error = await Assert.ThrowsAsync<PithyxException>(() => restic.SnapshotsAsync(location, Token));
        Assert.Equal((ErrorCodes.BackupTargetUnreachable, "refused"), (error.Code, error.Parameters["reason"]));
        Assert.Null(run);
        Assert.Empty(Mountpoints);
    }

    [Fact]
    public async Task AMountpointThatStillHoldsFilesIsNeverEmptied()
    {
        _commands.Handler = request => request.FileName == "umount" ? new CommandResult(32, "", "target is busy", TimeSpan.Zero) : null;
        var left = Path.Combine(_factory.DataDirectory, BackupSmb.RootName, "left");
        Directory.CreateDirectory(left);
        await File.WriteAllTextAsync(Path.Combine(left, "backup"), "precious", Token);

        await Smb.StartAsync(Token);

        Assert.True(File.Exists(Path.Combine(left, "backup")));
        Assert.Contains(_commands.Calls, call => call.FileName == "umount" && call.Arguments.Contains("--lazy"));
    }

    [Fact]
    public async Task AMirrorNeedsATargetOverSsh()
    {
        var id = (await CreateAsync()).GetProperty("id").GetInt64();
        var share = await _factory.ScalarAsync<long>(
            "INSERT INTO shares (name, path, dataset, created_at, updated_at) VALUES ('Media', @path, 'pithyxtestm', 'x', 'x') RETURNING id", new { path = _share.Folder });

        using var response = await _admin.PostAsync("/api/backups/mirrors", new
        {
            targetId = id,
            folder = "copy",
            settings = new { name = "Mirror", sources = new[] { new { shareId = share, path = "" } }, schedule = "0 3 * * *", enabled = true, retention = new { last = 0, hourly = 0, daily = 0, weekly = 0, monthly = 0, yearly = 0 } },
            mirror = new { delete = false },
        });

        var problem = await response.JsonAsync();
        Assert.Equal((ErrorCodes.BackupJobUnsupported, "share"), (problem.GetProperty("code").GetString(), problem.GetProperty("params").GetProperty("action").GetString()));
    }

    private static BackupTargetRequest Request(string name = "NAS", string host = "nas.lan", string user = "anna", string path = "Backups/Pithyx", string share = "Backup", string? password = Password) =>
        new(name, host, user, Path: path, Password: password, Kind: BackupTargetKind.Smb, Share: share);

    private async Task<JsonElement> CreateAsync()
    {
        using var response = await _admin.PostAsync("/api/backups/targets", Request());
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await response.JsonAsync();
    }

    private async Task<HttpResponseMessage> PutAsync(long id, BackupTargetRequest request) =>
        await _admin.PutAsJsonAsync($"/api/backups/targets/{id}", new { request.Name, request.Host, request.User, request.Path, request.Share, request.Password }, Token);

    private async Task<JsonElement> ListAsync() =>
        (await _admin.GetFromJsonAsync<JsonElement>("/api/backups/targets", Token)).GetProperty("targets");
}
