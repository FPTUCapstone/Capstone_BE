-- UC-52 batch D (22/12/2026): at most one lunch break per weekday of a place. Idempotent; no existing row changes.
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'catalog.POIOpeningBreaks', N'U') IS NULL
BEGIN
    CREATE TABLE catalog.POIOpeningBreaks (
        poi_id       BIGINT  NOT NULL,
        day_of_week  TINYINT NOT NULL,
        break_start  TIME    NOT NULL,
        break_end    TIME    NOT NULL,
        CONSTRAINT PK_POIOpeningBreaks PRIMARY KEY (poi_id, day_of_week),
        CONSTRAINT FK_POIOpeningBreaks_POIs FOREIGN KEY (poi_id)
            REFERENCES catalog.POIs(poi_id) ON DELETE CASCADE,
        CONSTRAINT CK_POIOpeningBreaks_Day CHECK (day_of_week BETWEEN 0 AND 6),
        CONSTRAINT CK_POIOpeningBreaks_Range CHECK (break_start < break_end)
    );
END;

COMMIT;
