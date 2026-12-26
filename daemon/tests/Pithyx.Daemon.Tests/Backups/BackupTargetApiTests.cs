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
using Pithyx.Daemon.Tests.Support;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Backups;

/// <summary>Backup targets through the API (#393): saved only with a confirmed host key, each with its own SSH key.</summary>
public sealed class BackupTargetApiTests : IAsyncLifetime
{
    private const string GitHubKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl";
    private const string OtherKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIGROjxMz6ZIWYK4dbwW+t0sbyhqFPj5hp9hpkGhgDB1d";

    private readonly DaemonFactory _factory = new();
    private readonly ScriptedCommandRunner _commands = new();
    private WebApplicationFactory<Program> _daemon = null!;
    private HttpClient _admin = null!;
    private const string Password = "pa ss'\"$x";
    private CommandResult _sftp = new(0, "", "", TimeSpan.Zero);
    private CommandResult? _signIn;
    private string? _authorizedKeys;
    private readonly List<string> _passwords = [];

    /// <summary>The server is a Pithyx box: over SFTP the top takes no files, the user's own are below home.</summary>
    private bool _pithyx;

    public async ValueTask InitializeAsync()
    {
        _commands.Handler = Answer;
        _daemon = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton(new BackupSsh(_commands)).AddSingleton(SmbShare.Client(_commands, _factory.DataDirectory))));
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

    [Fact]
    public async Task AScanShowsTheServersKeysWithTheirFingerprints()
    {
        using var response = await _admin.PostAsync("/api/backups/targets/host-keys", new { host = "U1.Example.de", port = 23 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var keys = (await response.JsonAsync()).GetProperty("keys");
        Assert.Equal("ssh-ed25519", keys[0].GetProperty("type").GetString());
        Assert.Equal("SHA256:+k2DS16k//dZzjNhStd/auE6WNdHV8IwySL7UEOyg0o", keys[0].GetProperty("fingerprint").GetString());
        var scan = Assert.Single(_commands.Calls, call => call.FileName == "ssh-keyscan");
        Assert.Equal(["-T", "15", "-t", "ssh-ed25519,ecdsa-sha2-nistp256,ecdsa-sha2-nistp384,ecdsa-sha2-nistp521,ssh-rsa", "-p", "23", "--", "u1.example.de"], scan.Arguments);
    }

    [Fact]
    public async Task AServerWithoutKeysIsAFailedScan()
    {
        using var response = await _admin.PostAsync("/api/backups/targets/host-keys", new { host = "nothing.example.de" });

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(ErrorCodes.BackupHostKeyScanFailed, await response.ErrorCodeAsync());
    }

    [Fact]
    public async Task ATargetIsSavedOnlyWithAHostKeyAndGetsItsOwnSshKey()
    {
        using (var missing = await _admin.PostAsync("/api/backups/targets", new { name = "Box", host = "u1.example.de", user = "u1" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            Assert.Equal("hostKey", (await missing.JsonAsync()).GetProperty("params").GetProperty("field").GetString());
        }

        var first = await CreateAsync("Storage box");
        var second = await CreateAsync("Second");

        Assert.Equal("sftp", first.GetProperty("kind").GetString());
        Assert.Equal(22, first.GetProperty("port").GetInt32());
        Assert.Equal("SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU", first.GetProperty("hostKey").GetProperty("fingerprint").GetString());
        Assert.StartsWith("ssh-ed25519 PUBLIC-", first.GetProperty("publicKey").GetString(), StringComparison.Ordinal);
        Assert.NotEqual(first.GetProperty("publicKey").GetString(), second.GetProperty("publicKey").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("lastTest").ValueKind);
        Assert.DoesNotContain("PRIVATE", await _admin.GetStringAsync("/api/backups/targets", Token), StringComparison.Ordinal);

        using var taken = await _admin.PostAsync("/api/backups/targets", new { name = "storage BOX", host = "h", user = "u", hostKey = GitHubKey });
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal(ErrorCodes.BackupTargetNameTaken, await taken.ErrorCodeAsync());

        var audit = await AuditAsync();
        Assert.Contains(("backup.target.created", "Storage box"), audit);
    }

    [Fact]
    public async Task ATestConnectsOnlyWithThePinnedKeyAndKeepsItsOutcome()
    {
        var target = await CreateAsync("Box", path: "backups/pithyx");
        var id = target.GetProperty("id").GetInt64();
        _sftp = new CommandResult(255, "", "Host key verification failed.\nConnection closed\n", TimeSpan.Zero);

        var failed = await TestAsync(id);

        var test = failed.GetProperty("lastTest");
        Assert.False(test.GetProperty("succeeded").GetBoolean());
        Assert.Equal(ErrorCodes.BackupTargetHostKeyChanged, test.GetProperty("errorCode").GetString());
        var call = Assert.Single(_commands.Calls, call => call.FileName == "env");
        Assert.Contains("StrictHostKeyChecking=yes", call.Arguments);
        Assert.Contains("HostName=u1.example.de", call.Arguments);
        Assert.Equal(BackupSsh.Alias, call.Arguments[^1]);
        Assert.Contains("cd \"backups/pithyx\"", call.StandardInput, StringComparison.Ordinal);

        Assert.Equal(JsonValueKind.Null, failed.GetProperty("space").ValueKind);

        _sftp = new CommandResult(0, File.ReadAllText(Path.Combine(RepositoryFiles.Root, "daemon", "tests", "fixtures", "backups", "sftp-ok.stdout")), "", TimeSpan.Zero);
        var passed = await TestAsync(id);
        Assert.True(passed.GetProperty("lastTest").GetProperty("succeeded").GetBoolean());
        Assert.Equal(JsonValueKind.Null, passed.GetProperty("lastTest").GetProperty("errorCode").ValueKind);
        Assert.Equal(15_718_360L * 1024, passed.GetProperty("space").GetProperty("freeBytes").GetInt64());
        Assert.Equal(63_253_188L * 1024, passed.GetProperty("space").GetProperty("totalBytes").GetInt64());
    }

    [Fact]
    public async Task APasswordSignsInOnceToAddTheKeyAndIsStoredNowhere()
    {
        _authorizedKeys = "ssh-ed25519 SOMEBODY else";
        var target = await CreateAsync("Box", password: Password);

        Assert.True(target.GetProperty("lastTest").GetProperty("succeeded").GetBoolean());
        Assert.Equal($"ssh-ed25519 SOMEBODY else\n{target.GetProperty("publicKey").GetString()}\n", _authorizedKeys);
        var signIns = _commands.Calls.Where(call => call.Arguments.Contains("SSH_ASKPASS_REQUIRE=force")).ToList();
        Assert.Equal(2, signIns.Count);
        Assert.All(signIns, call =>
        {
            Assert.Contains("StrictHostKeyChecking=yes", call.Arguments);
            Assert.Contains("BatchMode=no", call.Arguments);
            Assert.DoesNotContain("-i", call.Arguments.Skip(call.Arguments.ToList().IndexOf("sftp")));
        });
        Assert.DoesNotContain(_commands.Calls, call => call.Arguments.Any(argument => argument.Contains(Password, StringComparison.Ordinal)) || call.StandardInput?.Contains(Password, StringComparison.Ordinal) == true);
        Assert.Equal([Password, Password], _passwords);
        Assert.Contains(("backup.target.authorized", "Box"), await AuditAsync());
        await using (var connection = await _daemon.Services.GetRequiredService<SqliteConnectionFactory>().OpenAsync(Token))
        {
            Assert.DoesNotContain(await connection.QueryAsync<string>("SELECT coalesce(params, '') FROM audit_log"), details => details.Contains(Password, StringComparison.Ordinal));
        }

        // Once more changes nothing on the server.
        var before = _authorizedKeys;
        using var again = await _admin.PostAsync($"/api/backups/targets/{target.GetProperty("id").GetInt64()}/authorize", new { password = Password });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(before, _authorizedKeys);
    }

    [Fact]
    public async Task OnAnotherPithyxBoxTheKeyAndTheBackupsGoIntoTheUsersHome()
    {
        _pithyx = true;

        var target = await CreateAsync("Second box", password: Password);
        var below = await CreateAsync("Below", path: "copies", password: Password);

        Assert.Equal(target.GetProperty("publicKey").GetString() + "\n" + below.GetProperty("publicKey").GetString() + "\n", _authorizedKeys);
        Assert.Equal(("home", "home/copies"), (target.GetProperty("path").GetString(), below.GetProperty("path").GetString()));
    }

    [Fact]
    public async Task AServersKeyMayOnlyReadAndAWrongPasswordSavesNothing()
    {
        _signIn = new CommandResult(255, "", "u1@pithyx-target: Permission denied (publickey,password).\nConnection closed\n", TimeSpan.Zero);
        await RefusedAsync("wrong");
        _signIn = new CommandResult(255, "", "u1@pithyx-target: Permission denied (publickey).\nConnection closed\n", TimeSpan.Zero);
        await RefusedAsync("off");
        using (var invalid = await _admin.PostAsync("/api/backups/targets", new { name = "Web", host = "web01.lan", user = "u1", hostKey = GitHubKey, password = "two\nlines" }))
        {
            Assert.Equal(ErrorCodes.BackupTargetInvalid, await invalid.ErrorCodeAsync());
        }
        Assert.Empty(JsonDocument.Parse(await _admin.GetStringAsync("/api/backups/targets", Token)).RootElement.GetProperty("targets").EnumerateArray());

        _signIn = null;
        using var created = await _admin.PostAsync("/api/backups/targets", new { name = "Web", host = "web01.lan", user = "u1", path = "/srv", hostKey = GitHubKey, purpose = "server", password = Password });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.StartsWith("restrict,command=\"rrsync -ro /srv\" ssh-ed25519 PUBLIC-", _authorizedKeys, StringComparison.Ordinal);

        async Task RefusedAsync(string reason)
        {
            using var refused = await _admin.PostAsync("/api/backups/targets", new { name = "Web", host = "web01.lan", user = "u1", hostKey = GitHubKey, password = Password });
            var problem = await refused.JsonAsync();
            Assert.Equal((ErrorCodes.BackupTargetPasswordRefused, reason), (problem.GetProperty("code").GetString(), problem.GetProperty("params").GetProperty("reason").GetString()));
        }
    }

    [Fact]
    public async Task MovingATargetNeedsTheNewServersKeyAndForgetsTheTest()
    {
        var id = (await CreateAsync("Box")).GetProperty("id").GetInt64();
        await TestAsync(id);

        using (var renamed = await _admin.PutAsJsonAsync($"/api/backups/targets/{id}", new { name = "Renamed", host = "u1.example.de", user = "u1", path = "" }, Token))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            Assert.NotEqual(JsonValueKind.Null, (await renamed.JsonAsync()).GetProperty("lastTest").ValueKind);
        }
        using (var moved = await _admin.PutAsJsonAsync($"/api/backups/targets/{id}", new { name = "Renamed", host = "u2.example.de", user = "u1" }, Token))
        {
            Assert.Equal(HttpStatusCode.BadRequest, moved.StatusCode);
            Assert.Equal("hostKey", (await moved.JsonAsync()).GetProperty("params").GetProperty("field").GetString());
        }
        using (var moved = await _admin.PutAsJsonAsync($"/api/backups/targets/{id}", new { name = "Renamed", host = "u2.example.de", user = "u1", hostKey = OtherKey }, Token))
        {
            var target = await moved.JsonAsync();
            Assert.Equal("u2.example.de", target.GetProperty("host").GetString());
            Assert.Equal(OtherKey, target.GetProperty("hostKey").GetProperty("key").GetString());
            Assert.Equal(JsonValueKind.Null, target.GetProperty("lastTest").ValueKind);
        }
    }

    [Fact]
    public async Task ANewHostKeyIsPinnedOnlyWhenConfirmedAndAudited()
    {
        var id = (await CreateAsync("Box")).GetProperty("id").GetInt64();

        using (var bad = await _admin.PutAsJsonAsync($"/api/backups/targets/{id}/host-key", new { hostKey = "nope" }, Token))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        using var response = await _admin.PutAsJsonAsync($"/api/backups/targets/{id}/host-key", new { hostKey = "u1.example.de " + OtherKey }, Token);

        Assert.Equal(OtherKey, (await response.JsonAsync()).GetProperty("hostKey").GetProperty("key").GetString());
        Assert.Contains(("backup.target.host_key_confirmed", "Box"), await AuditAsync());
    }

    [Fact]
    public async Task ADeletedTargetIsGoneWithItsKey()
    {
        var id = (await CreateAsync("Box")).GetProperty("id").GetInt64();

        using var deleted = await _admin.DeleteAsync($"/api/backups/targets/{id}", Token);
        using var again = await _admin.DeleteAsync($"/api/backups/targets/{id}", Token);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(ErrorCodes.BackupTargetNotFound, await again.ErrorCodeAsync());
        await using var connection = await _daemon.Services.GetRequiredService<SqliteConnectionFactory>().OpenAsync(Token);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM backup_targets"));
        Assert.Contains(("backup.target.deleted", "Box"), await AuditAsync());
    }

    private async Task<JsonElement> CreateAsync(string name, string path = "", string? password = null)
    {
        using var response = await _admin.PostAsync("/api/backups/targets", new { name, host = "u1.example.de", user = "u1", path, hostKey = GitHubKey, password });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await response.JsonAsync();
    }

    private async Task<JsonElement> TestAsync(long id)
    {
        _commands.ClearCalls();
        using var response = await _admin.PostAsync($"/api/backups/targets/{id}/test", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }

    private async Task<List<(string Action, string Target)>> AuditAsync()
    {
        await using var connection = await _daemon.Services.GetRequiredService<SqliteConnectionFactory>().OpenAsync(Token);
        return [.. await connection.QueryAsync<(string, string)>("SELECT action, target FROM audit_log ORDER BY id")];
    }

    /// <summary>sftp with a password: hands out and takes the server's authorized_keys as the batch asks.</summary>
    private CommandResult SignIn(CommandRequest request)
    {
        var helper = request.Arguments.Single(argument => argument.StartsWith("SSH_ASKPASS=", StringComparison.Ordinal))[12..];
        _passwords.Add(File.ReadAllText(Path.Combine(Path.GetDirectoryName(helper)!, "password")).TrimEnd('\n'));
        if (_signIn is not null)
        {
            return _signIn;
        }
        var error = "";
        foreach (var line in request.StandardInput!.Split('\n'))
        {
            var parts = line.Split('"');
            if (_pithyx && line.StartsWith("put", StringComparison.Ordinal) && !parts[3].StartsWith("home/", StringComparison.Ordinal))
            {
                return new CommandResult(1, "sftp> " + line + "\n", "dest open \"/.ssh/authorized_keys\": No such file or directory\n", TimeSpan.Zero);
            }
            if (line.StartsWith("-get", StringComparison.Ordinal))
            {
                if (_authorizedKeys is null)
                {
                    error = "File \"/home/u1/.ssh/authorized_keys\" not found.\n";
                }
                else
                {
                    File.WriteAllText(parts[3], _authorizedKeys);
                }
            }
            else if (line.StartsWith("put -a", StringComparison.Ordinal))
            {
                _authorizedKeys += File.ReadAllText(parts[1])[_authorizedKeys!.Length..];
            }
            else if (line.StartsWith("put", StringComparison.Ordinal))
            {
                _authorizedKeys = File.ReadAllText(parts[1]);
            }
        }
        return new CommandResult(0, "", error, TimeSpan.Zero);
    }

    private CommandResult? Answer(CommandRequest request)
    {
        switch (request.FileName)
        {
            case "ssh-keygen":
                var key = request.Arguments[request.Arguments.ToList().IndexOf("-f") + 1];
                var token = Guid.NewGuid().ToString("N");
                File.WriteAllText(key, $"PRIVATE-{token}\n");
                File.WriteAllText(key + ".pub", $"ssh-ed25519 PUBLIC-{token} pithyx-backup@test\n");
                return new CommandResult(0, "", "", TimeSpan.Zero);
            case "ssh-keyscan":
                var stdout = request.Arguments[^1] == "nothing.example.de"
                    ? ""
                    : File.ReadAllText(Path.Combine(RepositoryFiles.Root, "daemon", "tests", "fixtures", "backups", "keyscan-localhost.stdout"));
                return new CommandResult(stdout.Length > 0 ? 0 : 1, stdout, "", TimeSpan.Zero);
            case "env" when request.Arguments.Contains("SSH_ASKPASS_REQUIRE=force"):
                return SignIn(request);
            case "env":
                return _sftp;
            default:
                return null;
        }
    }
}
