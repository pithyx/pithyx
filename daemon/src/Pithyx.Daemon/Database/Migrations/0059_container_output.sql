-- The output of container projects (#524, D448): how much of it Docker keeps, and whether the Log Center takes it as well.

-- Megabytes each container of the project keeps; null for the box's default (setting containers.output_mb).
ALTER TABLE container_projects ADD COLUMN output_mb INTEGER CHECK (output_mb IS NULL OR output_mb BETWEEN 1 AND 10240);
ALTER TABLE container_projects ADD COLUMN output_to_logs INTEGER NOT NULL DEFAULT 0 CHECK (output_to_logs IN (0, 1));

-- Output an administrator cleared: lines before the mark are not shown any more, Docker drops them by itself.
CREATE TABLE container_output_marks (
    container_id TEXT PRIMARY KEY,
    cleared_at TEXT NOT NULL
) STRICT;
