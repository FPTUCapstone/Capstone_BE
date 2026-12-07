/* Rollback of 20261205_add_itinerary_boundary_legs_and_start_label.sql (ADR-0007).
   Idempotent and safe to run repeatedly. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Itineraries_InitialTravelDuration' AND parent_object_id = OBJECT_ID(N'planning.Itineraries'))
        ALTER TABLE planning.Itineraries DROP CONSTRAINT CK_Itineraries_InitialTravelDuration;

    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Itineraries_InitialTravelDistance' AND parent_object_id = OBJECT_ID(N'planning.Itineraries'))
        ALTER TABLE planning.Itineraries DROP CONSTRAINT CK_Itineraries_InitialTravelDistance;

    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Itineraries_ReturnTravelDuration' AND parent_object_id = OBJECT_ID(N'planning.Itineraries'))
        ALTER TABLE planning.Itineraries DROP CONSTRAINT CK_Itineraries_ReturnTravelDuration;

    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Itineraries_ReturnTravelDistance' AND parent_object_id = OBJECT_ID(N'planning.Itineraries'))
        ALTER TABLE planning.Itineraries DROP CONSTRAINT CK_Itineraries_ReturnTravelDistance;

    IF COL_LENGTH(N'planning.Itineraries', N'initial_travel_duration_minutes') IS NOT NULL
        ALTER TABLE planning.Itineraries DROP COLUMN initial_travel_duration_minutes;

    IF COL_LENGTH(N'planning.Itineraries', N'initial_travel_distance_meters') IS NOT NULL
        ALTER TABLE planning.Itineraries DROP COLUMN initial_travel_distance_meters;

    IF COL_LENGTH(N'planning.Itineraries', N'return_travel_duration_minutes') IS NOT NULL
        ALTER TABLE planning.Itineraries DROP COLUMN return_travel_duration_minutes;

    IF COL_LENGTH(N'planning.Itineraries', N'return_travel_distance_meters') IS NOT NULL
        ALTER TABLE planning.Itineraries DROP COLUMN return_travel_distance_meters;

    IF COL_LENGTH(N'planning.SchedulingRequests', N'start_location_name') IS NOT NULL
        ALTER TABLE planning.SchedulingRequests DROP COLUMN start_location_name;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
