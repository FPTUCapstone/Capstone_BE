/*
   UC-10 phase 2 (C1): sets status = 'Inactive' on 132 places, as reviewed and decided by the project owner on
   2026-12-15 (C1_junk_groupA_review.csv). Two kinds of place were selectable by the planner and are taken out:
     - places that are not real places to visit: road signs, roundabouts and rail crossings, generic names, duplicates
       with a non-Latin name, rooms or bodies inside a church or congregation;
     - ordinary businesses the owner does not want the planner to schedule: malls, supermarkets, electronics and book
       shops, tailors, small spas, cinemas, bars and game rooms, souvenir and specialty shops, stone-carving shops.
   Sông Hàn (2956) and the 8 places the owner marked N in the review stay Active.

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
        (2640, N'Bùng binh ngã tư Nguyễn Tri Phương'),
        (2734, N'Chắn đường sắt Nguyễn Sinh Sắc'),
        (3254, N'Bùng Binh Hòa Xuân'),
        (3440, N'CẤM ĐẬU ĐỖ XE'),
        (3558, N'Ngã sáu Hoàng Diệu'),
        (3572, N'Chắn tàu Lê Độ'),
        (4270, N'Cầu vượt Ngô Sĩ Liên'),
        (4618, N'Chắn đường sắt Nguyễn Khuyến'),
        (2663, N'Đá Mỹ Nghệ Non Nước'),
        (2726, N'CƠ SỞ ĐIÊU KHẮC ĐÁ MỸ NGHỆ VĨ HƯƠNG ĐÀ NẴNG'),
        (2836, N'Cơ Sở Điêu Khắc Đá Mỹ Nghệ HUY HÙNG'),
        (3384, N'Đá mỹ nghệ Non Nước Chí Thức'),
        (3511, N'ĐIÊU KHẮC ĐÁ NON NƯỚC HOÀNG QUÂN'),
        (3751, N'Cơ Sở Điêu Khắc Đá Mỹ Nghệ Vinh Hiền'),
        (3792, N'Cơ Sở Điêu Khắc Đá Dũng Tuyết'),
        (4012, N'Cơ sở điêu khắc đá đà nẵng'),
        (4238, N'Đá Mỹ Nghệ Non Nước Đà Nẵng Phan Sơn'),
        (4377, N'Điêu Khắc Đá Nguyễn Hùng 2'),
        (2681, N'Tổng Đại Lý Vé Máy Bay Thiên Lý'),
        (3252, N'Phun Xăm Thẩm Mỹ Thanh Khê - KENGMIN'),
        (3458, N'Điền Trang herbal'),
        (3505, N'Điện Máy Hà Dũng'),
        (3763, N'Quán nhậu hải sản tươi sống HuySang'),
        (3851, N'Hội Quán Honda 67'),
        (3982, N'Trạm Hoa Tươi Tuấn Lê'),
        (4178, N'Trầm Hương Mụ Ngọc'),
        (4182, N'Hiệu Buly Toa Dung'),
        (4383, N'GOOD LUCK GROUP'),
        (4593, N'Cua Cùi chỏ'),
        (3244, N'Hội thánh Tin lành An Trung'),
        (3363, N'Da Nang International Fellowship'),
        (3468, N'Hội Thánh Tin Lành Hòa Khánh'),
        (3545, N'Học Viện Phật Giáo Việt Nam'),
        (4114, N'Cộng Đoàn Đa Minh Đà Nẵng'),
        (4167, N'Hội Thánh Tin Lành Non Nước'),
        (4169, N'Trung tâm Mục vụ Giáo phận Đà Nẵng'),
        (5071, N'Rạp Chiếu phim Lê Độ'),
        (5072, N'RIO Hòa Khánh Đà Nẵng'),
        (5321, N'Metiz Cinema'),
        (5342, N'Blue Arena Ps5-Nintendo-Cinema'),
        (5527, N'STARLIGHT ĐÀ NẴNG'),
        (5542, N'LOTTE Cinema Đà Nẵng'),
        (5548, N'Galaxy Đà Nẵng'),
        (5571, N'OQ Club'),
        (5575, N'Hair of the dog bar Hoi An'),
        (5576, N'Market Bar Hội An'),
        (5579, N'Paradise Bowling & Game'),
        (5583, N'Timezone AEON Mall Thanh Khê'),
        (5075, N'Nhà Sách Đà Nẵng'),
        (5076, N'Vincom Plaza Ngô Quyền Đà Nẵng'),
        (5077, N'MM Mega Market Đà Nẵng'),
        (5078, N'Co.opmart Đà Nẵng'),
        (5079, N'Siêu thị Danavi Mart'),
        (5080, N'siêu thị mẹ & bé BABY HOUSE'),
        (5081, N'Siêu Thị WinMart Đà Nẵng'),
        (5082, N'Siêu Thị Điện Máy Nội Thất Chợ Lớn'),
        (5083, N'Siêu thị Điện máy Viettronimex Đà Nẵng'),
        (5084, N'Trung Tâm Mua Sắm Điện Máy Nguyễn Kim Đà Nẵng'),
        (5338, N'Trung tâm thương mại Hoà Thọ'),
        (5345, N'Nhà Sách Minh Khoa'),
        (5346, N'Nhà sách Đồng Nguyên'),
        (5349, N'Nhà sách Hồng Đức'),
        (5350, N'Nhà sách Cẩm Lệ'),
        (5353, N'Nhà sách Quân Trí'),
        (5354, N'Nhà sách Đà Nẵng 3'),
        (5481, N'Siêu thị Co.opmart Tam Kỳ'),
        (5482, N'Nhà Sách FAHASA Đà Nẵng'),
        (5483, N'mini go! Tam Kỳ'),
        (5533, N'GO! DA NANG'),
        (5534, N'Diamond Time Complex'),
        (5536, N'Lotte Mart Đà Nẵng'),
        (5538, N'Indochina Mall'),
        (5596, N'The Vy - Custom Tailor, Suits, Shirts and Dresses'),
        (5597, N'MinhQuy Bespoke Tailoring – Custom Suits in Da Nang'),
        (5599, N'Kimmy Tailor'),
        (5600, N'Lana Tailor'),
        (5601, N'B''Lan Silk Hiệu vải Phước Hưng'),
        (5602, N'A Dong Silk Tailor in Hoi An'),
        (5603, N'HoiAn Outfit - Thuê Áo Dài, Váy, Yếm, Phụ Kiện Chụp Ảnh Hội An'),
        (5604, N'Tiệm Cô Thắm - địa chỉ cho thuê váy đà nẵng'),
        (5605, N'Áo dài Hội An'),
        (5608, N'Friendly shoe shop'),
        (5611, N'Tiệm may & cho thuê áo dài Vy Vy'),
        (5664, N'ĐẶC SẢN THIÊN PHÚ , SIÊU THỊ THIÊN PHÚ'),
        (5665, N'Trà Thái Nguyên - Tân Cương Xanh Miền Trung'),
        (5667, N'ALLUVIA CHOCOLATE ĐÀ NẴNG'),
        (5668, N'Chả Bò Bà Lộc Đà Nẵng® – Đặc Sản Đà Nẵng'),
        (5669, N'Alluvia Chocolate House Hội An'),
        (5670, N'Bánh khô mè Bà Liễu Hoàng Quân Shop'),
        (5671, N'Cửa hàng Đặc Sản Đà Nẵng Làm Quà'),
        (5672, N'Nước mắm Nam Ô - Hương Làng Cổ'),
        (5673, N'Đặc sản Quà Miền Trung'),
        (5674, N'TTCENTER - Trung Tâm Quà Tặng Trang Sức Ngọc Trai Trầm Hương Cao Cấp'),
        (5675, N'Trầm Hương Đà Nẵng'),
        (5676, N'Hoa Lan Souvenir and Coffee Shop'),
        (5552, N'Herbal Spa'),
        (5553, N'LUVINA SPA HỘI AN'),
        (5554, N'Chua Spa'),
        (5555, N'Queen Spa'),
        (5556, N'Charm Spa - Massage Da Nang'),
        (5557, N'Maison Spa'),
        (5559, N'ALTAI Wellness & Spa'),
        (5560, N'Ylang Ylang Spa - Hội An'),
        (5561, N'CITRUS HEALTH SPA HOI AN'),
        (5562, N'La Spa Hoi An'),
        (5563, N'White Rose Spa'),
        (5564, N'Pandanus Spa Hoi An'),
        (5565, N'Healing Hands Spa'),
        (5566, N'Lala Spa Massage Trị Liệu - Gội Đầu Dưỡng Sinh'),
        (5567, N'Massage Vật lý trị liệu Thảo Mộc'),
        (5568, N'Spa & Massage Trị Liệu Tâm An - Best Spa & Massage Da Nang'),
        (5569, N'Dưỡng Sinh Home Spa & Massage Clinic Dr Quyên – Trị liệu cổ vai gáy Đà Nẵng'),
        (2642, N'다낭 오행산'),
        (2857, N'五行山教堂'),
        (2934, N'القرية الفرنسية'),
        (3190, N'Руки'),
        (3204, N'Смотровая площадка'),
        (5558, N'다낭 고요스파(GOYOSPA)'),
        (5666, N'Vigift Đà Nẵng – Quà Đặc Sản | Souvenir & Speciality | 기념품 & 특산품'),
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
