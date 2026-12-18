-- Rollback of 20261210_tm248_add_poi_city.sql.
-- Dropping the column discards the backfilled city values; re-running the forward script
-- recomputes them from catalog.POIs.address. Roll the Backend back first: this build reads city.
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    DROP INDEX IF EXISTS IX_POIs_City_Status ON catalog.POIs;
    IF COL_LENGTH(N'catalog.POIs', N'city') IS NOT NULL
        ALTER TABLE catalog.POIs DROP COLUMN city;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
