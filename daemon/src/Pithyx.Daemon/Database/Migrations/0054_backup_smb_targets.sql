-- Backup targets over SMB (#398, D437): a shared folder of another server with a user and a password instead of SSH keys.
-- SQLite cannot change a CHECK or drop a NOT NULL, so backup_targets is rebuilt; the jobs that refer to it, with their
-- runs, versions and tests, are kept aside meanwhile.
CREATE TEMP TABLE backup_jobs_kept AS SELECT * FROM backup_jobs;
CREATE TEMP TABLE backup_runs_kept AS SELECT * FROM backup_runs;
CREATE TEMP TABLE backup_versions_kept AS SELECT * FROM backup_versions;
DELETE FROM backup_versions;
DELETE FROM backup_runs;
DELETE FROM backup_jobs;

CREATE TABLE backup_targets_new (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE COLLATE NOCASE CHECK (length(name) BETWEEN 1 AND 64),
    kind TEXT NOT NULL CHECK (kind IN ('sftp', 'smb')),
    host TEXT NOT NULL CHECK (length(host) BETWEEN 1 AND 253),
    port INTEGER NOT NULL CHECK (port BETWEEN 1 AND 65535),
    user_name TEXT NOT NULL CHECK (length(user_name) BETWEEN 1 AND 200),
    -- Over SFTP the folder on the server, relative to the login folder or absolute; over SMB the folder in the share.
    path TEXT NOT NULL CHECK (length(path) <= 500),
    -- Over SFTP: the confirmed host key as "<type> <base64>", and the target's own key.
    host_key TEXT,
    ssh_private_key TEXT,
    ssh_public_key TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    -- The last connection test: when, and the error of a failed one (code and JSON params).
    tested_at TEXT,
    test_error_code TEXT,
    test_error_params TEXT CHECK (test_error_params IS NULL OR json_valid(test_error_params)),
    space_total_bytes INTEGER CHECK (space_total_bytes IS NULL OR space_total_bytes >= 0),
    space_free_bytes INTEGER CHECK (space_free_bytes IS NULL OR space_free_bytes >= 0),
    space_at TEXT,
    purpose TEXT NOT NULL DEFAULT 'target' CHECK (purpose IN ('target', 'server')),
    -- Over SMB: the shared folder's name and the user's password.
    share TEXT,
    password TEXT,
    CHECK (kind <> 'sftp' OR (host_key IS NOT NULL AND ssh_private_key IS NOT NULL AND ssh_public_key IS NOT NULL)),
    CHECK (kind <> 'smb' OR (share IS NOT NULL AND password IS NOT NULL AND purpose = 'target'))
) STRICT;

INSERT INTO backup_targets_new (id, name, kind, host, port, user_name, path, host_key, ssh_private_key, ssh_public_key, created_at,
    updated_at, tested_at, test_error_code, test_error_params, space_total_bytes, space_free_bytes, space_at, purpose)
SELECT id, name, kind, host, port, user_name, path, host_key, ssh_private_key, ssh_public_key, created_at,
    updated_at, tested_at, test_error_code, test_error_params, space_total_bytes, space_free_bytes, space_at, purpose
FROM backup_targets;
DROP TABLE backup_targets;
ALTER TABLE backup_targets_new RENAME TO backup_targets;

INSERT INTO backup_jobs SELECT * FROM temp.backup_jobs_kept;
INSERT INTO backup_runs SELECT * FROM temp.backup_runs_kept;
INSERT INTO backup_versions SELECT * FROM temp.backup_versions_kept;
DROP TABLE temp.backup_jobs_kept;
DROP TABLE temp.backup_runs_kept;
DROP TABLE temp.backup_versions_kept;
