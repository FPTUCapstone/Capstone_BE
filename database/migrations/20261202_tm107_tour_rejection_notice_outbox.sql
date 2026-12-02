IF OBJECT_ID(N'commerce.TourRejectionNoticeOutbox', N'U') IS NULL
BEGIN
    CREATE TABLE commerce.TourRejectionNoticeOutbox (
        id BIGINT IDENTITY(1,1) NOT NULL,
        tour_id BIGINT NOT NULL,
        operator_user_id BIGINT NOT NULL,
        tour_title NVARCHAR(200) NOT NULL,
        rejection_reason NVARCHAR(500) NOT NULL,
        rejected_at_utc DATETIME2 NOT NULL,
        next_attempt_at_utc DATETIME2 NOT NULL,
        CONSTRAINT PK_TourRejectionNoticeOutbox PRIMARY KEY (id)
    );

    CREATE INDEX IX_TourRejectionNoticeOutbox_Due
        ON commerce.TourRejectionNoticeOutbox (next_attempt_at_utc, id);
END;
GO
