-- Restore tests and repairs (#457 to #459, D431, D432). A run may now be a restore test ('test') or a repair of the
-- repository ('repair'); SQLite cannot change a CHECK, so backup_runs is rebuilt.
CREATE TABLE backup_runs_new (
    id INTEGER PRIMARY KEY,
    job_id INTEGER NOT NULL REFERENCES backup_jobs (id) ON DELETE CASCADE,
    kind TEXT NOT NULL CHECK (kind IN ('backup', 'check', 'test', 'repair')),
    trigger TEXT NOT NULL CHECK (trigger IN ('schedule', 'manual')),
    -- The run's job on the job board; not a foreign key, the board forgets old jobs.
    board_job_id INTEGER,
    state TEXT NOT NULL CHECK (state IN ('running', 'succeeded', 'warning', 'failed', 'cancelled', 'interrupted')),
    started_at TEXT NOT NULL,
    finished_at TEXT,
    files INTEGER,
    bytes INTEGER,
    added_bytes INTEGER,
    snapshot TEXT,
    warnings INTEGER NOT NULL DEFAULT 0,
    error_code TEXT,
    error_params TEXT CHECK (error_params IS NULL OR json_valid(error_params)),
    -- JSON array of {"path": "<share>/<folder>/<file>", "reason": "..."} of at most 100 entries.
    unreadable TEXT CHECK (unreadable IS NULL OR json_valid(unreadable)),
    repository_bytes INTEGER,
    -- A restore test's files that were the same as the originals on the box, byte by byte.
    compared INTEGER,
    -- A restore test's files that are larger than its limit, which it left out.
    left_out INTEGER NOT NULL DEFAULT 0
) STRICT;

INSERT INTO backup_runs_new (id, job_id, kind, trigger, board_job_id, state, started_at, finished_at, files, bytes, added_bytes,
    snapshot, warnings, error_code, error_params, unreadable, repository_bytes)
SELECT id, job_id, kind, trigger, board_job_id, state, started_at, finished_at, files, bytes, added_bytes,
    snapshot, warnings, error_code, error_params, unreadable, repository_bytes
FROM backup_runs;
DROP TABLE backup_runs;
ALTER TABLE backup_runs_new RENAME TO backup_runs;
CREATE INDEX backup_runs_job ON backup_runs (job_id, id);
CREATE INDEX backup_runs_started ON backup_runs (started_at);

-- When the backup is restored for a test (cron, null: never) and how much each test restores in GiB (0: everything).
ALTER TABLE backup_jobs ADD COLUMN test_schedule TEXT;
ALTER TABLE backup_jobs ADD COLUMN test_limit_gib INTEGER NOT NULL DEFAULT 0 CHECK (test_limit_gib >= 0);
-- The path a test with a limit goes on after; null starts from the first.
ALTER TABLE backup_jobs ADD COLUMN test_position TEXT;
-- Known damage of the repository: {"since": "<UTC>", "onlyOlder": bool}; null when none is known.
ALTER TABLE backup_jobs ADD COLUMN damage TEXT CHECK (damage IS NULL OR json_valid(damage));
-- A copy of the repository's config and key files (both encrypted with the repository's key), as a JSON object of name
-- to base64: without them the repository cannot be opened, and they are never written again.
ALTER TABLE backup_jobs ADD COLUMN repository_files TEXT CHECK (repository_files IS NULL OR json_valid(repository_files));
-- When a restore test last restored the whole version without an error.
ALTER TABLE backup_versions ADD COLUMN tested_at TEXT;
