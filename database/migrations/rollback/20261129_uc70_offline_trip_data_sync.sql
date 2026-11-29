-- Guarded rollback of 20261129_uc70_offline_trip_data_sync.sql.
-- It refuses to run once any UC-70 row exists (a batch bound to a session, or an item with a Traveler):
-- dropping the columns would destroy conflict entries and the idempotency keys of synchronised records.
-- Back up first; a database that already holds UC-70 data needs roll-forward recovery instead.
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'traveler_user_id') IS NOT NULL
        EXEC(N'IF EXISTS (SELECT 1 FROM trip.OfflineSyncItems WITH (UPDLOCK, HOLDLOCK) WHERE traveler_user_id IS NOT NULL)
            THROW 51071, ''Rollback refused: UC-70 offline sync items exist; roll-forward recovery is required.'', 1;');

    IF COL_LENGTH(N'trip.OfflineSyncBatches', N'session_id') IS NOT NULL
        EXEC(N'IF EXISTS (SELECT 1 FROM trip.OfflineSyncBatches WITH (UPDLOCK, HOLDLOCK) WHERE session_id IS NOT NULL)
            THROW 51071, ''Rollback refused: UC-70 offline sync batches exist; roll-forward recovery is required.'', 1;');

    DROP INDEX IF EXISTS IX_OfflineSyncItems_Conflicts ON trip.OfflineSyncItems;
    DROP INDEX IF EXISTS UX_OfflineSyncItems_Traveler_ClientRecord ON trip.OfflineSyncItems;
    DROP INDEX IF EXISTS IX_OfflineSyncBatches_Session ON trip.OfflineSyncBatches;

    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_OfflineSyncItems_Outcome' AND parent_object_id = OBJECT_ID(N'trip.OfflineSyncItems'))
        ALTER TABLE trip.OfflineSyncItems DROP CONSTRAINT CK_OfflineSyncItems_Outcome;
    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_OfflineSyncItems_Traveler' AND parent_object_id = OBJECT_ID(N'trip.OfflineSyncItems'))
        ALTER TABLE trip.OfflineSyncItems DROP CONSTRAINT FK_OfflineSyncItems_Traveler;
    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_OfflineSyncBatches_Session' AND parent_object_id = OBJECT_ID(N'trip.OfflineSyncBatches'))
        ALTER TABLE trip.OfflineSyncBatches DROP CONSTRAINT FK_OfflineSyncBatches_Session;

    IF COL_LENGTH(N'trip.OfflineSyncItems', N'acknowledged_at') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN acknowledged_at;
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'resolved_at') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN resolved_at;
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'applied_value') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN applied_value;
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'server_value') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN server_value;
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'local_value') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN local_value;
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'conflict_field') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN conflict_field;
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'local_version') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN local_version;
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'outcome') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN outcome;
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'record_type') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN record_type;
    IF COL_LENGTH(N'trip.OfflineSyncItems', N'traveler_user_id') IS NOT NULL ALTER TABLE trip.OfflineSyncItems DROP COLUMN traveler_user_id;
    IF COL_LENGTH(N'trip.OfflineSyncBatches', N'session_id') IS NOT NULL ALTER TABLE trip.OfflineSyncBatches DROP COLUMN session_id;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;