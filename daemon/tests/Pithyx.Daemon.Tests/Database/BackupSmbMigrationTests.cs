using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Pithyx.Daemon.Database;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Database;

/// <summary>Migration 0054 (D437) rebuilds the backup targets; their backups with every run and version stay.</summary>
public sealed class BackupSmbMigrationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pithyx-smb-targets-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task TargetsKeepTheirBackupsRunsAndVersions()
    {
        var connections = new SqliteConnectionFactory(Path.Combine(_directory, "pithyx.db"));
        var runner = new MigrationRunner(connections, TimeProvider.System, NullLogger<MigrationRunner>.Instance);
        await runner.RunAsync([.. Migration.Embedded().Where(migration => migration.Version < 54)], Token);
        await using (var before = await connections.OpenAsync(Token))
        {
            await before.ExecuteAsync(
                """
                INSERT INTO backup_targets (id, name, kind, host, port, user_name, path, host_key, ssh_private_key, ssh_public_key, created_at, updated_at, space_total_bytes, space_free_bytes, space_at, purpose)
                VALUES (3, 'Box', 'sftp', 'u1.example.de', 23, 'u1', 'backups', 'ssh-ed25519 A', 'PRIVATE', 'PUBLIC', 'c', 'u', 10, 5, 's', 'target');
                INSERT INTO backup_jobs (id, name, kind, target_id, repository, repository_key, sources, schedule, enabled, created_at, updated_at, apps)
                VALUES (7, 'Media', 'versioned', 3, 'media', 'KEY', '[]', '0 3 * * *', 1, 'c', 'u', '["com.example.chat"]');
                INSERT INTO backup_runs (id, job_id, kind, trigger, state, started_at) VALUES (9, 7, 'backup', 'manual', 'succeeded', 's');
                INSERT INTO backup_versions (job_id, snapshot, origin, time) VALUES (7, 'abc', 'abc', 't');
                """);
        }

        await runner.RunAsync([.. Migration.Embedded().Where(migration => migration.Version <= 54)], Token);

        await using var connection = await connections.OpenAsync(Token);
        Assert.Equal(("Box", "sftp", "PRIVATE", 5L), await connection.QuerySingleAsync<(string, string, string, long)>("SELECT name, kind, ssh_private_key, space_free_bytes FROM backup_targets"));
        Assert.Equal(("KEY", "[\"com.example.chat\"]"), await connection.QuerySingleAsync<(string, string)>("SELECT repository_key, apps FROM backup_jobs WHERE target_id = 3"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM backup_runs WHERE job_id = 7"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM backup_versions WHERE job_id = 7"));
        Assert.Empty(await connection.QueryAsync("PRAGMA foreign_key_check"));
        // The link between a backup and its target still holds.
        await Assert.ThrowsAsync<SqliteException>(() => connection.ExecuteAsync("DELETE FROM backup_targets"));
        await Assert.ThrowsAsync<SqliteException>(() => connection.ExecuteAsync(
            "INSERT INTO backup_targets (name, kind, host, port, user_name, path, share, created_at, updated_at) VALUES ('NAS', 'smb', 'h', 445, 'u', '', 'share', 'c', 'u')"));
    }
}
