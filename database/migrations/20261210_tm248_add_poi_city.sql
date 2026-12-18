-- TM-248: Explore Points of Interest filters by city (UC-12 "Selected area").
-- Adds a nullable catalog.POIs.city and backfills Da Nang, Hoi An and Hue from the stored address.
-- Idempotent: safe to run again. Rows whose address names none of the cities keep city = NULL.
-- Hoi An is matched before Da Nang because a Hoi An address can end with ", Da Nang" after the
-- 2025 province merge.
-- catalog.POIs has filtered indexes, so UPDATE needs QUOTED_IDENTIFIER ON (sqlcmd defaults to OFF).
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'catalog.POIs', N'U') IS NULL
    THROW 52480, N'catalog.POIs must exist before applying the TM-248 POI city migration.', 1;

IF COL_LENGTH(N'catalog.POIs', N'city') IS NULL
    ALTER TABLE catalog.POIs ADD city NVARCHAR(100) COLLATE Vietnamese_100_CI_AS NULL;

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_POIs_City_Status' AND object_id = OBJECT_ID(N'catalog.POIs'))
    EXEC(N'CREATE INDEX IX_POIs_City_Status ON catalog.POIs(city, status);');

EXEC(N'
UPDATE catalog.POIs
SET city = CASE
        WHEN address COLLATE Vietnamese_100_CI_AS LIKE N''%Hội An%''
          OR address COLLATE Vietnamese_100_CI_AS LIKE N''%Hoi An%'' THEN N''Hội An''
        WHEN address COLLATE Vietnamese_100_CI_AS LIKE N''%Huế%'' THEN N''Huế''
        WHEN address COLLATE Vietnamese_100_CI_AS LIKE N''%Đà Nẵng%''
          OR address COLLATE Vietnamese_100_CI_AS LIKE N''%Da Nang%'' THEN N''Đà Nẵng''
    END
WHERE city IS NULL
  AND address IS NOT NULL;');

COMMIT TRANSACTION;
