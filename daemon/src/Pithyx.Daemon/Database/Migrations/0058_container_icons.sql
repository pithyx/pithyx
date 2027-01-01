-- The icon of a container project (#523): one of the desktop's symbols by name, or a picture that was uploaded or taken from
-- the project's own web interface. Without either the desktop shows its default.

ALTER TABLE container_projects ADD COLUMN icon_symbol TEXT CHECK (icon_symbol IS NULL OR length(icon_symbol) BETWEEN 1 AND 40);
ALTER TABLE container_projects ADD COLUMN icon_image BLOB;
-- The picture's media type, and the start of its SHA-256 for its address, so a new picture is a new address.
ALTER TABLE container_projects ADD COLUMN icon_type TEXT;
ALTER TABLE container_projects ADD COLUMN icon_version TEXT;
