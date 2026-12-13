/* Rollback of 20261213_uc10_multi_day_trips.sql (UC-10 multi-day trips).
   Refuses while planning.Trips holds any row. Idempotent and safe to run repeatedly.
   Roll back the application first: it reads and writes these objects. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    /* Nested on purpose: SQL Server compiles one condition as a whole, so it must not name a dropped table. */
    IF OBJECT_ID(N'planning.Trips', N'U') IS NOT NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM planning.Trips)
            THROW 51214, 'planning.Trips still holds rows. Remove the trips deliberately before this rollback.', 1;
    END;

    IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_TravelGroups_Trip_Active' AND object_id = OBJECT_ID(N'social.TravelGroups'))
        DROP INDEX UX_TravelGroups_Trip_Active ON social.TravelGroups;

    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_TravelGroups_Trip' AND parent_object_id = OBJECT_ID(N'social.TravelGroups'))
        ALTER TABLE social.TravelGroups DROP CONSTRAINT FK_TravelGroups_Trip;

    IF COL_LENGTH(N'social.TravelGroups', N'trip_id') IS NOT NULL
        ALTER TABLE social.TravelGroups DROP COLUMN trip_id;

    IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SchedulingRequests_Trip_Day' AND object_id = OBJECT_ID(N'planning.SchedulingRequests'))
        DROP INDEX UX_SchedulingRequests_Trip_Day ON planning.SchedulingRequests;

    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_SchedulingRequests_TripDay' AND parent_object_id = OBJECT_ID(N'planning.SchedulingRequests'))
        ALTER TABLE planning.SchedulingRequests DROP CONSTRAINT CK_SchedulingRequests_TripDay;

    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_SchedulingRequests_Trip' AND parent_object_id = OBJECT_ID(N'planning.SchedulingRequests'))
        ALTER TABLE planning.SchedulingRequests DROP CONSTRAINT FK_SchedulingRequests_Trip;

    IF COL_LENGTH(N'planning.SchedulingRequests', N'day_no') IS NOT NULL
        ALTER TABLE planning.SchedulingRequests DROP COLUMN day_no;

    IF COL_LENGTH(N'planning.SchedulingRequests', N'trip_id') IS NOT NULL
        ALTER TABLE planning.SchedulingRequests DROP COLUMN trip_id;

    IF OBJECT_ID(N'planning.Trips', N'U') IS NOT NULL
        DROP TABLE planning.Trips;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
