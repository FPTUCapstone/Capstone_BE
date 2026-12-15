/*
   UC-10 phase 2 (B3): removes the "Nổi bật" tag from places the project owner reviewed on 2026-12-15 and decided
   are not notable (review file B3_notable_review.csv, column keep_notable = N). 141 places:
   73 planner-selectable ones (supermarkets, malls, tailors, small spas, souvenir shops, small workshops, game
   rooms), 6 transport places, 12 sports places and 50 ordinary or chain cafes and restaurants.
   The aim is the AC-B3.1 limit: places tagged "Nổi bật" must stay under 10% of the places the planner can pick.
   Run this seed BEFORE 20261215_seed_poi_notable_additions.sql and before NotableWeight is switched on.

   Only the tag link (catalog.POITagMap) is deleted; the place and the tag are untouched. A place is matched by
   poi_id AND name (accent-insensitive), so running it against a database whose ids differ changes nothing and
   reports the mismatches. Idempotent: a second run finds no tag left to remove.

   @DryRun = 1 (default) prints what would change and rolls back. Set it to 0 to apply.
   Undo: the script prints the removed ids and a ready INSERT statement that puts the tag back.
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
        (5047, N'CocoMeo Phạm Hùng, Hòa Vang - Khu vui chơi trẻ em'),
        (5039, N'Khu vui chơi & Coffee Hippo Kids'),
        (4912, N'Khu Vui Chơi Funny Land Hội An'),
        (4910, N'Khu Vui Chơi Thiếu Nhi Dế Mèn Hội An ( Demen World HOIAN Playground )'),
        (5548, N'Galaxy Đà Nẵng'),
        (5575, N'Hair of the dog bar Hoi An'),
        (5542, N'LOTTE Cinema Đà Nẵng'),
        (5576, N'Market Bar Hội An'),
        (5571, N'OQ Club'),
        (5579, N'Paradise Bowling & Game'),
        (5527, N'STARLIGHT ĐÀ NẴNG'),
        (5583, N'Timezone AEON Mall Thanh Khê'),
        (5602, N'A Dong Silk Tailor in Hoi An'),
        (5667, N'ALLUVIA CHOCOLATE ĐÀ NẴNG'),
        (5669, N'Alluvia Chocolate House Hội An'),
        (5605, N'Áo dài Hội An'),
        (5670, N'Bánh khô mè Bà Liễu Hoàng Quân Shop'),
        (5601, N'B''Lan Silk Hiệu vải Phước Hưng'),
        (5668, N'Chả Bò Bà Lộc Đà Nẵng® – Đặc Sản Đà Nẵng'),
        (5671, N'Cửa hàng Đặc Sản Đà Nẵng Làm Quà'),
        (5673, N'Đặc sản Quà Miền Trung'),
        (5664, N'ĐẶC SẢN THIÊN PHÚ , SIÊU THỊ THIÊN PHÚ'),
        (5534, N'Diamond Time Complex'),
        (5608, N'Friendly shoe shop'),
        (5533, N'GO! DA NANG'),
        (5676, N'Hoa Lan Souvenir and Coffee Shop'),
        (5603, N'HoiAn Outfit - Thuê Áo Dài, Váy, Yếm, Phụ Kiện Chụp Ảnh Hội An'),
        (5538, N'Indochina Mall'),
        (5599, N'Kimmy Tailor'),
        (5600, N'Lana Tailor'),
        (5536, N'Lotte Mart Đà Nẵng'),
        (5597, N'MinhQuy Bespoke Tailoring – Custom Suits in Da Nang'),
        (5483, N'mini go! Tam Kỳ'),
        (5482, N'Nhà Sách FAHASA Đà Nẵng'),
        (5672, N'Nước mắm Nam Ô - Hương Làng Cổ'),
        (5481, N'Siêu thị Co.opmart Tam Kỳ'),
        (5596, N'The Vy - Custom Tailor, Suits, Shirts and Dresses'),
        (5604, N'Tiệm Cô Thắm - địa chỉ cho thuê váy đà nẵng'),
        (5611, N'Tiệm may & cho thuê áo dài Vy Vy'),
        (5665, N'Trà Thái Nguyên - Tân Cương Xanh Miền Trung'),
        (5675, N'Trầm Hương Đà Nẵng'),
        (5674, N'TTCENTER - Trung Tâm Quà Tặng Trang Sức Ngọc Trai Trầm Hương Cao Cấp'),
        (5666, N'Vigift Đà Nẵng – Quà Đặc Sản , Souvenir & Speciality , 기념품 & 특산품'),
        (5559, N'ALTAI Wellness & Spa'),
        (5556, N'Charm Spa - Massage Da Nang'),
        (5554, N'Chua Spa'),
        (5561, N'CITRUS HEALTH SPA HOI AN'),
        (5569, N'Dưỡng Sinh Home Spa & Massage Clinic Dr Quyên – Trị liệu cổ vai gáy Đà Nẵng'),
        (5565, N'Healing Hands Spa'),
        (5552, N'Herbal Spa'),
        (5562, N'La Spa Hoi An'),
        (5566, N'Lala Spa Massage Trị Liệu - Gội Đầu Dưỡng Sinh'),
        (5553, N'LUVINA SPA HỘI AN'),
        (5557, N'Maison Spa'),
        (5567, N'Massage Vật lý trị liệu Thảo Mộc'),
        (5564, N'Pandanus Spa Hoi An'),
        (5555, N'Queen Spa'),
        (5568, N'Spa & Massage Trị Liệu Tâm An - Best Spa & Massage Da Nang'),
        (5563, N'White Rose Spa'),
        (5560, N'Ylang Ylang Spa - Hội An'),
        (5558, N'다낭 고요스파(GOYOSPA)'),
        (5598, N'Create Danang Art Space'),
        (5594, N'GOM coffee & workshop'),
        (5584, N'hoi an gioan cooking class'),
        (5588, N'Hoi An Silver Handmade - Work Shop Hội An'),
        (5586, N'Lantern Making Class Hưng An Workshop'),
        (5591, N'Lantern Making Class With Lynn'),
        (5593, N'Lep Pottery'),
        (5587, N'Mai Home Hoi An (Cooking class & Restaurant)'),
        (5590, N'Meadows Handmade Leather Workshop'),
        (5595, N'Nến Thơm Handmade - YAM CANDLE'),
        (5592, N'Tadaa - Workshop & Studio'),
        (5589, N'THIÊN KIM Silver Handmade - Workshop Hội An'),
        (5450, N'25s Cafe & Brunch'),
        (5708, N'43 TOWN - Culinary Delights in One Place'),
        (5549, N'92 station restaurant & cafe'),
        (5657, N'ALT Plant-Based Vegan Café & Cooking Class by Chickpea Eatery'),
        (5653, N'Babas Kitchen Indian Restaurant'),
        (5479, N'Bánh Tráng Kẹp Dì Hoa'),
        (5473, N'Bò Thư Giãn'),
        (5547, N'Bún Chả Cá Bà Lữ'),
        (5467, N'Bún Chả cá Ông Tạ'),
        (5480, N'Bún Đậu Gia Di - Bánh Tráng Thịt Heo CN 2 Tháng 9'),
        (5466, N'BÚN MẮM HỒNG HEO QUAY _ TRẦN KẾ XƯƠNG ĐÀ NẴNG'),
        (5551, N'Bún Mắm Vân'),
        (5659, N'byC. café and brunch'),
        (5454, N'Cao lầu Không Gian Xanh'),
        (5463, N'Cardi Pizzeria Bạch Đằng: Premium Steak & Pizza'),
        (5655, N'Chickpea Eatery'),
        (5459, N'Coffee Xóm Chiêu'),
        (5456, N'Cơm Gà bà Nga Hội an'),
        (5455, N'Cơm Gà Má Hải - Hội An Quán'),
        (5475, N'Cơm Ngon Đà Nẵng - Bếp Huế'),
        (5468, N'Cộng Cà Phê'),
        (5478, N'Đặc sản Trần'),
        (5471, N'Dosa Express 75 - Pure Veg South Indian Restaurant in Da Nang'),
        (5658, N'Êm - Comfort Food'),
        (5650, N'Family Indian Halal Restaurant'),
        (5654, N'Ganesh Indian Restaurant'),
        (5662, N'Ibasho Coffee'),
        (5462, N'Incheon Coffee Đà Nẵng'),
        (5652, N'Istanbul Anatolian Kebab House'),
        (5458, N'Jam Space Café'),
        (5660, N'KURUMI'),
        (5470, N'Mì Quảng Bà Ngân'),
        (5447, N'Moments Hoi An'),
        (5663, N'Namto House'),
        (5461, N'Namto House Coffee'),
        (5476, N'Ốc Hút 277'),
        (5656, N'Pause and Enjoy Restaurant'),
        (5453, N'Phin Coffee Restaurant'),
        (5469, N'Quán Mậu since 1962 - bánh tráng cuốn thịt heo'),
        (5644, N'Rasoi Indian pure vegetarian restaurant'),
        (5546, N'Reaching Out Teahouse'),
        (5661, N'Reply 1988 Cafe'),
        (5448, N'Shore Club An Bang Beach'),
        (5452, N'Soul Kitchen'),
        (5477, N'SPICY BOX VINCOM ĐÀ NẴNG'),
        (5464, N'The Chill Bean Espresso Bar & Brunch'),
        (5451, N'The DeckHouse An Bang Beach'),
        (5642, N'Voi''s Kitchen 2'),
        (5460, N'WONDERLUST - Coffee & Souvenir'),
        (5465, N'XLIII Specialty Coffee'),
        (5091, N'Bến Xe Khách Đà Nẵng'),
        (5088, N'Cảng hàng không quốc tế Đà Nẵng'),
        (5090, N'Công ty cổ phần Cảng Đà Nẵng'),
        (5087, N'Nhà Ga Quốc Nội - Cảng HKQT Đà Nẵng'),
        (5092, N'Tam Ky'),
        (5089, N'Tra Kieu Train Station'),
        (5614, N'243 Pickleball Club & Coffee - Sân Pickleball Đà Nẵng'),
        (5613, N'AK Club Pickleball'),
        (5618, N'Danang Climbing Gym'),
        (5612, N'DaNang Surf School ( Surf Lesson/Surfboard Rental)'),
        (5620, N'Heart Studio by Chan - Yoga & Wellness Danang'),
        (5617, N'Rooftop Yoga & Pilates Danang by Keina Wellness'),
        (5704, N'Sân vận động Hòa Xuân'),
        (5707, N'Sân vận động Hội An'),
        (5706, N'Sân Vận Động Quân Khu 5'),
        (5705, N'Sân vận động Tam Kỳ'),
        (5616, N'Trường Sơn Pickleball'),
        (5610, N'Vietnamsraisder SURF SCHOOL SURF RENTAL');

    DECLARE @TagId INT = (SELECT tag_id FROM catalog.Tags WHERE name = N'Nổi bật');
    DECLARE @Requested INT = (SELECT COUNT(*) FROM #Targets);
    DECLARE @Matched INT =
        (SELECT COUNT(*) FROM #Targets AS t
         INNER JOIN catalog.POIs AS p ON p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name);
    DECLARE @Mismatch NVARCHAR(MAX) =
        (SELECT STRING_AGG(CAST(t.poi_id AS NVARCHAR(MAX)), N', ')
         FROM #Targets AS t
         WHERE NOT EXISTS (SELECT 1 FROM catalog.POIs AS p
                           WHERE p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name));

    -- The links that will be removed (also the undo list).
    SELECT p.poi_id, p.name
    INTO #Removed
    FROM #Targets AS t
    INNER JOIN catalog.POIs AS p ON p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name
    INNER JOIN catalog.POITagMap AS m ON m.poi_id = p.poi_id AND m.tag_id = @TagId;

    DELETE m
    FROM catalog.POITagMap AS m
    INNER JOIN #Removed AS r ON r.poi_id = m.poi_id
    WHERE m.tag_id = @TagId;
    DECLARE @RemovedRows INT = @@ROWCOUNT;

    PRINT CONCAT(N'Requested: ', @Requested, N'; matched by id and name: ', @Matched, N'; tag removed from: ', @RemovedRows,
                 N'; already without the tag: ', @Matched - @RemovedRows);
    IF @TagId IS NULL PRINT N'Tag "Nổi bật" does not exist in this database: nothing to remove.';
    IF @Mismatch IS NOT NULL PRINT CONCAT(N'Skipped (id missing or name differs): ', @Mismatch);
    IF @RemovedRows > 0
    BEGIN
        SELECT poi_id, name AS removed_from FROM #Removed ORDER BY poi_id;
        DECLARE @UndoIds NVARCHAR(MAX) = (SELECT STRING_AGG(CAST(CONCAT(N'(', poi_id, N')') AS NVARCHAR(MAX)), N',') FROM #Removed);
        PRINT CONCAT(N'Undo: INSERT INTO catalog.POITagMap (poi_id, tag_id) SELECT poi_id, ', @TagId, N' FROM (VALUES ', @UndoIds, N') AS v(poi_id);');
    END

    DROP TABLE #Removed;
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
