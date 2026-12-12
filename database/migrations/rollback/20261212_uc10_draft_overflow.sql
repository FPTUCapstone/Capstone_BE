/* Rollback of 20261212_uc10_draft_overflow.sql (UC-10 draft overflow).
   Drops the three columns. Idempotent and safe to run repeatedly.
   Roll back the application first: it reads and writes all three columns. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_ItineraryItems_IsStayCustom' AND parent_object_id = OBJECT_ID(N'planning.ItineraryItems'))
        ALTER TABLE planning.ItineraryItems DROP CONSTRAINT DF_ItineraryItems_IsStayCustom;

    IF EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_ItineraryItems_AddedByFill' AND parent_object_id = OBJECT_ID(N'planning.ItineraryItems'))
        ALTER TABLE planning.ItineraryItems DROP CONSTRAINT DF_ItineraryItems_AddedByFill;

    IF COL_LENGTH(N'planning.ItineraryItems', N'is_stay_custom') IS NOT NULL
        ALTER TABLE planning.ItineraryItems DROP COLUMN is_stay_custom;

    IF COL_LENGTH(N'planning.ItineraryItems', N'added_by_fill') IS NOT NULL
        ALTER TABLE planning.ItineraryItems DROP COLUMN added_by_fill;

    IF COL_LENGTH(N'planning.SchedulingRequests', N'fill_dismissed_poi_ids_json') IS NOT NULL
        ALTER TABLE planning.SchedulingRequests DROP COLUMN fill_dismissed_poi_ids_json;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
