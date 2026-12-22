-- QA 2026-12-21 QA-02: four places that cannot be visited as a stop are set Inactive, as decided by the project owner on
-- 2026-12-22: "Sông Hàn" (the river itself, its pin floats in the water), "Hòn Sụp" (a rock in the sea), "CHỢ NAM Ô" and
-- "Lăng Mộ Ngài Nguyễn Văn Diêu" (not places for a visitor's plan). "Đài Vọng Giang" is NOT part of this; it waits for the
-- parent-place work.
--
-- Effect of Inactive (same as the seed 20261216_seed_poi_non_tourism_inactive.sql): the place disappears from Explore,
-- search, the planner, favourites, tours and routes; an itinerary that already holds it still opens and shows the stop as
-- unavailable.
-- Safety: a place is changed only when it is matched by poi_id AND name (case and accent-insensitive) and nothing important
-- depends on it. A place is SKIPPED, and listed with the reason, when it has any of: an item in an Active itinerary that
-- has not ended, a favourite, a review, an Active route, a tour stop, a provider link, a commercial service or a stay
-- listing. A skipped place stays Active; the migration can be run again once the dependency is gone. Items in Draft,
-- Cancelled or ended itineraries are not a reason to skip; they are counted.
-- Idempotent: a place already Inactive is left alone, and a database without these places is not touched. The audit log is
-- not written (the admin screen writes one per place); the printed undo statement is the record.
SET XACT_ABORT ON;
SET NOCOUNT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE #Targets
    (
        poi_id BIGINT NOT NULL PRIMARY KEY,
        name NVARCHAR(400) COLLATE Latin1_General_100_CI_AI NOT NULL
    );

    INSERT INTO #Targets (poi_id, name)
    VALUES
        (2956, N'Sông Hàn'),
        (3436, N'Hòn Sụp'),
        (5503, N'CHỢ NAM Ô'),
        (2691, N'Lăng Mộ Ngài Nguyễn Văn Diêu');

    DECLARE @Requested INT = (SELECT COUNT(*) FROM #Targets);

    -- Matched places with what depends on them.
    SELECT p.poi_id, p.name, p.status, p.updated_at,
           (SELECT COUNT(*) FROM planning.ItineraryItems AS it
            INNER JOIN planning.Itineraries AS i ON i.itinerary_id = it.itinerary_id
            WHERE it.poi_id = p.poi_id AND i.status = N'Active'
              AND (i.valid_to IS NULL OR i.valid_to >= SYSUTCDATETIME())) AS active_itinerary_items,
           (SELECT COUNT(*) FROM planning.ItineraryItems AS it
            INNER JOIN planning.Itineraries AS i ON i.itinerary_id = it.itinerary_id
            WHERE it.poi_id = p.poi_id
              AND (i.status <> N'Active' OR i.valid_to < SYSUTCDATETIME())) AS other_itinerary_items,
           (SELECT COUNT(*) FROM social.PoiFavorites AS f WHERE f.poi_id = p.poi_id)
             + (SELECT COUNT(*) FROM catalog.FavoritePOIs AS f2 WHERE f2.poi_id = p.poi_id) AS favorites,
           (SELECT COUNT(*) FROM social.TripReviews AS r WHERE r.poi_id = p.poi_id) AS reviews,
           (SELECT COUNT(*) FROM catalog.RouteSegments AS rs
            WHERE (rs.from_poi_id = p.poi_id OR rs.to_poi_id = p.poi_id) AND rs.status = N'Active') AS active_routes,
           (SELECT COUNT(*) FROM commerce.TourItineraryItems AS ti WHERE ti.poi_id = p.poi_id) AS tour_stops,
           (SELECT COUNT(*) FROM commercial.ProviderPoiLinks AS pl WHERE pl.poi_id = p.poi_id)
             + (SELECT COUNT(*) FROM commercial.Services AS s WHERE s.poi_id = p.poi_id)
             + (SELECT COUNT(*) FROM commercial.StayListings AS sl WHERE sl.poi_id = p.poi_id) AS commercial_links
    INTO #Matched
    FROM #Targets AS t
    INNER JOIN catalog.POIs AS p ON p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name;

    DECLARE @Matched INT = (SELECT COUNT(*) FROM #Matched);
    DECLARE @AlreadyInactive INT = (SELECT COUNT(*) FROM #Matched WHERE status = N'Inactive');

    SELECT poi_id, name, active_itinerary_items, favorites, reviews, active_routes, tour_stops, commercial_links
    INTO #Blocked
    FROM #Matched
    WHERE status = N'Active'
      AND (active_itinerary_items > 0 OR favorites > 0 OR reviews > 0 OR active_routes > 0
           OR tour_stops > 0 OR commercial_links > 0);

    SELECT poi_id, name, status, updated_at, other_itinerary_items
    INTO #ToChange
    FROM #Matched AS m
    WHERE m.status = N'Active' AND NOT EXISTS (SELECT 1 FROM #Blocked AS b WHERE b.poi_id = m.poi_id);

    UPDATE p
    SET p.status = N'Inactive', p.updated_at = SYSUTCDATETIME()
    FROM catalog.POIs AS p
    INNER JOIN #ToChange AS c ON c.poi_id = p.poi_id
    WHERE p.status = N'Active';
    DECLARE @Changed INT = @@ROWCOUNT;
    DECLARE @Skipped INT = (SELECT COUNT(*) FROM #Blocked);

    PRINT CONCAT(N'Requested: ', @Requested, N'; matched by id and name: ', @Matched, N'; set Inactive: ', @Changed,
                 N'; already Inactive: ', @AlreadyInactive, N'; skipped because something depends on them: ', @Skipped);

    IF EXISTS (SELECT 1 FROM #Blocked)
    BEGIN
        PRINT N'Skipped places (still Active), with what depends on them:';
        SELECT * FROM #Blocked ORDER BY poi_id;
    END

    IF @Changed > 0
    BEGIN
        DECLARE @OtherItems INT = (SELECT SUM(other_itinerary_items) FROM #ToChange);
        PRINT CONCAT(N'Items left in Draft, Cancelled or ended itineraries: ', @OtherItems,
                     N' (they stay and show the stop as unavailable).');
        DECLARE @UndoRows NVARCHAR(MAX) =
            (SELECT STRING_AGG(CAST(CONCAT(N'(', x.poi_id, N', ''', CONVERT(NVARCHAR(33), x.updated_at, 126), N''')') AS NVARCHAR(MAX)), N',')
             FROM #ToChange AS x);
        PRINT CONCAT(N'Undo: UPDATE p SET p.status = N''Active'', p.updated_at = v.updated_at FROM catalog.POIs AS p INNER JOIN (VALUES ',
                     @UndoRows, N') AS v(poi_id, updated_at) ON v.poi_id = p.poi_id WHERE p.status = N''Inactive'';');
    END

    DROP TABLE #ToChange;
    DROP TABLE #Blocked;
    DROP TABLE #Matched;
    DROP TABLE #Targets;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
