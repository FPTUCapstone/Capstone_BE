/*
   POI Tripadvisor links, "Nổi bật" group (UC-10 phase 2, B4): fills catalog.POIs.tripadvisor_location_id for
   notable places that the planner can select and that had none, so the public "Đánh giá từ du khách" block can
   load ratings and reviews once Tripadvisor__Enabled is switched on (it is OFF; this seed does not change it).
   Needs migrations/20261016_add_poi_tripadvisor_location.sql. Companion of 20261213_seed_poi_tripadvisor_links.sql,
   which holds other places; no id here is in that file.

   Only the location id is stored. Ratings and reviews are still read live from Terra and cached as before.

   Source: the public Tripadvisor attraction page of each place, found 2026-12-15 by searching the place name; the
   id is the "-d<number>-" part of its URL (the same id the Terra content API uses). Each result was matched by
   name and city, and by street address where the page showed one (Sky36 36 Bach Dang, Lotte Mart 06 Nai Nam,
   Ba Mu temple 675a Hai Ba Trung, Precious Heritage 26 Phan Boi Chau, Gioan 222/17 Ly Thuong Kiet, The Lantern
   Lady 3/6 Phan Boi Chau, Hung An workshop 63 Nguyen Thi Minh Khai); Red Bridge, Tra Que Water Wheel and Son Tra
   Night Market were matched by name and area only. The listing pages themselves were not opened (search result
   snippets only), so re-check every id with the Terra location details call once a key is available.

   Scope: 20 of the 91 planner-selectable notable places were searched, 10 are linked here. Searched but not
   linked, because the match was not unique or not found:
     - Hoi An Memories Island (4877): two listings ("Hoi An Memories Land" 13965065, "Hoi An Memories Show - Hoi An
       Impression Theme Park" 18189855); which one is the place needs a human decision.
     - Tàu Rồng Sông Hàn (5578) and POSEIDON Cruise (5577): several operators and product listings.
     - Vy's Market (5581) and Mai Home Hoi An (5587): a restaurant listing and a cooking-school listing each.
     - East West Brewing (5572): two listings in Da Nang.
     - Indochina Mall (5538): the listing is "Indochina Riverside Mall" (7246277); name not identical.
     - Làng Mê Hòa Bắc (5474), Lep Pottery (5593), Paradise Bowling & Game (5579): no listing found.
   The other 71 (shops, spas, tailors, workshops) were not searched; the group is still being reviewed by the team
   (AC-B3.1), so more ids can follow in a later seed once the final group is known.

   Fill-only, never overwrite: a POI is updated only while tripadvisor_location_id is NULL. A POI is matched by name
   (accent-insensitive column collation) and skipped when the name is missing or ambiguous. An id already used by
   another POI is skipped (UX_POIs_TripadvisorLocationId).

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
        (N'Sky36', 7021088),
        (N'Lotte Mart Đà Nẵng', 14086808),
        (N'CHỢ ĐÊM SƠN TRÀ ĐÀ NẴNG', 15852704),
        (N'Chùa Bà Mụ', 26691224),
        (N'Precious Heritage Art Gallery Museum', 11929918),
        (N'Red Bridge Cooking School, Restaurant, and Villa - Hoi An Riverside', 1061045),
        (N'Tra Que Water Wheel Restaurant & Cooking classes', 1163962),
        (N'hoi an gioan cooking class', 1972169),
        (N'The Lantern Lady', 9883197),
        (N'Lantern Making Class Hưng An Workshop', 32863849);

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
