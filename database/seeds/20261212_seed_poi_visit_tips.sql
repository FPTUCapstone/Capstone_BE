/*
   POI visit tips: fills catalog.POIs.visit_tips of all 41 curated Da Nang / Hoi An POIs (attractions and restaurants) with short,
   practical advice (when to go, what to bring, how to get around). Needs
   migrations/20261212_add_poi_visit_tips.sql; without it the script prints a message and changes nothing.

   Fill-only, never overwrite: a POI is updated only while visit_tips is NULL or blank, so an admin edit
   always wins. A POI is matched by name (accent-insensitive column collation) and skipped when the name
   is missing or ambiguous, exactly like 20261212_seed_poi_detail_enrichment.sql.

   Content: written for TripMate in Vietnamese as general advice. No ticket prices or opening times are
   stated here (those change and live in estimated_visit_cost / catalog.POIOpeningHours). No Tripadvisor,
   Google Maps/Places or Wikipedia text is copied. Restaurant tips are about ordering and getting there,
   not about the food quality, and do not repeat the description.

   @DryRun = 1 (default) prints what would change and rolls back. Set it to 0 to apply.
   Idempotent: a second run finds nothing left to fill.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @DryRun BIT = 1;

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE #Tips
    (
        -- Same collation as catalog.POIs.name (20261015_poi_name_accent_insensitive.sql).
        name NVARCHAR(200) COLLATE Latin1_General_100_CI_AI NOT NULL PRIMARY KEY,
        visit_tips NVARCHAR(1000) NOT NULL,
        poi_id BIGINT NULL
    );

    INSERT #Tips (name, visit_tips) VALUES
        (N'Cầu Rồng (Dragon Bridge)',
            N'Tối cuối tuần đường quanh cầu thường kẹt xe trước giờ phun lửa: nên gửi xe xa một chút rồi đi bộ, giữ đồ cá nhân cẩn thận khi đông người.' + NCHAR(10)
            + N'Ngoài hai bờ sông Hàn, có thể ngắm cầu lên đèn từ du thuyền trên sông.'),
        (N'Cầu Sông Hàn (Han River Bridge)',
            N'Đẹp nhất khi cầu lên đèn buổi tối. Có thể đi bộ dọc đường Bạch Đằng để ngắm cả Cầu Sông Hàn, Cầu Rồng và Cầu Tình Yêu trong một buổi.'),
        (N'Cầu Tình Yêu & Tượng Cá Chép Hóa Rồng',
            N'Nên đến buổi tối khi cầu lên đèn. Điểm này gần Cầu Rồng, có thể kết hợp xem cầu phun lửa tối cuối tuần.'),
        (N'Công viên APEC',
            N'Công viên ngoài trời bên bờ sông Hàn, đẹp nhất lúc chiều muộn và buổi tối khi lên đèn. Ban trưa ít bóng mát, nên tránh giờ nắng gắt.'),
        (N'Bãi biển Mỹ Khê',
            N'Chỉ tắm biển trong khu vực có cứu hộ và chú ý cờ báo. Không xuống biển khi sóng lớn, nhất là mùa mưa bão (khoảng tháng 9 đến tháng 12).' + NCHAR(10)
            + N'Sáng sớm và chiều muộn là lúc dễ chịu nhất; mang kem chống nắng nếu đi giữa trưa.'),
        (N'Bãi tắm Liên Chiểu',
            N'Bãi biển còn hoang sơ, ít dịch vụ. Mang theo nước uống và chú ý an toàn vì có thể không có cứu hộ thường trực.'),
        (N'Marble Mountains - Thuy Son Peak',
            N'Mang giày đế bám vì bậc đá dốc và trơn khi trời mưa. Có thang máy lên một đoạn ở núi Thủy Sơn nếu không muốn leo bộ.' + NCHAR(10)
            + N'Nên đi buổi sáng để tránh nắng và dành 2–3 giờ để đi hết các hang, chùa.'),
        (N'Am Phu Cave',
            N'Lối đi trong động tối, ẩm và có đoạn dốc. Mang giày bám, cẩn thận khi đi cùng trẻ nhỏ hoặc người lớn tuổi.'),
        (N'Sun World Ba Na Hills',
            N'Trên đỉnh mát và lạnh hơn trung tâm thành phố khá nhiều, nên mang áo khoác mỏng. Ngày sương mù có thể hạn chế tầm nhìn.' + NCHAR(10)
            + N'Đi sớm để tránh xếp hàng cáp treo và dành gần trọn ngày cho khu du lịch.'),
        (N'Chùa Linh Ứng Bãi Bụt (Sơn Trà)',
            N'Mặc trang phục kín đáo khi vào chùa. Đường lên bán đảo Sơn Trà nhiều dốc và khúc cua, nên đi chậm và tránh lúc mưa lớn.' + NCHAR(10)
            + N'Sơn Trà là nơi sinh sống của voọc chà vá chân nâu; không cho động vật hoang dã ăn.'),
        (N'Sơn Trà Tịnh Viên',
            N'Mặc trang phục kín đáo và giữ yên lặng trong khuôn viên chùa. Đường lên Sơn Trà nhiều dốc, nên đi khi trời khô ráo.'),
        (N'Đỉnh Bàn Cờ',
            N'Đường lên đỉnh rất dốc và nhiều khúc cua gấp, chỉ nên đi khi xe tốt, tay lái vững và trời khô ráo. Trên đỉnh gió mạnh, ít dịch vụ; mang theo nước uống.'),
        (N'Thánh địa Mỹ Sơn',
            N'Khu di tích nằm ngoài trời, ít bóng râm: nên đi sáng sớm, mang nón, nước và kem chống nắng. Đi giày thoải mái vì phải đi bộ khá nhiều giữa các cụm tháp.' + NCHAR(10)
            + N'Nên ghé Bảo tàng Điêu khắc Chăm ở Đà Nẵng trước để hiểu thêm về nghệ thuật Chăm Pa.'),
        (N'VinWonders Nam Hội An',
            N'Nên dành gần trọn ngày. Mang đồ bơi và đồ thay nếu muốn vào khu công viên nước.'),
        (N'Than Tai Hot Spring Park',
            N'Mang đồ bơi, khăn và đồ thay để dùng khu tắm khoáng. Nên dành nửa ngày đến cả ngày.'),
        (N'Chợ Hàn',
            N'Hỏi giá trước khi mua và có thể trả giá. Tầng trệt bán đặc sản, đồ khô; tầng trên bán vải và nhận may đo.'),
        (N'Chợ Cồn',
            N'Khu ăn vặt trong chợ là điểm hút khách nhất. Hỏi giá trước khi gọi món và giữ đồ cá nhân cẩn thận khi chợ đông.'),
        (N'Chợ Đêm An Thượng',
            N'Chợ hoạt động chủ yếu buổi tối. Hỏi giá trước khi gọi món hoặc mua hàng.'),
        (N'Làng đá mỹ nghệ Non Nước',
            N'Hỏi giá và kiểm tra kỹ sản phẩm trước khi mua. Với tượng đá lớn, có thể nhờ cửa hàng đóng gói và gửi vận chuyển.'),
        (N'Làng mộc Kim Bồng',
            N'Dễ kết hợp với chuyến tham quan Hội An. Đạp xe quanh làng là cách hay để xem các xưởng mộc và đóng ghe.'),
        (N'Da Nang Museum of Cham Sculpture',
            N'Tắt đèn flash khi chụp và không chạm vào hiện vật sa thạch. Thuê thuyết minh viên hoặc dùng thuyết minh tự động nếu có để hiểu biểu tượng của từng vị thần.'),
        (N'Da Nang Museum',
            N'Dành khoảng một đến hai giờ. Nhiều bảng chú thích chủ yếu bằng tiếng Việt; khách nước ngoài có thể dùng ứng dụng dịch qua camera.'),
        (N'Da Nang Fine Arts Museum',
            N'Bảo tàng có nhiều tầng và đi lại chủ yếu bằng cầu thang; người lớn tuổi nên tính trước. Không chạm vào tác phẩm và hỏi nhân viên trước khi chụp ảnh.'),
        (N'Military Zone 5 Museum',
            N'Khu trưng bày khí tài ngoài trời ít bóng mát: mang mũ, nước uống và tránh giữa trưa. Không leo trèo lên khí tài nếu không có chỉ dẫn cho phép.'),
        (N'Bảo tàng Hồ Chí Minh',
            N'Ăn mặc lịch sự khi vào khu trưng bày. Bảo tàng Quân khu 5 ở ngay bên cạnh, có thể tham quan cả hai trong một buổi sáng.'),
        (N'Dong Dinh Museum',
            N'Đường Hoàng Sa lên bán đảo Sơn Trà dốc và nhiều khúc cua: chạy chậm, xe có tay lái vững. Ven đường có khỉ hoang dã, không cho khỉ ăn và giữ kỹ đồ đạc.'),
        (N'Bảo tàng 3D Art In Paradise',
            N'Thường phải bỏ giày trước khi vào, nên mang tất. Đi từ hai người trở lên để chụp cho nhau; chụp từ điểm đặt máy ảnh gợi ý cạnh mỗi bức tranh thì hiệu ứng 3D rõ nhất.'),
        (N'Hoa Phu Thanh Tourist Area',
            N'Mang quần áo khô để thay, túi chống nước cho điện thoại và giày dép bám tốt. Khu du lịch cách trung tâm khá xa, nên hẹn trước xe về; hỏi lịch các lượt vượt thác ngay khi đến.'),
        (N'Mikazuki 365 Water Park',
            N'Mang đồ bơi và khăn tắm. Trẻ em cần người lớn đi kèm ở khu trượt. Ngày thường thường vắng hơn cuối tuần.'),
        (N'Suoi Luong Ecotourism Area',
            N'Đá ven suối trơn, nên mang giày dép bám tốt. Không tắm ở chỗ nước sâu hoặc chảy xiết, và mang rác ra khỏi khu suối.'),
        (N'Bánh Xèo 76',
            N'Cuốn và chấm ngay khi bánh còn nóng để giữ độ giòn. Quán nhỏ, giờ cơm thường đông, nên đi lệch giờ cao điểm.'),
        (N'Bánh xèo Bà Dưỡng',
            N'Trong kiệt có vài quán bánh xèo khác; đi hết kiệt để tới đúng quán. Cuốn bánh với nem lụi và rau sống, chấm nước chấm gan heo khi bánh còn nóng.'),
        (N'Bún chả cá 109',
            N'Thêm chút mắm ruốc và ớt để ăn đúng vị Đà Nẵng. Giờ ăn sáng thường đông nhất.'),
        (N'Mì Quảng Bà Mua',
            N'Mì Quảng ít nước, trộn đều trước khi ăn; bẻ bánh tráng mè vào tô và thêm chanh, ớt tùy khẩu vị.'),
        (N'Mỳ Quảng Quê Xưa',
            N'Nếu lần đầu ăn mì Quảng, nên thử loại tôm thịt truyền thống. Trộn đều sợi mì với nước dùng sệt, ăn kèm bánh tráng mè và rau sống.'),
        (N'Cơm gà Bà Buội',
            N'Trộn đều cơm với gà, rau răm và nước mắm gừng trước khi ăn. Phố cổ Hội An hạn chế xe máy theo khung giờ, nên gửi xe bên ngoài và đi bộ vào.'),
        (N'Hải sản Bé Ni 2',
            N'Xem cân hải sản trước khi chế biến, chốt cách nấu cho từng món và kiểm tra lại hóa đơn trước khi thanh toán. Buổi tối đông khách, đi nhóm nên đến sớm.'),
        (N'Hải sản Năm Đảnh',
            N'Quán bình dân, bàn ghế nhựa và không có máy lạnh; buổi tối sẽ dễ chịu hơn. Ô tô khó vào kiệt, nên đi xe máy hoặc đi bộ đoạn cuối.'),
        (N'Hải sản Mộc Quán',
            N'Buổi tối và cuối tuần thường kín chỗ, nên gọi đặt bàn trước. Hỏi giá theo cân và kích cỡ hải sản trước khi chế biến.'),
        (N'Morning Glory Signature',
            N'Nhà hàng ở tầng 2; nếu đi cùng người lớn tuổi hoặc xe đẩy, nên hỏi trước về lối lên. Sau bữa tối có thể dạo phố cổ và ngắm đèn lồng bên sông Hoài.'),
        (N'Nhà hàng Madame Lân',
            N'Thực đơn rất dài; đi đông nên gọi nhiều món ăn chung để thử ẩm thực Quảng - Đà. Sau bữa ăn có thể dạo bộ dọc bờ sông Hàn tới cầu Rồng.');

    UPDATE tips
    SET poi_id = match.poi_id
    FROM #Tips AS tips
    INNER JOIN
    (
        SELECT seed.name, MIN(poi.poi_id) AS poi_id
        FROM #Tips AS seed
        INNER JOIN catalog.POIs AS poi ON poi.name = seed.name
        GROUP BY seed.name
        HAVING COUNT(*) = 1
    ) AS match ON match.name = tips.name;

    DECLARE @Requested INT = (SELECT COUNT(*) FROM #Tips);
    DECLARE @Matched INT = (SELECT COUNT(*) FROM #Tips WHERE poi_id IS NOT NULL);
    DECLARE @Skipped NVARCHAR(MAX) =
        (SELECT STRING_AGG(CAST(name AS NVARCHAR(MAX)), N'; ') FROM #Tips WHERE poi_id IS NULL);

    DECLARE @TipRows INT = 0;
    IF COL_LENGTH(N'catalog.POIs', N'visit_tips') IS NULL
        PRINT N'Visit tips skipped: apply migrations/20261212_add_poi_visit_tips.sql first.';
    ELSE
        -- Dynamic SQL so the script still compiles on a database without the column.
        EXEC sp_executesql N'
            UPDATE poi
            SET visit_tips = tips.visit_tips, updated_at = SYSUTCDATETIME()
            FROM catalog.POIs AS poi
            INNER JOIN #Tips AS tips ON tips.poi_id = poi.poi_id
            WHERE poi.visit_tips IS NULL OR LTRIM(RTRIM(poi.visit_tips)) = N'''';
            SET @rows = @@ROWCOUNT;',
            N'@rows INT OUTPUT',
            @rows = @TipRows OUTPUT;
    DROP TABLE #Tips;

    PRINT CONCAT(N'Matched POIs: ', @Matched, N' of ', @Requested);
    PRINT CONCAT(N'POIs with visit tips filled: ', @TipRows);
    IF @Skipped IS NOT NULL PRINT CONCAT(N'Skipped (missing or duplicate name): ', @Skipped);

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
