-- Whether this box made a version (#518, D446): only then do the owners and groups stored in it mean the same users and
-- shared folders here. A version read from a repository that was opened from elsewhere stays at 0.
ALTER TABLE backup_versions ADD COLUMN own INTEGER NOT NULL DEFAULT 0 CHECK (own IN (0, 1));
UPDATE backup_versions SET own = 1
WHERE EXISTS (SELECT 1 FROM backup_runs AS run WHERE run.job_id = backup_versions.job_id AND run.kind IN ('backup', 'repair') AND run.snapshot = backup_versions.origin);
