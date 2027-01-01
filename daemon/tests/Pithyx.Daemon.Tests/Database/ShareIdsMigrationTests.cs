using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Pithyx.Daemon.Database;
using static Pithyx.Daemon.Tests.Auth.AuthApi;

namespace Pithyx.Daemon.Tests.Database;

/// <summary>Migration 0055 (D444) rebuilds the shared folders, so an id is never given out again; everything that belongs to one stays.</summary>
public sealed class ShareIdsMigrationTests : IDisposable
{
    private const string NewShare = "INSERT INTO shares (name, path, created_at, updated_at) VALUES (@name, @name, 'c', 'u') RETURNING id";

    private readonly string _directory = Directory.CreateTempSubdirectory("pithyx-share-ids-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task<SqliteConnection> MigrateAsync(string rows)
    {
        var connections = new SqliteConnectionFactory(Path.Combine(_directory, "pithyx.db"));
        var runner = new MigrationRunner(connections, TimeProvider.System, NullLogger<MigrationRunner>.Instance);
        await runner.RunAsync([.. Migration.Embedded().Where(migration => migration.Version < 55)], Token);
        await using (var before = await connections.OpenAsync(Token))
        {
            await before.ExecuteAsync(rows);
        }
        await runner.RunAsync([.. Migration.Embedded().Where(migration => migration.Version <= 55)], Token);
        return await connections.OpenAsync(Token);
    }

    [Fact]
    public async Task SharedFoldersKeepWhatBelongsToThem()
    {
        await using var connection = await MigrateAsync(
            """
            INSERT INTO id_allocations (id, kind, name, allocated_at) VALUES (20000, 'user', 'ada', 'x'), (30000, 'group', 'share-3-read', 'x'), (30001, 'group', 'share-3-write', 'x'), (40000, 'app', 'com.example.chat', 'x');
            INSERT INTO users (id, username, password_hash, uid, created_at, updated_at) VALUES (20000, 'ada', 'h', 20000, 'c', 'u');
            INSERT INTO apps (id, version, manifest, source, icon, package_sha256, uid, installed_at, updated_at)
            VALUES ('com.example.chat', '1.0.0', '{}', 'sideload', x'3c7376672f3e', replace(hex(zeroblob(32)), '00', 'aa'), 40000, 'x', 'x');
            INSERT INTO shares (id, name, path, created_at, updated_at, trash_retention_days, description, dataset, acl, smb, sftp, smb_encrypt, read_gid, write_gid, webdav, ftp, previous_versions)
            VALUES (3, 'Media', '/tank/media', 'c', 'u', 7, 'Films', 'tank/media', 'acl', 0, 1, 1, 30000, 30001, 0, 1, 0);
            INSERT INTO shares (id, name, path, created_at, updated_at, home, home_user_id) VALUES (4, 'home:ada', '/tank/homes/ada', 'c', 'u', 1, 20000);
            INSERT INTO grants (subject_kind, subject_id, resource, level) VALUES ('user', 20000, 'share:3', 'read');
            INSERT INTO trash_items (id, share_id, original_path, kind, size, deleted_at) VALUES (9, 3, 'a.txt', 'file', 1, 'x');
            INSERT INTO storage_mappings (app_id, storage_id, share_id, path, access) VALUES ('com.example.chat', 'files', 3, 'Chat', 'read');
            INSERT INTO recent_files (user_id, share_id, path, opened_at) VALUES (20000, 3, 'b.txt', 'x');
            INSERT INTO share_user_quotas (share_id, user_id, quota_bytes) VALUES (3, 20000, 1048576);
            """);

        Assert.Equal(
            "3|Media|/tank/media|7|Films|tank/media|acl|0|1|1|30000|30001|0|1|0",
            await connection.ExecuteScalarAsync<string>(
                """
                SELECT concat_ws('|', id, name, path, trash_retention_days, description, dataset, acl, smb, sftp, smb_encrypt, read_gid, write_gid, webdav, ftp, previous_versions)
                FROM shares WHERE id = 3
                """));
        Assert.Equal((1L, 20000L), await connection.QuerySingleAsync<(long, long)>("SELECT home, home_user_id FROM shares WHERE id = 4"));
        Assert.Empty(await connection.QueryAsync("PRAGMA foreign_key_check"));
        const string belongings =
            """
            SELECT (SELECT count(*) FROM grants WHERE resource = 'share:3') + (SELECT count(*) FROM trash_items WHERE id = 9 AND share_id = 3)
                + (SELECT count(*) FROM storage_mappings) + (SELECT count(*) FROM recent_files) + (SELECT count(*) FROM share_user_quotas)
            """;
        Assert.Equal(5, await connection.ExecuteScalarAsync<int>(belongings));

        // They still go with their shared folder, whose id is not given to the next one.
        await connection.ExecuteAsync("DELETE FROM shares");
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>(belongings));
        Assert.Equal(5, await connection.ExecuteScalarAsync<long>(NewShare, new { name = "New" }));
    }

    [Fact]
    public async Task AnIdABackupStillNamesIsTaken()
    {
        await using var connection = await MigrateAsync(
            """
            INSERT INTO backup_targets (id, name, kind, host, port, user_name, path, host_key, ssh_private_key, ssh_public_key, created_at, updated_at, purpose)
            VALUES (1, 'Box', 'sftp', 'h', 22, 'u', 'p', 'ssh-ed25519 A', 'K', 'K', 'x', 'x', 'target');
            INSERT INTO backup_jobs (name, kind, target_id, repository, repository_key, sources, schedule, enabled, created_at, updated_at)
            VALUES ('Gone', 'versioned', 1, 'gone', 'KEY', '[{"shareId":2,"path":""},{"shareId":6,"path":"a"}]', '0 3 * * *', 1, 'x', 'x');
            INSERT INTO shares (id, name, path, created_at, updated_at) VALUES (1, 'Media', '/tank/media', 'c', 'u');
            """);

        Assert.Equal(7, await connection.ExecuteScalarAsync<long>(NewShare, new { name = "New" }));
    }

    [Fact]
    public async Task ABoxWithoutSharedFoldersStartsAtOne()
    {
        await using var connection = await MigrateAsync("SELECT 1");

        Assert.Equal(1, await connection.ExecuteScalarAsync<long>(NewShare, new { name = "New" }));
    }
}
