-- Compose projects of the administrators (#522, D447), next to the store apps but apart from them: the Compose file, its
-- .env and the volumes live in the project's dataset on the app pool (setting apps.pool); only what the box has to know
-- without that pool is here, in the backup part "Apps".

CREATE TABLE container_projects (
    -- Never given out again: the bridges of the project's networks and the labels of its containers carry it.
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    -- The Compose project name, also the folder; "pithyx-" belongs to the backends of the store apps.
    name TEXT NOT NULL UNIQUE CHECK (length(name) BETWEEN 1 AND 50 AND name GLOB '[a-z0-9]*' AND name NOT GLOB '*[^a-z0-9_-]*' AND name NOT GLOB 'pithyx-*'),
    -- Whether the administrator wants it to run: after a restart of the box it starts again.
    wanted INTEGER NOT NULL DEFAULT 0 CHECK (wanted IN (0, 1)),
    -- Whether its networks may open connections to the box's own services (desktop, SSH, SMB).
    box_access INTEGER NOT NULL DEFAULT 0 CHECK (box_access IN (0, 1)),
    -- The rights beyond the isolation an administrator granted, a JSON array of objects
    -- with right and tier; a file that asks for others, or for one with a higher tier, does not start.
    rights TEXT NOT NULL DEFAULT '[]' CHECK (json_valid(rights)),
    -- The group a service runs with in its container, by service, where the box cannot tell it itself: a JSON object of numbers.
    groups TEXT NOT NULL DEFAULT '{}' CHECK (json_valid(groups)),
    -- The ids of the shared folders its file mounts, as of the last save or start: a JSON array of numbers.
    shares TEXT NOT NULL DEFAULT '[]' CHECK (json_valid(shares)),
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
) STRICT;
