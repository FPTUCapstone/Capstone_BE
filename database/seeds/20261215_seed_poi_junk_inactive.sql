/*
   UC-10 phase 2 (C1): sets status = 'Inactive' on 33 places that are not real places to visit, as reviewed by the
   project owner on 2026-12-15 (C1_junk_groupA_review.csv): road signs, roundabouts and rail crossings, places with a
   generic name, duplicates with a non-Latin name, and rooms or bodies inside a church or congregation.
   They were selectable by the planner (UC-10 candidates). Sông Hàn (2956) and the 99 real businesses (malls, spas,
   cinemas, tailors, shops) are NOT in this list: they stay Active.

   Effect of Inactive: the place disappears from Explore, search, the planner, favourites, tours and routes; an
   itinerary that already holds it still opens and shows the stop as unavailable.
   Safety: a place is changed only when it is matched by poi_id AND name (accent-insensitive) and nothing important
   depends on it. A place is SKIPPED, and listed, when it has any of: an item in an Active itinerary, a favourite, a
   review, an Active route, a tour stop, a provider link, a commercial service or a stay listing. On the Azure data of
   2026-12-15 none of the 33 has any of these (0 Active itineraries, 0 favourites, 0 reviews); the output prints the
   numbers again at run time. Items in Draft or Cancelled itineraries are not a reason to skip; they are counted.
   Idempotent: a place already Inactive is left alone.

   The audit log is not written (the admin screen writes one per place); the printed undo statement is the record.

   @DryRun = 1 (default) prints what would change and rolls back. Set it to 0 to apply.
   Undo: the script prints a ready UPDATE that restores status = 'Active' and each place's previous updated_at.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @DryRun BIT = 1;

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE #Targets
    (
        poi_id BIGINT NOT NULL PRIMARY KEY,
        name NVARCHAR(400) COLLATE Latin1_General_100_CI_AI NOT NULL
    );

    INSERT INTO #Targets (poi_id, name)
    VALUES
        (2640, N'Bùng binh ngã tư Nguyễn Tri Phương'),
        (2734, N'Chắn đường sắt Nguyễn Sinh Sắc'),
        (3254, N'Bùng Binh Hòa Xuân'),
        (3440, N'CẤM ĐẬU ĐỖ XE'),
        (3558, N'Ngã sáu Hoàng Diệu'),
        (3572, N'Chắn tàu Lê Độ'),
        (4270, N'Cầu vượt Ngô Sĩ Liên'),
        (4618, N'Chắn đường sắt Nguyễn Khuyến'),
        (3244, N'Hội thánh Tin lành An Trung'),
        (3363, N'Da Nang International Fellowship'),
        (3468, N'Hội Thánh Tin Lành Hòa Khánh'),
        (3545, N'Học Viện Phật Giáo Việt Nam'),
        (4114, N'Cộng Đoàn Đa Minh Đà Nẵng'),
        (4167, N'Hội Thánh Tin Lành Non Nước'),
        (4169, N'Trung tâm Mục vụ Giáo phận Đà Nẵng'),
        (2642, N'다낭 오행산'),
        (2857, N'五行山教堂'),
        (2934, N'القرية الفرنسية'),
        (3190, N'Руки'),
        (3204, N'Смотровая площадка'),
        (3006, N'Khu Dừng Chân'),
        (3179, N'Private Trip'),
        (3268, N'Suối Lạc T'),
        (3429, N'Chốn Bình Yên'),
        (3543, N'Sightseeing'),
        (3814, N'Nhà thờ tổ'),
        (3828, N'Cây đời xanh tươi'),
        (3884, N'Nhà thờ'),
        (4109, N'The Oasis'),
        (4264, N'Lê Kim Dự'),
        (4375, N'City view'),
        (4440, N'Tâm Linh'),
        (4488, N'Sơn Trà');

    DECLARE @Requested INT = (SELECT COUNT(*) FROM #Targets);
    DECLARE @Mismatch NVARCHAR(MAX) =
        (SELECT STRING_AGG(CAST(t.poi_id AS NVARCHAR(MAX)), N', ')
         FROM #Targets AS t
         WHERE NOT EXISTS (SELECT 1 FROM catalog.POIs AS p
                           WHERE p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name));

    -- Matched places with what depends on them.
    SELECT p.poi_id, p.name, p.status, p.updated_at,
           (SELECT COUNT(*) FROM planning.ItineraryItems AS it
            INNER JOIN planning.Itineraries AS i ON i.itinerary_id = it.itinerary_id
            WHERE it.poi_id = p.poi_id AND i.status = N'Active') AS active_itinerary_items,
           (SELECT COUNT(*) FROM planning.ItineraryItems AS it
            INNER JOIN planning.Itineraries AS i ON i.itinerary_id = it.itinerary_id
            WHERE it.poi_id = p.poi_id AND i.status <> N'Active') AS other_itinerary_items,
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
                 N'; already Inactive: ', @AlreadyInactive, N'; skipped because something depends on them: ',
                 @Skipped);
    IF @Mismatch IS NOT NULL PRINT CONCAT(N'Skipped (id missing or name differs): ', @Mismatch);

    IF EXISTS (SELECT 1 FROM #Blocked)
    BEGIN
        PRINT N'Skipped places (still Active), with what depends on them:';
        SELECT * FROM #Blocked ORDER BY poi_id;
    END

    IF @Changed > 0
    BEGIN
        DECLARE @OtherItems INT = (SELECT SUM(other_itinerary_items) FROM #ToChange);
        PRINT CONCAT(N'Affected by the places set Inactive: Active itineraries 0, favourites 0, reviews 0, Active routes 0, tour stops 0, commercial links 0 (checked above). Items left in Draft or Cancelled itineraries: ', @OtherItems, N' (they stay and show the stop as unavailable).');
        SELECT poi_id, name AS set_inactive, other_itinerary_items AS draft_or_cancelled_items FROM #ToChange ORDER BY poi_id;
        DECLARE @UndoRows NVARCHAR(MAX) =
            (SELECT STRING_AGG(CAST(CONCAT(N'(', poi_id, N', ''', CONVERT(NVARCHAR(33), updated_at, 126), N''')') AS NVARCHAR(MAX)), N',')
             FROM #ToChange);
        PRINT CONCAT(N'Undo: UPDATE p SET p.status = N''Active'', p.updated_at = v.updated_at FROM catalog.POIs AS p INNER JOIN (VALUES ',
                     @UndoRows, N') AS v(poi_id, updated_at) ON v.poi_id = p.poi_id WHERE p.status = N''Inactive'';');
    END

    DROP TABLE #ToChange;
    DROP TABLE #Blocked;
    DROP TABLE #Matched;
    DROP TABLE #Targets;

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
