-- Roll the app back first. Retain both columns if any administrator data exists.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('catalog.POIs', 'google_maps_url') IS NOT NULL
   AND COL_LENGTH('catalog.POIs', 'google_place_id') IS NOT NULL
BEGIN
    EXEC(N'IF NOT EXISTS (SELECT 1 FROM catalog.POIs WITH (TABLOCKX,HOLDLOCK)
                          WHERE google_maps_url IS NOT NULL OR google_place_id IS NOT NULL)
           ALTER TABLE catalog.POIs DROP COLUMN google_maps_url, google_place_id;');
END;
COMMIT;
