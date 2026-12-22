-- UC-52 batch D (22/12/2026): special days that replace the weekday hours of one date (Tết, maintenance).
-- Idempotent; no existing row changes.
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'catalog.POIOpeningExceptions', N'U') IS NULL
BEGIN
    CREATE TABLE catalog.POIOpeningExceptions (
        poi_id          BIGINT        NOT NULL,
        exception_date  DATE          NOT NULL,
        is_closed       BIT           NOT NULL,
        open_time       TIME          NULL,
        close_time      TIME          NULL,
        note            NVARCHAR(200) NULL,
        updated_by_id   BIGINT        NOT NULL,
        updated_at_utc  DATETIME2     NOT NULL,
        CONSTRAINT PK_POIOpeningExceptions PRIMARY KEY (poi_id, exception_date),
        CONSTRAINT FK_POIOpeningExceptions_POIs FOREIGN KEY (poi_id)
            REFERENCES catalog.POIs(poi_id) ON DELETE CASCADE,
        CONSTRAINT FK_POIOpeningExceptions_Users FOREIGN KEY (updated_by_id)
            REFERENCES dbo.Users(user_id),
        CONSTRAINT CK_POIOpeningExceptions_Hours CHECK (
            (is_closed = 1 AND open_time IS NULL AND close_time IS NULL)
            OR (is_closed = 0 AND open_time IS NOT NULL AND close_time IS NOT NULL AND open_time < close_time))
    );
END;

COMMIT;
