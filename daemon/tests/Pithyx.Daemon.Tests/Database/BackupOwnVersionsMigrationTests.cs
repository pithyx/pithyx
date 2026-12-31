using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Pithyx.Daemon.Database;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Database;

/// <summary>Migration 0056 (D446) finds the versions this box made by its runs.</summary>
public sealed class BackupOwnVersionsMigrationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pithyx-own-versions-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task OnlyVersionsARunOfTheirBackupMadeAreOwn()
    {
        var connections = new SqliteConnectionFactory(Path.Combine(_directory, "pithyx.db"));
        var runner = new MigrationRunner(connections, TimeProvider.System, NullLogger<MigrationRunner>.Instance);
        await runner.RunAsync([.. Migration.Embedded().Where(migration => migration.Version < 56)], Token);
        await using (var before = await connections.OpenAsync(Token))
        {
            await before.ExecuteAsync(
                """
                INSERT INTO backup_targets (id, name, kind, host, port, user_name, path, host_key, ssh_private_key, ssh_public_key, created_at, updated_at, purpose)
                VALUES (1, 'Box', 'sftp', 'h', 22, 'u', 'p', 'ssh-ed25519 A', 'K', 'K', 'x', 'x', 'target');
                INSERT INTO backup_jobs (id, name, kind, target_id, repository, repository_key, sources, schedule, enabled, created_at, updated_at)
                VALUES (7, 'Media', 'versioned', 1, 'media', 'KEY', '[]', '0 3 * * *', 1, 'x', 'x');
                INSERT INTO backup_runs (job_id, kind, trigger, state, started_at, snapshot)
                VALUES (7, 'backup', 'manual', 'succeeded', 's', 'made'), (7, 'repair', 'manual', 'succeeded', 's', 'repaired'), (7, 'test', 'manual', 'succeeded', 's', 'tested');
                INSERT INTO backup_versions (job_id, snapshot, origin, time) VALUES (7, 'rewritten', 'made', 't'), (7, 'repaired', 'repaired', 't'), (7, 'tested', 'tested', 't'), (7, 'other', 'other', 't');
                """);
        }

        await runner.RunAsync([.. Migration.Embedded().Where(migration => migration.Version <= 56)], Token);

        await using var connection = await connections.OpenAsync(Token);
        Assert.Equal(["made", "repaired"], await connection.QueryAsync<string>("SELECT origin FROM backup_versions WHERE own = 1 ORDER BY origin"));
    }
}
