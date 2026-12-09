-- TM-234 slice B: one evening pre-trip check per itinerary chain and local date.
-- Idempotent: safe to run again on a database that already has the table.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.Users', N'U') IS NULL
    THROW 52340, N'dbo.Users must exist before applying the TM-234 pre-trip check migration.', 1;
IF OBJECT_ID(N'planning.Itineraries', N'U') IS NULL
    THROW 52341, N'planning.Itineraries must exist before applying the TM-234 pre-trip check migration.', 1;
IF OBJECT_ID(N'dbo.Notifications', N'U') IS NULL
    THROW 52342, N'dbo.Notifications must exist before applying the TM-234 pre-trip check migration.', 1;

IF OBJECT_ID(N'trip.PreTripChecks', N'U') IS NULL
BEGIN
    CREATE TABLE trip.PreTripChecks
    (
        id                BIGINT IDENTITY(1,1) NOT NULL,
        traveler_user_id  BIGINT NOT NULL,
        chain_key         VARCHAR(40) NOT NULL,
        itinerary_id      BIGINT NOT NULL,
        local_date        DATE NOT NULL,
        outcome           VARCHAR(20) NOT NULL,
        warning_count     INT NOT NULL,
        checked_at        DATETIME2 NOT NULL,
        notification_id   BIGINT NULL,
        CONSTRAINT PK_PreTripChecks PRIMARY KEY (id),
        CONSTRAINT UQ_PreTripChecks_Chain_Date UNIQUE (chain_key, local_date),
        CONSTRAINT CK_PreTripChecks_Outcome
            CHECK (outcome IN ('Warning', 'InfoOnly', 'NoRisk', 'WeatherUnavailable')),
        CONSTRAINT CK_PreTripChecks_WarningCount CHECK (warning_count >= 0),
        CONSTRAINT FK_PreTripChecks_Users
            FOREIGN KEY (traveler_user_id) REFERENCES dbo.Users(user_id),
        CONSTRAINT FK_PreTripChecks_Itineraries
            FOREIGN KEY (itinerary_id) REFERENCES planning.Itineraries(itinerary_id),
        CONSTRAINT FK_PreTripChecks_Notifications
            FOREIGN KEY (notification_id) REFERENCES dbo.Notifications(notification_id)
    );

    CREATE INDEX IX_PreTripChecks_Itinerary ON trip.PreTripChecks (itinerary_id);
END;

COMMIT TRANSACTION;
