/* ADR-0007: persist optional Starting Point display name on planning.SchedulingRequests
   and Approach/Return boundary leg metrics on planning.Itineraries.
   Additive, nullable, idempotent, and rerunnable: legacy rows keep NULL. */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'planning.SchedulingRequests', N'U') IS NULL
    THROW 51205, 'planning.SchedulingRequests must exist before applying the boundary legs migration.', 1;

IF OBJECT_ID(N'planning.Itineraries', N'U') IS NULL
    THROW 51206, 'planning.Itineraries must exist before applying the boundary legs migration.', 1;

IF COL_LENGTH(N'planning.SchedulingRequests', N'start_location_name') IS NULL
    ALTER TABLE planning.SchedulingRequests ADD start_location_name NVARCHAR(200) NULL;

IF COL_LENGTH(N'planning.Itineraries', N'initial_travel_duration_minutes') IS NULL
    ALTER TABLE planning.Itineraries ADD initial_travel_duration_minutes INT NULL
        CONSTRAINT CK_Itineraries_InitialTravelDuration CHECK (initial_travel_duration_minutes >= 0);

IF COL_LENGTH(N'planning.Itineraries', N'initial_travel_distance_meters') IS NULL
    ALTER TABLE planning.Itineraries ADD initial_travel_distance_meters INT NULL
        CONSTRAINT CK_Itineraries_InitialTravelDistance CHECK (initial_travel_distance_meters >= 0);

IF COL_LENGTH(N'planning.Itineraries', N'return_travel_duration_minutes') IS NULL
    ALTER TABLE planning.Itineraries ADD return_travel_duration_minutes INT NULL
        CONSTRAINT CK_Itineraries_ReturnTravelDuration CHECK (return_travel_duration_minutes >= 0);

IF COL_LENGTH(N'planning.Itineraries', N'return_travel_distance_meters') IS NULL
    ALTER TABLE planning.Itineraries ADD return_travel_distance_meters INT NULL
        CONSTRAINT CK_Itineraries_ReturnTravelDistance CHECK (return_travel_distance_meters >= 0);

COMMIT TRANSACTION;
