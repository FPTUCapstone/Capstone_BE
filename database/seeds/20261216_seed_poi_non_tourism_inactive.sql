/*
   UC-10 phase 2 (C3): sets status = 'Inactive' on 74 places that are not tourism places, as reviewed and decided by
   the project owner on 2026-12-16 (C3_non_tourism_candidates.csv): craft shops and workshops; tour operators,
   rentals, lodging and camping; cinemas, indoor games and children play areas; family clan temples and tombs; places
   that are not for visitors; bars and clubs (so that a daytime plan cannot schedule them). Hoi An cooking and lantern
   classes stay Active.

   Effect of Inactive: the place disappears from Explore, search, the planner, favourites, tours and routes; an
   itinerary that already holds it still opens and shows the stop as unavailable.
   Safety: a place is changed only when it is matched by poi_id AND name (accent-insensitive) and nothing important
   depends on it. A place is SKIPPED, and listed with the reason, when it has any of: an item in an Active itinerary that has not ended,
   a favourite, a review, an Active route, a tour stop, a provider link, a commercial service or a stay listing. A
   skipped place stays Active; run the seed again later (it is idempotent) once the dependency is gone, for example
   once that itinerary has ended. Items in Draft, Cancelled or ended itineraries are not a reason to skip; they are counted.
   Idempotent: a place already Inactive is left alone.

   The audit log is not written (the admin screen writes one per place); the printed undo statement is the record.

   @DryRun = 1 (default) prints what would change and rolls back. Set it to 0 to apply.
   Undo: the script prints ready UPDATE statements (in batches of 40 places) that restore status = 'Active' and each place's previous updated_at.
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
        -- craft shops and workshops (10)
        (5595, N'Nến Thơm Handmade - YAM CANDLE'),
        (5588, N'Hoi An Silver Handmade - Work Shop Hội An'),
        (5589, N'THIÊN KIM Silver Handmade - Workshop Hội An'),
        (5590, N'Meadows Handmade Leather Workshop'),
        (5592, N'Tadaa - Workshop & Studio'),
        (5593, N'Lep Pottery'),
        (5594, N'GOM coffee & workshop'),
        (5598, N'Create Danang Art Space'),
        (4651, N'Mắm Truyền Thống Nam Ô Nam Ô - Hợp Tác Xã Ô Long'),
        (5351, N'Hộ làm nghề truyền thống đan Chiếu (Cói)'),
        -- tour operators, rentals, lodging and camping (12)
        (3164, N'Da Nang Food Tour Festival'),
        (3515, N'Đà Nẵng Food Tour'),
        (3503, N'Son Tra Monkey Tour'),
        (2936, N'Lặn ngắm san hô Sơn Trà Đà Nẵng'),
        (4205, N'Chèo SUP Vương Phùng'),
        (4921, N'Cham Island Diving'),
        (4551, N'Toom Sara Forest Stay'),
        (4279, N'Lái Thiêu Glamping'),
        (3531, N'BANA RITA GLAMPING FARM'),
        (2740, N'BORO Campsite'),
        (4313, N'Camping site Hoa Trung Lake'),
        (5034, N'Yên Retreat'),
        -- cinemas, indoor games and children play areas (9)
        (5322, N'CGV Vincom Đà Nẵng'),
        (2654, N'Trung Tâm Giải Trí Helio'),
        (4761, N'Locked Danang - Escape Room'),
        (3526, N'BK ARENA'),
        (4910, N'Khu Vui Chơi Thiếu Nhi Dế Mèn Hội An ( Demen World HOIAN Playground )'),
        (4912, N'Khu Vui Chơi Funny Land Hội An'),
        (5039, N'Khu vui chơi & Coffee Hippo Kids'),
        (5047, N'CocoMeo Phạm Hùng, Hòa Vang - Khu vui chơi trẻ em'),
        (2831, N'Khu vui chơi trẻ em Khuê Mỹ'),
        -- family clan temples and tombs (private) (27)
        (2668, N'Nhà thờ tộc ĐÒAN'),
        (2670, N'Nhà thờ ông bà Phó Cứ'),
        (2707, N'Nhà thờ Tộc Mai Đăng'),
        (2749, N'Nhà thờ tộc Hồ Văn'),
        (2933, N'Nhà Thờ Tộc Nguyễn Văn Hậu hiền Hải Châu'),
        (3265, N'Nhà thờ Tộc ĐẶNG NGỌC Làng TÍCH PHÚ'),
        (3299, N'Từ đường tộc Tán Tỉnh'),
        (3659, N'Nhà thờ Lê Tộc - Tân Thái'),
        (3674, N'Nhà thờ tộc Nguyễn'),
        (3707, N'Nhà thờ tộc NGUYỄN BÁ'),
        (3755, N'Tộc Nguyễn - Tiền Hiền'),
        (3779, N'Nhà thờ tộc Huỳnh Kim'),
        (3895, N'Khu Lăng Mộ Gia Tộc Họ Phùng'),
        (4026, N'Nhà thờ tộc Trần Sơn Thủy'),
        (4081, N'Nhà thờ Gia tộc Nguyễn Văn - Hòa Quý'),
        (4201, N'Lăng mộ Bà Tiền hiền nhánh họ ĐẶNG (Cẩm Toại Tây - Hương Lam)'),
        (4214, N'Nhà thờ tộc Nguyễn Văn'),
        (4228, N'Bia mộ Long Thủ'),
        (4239, N'DI TÍCH LỊCH SỬ CẤP THÀNH PHỐ (ĐÀ NẴNG): MỘ THỦY TỔ TỘC HUỲNH ĐỨC (THỊ AN)'),
        (4241, N'Nhà thờ tộc Đỗ thôn Nam Thành, xã Hòa Phong, huyện Hòa Vang, tp Đà Nẵng'),
        (4252, N'Nhà thờ Phan tộc Thanh Vinh'),
        (4398, N'Nhà thờ Tộc Đặng'),
        (4491, N'Nhà Thờ Tộc Phạm Xuân Thiều'),
        (4531, N'Nhà thờ Tộc Huỳnh Đăng'),
        (4607, N'Lăng mộ Thủy tổ dòng họ Nguyễn Hữu (Lạc Thành)'),
        (4652, N'Nhà thờ Phái Tư Tộc Mai Văn'),
        (4791, N'Nhà thờ Tộc Mai Văn'),
        -- not visitor places (private homes and gardens, prayer rooms, administrative and military sites) (11)
        (3693, N'Nhà Mẹ Việt Nam anh hùng Dương Thị Bối, phường Thạc Gián'),
        (3041, N'Nhà truyền thống phường Hòa Hải'),
        (3978, N'Mosque / musholla / Muslim prayer room'),
        (4309, N'Bana Hill Muslim prayer room'),
        (4227, N'Danang vision Korean church'),
        (3613, N'Hội Quán Hoa Lan Tao Ngộ'),
        (3117, N'Vườn Mai Nguyễn Văn Phương'),
        (3072, N'Mai Vang (Yellow Blossom) Bonsai Garden'),
        (4348, N'TAMNGUYEN''s garden'),
        (4004, N'Radar Sơn Trà 1'),
        (4052, N'Khu vực thả cá phóng sanh'),
        -- bars and clubs (5)
        (5530, N'Sky36'),
        (5570, N'Horizon Restaurant & Bar'),
        (5572, N'East West Brewing'),
        (5573, N'The Deck Hội An'),
        (5574, N'New Phương Đông Club');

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
        PRINT CONCAT(N'Affected by the places set Inactive: Active itineraries 0, favourites 0, reviews 0, Active routes 0, tour stops 0, commercial links 0 (checked above). Items left in Draft, Cancelled or ended itineraries: ', @OtherItems, N' (they stay and show the stop as unavailable).');
        SELECT poi_id, name AS set_inactive, other_itinerary_items AS draft_or_cancelled_items FROM #ToChange ORDER BY poi_id;
        -- PRINT cuts a message at 4000 characters, so the undo is printed in batches of 40 places, each a complete statement.
        DECLARE @UndoRows NVARCHAR(MAX);
        DECLARE @Batch INT = 0;
        DECLARE @BatchSize INT = 40;
        WHILE @Batch * @BatchSize < @Changed
        BEGIN
            SET @UndoRows =
                (SELECT STRING_AGG(CAST(CONCAT(N'(', x.poi_id, N', ''', CONVERT(NVARCHAR(33), x.updated_at, 126), N''')') AS NVARCHAR(MAX)), N',')
                 FROM (SELECT poi_id, updated_at, ROW_NUMBER() OVER (ORDER BY poi_id) AS rn FROM #ToChange) AS x
                 WHERE x.rn > @Batch * @BatchSize AND x.rn <= (@Batch + 1) * @BatchSize);
            PRINT CONCAT(N'Undo: UPDATE p SET p.status = N''Active'', p.updated_at = v.updated_at FROM catalog.POIs AS p INNER JOIN (VALUES ',
                         @UndoRows, N') AS v(poi_id, updated_at) ON v.poi_id = p.poi_id WHERE p.status = N''Inactive'';');
            SET @Batch += 1;
        END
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
