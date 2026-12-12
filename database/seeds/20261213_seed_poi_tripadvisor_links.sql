/*
   POI Tripadvisor links: fills catalog.POIs.tripadvisor_location_id for curated Da Nang / Hoi An
   attractions that had none, so the public "Đánh giá từ du khách" block can load ratings and reviews.
   Needs migrations/20261016_add_poi_tripadvisor_location.sql.

   Only the location id is stored. Ratings and reviews are still read live from Terra and cached as
   before (Tripadvisor caching policy allows keeping the location id).

   Source: the public Tripadvisor attraction page of each place, opened 2026-12-13; the id is the
   "-d<number>-" part of its URL (the same id the Terra content API uses). Each page was checked by
   name, city and address. Not linked on purpose:
     - Am Phu Cave: no own listing; it is part of The Marble Mountains (454980), already linked to
       "Marble Mountains - Thuy Son Peak".
     - Bảo tàng Hồ Chí Minh: the listing "Ho Chi Minh and the Fifth Military Zone Museum" (8647358)
       is one complex with "Military Zone 5 Museum"; the id goes to that POI (one id per POI).
     - Sơn Trà Tịnh Viên, Bãi tắm Liên Chiểu: no listing found.
     - Suoi Luong Ecotourism Area: only a tour operator listing exists, not the place.
     - Bánh Xèo 76: no listing found.
   Than Tai has two listings; 13384709 ("Hot spring Park", the one with most reviews) is used.
   Re-check every id with the Terra location details call once a key is available.

   Fill-only, never overwrite: a POI is updated only while tripadvisor_location_id is NULL. A POI is
   matched by name (accent-insensitive column collation) and skipped when the name is missing or
   ambiguous. An id already used by another POI is skipped (UX_POIs_TripadvisorLocationId).

   @DryRun = 1 (default) prints what would change and rolls back. Set it to 0 to apply.
   Idempotent: a second run finds nothing left to fill.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @DryRun BIT = 1;

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE #Links
    (
        -- Same collation as catalog.POIs.name (20261015_poi_name_accent_insensitive.sql).
        name NVARCHAR(200) COLLATE Latin1_General_100_CI_AI NOT NULL PRIMARY KEY,
        location_id BIGINT NOT NULL UNIQUE,
        poi_id BIGINT NULL
    );

    INSERT INTO #Links (name, location_id)
    VALUES
        (N'Sun World Ba Na Hills', 2255351),
        (N'Thánh địa Mỹ Sơn', 317894),
        (N'Chùa Linh Ứng Bãi Bụt (Sơn Trà)', 7118743),
        (N'Chợ Hàn', 5599000),
        (N'Chợ Cồn', 7396121),
        (N'Cầu Sông Hàn (Han River Bridge)', 8090733),
        (N'Chợ Đêm An Thượng', 14086698),
        (N'Cầu Tình Yêu & Tượng Cá Chép Hóa Rồng', 17807020),
        (N'Than Tai Hot Spring Park', 13384709),
        (N'VinWonders Nam Hội An', 14120369),
        (N'Đỉnh Bàn Cờ', 7022776),
        (N'Làng mộc Kim Bồng', 1898665),
        (N'Da Nang Museum', 8400852),
        (N'Da Nang Fine Arts Museum', 12179215),
        (N'Dong Dinh Museum', 12593527),
        (N'Military Zone 5 Museum', 8647358),
        (N'Bảo tàng 3D Art In Paradise', 12639177),
        (N'Hoa Phu Thanh Tourist Area', 12292790),
        (N'Mikazuki 365 Water Park', 33304009),
        (N'Công viên APEC', 17653598),
        (N'Làng đá mỹ nghệ Non Nước', 32711464),
        -- Restaurants the 2026-10-16 Terra search did not match; listing address checked against the seed.
        (N'Hải sản Mộc Quán', 16891168),
        (N'Hải sản Bé Ni 2', 12251066),
        (N'Hải sản Năm Đảnh', 12963629);

    UPDATE links
    SET poi_id = match.poi_id
    FROM #Links AS links
    INNER JOIN
    (
        SELECT seed.name, MIN(poi.poi_id) AS poi_id
        FROM #Links AS seed
        INNER JOIN catalog.POIs AS poi ON poi.name = seed.name
        GROUP BY seed.name
        HAVING COUNT(*) = 1
    ) AS match ON match.name = links.name;

    DECLARE @Requested INT = (SELECT COUNT(*) FROM #Links);
    DECLARE @Matched INT = (SELECT COUNT(*) FROM #Links WHERE poi_id IS NOT NULL);
    DECLARE @Skipped NVARCHAR(MAX) =
        (SELECT STRING_AGG(CAST(name AS NVARCHAR(MAX)), N'; ') FROM #Links WHERE poi_id IS NULL);
    DECLARE @Taken NVARCHAR(MAX) =
        (SELECT STRING_AGG(CAST(CONCAT(links.name, N' (', links.location_id, N')') AS NVARCHAR(MAX)), N'; ')
         FROM #Links AS links
         INNER JOIN catalog.POIs AS other
             ON other.tripadvisor_location_id = links.location_id AND other.poi_id <> links.poi_id
         WHERE links.poi_id IS NOT NULL);

    UPDATE poi
    SET tripadvisor_location_id = links.location_id, updated_at = SYSUTCDATETIME()
    FROM catalog.POIs AS poi
    INNER JOIN #Links AS links ON links.poi_id = poi.poi_id
    WHERE poi.tripadvisor_location_id IS NULL
      AND NOT EXISTS (
          SELECT 1 FROM catalog.POIs AS other
          WHERE other.tripadvisor_location_id = links.location_id);
    DECLARE @LinkRows INT = @@ROWCOUNT;
    DROP TABLE #Links;

    DECLARE @Linked INT = (SELECT COUNT(*) FROM catalog.POIs WHERE tripadvisor_location_id IS NOT NULL);
    PRINT CONCAT(N'Matched POIs: ', @Matched, N' of ', @Requested);
    PRINT CONCAT(N'POIs linked to Tripadvisor now: ', @LinkRows);
    PRINT CONCAT(N'POIs with a Tripadvisor link in total: ', @Linked);
    IF @Skipped IS NOT NULL PRINT CONCAT(N'Skipped (missing or duplicate name): ', @Skipped);
    IF @Taken IS NOT NULL PRINT CONCAT(N'Skipped (id already used by another POI): ', @Taken);

    IF @DryRun = 1
    BEGIN
        PRINT N'Dry run: rolling back. Set @DryRun = 0 to apply.';
        ROLLBACK TRANSACTION;
    END
    ELSE
        COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
