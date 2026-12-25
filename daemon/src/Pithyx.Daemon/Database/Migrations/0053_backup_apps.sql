-- Backups of apps (#468, D436): the ids of the apps whose data a versioned backup holds, as a JSON array.
ALTER TABLE backup_jobs ADD COLUMN apps TEXT NOT NULL DEFAULT '[]' CHECK (json_valid(apps));
