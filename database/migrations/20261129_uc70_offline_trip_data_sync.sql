-- UC-70 Synchronize Offline Trip Data (SRS 3.10.3).
-- Additive and idempotent: puts the v7 staging inbox (trip.OfflineSyncBatches / trip.OfflineSyncItems) to use.
-- Every new column is nullable, so rows already present (UAT seed rows) stay valid and are never rewritten.
-- Coordinates are NOT stored here: GPS samples live only in trip.TripLocationLogs.
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
SET NOCOUNT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'trip.OfflineSyncBatches', N'U') IS NULL
       OR OBJECT_ID(N'trip.OfflineSyncItems', N'U') IS NULL
        THROW 51070, 'trip.OfflineSyncBatches and trip.OfflineSyncItems must exist before applying the UC-70 migration.', 1;

    IF OBJECT_ID(N'trip.TripSessions', N'U') IS NULL
       OR OBJECT_ID(N'dbo.Users', N'U') IS NULL
        THROW 51070, 'trip.TripSessions and dbo.Users must exist before applying the UC-70 migration.', 1;

    -- ---- trip.OfflineSyncBatches -----------------------------------------------------------------
    IF COL_LENGTH(N'trip.OfflineSyncBatches', N'session_id') IS NULL
        EXEC sys.sp_executesql N'
            ALTER TABLE trip.OfflineSyncBatches
            ADD session_id BIGINT NULL;';

    IF NOT EXISTS (
        SELECT 1
        FROM sys.foreign_keys
        WHERE name = N'FK_OfflineSyncBatches_Session'
          AND parent_object_id = OBJECT_ID(N'trip.OfflineSyncBatches'))
        EXEC sys.sp_executesql N'
            ALTER TABLE trip.OfflineSyncBatches
            ADD CONSTRAINT FK_OfflineSyncBatches_Session
                FOREIGN KEY (session_id) REFERENCES trip.TripSessions(session_id) ON DELETE CASCADE;';

    IF NOT EXISTS (
        SELECT 1
        FROM sys.indexes
        WHERE name = N'IX_OfflineSyncBatches_Session'
          AND object_id = OBJECT_ID(N'trip.OfflineSyncBatches'))
        EXEC sys.sp_executesql N'
            CREATE INDEX IX_OfflineSyncBatches_Session
                ON trip.OfflineSyncBatches(session_id);';

    -- ---- trip.OfflineSyncItems -------------------------------------------------------------------
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'traveler_user_id') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD traveler_user_id BIGINT NULL;';

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'record_type') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD record_type VARCHAR(30) NULL;';

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'outcome') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD outcome VARCHAR(10) NULL;';

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'local_version') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD local_version INT NULL;';

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'conflict_field') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD conflict_field VARCHAR(30) NULL;';

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'local_value') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD local_value NVARCHAR(200) NULL;';

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'server_value') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD server_value NVARCHAR(200) NULL;';

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'applied_value') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD applied_value NVARCHAR(200) NULL;';

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'resolved_at') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD resolved_at DATETIME2 NULL;';

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'acknowledged_at') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE trip.OfflineSyncItems ADD acknowledged_at DATETIME2 NULL;';

    IF NOT EXISTS (
        SELECT 1
        FROM sys.foreign_keys
        WHERE name = N'FK_OfflineSyncItems_Traveler'
          AND parent_object_id = OBJECT_ID(N'trip.OfflineSyncItems'))
        EXEC sys.sp_executesql N'
            ALTER TABLE trip.OfflineSyncItems
            ADD CONSTRAINT FK_OfflineSyncItems_Traveler
                FOREIGN KEY (traveler_user_id) REFERENCES dbo.Users(user_id);';

    IF NOT EXISTS (
        SELECT 1
        FROM sys.check_constraints
        WHERE name = N'CK_OfflineSyncItems_Outcome'
          AND parent_object_id = OBJECT_ID(N'trip.OfflineSyncItems'))
        EXEC sys.sp_executesql N'
            ALTER TABLE trip.OfflineSyncItems
            ADD CONSTRAINT CK_OfflineSyncItems_Outcome
                CHECK (outcome IS NULL OR outcome IN (''Applied'', ''Replayed'', ''Conflict'', ''Rejected''));';

    -- Idempotency key of BR-166: one row per Traveler and client record, across every batch.
    -- Seed/legacy rows have traveler_user_id NULL and are outside the filter.
    IF NOT EXISTS (
        SELECT 1
        FROM sys.indexes
        WHERE name = N'UX_OfflineSyncItems_Traveler_ClientRecord'
          AND object_id = OBJECT_ID(N'trip.OfflineSyncItems'))
        EXEC sys.sp_executesql N'
            CREATE UNIQUE INDEX UX_OfflineSyncItems_Traveler_ClientRecord
                ON trip.OfflineSyncItems(traveler_user_id, client_record_id)
                WHERE traveler_user_id IS NOT NULL AND client_record_id IS NOT NULL;';

    IF NOT EXISTS (
        SELECT 1
        FROM sys.indexes
        WHERE name = N'IX_OfflineSyncItems_Conflicts'
          AND object_id = OBJECT_ID(N'trip.OfflineSyncItems'))
        EXEC sys.sp_executesql N'
            CREATE INDEX IX_OfflineSyncItems_Conflicts
                ON trip.OfflineSyncItems(traveler_user_id, acknowledged_at)
                INCLUDE (batch_id)
                WHERE outcome = ''Conflict'';';

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;