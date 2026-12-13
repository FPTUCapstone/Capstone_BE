/* UC-10: multi-day trips (specs/UC-10-multi-day-trips-spec.md, sections 6 and 9).
   Additive only: one new table and nullable columns, so the previous release keeps working.
   Safe to run repeatedly. */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.Users', N'U') IS NULL
   OR OBJECT_ID(N'catalog.POIs', N'U') IS NULL
   OR OBJECT_ID(N'planning.SchedulingRequests', N'U') IS NULL
   OR COL_LENGTH(N'social.TravelGroups', N'status') IS NULL
BEGIN
    THROW 51213, 'UC-10 multi-day trips migration requires dbo.Users, catalog.POIs, planning.SchedulingRequests and social.TravelGroups.status.', 1;
END;

IF OBJECT_ID(N'planning.Trips', N'U') IS NULL
BEGIN
    CREATE TABLE planning.Trips (
        trip_id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Trips PRIMARY KEY,
        traveler_user_id   BIGINT NOT NULL CONSTRAINT FK_Trips_Traveler REFERENCES dbo.Users(user_id),
        title              NVARCHAR(200) NULL,
        start_date         DATE NOT NULL,
        day_count          INT NOT NULL CONSTRAINT CK_Trips_DayCount CHECK (day_count BETWEEN 2 AND 4),
        time_zone_id       VARCHAR(100) NOT NULL CONSTRAINT DF_Trips_TimeZoneId DEFAULT 'Asia/Ho_Chi_Minh',
        lodging_poi_id     BIGINT NULL CONSTRAINT FK_Trips_LodgingPoi REFERENCES catalog.POIs(poi_id),
        budget             DECIMAL(12,2) NULL,
        mandatory_poi_ids_json NVARCHAR(500) NOT NULL CONSTRAINT DF_Trips_MandatoryPoiIds DEFAULT (N'[]'),
        idempotency_key    UNIQUEIDENTIFIER NOT NULL,
        request_hash       CHAR(64) NOT NULL,
        status             VARCHAR(12) NOT NULL
            CONSTRAINT CK_Trips_Status CHECK (status IN ('Processing','Completed','Failed')),
        generation_owner_id UNIQUEIDENTIFIER NULL,
        generation_lease_expires_at DATETIME2 NULL,
        generation_attempt INT NOT NULL CONSTRAINT DF_Trips_GenerationAttempt DEFAULT 0,
        failure_code       VARCHAR(100) NULL,
        failure_message    NVARCHAR(500) NULL,
        created_at         DATETIME2 NOT NULL CONSTRAINT DF_Trips_CreatedAt DEFAULT SYSUTCDATETIME(),
        completed_at       DATETIME2 NULL,
        CONSTRAINT UQ_Trips_Traveler_Key UNIQUE (traveler_user_id, idempotency_key),
        CONSTRAINT CK_Trips_GenerationReservation CHECK (
            (status = 'Processing' AND generation_owner_id IS NOT NULL
                AND generation_lease_expires_at IS NOT NULL AND generation_attempt > 0)
            OR (status <> 'Processing' AND generation_owner_id IS NULL
                AND generation_lease_expires_at IS NULL AND generation_attempt >= 0))
    );
END;
GO

IF COL_LENGTH(N'planning.SchedulingRequests', N'trip_id') IS NULL
    ALTER TABLE planning.SchedulingRequests ADD trip_id BIGINT NULL;

IF COL_LENGTH(N'planning.SchedulingRequests', N'day_no') IS NULL
    ALTER TABLE planning.SchedulingRequests ADD day_no INT NULL;

/* Compile the constraints only after both new columns exist. The transaction spans GO batches. */
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE parent_object_id = OBJECT_ID(N'planning.SchedulingRequests')
      AND name = N'FK_SchedulingRequests_Trip')
BEGIN
    ALTER TABLE planning.SchedulingRequests
        ADD CONSTRAINT FK_SchedulingRequests_Trip FOREIGN KEY (trip_id) REFERENCES planning.Trips(trip_id);
END;

/* day_no IS NOT NULL is required: SQL Server accepts a CHECK that evaluates to UNKNOWN. */
IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE parent_object_id = OBJECT_ID(N'planning.SchedulingRequests')
      AND name = N'CK_SchedulingRequests_TripDay')
BEGIN
    ALTER TABLE planning.SchedulingRequests
        ADD CONSTRAINT CK_SchedulingRequests_TripDay CHECK (
            (trip_id IS NULL AND day_no IS NULL)
            OR (trip_id IS NOT NULL AND day_no IS NOT NULL AND day_no BETWEEN 1 AND 4));
END;

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'planning.SchedulingRequests')
      AND name = N'UX_SchedulingRequests_Trip_Day')
BEGIN
    CREATE UNIQUE INDEX UX_SchedulingRequests_Trip_Day
        ON planning.SchedulingRequests(trip_id, day_no) WHERE trip_id IS NOT NULL;
END;
GO

IF COL_LENGTH(N'social.TravelGroups', N'trip_id') IS NULL
    ALTER TABLE social.TravelGroups ADD trip_id BIGINT NULL;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE parent_object_id = OBJECT_ID(N'social.TravelGroups')
      AND name = N'FK_TravelGroups_Trip')
BEGIN
    ALTER TABLE social.TravelGroups
        ADD CONSTRAINT FK_TravelGroups_Trip FOREIGN KEY (trip_id) REFERENCES planning.Trips(trip_id);
END;

/* One active group per trip. Single-itinerary groups (trip_id NULL) keep their current behaviour.
   Only here, not in tripmate_schema_v7.sql: status comes from the UC-21 migration. */
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'social.TravelGroups')
      AND name = N'UX_TravelGroups_Trip_Active')
BEGIN
    CREATE UNIQUE INDEX UX_TravelGroups_Trip_Active
        ON social.TravelGroups(trip_id) WHERE trip_id IS NOT NULL AND status = 'Active';
END;
GO

COMMIT TRANSACTION;
GO
