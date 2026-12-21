-- TM-70 Production Semantic Tour Search: transactional outbox table for keeping Qdrant
-- vectors synchronized with authoritative SQL Tour lifecycle and public content changes.
-- Idempotent migration safe for repeated execution via database/apply-schema.sh.

IF OBJECT_ID(N'commerce.TourSearchIndexOutbox', N'U') IS NULL
BEGIN
    CREATE TABLE commerce.TourSearchIndexOutbox (
        index_outbox_id BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_TourSearchIndexOutbox PRIMARY KEY,
        tour_id BIGINT NOT NULL,
        sync_status VARCHAR(16) NOT NULL
            CONSTRAINT DF_TourSearchIndexOutbox_Status DEFAULT 'Pending',
        not_before_at DATETIME2 NOT NULL,
        attempt_count INT NOT NULL
            CONSTRAINT DF_TourSearchIndexOutbox_AttemptCount DEFAULT 0,
        max_attempts INT NOT NULL
            CONSTRAINT DF_TourSearchIndexOutbox_MaxAttempts DEFAULT 8,
        lease_token UNIQUEIDENTIFIER NULL,
        lease_expires_at DATETIME2 NULL,
        last_error_code NVARCHAR(100) NULL,
        created_at DATETIME2 NOT NULL
            CONSTRAINT DF_TourSearchIndexOutbox_CreatedAt DEFAULT SYSUTCDATETIME(),
        updated_at DATETIME2 NOT NULL
            CONSTRAINT DF_TourSearchIndexOutbox_UpdatedAt DEFAULT SYSUTCDATETIME(),
        completed_at DATETIME2 NULL,
        CONSTRAINT CK_TourSearchIndexOutbox_Status CHECK (
            sync_status IN ('Pending','InProgress','Completed','Exhausted')),
        CONSTRAINT CK_TourSearchIndexOutbox_Attempts CHECK (
            max_attempts BETWEEN 1 AND 100
            AND attempt_count BETWEEN 0 AND max_attempts),
        CONSTRAINT CK_TourSearchIndexOutbox_State CHECK (
            (sync_status = 'Pending'
                AND lease_token IS NULL
                AND lease_expires_at IS NULL
                AND completed_at IS NULL)
            OR (sync_status = 'InProgress'
                AND lease_token IS NOT NULL
                AND lease_expires_at IS NOT NULL
                AND completed_at IS NULL
                AND attempt_count BETWEEN 1 AND max_attempts)
            OR (sync_status = 'Completed'
                AND lease_token IS NULL
                AND lease_expires_at IS NULL
                AND completed_at IS NOT NULL)
            OR (sync_status = 'Exhausted'
                AND lease_token IS NULL
                AND lease_expires_at IS NULL
                AND completed_at IS NOT NULL
                AND attempt_count BETWEEN 1 AND max_attempts))
    );

    CREATE INDEX IX_TourSearchIndexOutbox_Due
        ON commerce.TourSearchIndexOutbox (sync_status, not_before_at, lease_expires_at, index_outbox_id);

    CREATE INDEX IX_TourSearchIndexOutbox_Tour
        ON commerce.TourSearchIndexOutbox (tour_id, sync_status);
END;
GO
