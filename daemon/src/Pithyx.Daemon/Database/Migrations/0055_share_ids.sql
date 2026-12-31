-- Ids of shared folders are never given out again (#512, D444): a backup names its folders by them, so a new shared
-- folder with the id of a deleted one would silently take its place. AUTOINCREMENT needs a new table, so shares is
-- rebuilt, with the rows that go with a shared folder kept aside meanwhile.
CREATE TEMP TABLE trash_items_kept AS SELECT * FROM trash_items;
CREATE TEMP TABLE storage_mappings_kept AS SELECT * FROM storage_mappings;
CREATE TEMP TABLE recent_files_kept AS SELECT * FROM recent_files;
CREATE TEMP TABLE share_user_quotas_kept AS SELECT * FROM share_user_quotas;
DELETE FROM trash_items;
DELETE FROM storage_mappings;
DELETE FROM recent_files;
DELETE FROM share_user_quotas;

CREATE TABLE shares_new (
    -- AUTOINCREMENT: backups refer to a shared folder by its id, also after it is gone, so an id is never reused.
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL UNIQUE COLLATE NOCASE CHECK (length(name) BETWEEN 1 AND 64),
    -- Absolute, canonical path of the share root on the host. Never sent to users who are not administrators.
    path TEXT NOT NULL UNIQUE,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    trash_retention_days INTEGER NOT NULL DEFAULT 30 CHECK (trash_retention_days BETWEEN 0 AND 3650),
    description TEXT NOT NULL DEFAULT '' CHECK (length(description) <= 200),
    dataset TEXT,
    acl TEXT,
    smb INTEGER NOT NULL DEFAULT 1 CHECK (smb IN (0, 1)),
    sftp INTEGER NOT NULL DEFAULT 1 CHECK (sftp IN (0, 1)),
    smb_encrypt INTEGER NOT NULL DEFAULT 0 CHECK (smb_encrypt IN (0, 1)),
    read_gid INTEGER REFERENCES id_allocations (id),
    write_gid INTEGER REFERENCES id_allocations (id),
    webdav INTEGER NOT NULL DEFAULT 1 CHECK (webdav IN (0, 1)),
    ftp INTEGER NOT NULL DEFAULT 1 CHECK (ftp IN (0, 1)),
    home INTEGER NOT NULL DEFAULT 0 CHECK (home IN (0, 1)),
    home_user_id INTEGER REFERENCES users (id) ON DELETE SET NULL,
    system TEXT CHECK (system IS NULL OR system = 'apps'),
    previous_versions INTEGER NOT NULL DEFAULT 1 CHECK (previous_versions IN (0, 1))
) STRICT;

INSERT INTO shares_new (id, name, path, created_at, updated_at, trash_retention_days, description, dataset, acl, smb, sftp,
    smb_encrypt, read_gid, write_gid, webdav, ftp, home, home_user_id, system, previous_versions)
SELECT id, name, path, created_at, updated_at, trash_retention_days, description, dataset, acl, smb, sftp,
    smb_encrypt, read_gid, write_gid, webdav, ftp, home, home_user_id, system, previous_versions
FROM shares;
DROP TABLE shares;
ALTER TABLE shares_new RENAME TO shares;
CREATE UNIQUE INDEX shares_dataset ON shares (dataset) WHERE dataset IS NOT NULL;
CREATE UNIQUE INDEX shares_home_user_id ON shares (home_user_id) WHERE home_user_id IS NOT NULL;
CREATE UNIQUE INDEX shares_system ON shares (system) WHERE system IS NOT NULL;
CREATE TRIGGER shares_grants_delete AFTER DELETE ON shares
BEGIN
    DELETE FROM grants WHERE resource = 'share:' || old.id;
END;

INSERT INTO trash_items SELECT * FROM temp.trash_items_kept;
INSERT INTO storage_mappings SELECT * FROM temp.storage_mappings_kept;
INSERT INTO recent_files SELECT * FROM temp.recent_files_kept;
INSERT INTO share_user_quotas SELECT * FROM temp.share_user_quotas_kept;
DROP TABLE temp.trash_items_kept;
DROP TABLE temp.storage_mappings_kept;
DROP TABLE temp.recent_files_kept;
DROP TABLE temp.share_user_quotas_kept;

-- The ids of shared folders that are gone but that a backup still names are taken as well.
DELETE FROM sqlite_sequence WHERE name = 'shares';
INSERT INTO sqlite_sequence (name, seq)
SELECT 'shares', max(
    (SELECT coalesce(max(id), 0) FROM shares),
    (SELECT coalesce(max(source.value ->> '$.shareId'), 0) FROM backup_jobs, json_each(backup_jobs.sources) AS source),
    (SELECT coalesce(max(destination_share_id), 0) FROM backup_jobs));
