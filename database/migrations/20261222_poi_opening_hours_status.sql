-- UC-51/52 batch C (22/12/2026): whether the opening hours of a place are published (Verified) or a TripMate
-- estimate (Estimated). Idempotent. Every existing place is Verified, except six seeded places whose hours the seed
-- file 20261015_seed_danang_city_real_pois.sql calls a planning window or estimate, while every open day still has
-- that window. They are marked only in the run that adds the column, so a re-run never undoes a Staff decision.
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

DECLARE @added BIT = CASE WHEN COL_LENGTH('catalog.POIs', 'opening_hours_status') IS NULL THEN 1 ELSE 0 END;

IF @added = 1
    ALTER TABLE catalog.POIs ADD opening_hours_status VARCHAR(10) NOT NULL
        CONSTRAINT DF_POIs_OpeningHoursStatus DEFAULT 'Verified';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_POIs_OpeningHoursStatus' AND parent_object_id = OBJECT_ID(N'catalog.POIs'))
    -- Dynamic SQL: the column does not exist when this batch is compiled.
    EXEC(N'ALTER TABLE catalog.POIs ADD CONSTRAINT CK_POIs_OpeningHoursStatus
        CHECK (opening_hours_status IN (''Verified'', ''Estimated''))');

IF @added = 1
    EXEC(N'
    WITH seeded(name, open_time, close_time) AS (
        SELECT name, CAST(open_time AS TIME), CAST(close_time AS TIME)
        FROM (VALUES
            (N''Cầu Rồng (Dragon Bridge)'', ''05:00'', ''23:00''),
            (N''Cầu Sông Hàn (Han River Bridge)'', ''05:00'', ''23:00''),
            (N''Cầu Tình Yêu & Tượng Cá Chép Hóa Rồng'', ''05:00'', ''23:00''),
            (N''Công viên APEC'', ''05:00'', ''23:00''),
            (N''Bãi biển Mỹ Khê'', ''05:00'', ''23:00''),
            (N''Làng đá mỹ nghệ Non Nước'', ''08:00'', ''17:30'')
        ) AS v(name, open_time, close_time))
    UPDATE poi
    SET opening_hours_status = ''Estimated''
    FROM catalog.POIs AS poi
    INNER JOIN seeded ON seeded.name = poi.name
    WHERE EXISTS (
            SELECT 1 FROM catalog.POIOpeningHours AS h
            WHERE h.poi_id = poi.poi_id AND h.is_closed = 0)
        AND NOT EXISTS (
            SELECT 1 FROM catalog.POIOpeningHours AS h
            WHERE h.poi_id = poi.poi_id AND h.is_closed = 0
                AND (h.open_time <> seeded.open_time OR h.close_time <> seeded.close_time));
    ');

COMMIT;
