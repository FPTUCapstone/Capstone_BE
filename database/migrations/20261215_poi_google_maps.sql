-- Optional manager overrides. Existing Maps CIDs are read from source_url, never copied over edits.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('catalog.POIs', 'google_maps_url') IS NULL
    ALTER TABLE catalog.POIs ADD google_maps_url NVARCHAR(2048) NULL;
IF COL_LENGTH('catalog.POIs', 'google_place_id') IS NULL
    ALTER TABLE catalog.POIs ADD google_place_id VARCHAR(255) NULL;
COMMIT;
