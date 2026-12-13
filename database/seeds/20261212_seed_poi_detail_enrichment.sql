/*
   POI detail enrichment: fills the empty description, photo gallery and tags of the curated
   Da Nang / Hoi An POIs from the 2026-09-14, 2026-10-15, 2026-10-16 and 2026-11-08 seeds, so the
   public POI detail page is no longer bare. Those seeds deliberately imported no text or photos.

   Fill-only, never overwrite:
   - description: written only when the POI has none (NULL or blank) or only a UAT placeholder text
     (contains the word "UAT"; the web already hides such text as "đang được cập nhật").
   - photos: inserted only when the POI has no photo row at all.
   - tags: mapped only when the POI has no tag at all, and only to tags that already exist
     (no tag is created, so Traveler interest matching is unchanged).
   - phone_number / website_url: each filled only while empty. Needs
     migrations/20261212_add_poi_contact.sql; without it this part is skipped with a message.
   A POI is matched by name (accent-insensitive column collation) and skipped when the name is
   missing or ambiguous, so admin-created POIs and edited rows are left alone.

   Sources:
   - Descriptions: written for TripMate in Vietnamese. No Tripadvisor, Google Maps/Places or
     Wikipedia text is copied. Restaurant texts only repeat facts already sourced in
     20261016_seed_danang_restaurants.sql (address, dish, Michelin Guide list).
   - Photos: Wikimedia Commons files under CC0 / public domain / CC BY / CC BY-SA, checked by hand
     to show the POI itself, looked up and verified (HTTP 200, image content type) on 2026-12-12. The caption
     carries the author and licence required by CC BY / BY-SA. Commons thumbnails are hotlinked;
     no image binary is stored. Am Phu Cave photos were added on 2026-12-13 after a second search.
     POIs without a matching free photo (most restaurants,
     Mikazuki, APEC Park, Non Nuoc, Ho Chi Minh Museum, 3D Art In Paradise, Hoa Phu Thanh,
     Suoi Luong, Lien Chieu) keep the category placeholder instead of an unrelated picture.
   - Contact details: OpenStreetMap tags (© OpenStreetMap contributors, ODbL) of the object with the
     same name at the POI, read through Overpass on 2026-12-12, plus madamelan.vn from the source
     already stored by 20261016_seed_danang_restaurants.sql. Every website answered HTTP 200 on
     2026-12-12; a link that failed (403/404) was left out. Phone numbers are as published in OSM.
     Added 2026-12-13 from the official website of the place itself: Cham Sculpture museum,
     Da Nang Museum, Than Tai, VinWonders Nam Hoi An (answers HTTP 200 to a browser; the 2026-12-12
     check got 403 from a bot user agent) and Suoi Luong (Hai Van Park).
   - No Tripadvisor content is stored; its rating and reviews stay live (TerraTripadvisorClient).

   @DryRun = 1 (default) prints what would change and rolls back. Set it to 0 to apply.
   Idempotent: a second run finds nothing left to fill.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @DryRun BIT = 1;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @Enrichment TABLE
    (
        -- Same collation as catalog.POIs.name (20261015_poi_name_accent_insensitive.sql).
        name NVARCHAR(200) COLLATE Latin1_General_100_CI_AI NOT NULL PRIMARY KEY,
        description NVARCHAR(2000) NOT NULL,
        tags NVARCHAR(200) NOT NULL
    );

    INSERT @Enrichment (name, description, tags) VALUES
        -- 20260914 planning POIs
        (N'Da Nang Museum of Cham Sculpture',
            N'Bảo tàng Điêu khắc Chăm nằm ở góc đường 2 Tháng 9 và Bạch Đằng, bên bờ sông Hàn, được người Pháp xây dựng từ năm 1915. Đây là nơi lưu giữ bộ sưu tập điêu khắc Chăm Pa lớn nhất Việt Nam, gồm tượng thần, phù điêu và bệ thờ bằng sa thạch từ thế kỷ VII đến XV, được đưa về từ các di tích như Mỹ Sơn, Trà Kiệu, Đồng Dương và Tháp Mẫm.' + NCHAR(10) + NCHAR(10)
            + N'Các phòng trưng bày được sắp xếp theo từng vùng di tích, rất phù hợp để tìm hiểu nghệ thuật và tín ngưỡng Chăm Pa trước khi tham quan Thánh địa Mỹ Sơn. Bảo tàng hoàn toàn trong nhà nên là lựa chọn tốt cho ngày mưa hoặc nắng gắt.',
            N'heritage,history,culture,architecture'),
        (N'Da Nang Museum',
            N'Bảo tàng Đà Nẵng ở số 42 Bạch Đằng giới thiệu lịch sử, văn hóa và thiên nhiên của thành phố qua các thời kỳ, từ thời tiền sử, Chăm Pa đến các cuộc kháng chiến và quá trình phát triển đô thị hiện đại. Bảo tàng có chuyên đề riêng về quần đảo Hoàng Sa cùng nhiều hiện vật, tư liệu và mô hình về đời sống cư dân ven biển miền Trung.' + NCHAR(10) + NCHAR(10)
            + N'Vị trí ngay trung tâm, gần cầu sông Hàn và chợ Hàn, nên dễ kết hợp với một buổi dạo bộ dọc bờ sông.',
            N'history,culture,heritage'),
        (N'Da Nang Fine Arts Museum',
            N'Bảo tàng Mỹ thuật Đà Nẵng tọa lạc tại 78 Lê Duẩn, trưng bày tranh, tượng của các họa sĩ, nhà điêu khắc Đà Nẵng và miền Trung, bên cạnh các bộ sưu tập mỹ thuật cổ, mỹ thuật dân gian và mỹ thuật của các dân tộc thiểu số.' + NCHAR(10) + NCHAR(10)
            + N'Không gian yên tĩnh, ít đông đúc, phù hợp với du khách yêu nghệ thuật muốn dành một đến hai giờ thong thả trong nhà giữa lịch trình tham quan thành phố.',
            N'culture,history'),
        (N'Military Zone 5 Museum',
            N'Bảo tàng Quân khu 5 trên đường Duy Tân lưu giữ tư liệu và hiện vật về các cuộc kháng chiến tại các tỉnh Nam Trung Bộ và Tây Nguyên. Khu trưng bày ngoài trời có nhiều xe tăng, pháo, máy bay và khí tài thu được trong chiến tranh, rất thu hút khách quan tâm đến lịch sử quân sự.' + NCHAR(10) + NCHAR(10)
            + N'Bảo tàng nằm cạnh Bảo tàng Hồ Chí Minh (chi nhánh Quân khu 5), có thể kết hợp tham quan cả hai trong một buổi.',
            N'history,heritage'),
        (N'Marble Mountains - Thuy Son Peak',
            N'Thủy Sơn là ngọn lớn và nổi tiếng nhất trong năm ngọn núi đá vôi của danh thắng Ngũ Hành Sơn (Kim, Mộc, Thủy, Hỏa, Thổ). Trên núi có các chùa cổ như Tam Thai, Linh Ứng, nhiều hang động như động Huyền Không, động Tàng Chơn và các điểm ngắm cảnh nhìn ra biển và thành phố như Vọng Giang Đài, Vọng Hải Đài.' + NCHAR(10) + NCHAR(10)
            + N'Lối lên núi có bậc đá khá dốc; khu vực cũng có thang máy cho người muốn tiết kiệm sức. Nên đi giày đế bám, mang nước và tránh khung giờ nắng gắt giữa trưa.',
            N'nature,heritage,culture,photography'),
        (N'Am Phu Cave',
            N'Động Âm Phủ nằm dưới chân núi Thủy Sơn trong quần thể Ngũ Hành Sơn. Hang động được bài trí theo quan niệm dân gian và Phật giáo về cõi âm, với các lối đi xuống sâu trong lòng núi, tượng điêu khắc minh họa sự phán xét thiện ác, đối lập với lối đi lên phía "cõi trời" phía trên.' + NCHAR(10) + NCHAR(10)
            + N'Bên trong ánh sáng yếu, nền đá có thể trơn và có nhiều bậc thang; không phù hợp với trẻ nhỏ dễ sợ hãi. Thường được tham quan cùng lượt với núi Thủy Sơn.',
            N'nature,culture,heritage'),
        (N'Sun World Ba Na Hills',
            N'Sun World Ba Na Hills nằm trên đỉnh núi Chúa ở độ cao khoảng 1.500 m, cách trung tâm Đà Nẵng khoảng 25 km về phía tây. Du khách lên núi bằng hệ thống cáp treo, rồi tham quan Cầu Vàng với đôi bàn tay đá khổng lồ, Làng Pháp, vườn hoa Le Jardin D''Amour, hầm rượu Debay và khu vui chơi trong nhà Fantasy Park.' + NCHAR(10) + NCHAR(10)
            + N'Khí hậu trên đỉnh mát hơn hẳn dưới thành phố và thời tiết đổi nhanh trong ngày, nên mang theo áo khoác mỏng. Nên dành gần trọn một ngày và đến sớm để tránh đông vào giờ cao điểm.',
            N'nature,architecture,photography,relaxation'),
        (N'Than Tai Hot Spring Park',
            N'Công viên Suối khoáng nóng Núi Thần Tài nằm ở xã Hòa Phú, cách trung tâm Đà Nẵng khoảng 30 km, giữa vùng núi rừng phía tây thành phố. Điểm nhấn là các dịch vụ tắm khoáng nóng, tắm bùn, onsen kiểu Nhật cùng công viên nước và nhiều khu vui chơi ngoài trời.' + NCHAR(10) + NCHAR(10)
            + N'Phù hợp cho gia đình và nhóm bạn muốn nghỉ ngơi thư giãn trọn nửa ngày đến một ngày; nên mang đồ bơi và quần áo thay.',
            N'relaxation,nature'),
        (N'Mikazuki 365 Water Park',
            N'Công viên nước Mikazuki 365 thuộc khu nghỉ dưỡng phong cách Nhật Bản trên đường Nguyễn Tất Thành, quận Liên Chiểu, hướng ra vịnh Đà Nẵng. Khu vui chơi được xây dựng trong nhà với mái che, nước được điều chỉnh nhiệt độ nên có thể hoạt động quanh năm, kể cả mùa mưa.' + NCHAR(10) + NCHAR(10)
            + N'Có các đường trượt, bể tạo sóng, bể thư giãn và khu vực riêng cho trẻ em; là lựa chọn thay thế tốt cho biển khi thời tiết xấu.',
            N'relaxation'),
        (N'Hoa Phu Thanh Tourist Area',
            N'Khu du lịch sinh thái Hòa Phú Thành nằm ở xã Hòa Phú, huyện Hòa Vang, giữa thung lũng có dòng suối chảy qua các ghềnh đá. Nơi đây nổi tiếng với trò vượt thác bằng phao trên suối, bên cạnh các hoạt động ngoài trời như leo núi, đu dây và tắm suối.' + NCHAR(10) + NCHAR(10)
            + N'Phù hợp cho nhóm bạn trẻ thích vận động; nên đi vào mùa khô, mang đồ bơi và theo hướng dẫn an toàn của khu du lịch, đặc biệt sau những ngày mưa khi nước suối lên cao.',
            N'nature'),
        (N'Suoi Luong Ecotourism Area',
            N'Khu du lịch sinh thái Suối Lương nằm dưới chân đèo Hải Vân, phường Hải Vân, phía bắc thành phố. Dòng suối trong chảy qua các ghềnh đá tạo thành nhiều hồ tắm tự nhiên, xung quanh là các chòi nghỉ dọc bờ suối và rừng cây xanh mát.' + NCHAR(10) + NCHAR(10)
            + N'Đây là điểm nghỉ cuối tuần quen thuộc của người dân địa phương, thích hợp cho buổi tắm suối, dã ngoại và thưởng thức món ăn đồng quê. Nên tránh đi khi trời mưa lớn.',
            N'nature,relaxation'),
        (N'Dong Dinh Museum',
            N'Bảo tàng Đồng Đình là một bảo tàng tư nhân nằm giữa rừng trên bán đảo Sơn Trà, dọc đường Hoàng Sa. Không gian trưng bày được đặt trong những ngôi nhà kiến trúc truyền thống, giới thiệu hiện vật văn hóa dân gian, đồ gốm và các tác phẩm nghệ thuật, hòa cùng cây xanh và đá tự nhiên.' + NCHAR(10) + NCHAR(10)
            + N'Có thể ghé trên đường tham quan chùa Linh Ứng và bán đảo Sơn Trà; không gian yên tĩnh, thích hợp để chụp ảnh.',
            N'culture,heritage,nature,photography'),

        -- 20261015 city-centre and Hoi An POIs
        (N'Cầu Rồng (Dragon Bridge)',
            N'Cầu Rồng bắc qua sông Hàn, nối trung tâm thành phố với sân bay và bãi biển phía đông, được khánh thành năm 2013. Cầu dài 666 m, có thân rồng bằng thép uốn lượn theo phong cách thời Lý, về đêm được chiếu sáng bằng hàng nghìn bóng đèn LED đổi màu.' + NCHAR(10) + NCHAR(10)
            + N'Vào tối thứ Bảy, Chủ nhật và các dịp lễ lớn, đầu rồng có màn phun lửa và phun nước (thường lúc 21:00). Nên đến sớm để chọn chỗ đứng gần đầu rồng phía đường Trần Hưng Đạo, và kiểm tra lại lịch phun khi có sự kiện đặc biệt.',
            N'architecture,photography'),
        (N'Cầu Sông Hàn (Han River Bridge)',
            N'Cầu sông Hàn là cây cầu quay đầu tiên của Việt Nam, khánh thành năm 2000 và trở thành biểu tượng quen thuộc của Đà Nẵng. Cầu nối đường Lê Duẩn với bờ đông sông Hàn; vào một số đêm, nhịp giữa cầu quay ngang để tàu thuyền đi qua.' + NCHAR(10) + NCHAR(10)
            + N'Lịch quay cầu có thể thay đổi theo từng thời kỳ, nên kiểm tra thông báo mới nhất trước khi đến xem. Dọc hai bờ sông là đường đi bộ thoáng mát, đẹp nhất về chiều tối khi cầu lên đèn.',
            N'architecture,photography'),
        (N'Cầu Tình Yêu & Tượng Cá Chép Hóa Rồng',
            N'Cầu Tình Yêu nằm trên đường Trần Hưng Đạo, bờ đông sông Hàn, gần chân Cầu Rồng. Dọc lan can là những ổ khóa tình yêu và hàng đèn hình trái tim lung linh về đêm. Ngay cạnh là tượng Cá Chép Hóa Rồng phun nước, hướng về phía Cầu Rồng, gắn với truyền thuyết cá chép vượt vũ môn.' + NCHAR(10) + NCHAR(10)
            + N'Điểm đến được các cặp đôi và khách chụp ảnh yêu thích, đẹp nhất vào buổi tối; có thể kết hợp xem Cầu Rồng phun lửa cuối tuần.',
            N'photography,relaxation'),
        (N'Công viên APEC',
            N'Công viên APEC nằm trên đường 2 Tháng 9, bờ tây sông Hàn, được xây dựng nhân dịp Đà Nẵng đăng cai Tuần lễ Cấp cao APEC năm 2017. Điểm nhấn là mái vòm hình cánh diều cách điệu, cùng tượng đài và các mảng xanh rộng thoáng hướng ra sông.' + NCHAR(10) + NCHAR(10)
            + N'Đây là nơi dạo bộ, tập thể dục và chụp ảnh của người dân và du khách, đặc biệt nhộn nhịp vào chiều tối; gần cầu Trần Thị Lý và Cầu Rồng.',
            N'architecture,relaxation,photography'),
        (N'Bãi biển Mỹ Khê',
            N'Mỹ Khê là bãi biển nổi tiếng nhất Đà Nẵng, trải dài dọc đường Võ Nguyên Giáp, với cát trắng mịn, nước trong và sóng tương đối êm vào mùa hè. Phía bắc nhìn về bán đảo Sơn Trà, dọc bờ có nhiều điểm tắm công cộng với chòi cứu hộ, nhà tắm nước ngọt và hàng quán.' + NCHAR(10) + NCHAR(10)
            + N'Thời điểm đẹp nhất là sáng sớm để ngắm bình minh và chiều muộn khi nắng dịu. Nên tắm trong khu vực có cứu hộ và chú ý cờ báo sóng, nhất là vào mùa mưa bão từ khoảng tháng 9 đến tháng 12.',
            N'beach,relaxation,nature'),
        (N'Chợ Cồn',
            N'Chợ Cồn ở góc đường Hùng Vương và Ông Ích Khiêm, quận Hải Châu, là một trong những chợ lớn và lâu đời nhất Đà Nẵng. Ngoài quần áo, đồ gia dụng và đặc sản khô, chợ được biết đến nhất với khu ẩm thực bình dân bên trong, bán đủ món như bánh bèo, bánh xèo, ốc, nem lụi, bún mắm và các loại chè.' + NCHAR(10) + NCHAR(10)
            + N'Là điểm đến lý tưởng để ăn vặt và trải nghiệm nhịp sống thường ngày của người dân địa phương; nên hỏi giá trước khi mua.',
            N'culinary,shopping,culture'),
        (N'Chùa Linh Ứng Bãi Bụt (Sơn Trà)',
            N'Chùa Linh Ứng Bãi Bụt nằm trên sườn bán đảo Sơn Trà, hướng ra vịnh Đà Nẵng. Điểm nổi bật là tượng Phật Quán Thế Âm cao 67 m, một trong những tượng Phật cao nhất Việt Nam, nhìn thấy được từ nhiều nơi trong thành phố. Khuôn viên chùa có vườn tượng La Hán, cây cảnh và nhiều góc nhìn bao quát biển và thành phố.' + NCHAR(10) + NCHAR(10)
            + N'Khi viếng chùa nên mặc trang phục kín đáo. Đường lên Sơn Trà có dốc và khúc cua, nên đi vào ban ngày; trên đường có thể bắt gặp voọc chà vá chân nâu.',
            N'heritage,culture,nature,photography'),
        (N'Làng đá mỹ nghệ Non Nước',
            N'Làng đá mỹ nghệ Non Nước nằm dưới chân danh thắng Ngũ Hành Sơn, là làng nghề chạm khắc đá truyền thống lâu đời của Đà Nẵng. Dọc đường Huyền Trân Công Chúa là các xưởng và cửa hàng trưng bày tượng, đồ trang trí và vật phẩm phong thủy bằng đá, từ món quà nhỏ đến những tác phẩm lớn.' + NCHAR(10) + NCHAR(10)
            + N'Du khách có thể xem nghệ nhân chế tác trực tiếp; thường kết hợp với chuyến tham quan núi Thủy Sơn. Khi mua hàng nên so sánh giá giữa các cửa hàng.',
            N'heritage,culture,shopping'),
        (N'Làng mộc Kim Bồng',
            N'Làng mộc Kim Bồng nằm trên xã đảo Cẩm Kim, đối diện phố cổ Hội An qua sông Thu Bồn. Thợ mộc Kim Bồng nổi tiếng từ hàng trăm năm với nghề chạm khắc gỗ và đóng ghe thuyền, góp tay xây dựng nhiều ngôi nhà cổ, hội quán ở Hội An.' + NCHAR(10) + NCHAR(10)
            + N'Du khách có thể đi đò hoặc đạp xe qua cầu để tham quan các xưởng mộc, xưởng đóng thuyền và mua đồ gỗ thủ công. Không gian làng quê yên bình, thích hợp cho một buổi sáng nhẹ nhàng.',
            N'heritage,culture'),
        (N'Thánh địa Mỹ Sơn',
            N'Thánh địa Mỹ Sơn nằm trong một thung lũng được bao quanh bởi núi đồi tại Duy Phú, Duy Xuyên, là quần thể đền tháp Chăm Pa được xây dựng và sử dụng liên tục từ khoảng thế kỷ IV đến XIII. Năm 1999, Mỹ Sơn được UNESCO công nhận là Di sản Văn hóa Thế giới.' + NCHAR(10) + NCHAR(10)
            + N'Khu di tích có các nhóm tháp gạch với kỹ thuật xây dựng độc đáo, cùng khu trưng bày và các buổi biểu diễn múa Chăm. Khu vực ngoài trời rộng và ít bóng mát; nên đi buổi sáng sớm, mang nón, nước và giày thoải mái.',
            N'heritage,history,architecture'),
        (N'VinWonders Nam Hội An',
            N'VinWonders Nam Hội An là công viên chủ đề rộng lớn bên bờ sông Trường Giang, trên đường Võ Chí Công, Thăng Bình. Công viên gồm nhiều khu như vườn thú safari trên sông, đảo văn hóa tái hiện làng quê và phố cổ Việt Nam, công viên nước và khu trò chơi cảm giác mạnh.' + NCHAR(10) + NCHAR(10)
            + N'Phù hợp cho gia đình có trẻ nhỏ và nhóm bạn; nên dành trọn một ngày, mang theo đồ bơi và kiểm tra lịch các buổi biểu diễn trong ngày.',
            N'relaxation'),

        -- 20261108 UC-14 sample POIs
        (N'Đỉnh Bàn Cờ',
            N'Đỉnh Bàn Cờ là điểm cao nhất của bán đảo Sơn Trà, gắn với truyền thuyết hai ông tiên xuống trần đánh cờ, được tái hiện bằng bức tượng hai cụ già bên bàn cờ đá. Từ đây có thể phóng tầm mắt bao quát toàn cảnh thành phố, vịnh Đà Nẵng, đèo Hải Vân và biển Đông.' + NCHAR(10) + NCHAR(10)
            + N'Đường lên đỉnh dốc, nhiều khúc cua gắt và sương mù khi trời xấu; chỉ nên đi bằng xe máy, ô tô có tay lái vững vào lúc thời tiết tốt.',
            N'nature,photography'),
        (N'Bãi tắm Liên Chiểu',
            N'Bãi tắm Liên Chiểu nằm dọc đường Nguyễn Tất Thành ở phía tây bắc vịnh Đà Nẵng, gần chân đèo Hải Vân. So với khu biển phía đông, bãi tắm ở đây yên tĩnh và ít khách du lịch hơn, có hàng cây xanh dọc bờ và tầm nhìn ra núi.' + NCHAR(10) + NCHAR(10)
            + N'Phù hợp cho buổi tắm biển hoặc dạo bộ chiều tối nhẹ nhàng; nên chú ý các biển báo và khu vực tắm an toàn.',
            N'beach,relaxation,nature'),
        (N'Sơn Trà Tịnh Viên',
            N'Sơn Trà Tịnh Viên là khu vườn cảnh mang phong cách thiền trên bán đảo Sơn Trà, với những tảng đá, cây bonsai, tượng đá và lối đi uốn lượn giữa sườn núi nhìn ra biển. Không gian được bài trí tỉ mỉ, mang lại cảm giác thanh tịnh tách biệt khỏi phố thị.' + NCHAR(10) + NCHAR(10)
            + N'Điểm đến được nhiều người yêu thích để chụp ảnh và thư giãn; nên đi vào sáng sớm hoặc chiều muộn, giữ yên tĩnh và tôn trọng quy định của khu vườn.',
            N'nature,photography,relaxation'),
        (N'Bảo tàng Hồ Chí Minh',
            N'Bảo tàng Hồ Chí Minh (chi nhánh Quân khu 5) ở số 3 Duy Tân gồm khu trưng bày tư liệu, hình ảnh về cuộc đời và sự nghiệp của Chủ tịch Hồ Chí Minh, cùng khu tái hiện nhà sàn và ao cá theo mô hình Khu di tích Phủ Chủ tịch tại Hà Nội.' + NCHAR(10) + NCHAR(10)
            + N'Bảo tàng nằm cạnh Bảo tàng Quân khu 5. Bảo tàng có ngày nghỉ trong tuần, nên xem lịch mở cửa trước khi đến.',
            N'history,heritage'),
        (N'Bảo tàng 3D Art In Paradise',
            N'Bảo tàng tranh 3D Art In Paradise trên đường Trần Nhân Tông, quận Sơn Trà, trưng bày hàng trăm bức tranh vẽ theo kỹ thuật ảo ảnh 3D, chia thành nhiều chủ đề như đại dương, thế giới động vật, cổ điển và kỳ ảo. Du khách có thể tạo dáng và tương tác với tranh để có những bức ảnh vui nhộn.' + NCHAR(10) + NCHAR(10)
            + N'Hoàn toàn trong nhà nên phù hợp cho ngày mưa và gia đình có trẻ em; nhớ sạc đầy pin điện thoại hoặc máy ảnh.',
            N'photography'),
        (N'Chợ Hàn',
            N'Chợ Hàn nằm ở 119 Trần Phú, ngay bên bờ sông Hàn, là khu chợ trung tâm gắn liền với lịch sử thương mại Đà Nẵng. Tầng trệt bán đặc sản khô như mực, cá, chả bò, mắm và các món ăn vặt; tầng trên chuyên vải vóc, quần áo và nhận may đo lấy nhanh.' + NCHAR(10) + NCHAR(10)
            + N'Là điểm mua quà đặc sản tiện lợi cho du khách; nên hỏi giá và so sánh giữa các sạp trước khi mua.',
            N'shopping,culinary,culture'),
        (N'Chợ Đêm An Thượng',
            N'Chợ đêm An Thượng nằm trong khu phố du lịch An Thượng, chỉ cách bãi biển Mỹ Khê vài bước chân. Chợ họp từ chiều tối với các gian hàng ẩm thực đường phố, trái cây, quần áo và đồ lưu niệm, trong khu phố quen thuộc với khách quốc tế.' + NCHAR(10) + NCHAR(10)
            + N'Phù hợp cho một buổi tối dạo chơi, ăn vặt sau khi tắm biển; chợ chỉ hoạt động từ khoảng 18:00 nên không xếp vào lịch ban ngày.',
            N'culinary,shopping,culture'),

        -- 20261016 restaurants (facts limited to the sources of that seed)
        (N'Nhà hàng Madame Lân',
            N'Nhà hàng Madame Lân ở số 4 Bạch Đằng, bên bờ sông Hàn, phục vụ các món ăn đặc trưng ba miền, nổi bật là ẩm thực Đà Nẵng và Quảng Nam như mì Quảng, bánh xèo, bánh tráng cuốn thịt heo. Không gian rộng, thiết kế mang dáng dấp nhà truyền thống, phù hợp cho gia đình và đoàn đông người.' + NCHAR(10) + NCHAR(10)
            + N'Chi tiêu tham khảo khoảng 150.000 đồng mỗi người; nên đặt bàn trước vào giờ cao điểm hoặc cuối tuần.',
            N'culinary'),
        (N'Mỳ Quảng Quê Xưa',
            N'Mỳ Quảng Quê Xưa ở 165-167 Núi Thành, quận Hải Châu, chuyên món mì Quảng – đặc sản của Quảng Nam – Đà Nẵng, với sợi mì vàng, nước dùng sệt và các loại nhân như tôm thịt, gà, cá lóc. Quán có tên trong danh sách cơ sở ẩm thực Michelin Guide giới thiệu tại Đà Nẵng.' + NCHAR(10) + NCHAR(10)
            + N'Chi tiêu tham khảo khoảng 60.000 đồng mỗi người, mở cửa từ sáng sớm đến tối muộn.',
            N'culinary'),
        (N'Bánh xèo Bà Dưỡng',
            N'Bánh xèo Bà Dưỡng nằm trong kiệt 280 Hoàng Diệu, là quán bánh xèo lâu năm nổi tiếng bậc nhất Đà Nẵng. Bánh xèo giòn, ăn kèm nem lụi, rau sống, bánh tráng và nước chấm đậm đà làm từ gan heo và đậu phộng.' + NCHAR(10) + NCHAR(10)
            + N'Quán nằm sâu trong hẻm nên nên đi bộ vào từ đầu kiệt; chi tiêu tham khảo khoảng 50.000 đồng mỗi người.',
            N'culinary'),
        (N'Mì Quảng Bà Mua',
            N'Mì Quảng Bà Mua ở 19-21 Trần Bình Trọng, quận Hải Châu, là thương hiệu mì Quảng quen thuộc với người dân và du khách. Thực đơn có nhiều loại mì Quảng như tôm thịt, gà, sườn, ếch, ăn kèm bánh tráng mè và rau sống.' + NCHAR(10) + NCHAR(10)
            + N'Chi tiêu tham khảo khoảng 40.000 đồng mỗi người, phù hợp cho bữa sáng hoặc bữa trưa nhanh gọn.',
            N'culinary'),
        (N'Bún chả cá 109',
            N'Quán bún chả cá 109 Nguyễn Chí Thanh phục vụ món bún chả cá đặc trưng Đà Nẵng: nước dùng ngọt thanh nấu từ cá và rau củ, ăn cùng chả cá chiên, chả hấp, bí đỏ và rau sống. Quán đông khách từ sáng sớm đến tối.' + NCHAR(10) + NCHAR(10)
            + N'Chi tiêu tham khảo khoảng 50.000 đồng mỗi người.',
            N'culinary'),
        (N'Hải sản Mộc Quán',
            N'Hải sản Mộc Quán ở 26 Tô Hiến Thành, quận Sơn Trà, gần biển Mỹ Khê, phục vụ hải sản tươi chế biến theo phong cách địa phương. Quán có tên trong danh sách cơ sở ẩm thực Michelin Guide giới thiệu tại Đà Nẵng.' + NCHAR(10) + NCHAR(10)
            + N'Chi tiêu tham khảo khoảng 185.000 đồng mỗi người; giá hải sản có thể thay đổi theo mùa và theo cân.',
            N'culinary'),
        (N'Hải sản Bé Ni 2',
            N'Hải sản Bé Ni 2 nằm trên đường Võ Nguyên Giáp, đối diện biển Mỹ Khê, là quán hải sản bình dân quen thuộc, nơi khách tự chọn hải sản tươi từ bể và yêu cầu cách chế biến. Quán được giới thiệu trong các danh sách nhà hàng Michelin khuyến nghị tại Đà Nẵng.' + NCHAR(10) + NCHAR(10)
            + N'Giá tính theo món và theo cân; nên hỏi giá trước khi gọi món.',
            N'culinary'),
        (N'Hải sản Năm Đảnh',
            N'Hải sản Năm Đảnh nằm sâu trong kiệt đường Trần Quang Khải, phường Thọ Quang, quận Sơn Trà. Quán bình dân, giá mềm, nổi tiếng với các món ốc, sò, hàu và hải sản chế biến đậm vị, được giới thiệu trong Michelin Guide khi cẩm nang này mở rộng tới Đà Nẵng năm 2024.' + NCHAR(10) + NCHAR(10)
            + N'Đường vào kiệt nhỏ và khá khó tìm, nên dùng bản đồ dẫn đường; chi tiêu tham khảo khoảng 80.000 đồng mỗi người.',
            N'culinary'),
        (N'Bánh Xèo 76',
            N'Bánh Xèo 76 ở 85A Lê Văn Hưu, quận Ngũ Hành Sơn, phục vụ bánh xèo kiểu miền Trung giòn rụm, cuốn cùng bánh tráng và rau sống, chấm nước chấm đậm đà. Quán có tên trong danh sách cơ sở ẩm thực Michelin Guide giới thiệu tại Đà Nẵng.' + NCHAR(10) + NCHAR(10)
            + N'Chi tiêu tham khảo khoảng 30.000 đồng mỗi người.',
            N'culinary'),
        (N'Cơm gà Bà Buội',
            N'Cơm gà Bà Buội ở 22 Phan Châu Trinh, trong phố cổ Hội An, là một trong những quán cơm gà lâu đời nổi tiếng nhất Hội An. Cơm được nấu bằng nước luộc gà cho hạt vàng và thơm, ăn cùng gà xé trộn hành, rau răm và nước mắm gừng.' + NCHAR(10) + NCHAR(10)
            + N'Quán đông nhất vào giờ trưa, nên đến sớm; chi tiêu tham khảo khoảng 55.000 đồng mỗi người.',
            N'culinary'),
        (N'Morning Glory Signature',
            N'Morning Glory Signature ở tầng 2, số 41 Nguyễn Phúc Chu, phường Hội An, phục vụ các món ăn Hội An và miền Trung được trình bày tinh tế, với tầm nhìn ra sông Hoài và phố cổ.' + NCHAR(10) + NCHAR(10)
            + N'Chi tiêu tham khảo khoảng 200.000 đồng mỗi người; nên đặt bàn trước nếu muốn ngồi gần cửa sổ vào buổi tối.',
            N'culinary');

    DECLARE @Photos TABLE
    (
        name NVARCHAR(200) COLLATE Latin1_General_100_CI_AI NOT NULL,
        sort_order INT NOT NULL,
        url NVARCHAR(500) NOT NULL,
        caption NVARCHAR(200) NOT NULL,
        PRIMARY KEY (name, sort_order)
    );

    INSERT @Photos (name, sort_order, url, caption) VALUES
        (N'Da Nang Museum of Cham Sculpture', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/e/ef/B%E1%BA%A3o_t%C3%A0ng_Ngh%E1%BB%87_thu%E1%BA%ADt_%C4%91i%C3%AAu_kh%E1%BA%AFc_Ch%C3%A0m_%C4%90%C3%A0_N%E1%BA%B5ng.jpg/1280px-B%E1%BA%A3o_t%C3%A0ng_Ngh%E1%BB%87_thu%E1%BA%ADt_%C4%91i%C3%AAu_kh%E1%BA%AFc_Ch%C3%A0m_%C4%90%C3%A0_N%E1%BA%B5ng.jpg', N'Bảo tàng Điêu khắc Chăm Đà Nẵng — Ảnh: CT Snow, CC BY 2.0 (Wikimedia Commons)'),
        (N'Da Nang Museum of Cham Sculpture', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/f/fe/Ganesha%2C_Champa_Hindu_artwork%2C_Museum_of_Cham_Sculpture%2C_Da_Nang_Vietnam.jpg/1280px-Ganesha%2C_Champa_Hindu_artwork%2C_Museum_of_Cham_Sculpture%2C_Da_Nang_Vietnam.jpg', N'Tượng thần Ganesha trong bảo tàng — Ảnh: Ms Sarah Welch, CC0 (Wikimedia Commons)'),
        (N'Da Nang Museum of Cham Sculpture', 2, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/9/91/0040223_Brahma%2C_Cham_Hindu_deity%2C_Museum_of_Cham_Sculpture%2C_Da_Nang_Vietnam.jpg/1280px-0040223_Brahma%2C_Cham_Hindu_deity%2C_Museum_of_Cham_Sculpture%2C_Da_Nang_Vietnam.jpg', N'Tượng thần Brahma trong bảo tàng — Ảnh: Ms Sarah Welch, CC0 (Wikimedia Commons)'),
        (N'Da Nang Museum', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/2/2b/B%E1%BA%A3o_t%C3%A0ng_%C4%90%C3%A0_N%E1%BA%B5ng.jpeg/1280px-B%E1%BA%A3o_t%C3%A0ng_%C4%90%C3%A0_N%E1%BA%B5ng.jpeg', N'Bảo tàng Đà Nẵng — Ảnh: Linhcandng, CC BY-SA 3.0 (Wikimedia Commons)'),
        (N'Da Nang Fine Arts Museum', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/d/d8/B%E1%BA%A3o_t%C3%A0ng_M%E1%BB%B9_thu%E1%BA%ADt_%C4%90%C3%A0_N%E1%BA%B5ng.jpeg/1280px-B%E1%BA%A3o_t%C3%A0ng_M%E1%BB%B9_thu%E1%BA%ADt_%C4%90%C3%A0_N%E1%BA%B5ng.jpeg', N'Bảo tàng Mỹ thuật Đà Nẵng — Ảnh: Linhcandng, CC BY-SA 3.0 (Wikimedia Commons)'),
        (N'Military Zone 5 Museum', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/4/4a/B%E1%BA%A3o_T%C3%A0ng_Khu_5%2C_Zone_5_Military_Museum%2C_Da_Nang%2C_2016.jpg/1280px-B%E1%BA%A3o_T%C3%A0ng_Khu_5%2C_Zone_5_Military_Museum%2C_Da_Nang%2C_2016.jpg', N'Bảo tàng Quân khu 5 — Ảnh: Mosbatho, CC BY 4.0 (Wikimedia Commons)'),
        (N'Military Zone 5 Museum', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/a/ab/M48A3_at_Zone_5_Military_Museum%2C_Danang.JPG/1280px-M48A3_at_Zone_5_Military_Museum%2C_Danang.JPG', N'Xe tăng M48A3 trưng bày ngoài trời — Ảnh: Mztourist, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Marble Mountains - Thuy Son Peak', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/9/90/Ch%C3%B9a_Tam_Thai%2C_Th%E1%BB%A7y_S%C6%A1n%2C_%C4%90%C3%A0_N%E1%BA%B5ng_%28Tam_Thai_Pagoda%2C_Thuy_Son_Marble_Mountain%29_-_img_01.jpg/1280px-Ch%C3%B9a_Tam_Thai%2C_Th%E1%BB%A7y_S%C6%A1n%2C_%C4%90%C3%A0_N%E1%BA%B5ng_%28Tam_Thai_Pagoda%2C_Thuy_Son_Marble_Mountain%29_-_img_01.jpg', N'Chùa Tam Thai trên núi Thủy Sơn — Ảnh: Chainwit., CC BY 4.0 (Wikimedia Commons)'),
        (N'Marble Mountains - Thuy Son Peak', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/1/13/Buddhist_temple_complex_on_the_Thuy_Son%2C_Da_Nang_Marble_Mountains_%282024%29_-_img_01.jpg/1280px-Buddhist_temple_complex_on_the_Thuy_Son%2C_Da_Nang_Marble_Mountains_%282024%29_-_img_01.jpg', N'Quần thể chùa trên núi Thủy Sơn — Ảnh: Chainwit., CC BY 4.0 (Wikimedia Commons)'),
        (N'Marble Mountains - Thuy Son Peak', 2, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/2/29/Buddhist_temple_complex_on_the_Thuy_Son%2C_Da_Nang_Marble_Mountains_%282024%29_-_img_02.jpg/1280px-Buddhist_temple_complex_on_the_Thuy_Son%2C_Da_Nang_Marble_Mountains_%282024%29_-_img_02.jpg', N'Lối lên chùa trên núi Thủy Sơn — Ảnh: Chainwit., CC BY 4.0 (Wikimedia Commons)'),
        (N'Sun World Ba Na Hills', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/0/02/Ba_Na_Hills_in_the_mist.jpg/1280px-Ba_Na_Hills_in_the_mist.jpg', N'Đỉnh Bà Nà trong sương — Ảnh: Vivu Vietnam, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Sun World Ba Na Hills', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/2/2e/Ba_Na_Hills_French_Village.jpg/1280px-Ba_Na_Hills_French_Village.jpg', N'Làng Pháp ở Bà Nà Hills — Ảnh: Vivu Vietnam, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Sun World Ba Na Hills', 2, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/7/7b/Cable_Car_at_Sun_World_Ba_Na_Hills_in_the_sunset.jpg/1280px-Cable_Car_at_Sun_World_Ba_Na_Hills_in_the_sunset.jpg', N'Cáp treo Bà Nà lúc hoàng hôn — Ảnh: Vivu Vietnam, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Than Tai Hot Spring Park', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/f/f8/CVKSN_N%C3%BAi_Th%E1%BA%A7n_T%C3%A0i.jpg/1280px-CVKSN_N%C3%BAi_Th%E1%BA%A7n_T%C3%A0i.jpg', N'Công viên Suối khoáng nóng Núi Thần Tài — Ảnh: Linhvvn, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Dong Dinh Museum', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/d/d3/B%E1%BA%A3o_t%C3%A0ng_%C4%90%E1%BB%93ng_%C4%90%C3%ACnh%2C_n%C3%BAi_S%C6%A1n_Tr%C3%A0%2C_%C4%90%C3%A0_N%E1%BA%B5ng.jpeg/1280px-B%E1%BA%A3o_t%C3%A0ng_%C4%90%E1%BB%93ng_%C4%90%C3%ACnh%2C_n%C3%BAi_S%C6%A1n_Tr%C3%A0%2C_%C4%90%C3%A0_N%E1%BA%B5ng.jpeg', N'Bảo tàng Đồng Đình trên núi Sơn Trà — Ảnh: Linhcandng, CC BY-SA 3.0 (Wikimedia Commons)'),
        (N'Cầu Rồng (Dragon Bridge)', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/d/d9/Da_Nang_Dragon_Bridge.jpg/1280px-Da_Nang_Dragon_Bridge.jpg', N'Cầu Rồng Đà Nẵng — Ảnh: Person-with-No Name, CC BY 2.0 (Wikimedia Commons)'),
        (N'Cầu Rồng (Dragon Bridge)', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/6/6f/Da_Nang_Dragon_Bridge_2020_IMG_3909.jpg/1280px-Da_Nang_Dragon_Bridge_2020_IMG_3909.jpg', N'Cầu Rồng về đêm — Ảnh: Kuroczynski, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Cầu Rồng (Dragon Bridge)', 2, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/0/07/Da_Nang_-_Dragon_Bridge.jpg/1280px-Da_Nang_-_Dragon_Bridge.jpg', N'Đầu rồng trên cầu — Ảnh: P. Hughes, CC BY 4.0 (Wikimedia Commons)'),
        (N'Cầu Sông Hàn (Han River Bridge)', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/2/29/Han_River_Bridge_1.jpg/1280px-Han_River_Bridge_1.jpg', N'Cầu sông Hàn — Ảnh: Christophe95, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Cầu Sông Hàn (Han River Bridge)', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/6/60/Han_River_Bridge%2C_Da_Nang%2C_20241209%2C_Ansicht02.jpeg/1280px-Han_River_Bridge%2C_Da_Nang%2C_20241209%2C_Ansicht02.jpeg', N'Cầu sông Hàn nhìn từ phía nam — Ảnh: Nobbipunktcom, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Cầu Tình Yêu & Tượng Cá Chép Hóa Rồng', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/a/a6/Dragon_Carp%2C_Da_Nang_05.19.jpg/1280px-Dragon_Carp%2C_Da_Nang_05.19.jpg', N'Tượng Cá Chép Hóa Rồng cạnh Cầu Tình Yêu — Ảnh: Supanut Arunoprayote.

Feel free to use any of my images, CC BY 4.0 (Wikimedia Commons)'),
        (N'Bãi biển Mỹ Khê', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/e/e5/My_Khe_Beach_Danang_Coastline.jpg/1280px-My_Khe_Beach_Danang_Coastline.jpg', N'Bờ biển Mỹ Khê nhìn từ trên cao — Ảnh: Jpatokal, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Bãi biển Mỹ Khê', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/f/f2/My_Khe_Beach_9.jpg/1280px-My_Khe_Beach_9.jpg', N'Bãi biển Mỹ Khê, phía xa là bán đảo Sơn Trà — Ảnh: Christophe95, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Bãi biển Mỹ Khê', 2, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/f/f3/My_Khe_Beach_20.jpg/1280px-My_Khe_Beach_20.jpg', N'Bãi biển Mỹ Khê — Ảnh: Christophe95, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Chợ Cồn', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/1/1d/Con_Market_at_sunset.jpg/1280px-Con_Market_at_sunset.jpg', N'Chợ Cồn lúc hoàng hôn — Ảnh: Christophe95, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Chợ Cồn', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/3/3b/Con_Market_across_intersection.JPG/1280px-Con_Market_across_intersection.JPG', N'Chợ Cồn nhìn từ ngã tư — Ảnh: Dragfyre, CC BY-SA 3.0 (Wikimedia Commons)'),
        (N'Chùa Linh Ứng Bãi Bụt (Sơn Trà)', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/2/2e/Son-Tra-Peninsula_Da-Nang_Vietnam_Linh-Ung-Pagoda-08.jpg/1280px-Son-Tra-Peninsula_Da-Nang_Vietnam_Linh-Ung-Pagoda-08.jpg', N'Tượng Phật Quán Thế Âm chùa Linh Ứng — Ảnh: CEphoto, Uwe Aranas, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Chùa Linh Ứng Bãi Bụt (Sơn Trà)', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/f/fe/Son-Tra-Peninsula_Da-Nang_Vietnam_Linh-Ung-Pagoda-01.jpg/1280px-Son-Tra-Peninsula_Da-Nang_Vietnam_Linh-Ung-Pagoda-01.jpg', N'Cổng chùa Linh Ứng — Ảnh: CEphoto, Uwe Aranas, CC BY-SA 3.0 (Wikimedia Commons)'),
        (N'Chùa Linh Ứng Bãi Bụt (Sơn Trà)', 2, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/3/35/Son-Tra-Peninsula_Da-Nang_Vietnam_Linh-Ung-Pagoda-03.jpg/1280px-Son-Tra-Peninsula_Da-Nang_Vietnam_Linh-Ung-Pagoda-03.jpg', N'Bên trong chùa Linh Ứng — Ảnh: CEphoto, Uwe Aranas, CC BY-SA 3.0 (Wikimedia Commons)'),
        (N'Làng mộc Kim Bồng', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/6/62/Kim_Bong_village_gate.JPG/1280px-Kim_Bong_village_gate.JPG', N'Cổng làng mộc Kim Bồng — Ảnh: Dragfyre, CC BY-SA 3.0 (Wikimedia Commons)'),
        (N'Làng mộc Kim Bồng', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/e/ed/Wood_Carver_Kim_Bong.JPG/1280px-Wood_Carver_Kim_Bong.JPG', N'Nghệ nhân chạm khắc gỗ Kim Bồng — Ảnh: Dragfyre, CC BY-SA 3.0 (Wikimedia Commons)'),
        (N'Thánh địa Mỹ Sơn', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/7/7d/My_Son_Sanctuary_Vietnam_06.jpg/1280px-My_Son_Sanctuary_Vietnam_06.jpg', N'Quần thể tháp Chăm Mỹ Sơn — Ảnh: Philip Nalangan, CC BY 4.0 (Wikimedia Commons)'),
        (N'Thánh địa Mỹ Sơn', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/f/f3/2024_-_M%E1%BB%B9_S%C6%A1n_Sanctuary_Temple_E7_-_img_01.jpg/1280px-2024_-_M%E1%BB%B9_S%C6%A1n_Sanctuary_Temple_E7_-_img_01.jpg', N'Tháp E7 tại Mỹ Sơn — Ảnh: Chainwit., CC BY 4.0 (Wikimedia Commons)'),
        (N'Thánh địa Mỹ Sơn', 2, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/e/ed/My_Son_Sanctuary_Vietnam_07.jpg/1280px-My_Son_Sanctuary_Vietnam_07.jpg', N'Di tích đền tháp Mỹ Sơn — Ảnh: Philip Nalangan, CC BY 4.0 (Wikimedia Commons)'),
        (N'VinWonders Nam Hội An', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/6/6e/Vinpearl_Nam_Hoi_An_%2849357445853%29.jpg/1280px-Vinpearl_Nam_Hoi_An_%2849357445853%29.jpg', N'Khu vui chơi Nam Hội An (tên cũ Vinpearl) — Ảnh: Martin Lewison, CC BY 2.0 (Wikimedia Commons)'),
        (N'Đỉnh Bàn Cờ', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/3/34/Chessboard_statue_in_Ban_Co_peak.jpg/1280px-Chessboard_statue_in_Ban_Co_peak.jpg', N'Tượng ông tiên đánh cờ trên đỉnh Bàn Cờ — Ảnh: Pedrovq, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Sơn Trà Tịnh Viên', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/7/78/2024-12-10_A_turtle_in_Tinh_Vien_Son_Tra%2C_Da_Nang.jpg/1280px-2024-12-10_A_turtle_in_Tinh_Vien_Son_Tra%2C_Da_Nang.jpg', N'Tượng rùa trong Sơn Trà Tịnh Viên — Ảnh: Alexkom000, CC BY 4.0 (Wikimedia Commons)'),
        (N'Chợ Hàn', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/8/8a/Han_Market_-_Da_Nang%2C_Vietnam_-_DSC02375.JPG/1280px-Han_Market_-_Da_Nang%2C_Vietnam_-_DSC02375.JPG', N'Chợ Hàn Đà Nẵng — Ảnh: Daderot, CC0 (Wikimedia Commons)'),
        (N'Chợ Hàn', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/9/9b/Han_Market_Da_Nang.JPG/1280px-Han_Market_Da_Nang.JPG', N'Bên trong chợ Hàn — Ảnh: Dragfyre, CC BY-SA 3.0 (Wikimedia Commons)'),
        (N'Chợ Hàn', 2, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/6/66/Fabric_in_Han_Market_-_Da_Nang%2C_Vietnam_-_DSC02377.JPG/1280px-Fabric_in_Han_Market_-_Da_Nang%2C_Vietnam_-_DSC02377.JPG', N'Quầy vải trong chợ Hàn — Ảnh: Daderot, CC0 (Wikimedia Commons)'),
        (N'Chợ Đêm An Thượng', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/8/86/Welcome_sign_at_An_Thuong_tourist_streets_entry%2C_Da_Nang.jpg/1280px-Welcome_sign_at_An_Thuong_tourist_streets_entry%2C_Da_Nang.jpg', N'Cổng khu phố du lịch An Thượng — Ảnh: Klientos, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Am Phu Cave', 0, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/0/06/Thuy_Son_Am_Phu_Cave_1.jpg/1280px-Thuy_Son_Am_Phu_Cave_1.jpg', N'Bàn thờ dưới giếng trời trong động Âm Phủ — Ảnh: Christophe95, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Am Phu Cave', 1, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/7/78/Thuy_Son_Am_Phu_Cave_2.jpg/1280px-Thuy_Son_Am_Phu_Cave_2.jpg', N'Tượng đá trong động Âm Phủ — Ảnh: Christophe95, CC BY-SA 4.0 (Wikimedia Commons)'),
        (N'Am Phu Cave', 2, N'https://thumb.wikimedia.org/wikipedia/commons/thumb/8/8e/Thuy_Son_Am_Phu_Cave_3.jpg/1280px-Thuy_Son_Am_Phu_Cave_3.jpg', N'Tượng cảnh âm phủ trong động — Ảnh: Christophe95, CC BY-SA 4.0 (Wikimedia Commons)');

    -- One POI per name; a missing or duplicated name is skipped rather than guessed.
    DECLARE @Target TABLE (name NVARCHAR(200) COLLATE Latin1_General_100_CI_AI PRIMARY KEY, poi_id BIGINT NOT NULL);
    INSERT @Target (name, poi_id)
    SELECT seed.name, MIN(poi.poi_id)
    FROM @Enrichment AS seed
    INNER JOIN catalog.POIs AS poi ON poi.name = seed.name
    GROUP BY seed.name
    HAVING COUNT(*) = 1;

    DECLARE @Skipped NVARCHAR(MAX) =
    (
        SELECT STRING_AGG(CAST(seed.name AS NVARCHAR(MAX)), N'; ')
        FROM @Enrichment AS seed
        WHERE NOT EXISTS (SELECT 1 FROM @Target AS target WHERE target.name = seed.name)
    );

    UPDATE poi
    SET description = seed.description, updated_at = SYSUTCDATETIME()
    FROM catalog.POIs AS poi
    INNER JOIN @Target AS target ON target.poi_id = poi.poi_id
    INNER JOIN @Enrichment AS seed ON seed.name = target.name
    WHERE poi.description IS NULL
       OR LTRIM(RTRIM(poi.description)) = N''
       -- UAT placeholder text, the same rule the web uses to hide it (isPlaceholderDescription: /\bUAT\b/i).
       OR N' ' + poi.description + N' ' LIKE N'%[^a-zA-Z0-9_]UAT[^a-zA-Z0-9_]%';
    DECLARE @Descriptions INT = @@ROWCOUNT;

    INSERT catalog.POIPhotos (poi_id, url, caption, sort_order)
    SELECT target.poi_id, photo.url, photo.caption, photo.sort_order
    FROM @Photos AS photo
    INNER JOIN @Target AS target ON target.name = photo.name
    WHERE NOT EXISTS (SELECT 1 FROM catalog.POIPhotos AS existing WHERE existing.poi_id = target.poi_id);
    DECLARE @PhotoRows INT = @@ROWCOUNT;

    INSERT catalog.POITagMap (poi_id, tag_id)
    SELECT DISTINCT target.poi_id, tag.tag_id
    FROM @Enrichment AS seed
    INNER JOIN @Target AS target ON target.name = seed.name
    CROSS APPLY STRING_SPLIT(seed.tags, ',') AS split
    INNER JOIN catalog.Tags AS tag ON tag.name = LTRIM(RTRIM(split.value))
    WHERE NOT EXISTS (SELECT 1 FROM catalog.POITagMap AS existing WHERE existing.poi_id = target.poi_id);
    DECLARE @TagRows INT = @@ROWCOUNT;

    -- Contact details: each column is filled only while it is empty, so an admin edit always wins.
    CREATE TABLE #Contact
    (
        poi_id BIGINT NOT NULL PRIMARY KEY,
        phone_number NVARCHAR(30) NULL,
        website_url NVARCHAR(500) NULL
    );
    INSERT #Contact (poi_id, phone_number, website_url)
    SELECT target.poi_id, contact.phone_number, contact.website_url
    FROM (VALUES
        (N'Marble Mountains - Thuy Son Peak', NULL, N'https://nguhanhson.org'),
        (N'Am Phu Cave', NULL, N'https://nguhanhson.org'),
        (N'Thánh địa Mỹ Sơn', NULL, N'https://disanvanhoamyson.vn/'),
        (N'Sun World Ba Na Hills', NULL, N'https://sunworld.vn/vi/banahills'),
        (N'Nhà hàng Madame Lân', NULL, N'https://madamelan.vn/'),
        (N'Bánh xèo Bà Dưỡng', N'+84 236 3873 168', NULL),
        (N'Bún chả cá 109', N'+84 94 571 31 71', NULL),
        (N'Hải sản Mộc Quán', N'+84 905 665 058', NULL),
        (N'Morning Glory Signature', N'+84 944 210 210', NULL),
        -- Official websites, read 2026-12-13 (phone as published on the same site).
        (N'Da Nang Museum of Cham Sculpture', N'+84 236 3572 935', N'https://chammuseum.vn/'),
        (N'Da Nang Museum', N'+84 236 3886 236', N'https://baotangdanang.vn/'),
        (N'Than Tai Hot Spring Park', N'+84 898 181 777', N'https://nuithantai.vn/'),
        (N'VinWonders Nam Hội An', N'1900 6677', N'https://vinwonders.com/vi/vinwonders-nam-hoi-an/'),
        (N'Suoi Luong Ecotourism Area', N'+84 935 449 344', N'https://suoiluong.vn/'))
        AS contact(name, phone_number, website_url)
    INNER JOIN @Target AS target ON target.name = contact.name COLLATE Latin1_General_100_CI_AI;

    DECLARE @ContactRows INT = 0;
    IF COL_LENGTH(N'catalog.POIs', N'phone_number') IS NULL OR COL_LENGTH(N'catalog.POIs', N'website_url') IS NULL
        PRINT N'Contact details skipped: apply migrations/20261212_add_poi_contact.sql first.';
    ELSE
        -- Dynamic SQL so the script still compiles on a database without the contact columns.
        EXEC sp_executesql N'
            UPDATE poi
            SET phone_number = COALESCE(poi.phone_number, contact.phone_number),
                website_url = COALESCE(poi.website_url, contact.website_url),
                updated_at = SYSUTCDATETIME()
            FROM catalog.POIs AS poi
            INNER JOIN #Contact AS contact ON contact.poi_id = poi.poi_id
            WHERE (poi.phone_number IS NULL AND contact.phone_number IS NOT NULL)
               OR (poi.website_url IS NULL AND contact.website_url IS NOT NULL);
            SET @rows = @@ROWCOUNT;',
            N'@rows INT OUTPUT',
            @rows = @ContactRows OUTPUT;
    DROP TABLE #Contact;

    DECLARE @Matched INT = (SELECT COUNT(*) FROM @Target);
    DECLARE @Requested INT = (SELECT COUNT(*) FROM @Enrichment);
    PRINT CONCAT(N'Matched POIs: ', @Matched, N' of ', @Requested);
    PRINT CONCAT(N'Descriptions filled: ', @Descriptions);
    PRINT CONCAT(N'Photo rows added: ', @PhotoRows);
    PRINT CONCAT(N'Tag mappings added: ', @TagRows);
    PRINT CONCAT(N'POIs with contact details filled: ', @ContactRows);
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
