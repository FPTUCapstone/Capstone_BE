/*
   Rollback of 20261219_poi_detail_curated_seed.sql (POI-DETAIL-SEED). Generated; do not edit by hand.
   A value is restored only while it still equals what the seed wrote, so later Staff edits are kept.
   A seeded guide is removed only when it is the POI's only revision and its payload is unchanged;
   one POI_UPDATE audit row records each removal. Run after the API that reads guides is rolled back.
*/
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @Poi TABLE (key_no INT NOT NULL PRIMARY KEY, name NVARCHAR(200) COLLATE Latin1_General_100_CI_AI NOT NULL, latitude DECIMAL(9, 6) NOT NULL, longitude DECIMAL(9, 6) NOT NULL, snapshot_updated_at DATETIME2(7) NOT NULL);
    INSERT @Poi (key_no, name, latitude, longitude, snapshot_updated_at) VALUES
        (1, N'Bảo tàng Điêu khắc Chăm Đà Nẵng', 16.060301, 108.223268, '2026-12-10T01:13:41.2934245'),
        (2, N'Bảo tàng Đà Nẵng', 16.071218, 108.225226, '2026-12-10T01:13:41.2934245'),
        (3, N'Bảo tàng Mỹ thuật Đà Nẵng', 16.073538, 108.219823, '2026-12-10T01:13:41.2934245'),
        (4, N'Núi Thủy Sơn - Ngũ Hành Sơn', 16.003759, 108.263876, '2026-12-10T01:13:41.2934245'),
        (5, N'Khu du lịch Bà Nà', 15.997596, 107.988215, '2026-12-10T01:13:41.2934245'),
        (6, N'Công viên suối khoáng nóng Núi Thần Tài', 15.987264, 107.986255, '2026-12-10T01:13:41.2934245'),
        (7, N'Cầu Rồng', 16.061104, 108.227693, '2026-12-10T01:13:41.2934245'),
        (8, N'Bãi biển Mỹ Khê', 16.061694, 108.246935, '2026-12-16T00:51:45.0796328'),
        (9, N'Chùa Linh Ứng Sơn Trà', 16.100205, 108.277882, '2026-12-16T00:51:45.0796328'),
        (10, N'Chợ Hàn', 16.068084, 108.224069, '2026-12-16T00:51:45.0796328'),
        (11, N'Đèo Hải Vân', 16.187700, 108.131300, '2026-12-16T00:51:45.0796328'),
        (12, N'Cầu Tình Yêu', 16.062800, 108.229700, '2026-12-10T01:13:41.2934245'),
        (13, N'Nhà thờ Chính Tòa Đà Nẵng', 16.066667, 108.223187, '2026-12-10T01:13:41.2934245'),
        (14, N'Bãi biển Non Nước', 16.000100, 108.271100, '2026-12-16T00:51:45.0796328'),
        (15, N'Làng đá mỹ nghệ Non Nước', 16.005000, 108.265000, '2026-12-10T01:13:41.2934245'),
        (16, N'Phố cổ Hội An', 15.877400, 108.328200, '2026-12-10T01:13:41.2934245'),
        (17, N'Chùa Cầu', 15.877000, 108.327700, '2026-12-10T01:13:41.2934245'),
        (18, N'Hội quán Phúc Kiến', 15.878800, 108.328300, '2026-12-10T01:13:41.2934245'),
        (19, N'Nhà cổ Tấn Ký', 15.877500, 108.327800, '2026-12-10T01:13:41.2934245'),
        (20, N'Rừng dừa Bảy Mẫu', 15.865300, 108.358500, '2026-12-10T01:13:41.2934245'),
        (21, N'Làng gốm Thanh Hà', 15.886000, 108.310000, '2026-12-10T01:13:41.2934245'),
        (22, N'Bãi biển An Bàng', 15.913400, 108.340800, '2026-12-10T01:13:41.2934245'),
        (23, N'Làng rau Trà Quế', 15.904000, 108.326000, '2026-12-10T01:13:41.2934245'),
        (24, N'Thánh địa Mỹ Sơn', 15.764000, 108.123000, '2026-12-18T08:44:49.8747378'),
        (25, N'Cù Lao Chàm', 15.955600, 108.513600, '2026-12-10T01:13:41.2934245');

    DECLARE @Desc TABLE (key_no INT NOT NULL PRIMARY KEY, old_value NVARCHAR(2000) NULL, new_value NVARCHAR(2000) NOT NULL);
    INSERT @Desc (key_no, old_value, new_value) VALUES
        (19, N'Nhà cổ Tấn Ký hơn 200 năm tuổi là ngôi nhà cổ đầu tiên tại Hội An được công nhận Di tích Quốc gia, kết hợp tinh hoa kiến trúc Việt – Hoa – Nhật và vẫn được gia tộc gìn giữ nguyên vẹn.', N'Nhà cổ Tấn Ký trên đường Nguyễn Thái Học, giữa phố cổ Hội An, được xây khoảng cuối thế kỷ XVIII và được gia đình gìn giữ suốt bảy thế hệ. Ngôi nhà kết hợp phong cách kiến trúc Việt – Trung – Nhật, lợp mái ngói âm dương.'),
        (23, N'Làng rau Trà Quế hơn 300 năm tuổi nổi tiếng với các loại rau thơm hữu cơ bón bằng rong sông Cổ Cò, mang đến trải nghiệm làm nông dân và thưởng thức ẩm thực đồng quê Hội An.', N'Làng rau Trà Quế hình thành từ thế kỷ XVI, thuộc vùng Cẩm Hà, cách trung tâm phố cổ Hội An khoảng 2,5 km về phía bắc. Đất màu mỡ và hệ thống sông đầm bao quanh giúp làng nổi tiếng với rau thơm; du khách có thể thử làm nông dân trồng rau và thưởng thức nước hạt é.');

    DECLARE @Cost TABLE (key_no INT NOT NULL PRIMARY KEY, old_value DECIMAL(12, 2) NULL, new_value DECIMAL(12, 2) NOT NULL);
    INSERT @Cost (key_no, old_value, new_value) VALUES
        (20, 150000.00, 30000.00),
        (25, 0.00, 90000.00);

    DECLARE @Duration TABLE (key_no INT NOT NULL PRIMARY KEY, old_value INT NOT NULL, new_value INT NOT NULL);
    INSERT @Duration (key_no, old_value, new_value) VALUES
        (7, 15, 45);

    DECLARE @Hours TABLE (key_no INT NOT NULL, day_of_week TINYINT NOT NULL, old_present BIT NOT NULL, old_open TIME NULL, old_close TIME NULL, old_closed BIT NULL, new_open TIME NOT NULL, new_close TIME NOT NULL, PRIMARY KEY (key_no, day_of_week));
    INSERT @Hours (key_no, day_of_week, old_present, old_open, old_close, old_closed, new_open, new_close) VALUES
        (1, 0, 1, '07:30:00', '17:00:00', 0, '07:00:00', '17:00:00'),
        (1, 1, 1, '07:30:00', '17:00:00', 0, '07:00:00', '17:00:00'),
        (1, 2, 1, '07:30:00', '17:00:00', 0, '07:00:00', '17:00:00'),
        (1, 3, 1, '07:30:00', '17:00:00', 0, '07:00:00', '17:00:00'),
        (1, 4, 1, '07:30:00', '17:00:00', 0, '07:00:00', '17:00:00'),
        (1, 5, 1, '07:30:00', '17:00:00', 0, '07:00:00', '17:00:00'),
        (1, 6, 1, '07:30:00', '17:00:00', 0, '07:00:00', '17:00:00'),
        (2, 0, 1, NULL, NULL, 1, '08:00:00', '17:00:00'),
        (2, 1, 1, NULL, NULL, 1, '08:00:00', '17:00:00'),
        (2, 2, 1, '08:00:00', '17:00:00', 0, '08:00:00', '17:00:00'),
        (2, 3, 1, '08:00:00', '17:00:00', 0, '08:00:00', '17:00:00'),
        (2, 4, 1, '08:00:00', '17:00:00', 0, '08:00:00', '17:00:00'),
        (2, 5, 1, '08:00:00', '17:00:00', 0, '08:00:00', '17:00:00'),
        (2, 6, 1, '08:00:00', '17:00:00', 0, '08:00:00', '17:00:00'),
        (4, 0, 1, '07:00:00', '17:30:00', 0, '07:00:00', '17:00:00'),
        (4, 1, 1, '07:00:00', '17:30:00', 0, '07:00:00', '17:00:00'),
        (4, 2, 1, '07:00:00', '17:30:00', 0, '07:00:00', '17:00:00'),
        (4, 3, 1, '07:00:00', '17:30:00', 0, '07:00:00', '17:00:00'),
        (4, 4, 1, '07:00:00', '17:30:00', 0, '07:00:00', '17:00:00'),
        (4, 5, 1, '07:00:00', '17:30:00', 0, '07:00:00', '17:00:00'),
        (4, 6, 1, '07:00:00', '17:30:00', 0, '07:00:00', '17:00:00'),
        (19, 0, 1, '08:00:00', '18:00:00', 0, '08:00:00', '17:45:00'),
        (19, 1, 1, '08:00:00', '18:00:00', 0, '08:00:00', '17:45:00'),
        (19, 2, 1, '08:00:00', '18:00:00', 0, '08:00:00', '17:45:00'),
        (19, 3, 1, '08:00:00', '18:00:00', 0, '08:00:00', '17:45:00'),
        (19, 4, 1, '08:00:00', '18:00:00', 0, '08:00:00', '17:45:00'),
        (19, 5, 1, '08:00:00', '18:00:00', 0, '08:00:00', '17:45:00'),
        (19, 6, 1, '08:00:00', '18:00:00', 0, '08:00:00', '17:45:00'),
        (24, 0, 1, '06:30:00', '17:30:00', 0, '06:00:00', '17:00:00'),
        (24, 1, 1, '06:30:00', '17:30:00', 0, '06:00:00', '17:00:00'),
        (24, 2, 1, '06:30:00', '17:30:00', 0, '06:00:00', '17:00:00'),
        (24, 3, 1, '06:30:00', '17:30:00', 0, '06:00:00', '17:00:00'),
        (24, 4, 1, '06:30:00', '17:30:00', 0, '06:00:00', '17:00:00'),
        (24, 5, 1, '06:30:00', '17:30:00', 0, '06:00:00', '17:00:00'),
        (24, 6, 1, '06:30:00', '17:30:00', 0, '06:00:00', '17:00:00');

    DECLARE @Tips TABLE (key_no INT NOT NULL PRIMARY KEY, tips NVARCHAR(1000) NOT NULL);
    INSERT @Tips (key_no, tips) VALUES
        (1, N'Mở cửa 07:00–17:00 mỗi ngày, kể cả Lễ, Tết. Có thuyết minh tự phục vụ: kết nối Wi-Fi của bảo tàng rồi mở chamaudio.com, chọn tiếng Việt, Anh hoặc Pháp và quét mã cạnh hiện vật. Mang thẻ sinh viên hoặc giấy tờ thường trú Đà Nẵng để mua vé ưu đãi. Không dùng đèn flash, chân máy và không chạm vào hiện vật.'),
        (2, N'Bảo tàng mở cửa 08:00–17:00 mỗi ngày. Nếu muốn xem cơ sở 2 (281 Phan Bội Châu), lưu ý nơi này nghỉ trưa 11:30–13:30. Người thường trú Đà Nẵng và sinh viên được mua vé ưu đãi, nhớ mang giấy tờ.'),
        (3, N'Mở cửa 08:00–17:00 mỗi ngày. Học sinh, sinh viên mua vé giảm; người dưới 18 tuổi và người từ 60 tuổi được miễn vé, nên mang giấy tờ để xuất trình. Phù hợp ghép lịch với Bảo tàng Đà Nẵng vì cùng đơn vị quản lý.'),
        (4, N'Đường lên núi là các bậc đá, nên đi giày đế bám và mang nước. Có thể mua vé lên cổng 01 hoặc cổng 02; nếu đi thang máy phải mua thêm vé thang máy. Động Âm Phủ bán vé riêng. Đi buổi sáng sớm để tránh nắng và đông khách.'),
        (5, N'Khu du lịch mở 08:00–22:00, giờ có thể thay đổi theo mùa. Đỉnh Bà Nà cao 1.487 m, thời tiết thay đổi nhanh trong ngày, nên mang áo khoác mỏng. Nên lên cáp treo buổi sáng để có thời gian đi Cầu Vàng, Làng Pháp trước khi đông khách. Người thường trú Đà Nẵng có giá vé riêng.'),
        (6, N'Mang đồ bơi, khăn và đồ thay. Vé vào cổng chưa gồm một số dịch vụ như tắm bùn (tính theo khách, tối thiểu 2 khách mỗi bồn). Nên đến từ sáng vì khu này đóng cửa lúc 17:30.'),
        (7, N'Cầu phun lửa và phun nước lúc 21:00 tối thứ Sáu, thứ Bảy, Chủ nhật và các dịp lễ lớn, mỗi lần khoảng 15 phút: phun lửa trước, phun nước sau. Đến trước 20:30 để có chỗ đứng. Nếu đứng gần đầu rồng nên chuẩn bị áo mưa hoặc túi chống nước cho điện thoại. Lịch có thể thay đổi khi thành phố tổ chức sự kiện lớn.'),
        (8, N'Chỉ tắm biển trong khu vực có cứu hộ và làm theo cờ, biển báo; lực lượng cứu hộ ở biển Đà Nẵng làm việc từ 04:30 đến 19:00. Buổi sáng sớm và chiều muộn mát hơn, nắng gắt nhất khoảng 10:00–15:00. Giữ đồ có giá trị bên mình.'),
        (9, N'Mặc trang phục kín đáo, che vai và gối khi vào chánh điện. Đường lên chùa trên bán đảo Sơn Trà dốc và có nhiều khúc cua; đi xe máy nên giữ tốc độ thấp. Nên đến buổi sáng hoặc chiều muộn để ngắm thành phố và biển khi trời dịu nắng.'),
        (10, N'Chợ mở khoảng 06:00–19:00. Hỏi giá và so sánh vài gian trước khi mua đặc sản. Nếu mang mắm hoặc đồ khô lên máy bay, hỏi người bán cách đóng gói kín và kiểm tra quy định hành lý của hãng bay. Giữ ví, điện thoại cẩn thận ở lối đi đông người.'),
        (11, N'Đường đèo dốc và nhiều khúc cua: kiểm tra xe, đổ đầy xăng, dùng số thấp khi xuống dốc. Tránh đi buổi tối, khi sương mù dày hoặc mưa bão; xem dự báo thời tiết trước khi đi. Hải Vân Quan trên đỉnh đèo không thu vé.'),
        (12, N'Đi bộ được từ đầu cầu Rồng phía đông, kết hợp xem tượng Cá chép hóa Rồng ngay cạnh. Buổi tối có đèn và đông người; nếu muốn chụp ảnh ít người nên đến lúc sáng sớm. Có thể ghép lịch với giờ cầu Rồng phun lửa tối cuối tuần.'),
        (13, N'Mặc trang phục lịch sự khi vào bên trong và giữ yên lặng; tránh tham quan, chụp ảnh trong giờ thánh lễ. Có thể ghé hang đá Đức Mẹ phía sau nhà thờ. Mặt tiền nhìn ra đường Trần Phú, dễ ghép lịch với Chợ Hàn gần đó.'),
        (14, N'Chỉ tắm ở khu vực có cứu hộ và làm theo cờ, biển báo; cứu hộ biển Đà Nẵng làm việc từ 04:30 đến 19:00. Bãi nằm gần Ngũ Hành Sơn và làng đá Non Nước, có thể ghép lịch trong nửa ngày. Tránh tắm biển khi trời tối hoặc biển động.'),
        (15, N'Tham quan làng không mất phí. Hỏi rõ chất liệu đá, kích thước và chi phí vận chuyển trước khi mua tượng lớn. Có thể ghép lịch với Ngũ Hành Sơn và bãi biển Non Nước gần đó.'),
        (16, N'Vé tham quan dùng để vào bên trong một số di tích như Chùa Cầu, hội quán Phúc Kiến, nhà cổ Tấn Ký; vé có giá trị 24 giờ. Nhà cổ, hội quán thường đóng cửa khoảng 17:00 nên tham quan bên trong vào buổi sáng hoặc chiều, để buổi tối dạo phố đèn lồng. Ba tháng đầu năm là thời điểm dễ chịu; ba tháng cuối năm là mùa mưa và có thể ngập.'),
        (17, N'Đi bộ qua và vào bên trong Chùa Cầu cần vé tham quan phố cổ Hội An. Buổi sáng sớm ít người hơn để chụp ảnh. Đây là công trình gỗ cổ: không leo lên lan can, không chạm vào tượng.'),
        (18, N'Vào cửa bằng vé tham quan phố cổ Hội An. Mở cửa thường từ 07:00 đến 17:00. Giữ yên lặng ở gian thờ và hỏi trước khi chụp ảnh người đang lễ.'),
        (19, N'Mở cửa hằng ngày 08:00–11:30 và 13:30–17:45, nghỉ trưa. Vào cửa bằng vé tham quan phố cổ Hội An. Nhà còn người ở, nên nói nhỏ và không chạm vào đồ trưng bày.'),
        (20, N'Vé vào khu rừng dừa chưa gồm đi thuyền thúng. Một thúng khoảng 200.000 đồng cho khoảng một tiếng và chở tối đa hai người; hỏi rõ giá trước khi lên thúng. Mang mũ, kem chống nắng; nên đi buổi sáng hoặc chiều mát.'),
        (21, N'Đến buổi sáng để xem nghệ nhân chuốt gốm và tự thử làm một sản phẩm. Nếu mua gốm mang đi xa, nhờ người bán gói chống vỡ. Làng cách phố cổ khoảng 3 km, đi xe đạp được.'),
        (22, N'Bãi cách trung tâm Hội An khoảng 3 km, đi xe đạp được. Chỉ tắm ở khu vực có cứu hộ, làm theo cờ và biển báo; tránh tắm khi biển động. Nắng gắt nhất khoảng 10:00–15:00.'),
        (23, N'Đi vào buổi sáng sớm hoặc chiều mát để xem nông dân làm vườn và tránh nắng. Mang mũ, giày dễ lội. Từ phố cổ có thể đạp xe khoảng 2,5 km tới làng.'),
        (24, N'Mở cửa 06:00–17:00 mỗi ngày, kể cả ngày lễ. Đến sớm để tránh nắng gắt giữa trưa; mang mũ, nước và giày đi bộ. Dân ca Chăm biểu diễn vào thứ Hai, thứ Tư, thứ Sáu lúc 09:00 và 14:45 tại dốc tháp H. Không leo lên các tháp và tường gạch cổ.'),
        (25, N'Đi từ tháng 3 đến tháng 8 khi biển lặng; các tháng còn lại hay có bão, tàu có thể ngừng chạy và cảng dừng tàu khi gió mạnh. Ngoài vé ca nô, mỗi người trả phí tham quan và phí môi trường, an ninh trên đảo. Hạn chế mang túi nilon, đồ nhựa dùng một lần; không giẫm, bẻ san hô khi lặn.');

    DECLARE @Contact TABLE (key_no INT NOT NULL PRIMARY KEY, phone NVARCHAR(30) NULL, website NVARCHAR(500) NULL);
    INSERT @Contact (key_no, phone, website) VALUES
        (1, N'0236 3574 801', N'https://chammuseum.vn/'),
        (2, N'0236 3886 236', N'https://baotangdanang.vn/'),
        (3, N'0236 3886 236', N'https://baotangdanang.vn/'),
        (5, N'1800 1000', N'https://sunworld.vn/vi/banahills/'),
        (6, N'0941 530 777', N'https://nuithantai.vn/'),
        (16, N'0843 42 8888', N'https://www.hoianworldheritage.org.vn/'),
        (24, N'0235 3731 309', N'https://mysonsanctuary.com.vn/');

    DECLARE @Guide TABLE (key_no INT NOT NULL PRIMARY KEY, payload NVARCHAR(MAX) NOT NULL);
    DECLARE @Evidence TABLE (key_no INT NOT NULL, field_path NVARCHAR(200) NOT NULL, url NVARCHAR(2048) NOT NULL, publisher NVARCHAR(300) NOT NULL);
    INSERT @Guide (key_no, payload) VALUES
        (1, N'{"schemaVersion":1,"highlights":["Lưu giữ 12 bảo vật quốc gia, nhiều nhất thành phố Đà Nẵng, trong đó có bàn thờ Trà Kiệu và tượng Bồ tát Tara."],"activities":[{"title":"Nghe thuyết minh điện tử qua chamaudio.com","notes":"Kết nối Wi-Fi bảo tàng, chọn tiếng Việt, Anh hoặc Pháp."},{"title":"Thuyết minh cho đoàn từ 15 người","notes":"07:30–11:00 và 14:00–17:00; tiếng Anh, Pháp cần đặt trước ít nhất 3 ngày."}],"prices":[{"label":"Vé thông thường","amountMin":60000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Vé ưu đãi cho người thường trú Đà Nẵng, sinh viên","amountMin":20000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}],"rules":["Không chạm vào hiện vật, không leo hay ngồi lên bục trưng bày.","Không dùng đèn flash và chân máy khi chụp ảnh.","Gửi hành lý trên 3 kg tại nơi quy định; không ăn uống, hút thuốc trong khu trưng bày."],"faq":[{"question":"Ai được miễn vé?","answer":"Trẻ em dưới 16 tuổi và học sinh, người Việt Nam từ 60 tuổi, người khuyết tật và khách ngoại giao; mọi người được miễn vé vào mùng 1 Tết, 29/3, 10/3 âm lịch và 2/9."}]}'),
        (2, N'{"schemaVersion":1,"highlights":["Cơ sở 1 mở cửa 08:00–17:00 hằng ngày; cơ sở 2 tại 281 Phan Bội Châu mở 07:30–11:30 và 13:30–16:30."],"prices":[{"label":"Vé thông thường","amountMin":50000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Vé cho người thường trú Đà Nẵng, sinh viên","amountMin":20000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (3, N'{"schemaVersion":1,"prices":[{"label":"Vé thông thường","amountMin":20000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Vé học sinh, sinh viên","amountMin":10000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}],"faq":[{"question":"Ai được miễn vé?","answer":"Người dưới 18 tuổi, người Việt Nam từ 60 tuổi, người khuyết tật có giấy xác nhận và người thuộc diện chính sách hưởng thụ văn hóa."}]}'),
        (4, N'{"schemaVersion":1,"highlights":["Ngũ Hành Sơn gồm Thủy Sơn, Kim Sơn, Hỏa Sơn, Thổ Sơn và Mộc Sơn; danh thắng được đón bằng di tích quốc gia đặc biệt năm 2019.","Thủy Sơn có chùa Tam Thai, chùa Linh Ứng, động Huyền Không, Vọng Giang Đài và Vọng Hải Đài.","Lễ hội Quán Thế Âm Ngũ Hành Sơn là di sản văn hóa phi vật thể quốc gia."],"prices":[{"label":"Vé Thủy Sơn – người lớn","amountMin":40000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Vé Thủy Sơn – học sinh, sinh viên","amountMin":10000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Vé động Âm Phủ – người lớn","amountMin":20000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}],"access":["Lên Thủy Sơn qua cổng 01 hoặc cổng 02; đi thang máy cần mua vé dịch vụ thang máy riêng."]}'),
        (5, N'{"schemaVersion":1,"highlights":["Nằm ở độ cao 1.487 m, cách trung tâm Đà Nẵng hơn 20 km; hệ thống cáp treo nhiều lần xác lập kỷ lục Guinness thế giới.","Cầu Vàng, Làng Pháp, Thác Thần Mặt Trời, Quảng trường Nhật Thực, vườn hoa tulip và cẩm tú cầu."],"bestTimes":["Khu du lịch mở cửa 08:00–22:00 (có thể thay đổi)."],"prices":[{"label":"Người lớn (không thường trú Đà Nẵng)","amountMin":1000000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Người cao tuổi, trẻ em (không thường trú)","amountMin":800000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Người lớn thường trú Đà Nẵng","amountMin":650000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (6, N'{"schemaVersion":1,"highlights":["Tắm suối khoáng nóng, công viên nước, dòng sông lười, công viên khủng long Jura Park và Đền Thần Tài."],"activities":[{"title":"Tắm bùn khoáng","notes":"200.000 đồng mỗi khách, tối thiểu 2 khách mỗi bồn."},{"title":"Onsen phong cách Nhật Bản"}],"prices":[{"label":"Vé người lớn","amountMin":490000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Vé trẻ em","amountMin":245000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (7, N'{"schemaVersion":1,"highlights":["Dài 666 m, rộng 37,5 m, 6 làn xe; đưa vào sử dụng ngày 29/3/2013.","Dầm thép tạo hình con rồng bay qua sông Hàn hướng ra biển."],"activities":[{"title":"Xem phun lửa, phun nước","minutes":15,"notes":"21:00 thứ Sáu, thứ Bảy, Chủ nhật: 2 lượt phun lửa, mỗi lượt 9 lần, rồi 3 lượt phun nước."}],"bestTimes":["Tối thứ Sáu, thứ Bảy, Chủ nhật và các dịp lễ lớn, từ 21:00."]}'),
        (8, N'{"schemaVersion":1,"highlights":["Được tạp chí Forbes gọi là một trong những bãi biển quyến rũ nhất hành tinh.","Cách trung tâm thành phố khoảng 2 km."],"activities":[{"title":"Lướt sóng, SUP, mô tô nước, dù lượn"}],"rules":["Cứu hộ làm việc từ 04:30 đến 19:00 hằng ngày; nên tắm trong khung giờ này."]}'),
        (9, N'{"schemaVersion":1,"highlights":["Tượng Phật Quán Thế Âm cao 67 m, bên trong có 12 tầng; tòa sen đường kính 35 m.","Khởi công ngày 4/7/2004, khánh thành ngày 30/7/2010, khuôn viên rộng 20 ha với vườn Lâm Tỳ Ni và vườn Lộc Uyển."],"access":["Nằm ở khu vực Bãi Bụt, bán đảo Sơn Trà, cách trung tâm Đà Nẵng khoảng 10 km về phía đông bắc."]}'),
        (10, N'{"schemaVersion":1,"highlights":["Gian hàng đặc sản: chả bò, mắm, hải sản khô, trà, bánh kẹo địa phương.","Có thể may áo dài và lấy ngay trong khoảng hơn nửa giờ."],"activities":[{"title":"Ăn bún chả cá rồi chọn quà mang về"}],"bestTimes":["Giờ hoạt động tham khảo 06:00–19:00 mỗi ngày."]}'),
        (11, N'{"schemaVersion":1,"highlights":["Đèo dài khoảng 20–21 km; Hải Vân Quan nằm ở đỉnh đèo, cao gần 496 m.","Hải Vân Quan do vua Minh Mạng cho xây năm 1826; cổng bắc đề \"Hải Vân Quan\", cổng nam khắc \"Thiên hạ đệ nhất hùng quan\"."],"prices":[{"label":"Tham quan Hải Vân Quan","amountMin":0,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}],"rules":["Hạn chế đi vào buổi tối hoặc khi sương mù dày; tránh lên đèo khi mưa bão lớn."]}'),
        (12, N'{"schemaVersion":1,"highlights":["Thuộc cụm bến du thuyền DHC-Marina, nằm cạnh tượng đá Cá chép hóa Rồng; khách gắn ổ khóa tình yêu làm kỷ niệm.","Tượng Cá chép hóa Rồng cạnh cầu cao 7,5 m, nặng gần 200 tấn, tạc từ 5 khối đá cẩm thạch trắng; đầu rồng được thiết kế phun mưa."]}'),
        (13, N'{"schemaVersion":1,"highlights":["Xây năm 1923, cao gần 70 m, theo kiến trúc Gothic; linh mục Louis Vallet đảm trách xây dựng.","Biểu tượng con gà trên nóc làm bằng hợp kim nhẹ nên người dân gọi là nhà thờ Con Gà; phía sau có hang đá Đức Mẹ mô phỏng hang Lộ Đức ở Pháp."]}'),
        (14, N'{"schemaVersion":1,"highlights":["Bãi biển trải dài gần 5 km, cát sạch và rộng, nước trong xanh."],"rules":["Cứu hộ làm việc từ 04:30 đến 19:00 hằng ngày; nên tắm trong khung giờ này."]}'),
        (15, N'{"schemaVersion":1,"highlights":["Nghề điêu khắc đá mỹ nghệ Non Nước hình thành khoảng thế kỷ XVII, do cụ Huỳnh Bá Quát (gốc Thanh Hóa) khởi dựng.","Được đưa vào Danh mục di sản văn hóa phi vật thể quốc gia, loại hình nghề thủ công truyền thống, năm 2014."],"prices":[{"label":"Tham quan làng nghề","amountMin":0,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (16, N'{"schemaVersion":1,"activities":[{"title":"Đi thuyền, thả hoa đăng trên sông Hoài","notes":"Thuyền khoảng 200.000 đồng mỗi chiếc, hoa đăng 10.000 đồng mỗi chiếc."}],"bestTimes":["Ba tháng đầu năm là thời gian lý tưởng; tháng 4 đến tháng 6 là mùa cao điểm; ba tháng cuối năm là mùa mưa.","Khu vực sông Hoài nhộn nhịp nhất từ 18:00 đến 22:00."],"prices":[{"label":"Vé tham quan – khách Việt Nam","amountMin":80000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Vé tham quan – khách quốc tế","amountMin":120000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Trẻ em cao 1–1,4 m","amountMin":50000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (17, N'{"schemaVersion":1,"highlights":["Do thương nhân Nhật Bản xây vào đầu thế kỷ 17; phần chùa được dựng thêm năm 1653.","Hai đầu cầu có tượng thú bằng gỗ đứng chầu: một đầu tượng chó, một đầu tượng khỉ.","Chùa không thờ Phật mà thờ Bắc Đế Trấn Võ; công trình đã qua ít nhất sáu lần trùng tu."],"prices":[{"label":"Vé tham quan phố cổ – khách Việt Nam","amountMin":80000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Vé tham quan phố cổ – khách quốc tế","amountMin":120000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (18, N'{"schemaVersion":1,"highlights":["Năm 1697 thương nhân Phúc Kiến mua lại khu đất chùa cũ; từ năm 1757 mang tên Phúc Kiến hội quán; xếp hạng di tích quốc gia năm 1990.","Thờ Thiên Hậu Thánh Mẫu ở gian chính; chính điện trưng bày mô hình thuyền buồm cổ của thương nhân thế kỷ 19."],"bestTimes":["Dịp Tết Nguyên tiêu (rằm tháng Giêng) và vía Bà Thiên Hậu (23 tháng 3 âm lịch)."]}'),
        (19, N'{"schemaVersion":1,"highlights":["Xây khoảng cuối thế kỷ XVIII, được gìn giữ suốt bảy thế hệ.","Kết hợp ba phong cách kiến trúc Việt – Trung – Nhật, mái ngói âm dương."],"bestTimes":["Mở cửa thứ Hai đến Chủ nhật: 08:00–11:30 và 13:30–17:45."]}'),
        (20, N'{"schemaVersion":1,"highlights":["Thuộc thôn 2, xã Cẩm Thanh, cách phố cổ khoảng 3 km về phía đông; xưa có khoảng 7 mẫu dừa nước, nay rộng gần gấp đôi.","Từng là khu căn cứ địa cách mạng trong thời chiến tranh."],"activities":[{"title":"Đi thuyền thúng trong rừng dừa","minutes":60,"notes":"Khoảng 200.000 đồng mỗi thúng, tối đa hai người."}],"prices":[{"label":"Vé vào rừng dừa Cẩm Thanh","amountMin":30000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (21, N'{"schemaVersion":1,"highlights":["Làng hình thành từ thế kỷ 16, cách phố cổ Hội An khoảng 3 km về phía tây nam."],"activities":[{"title":"Xem nghệ nhân trình diễn chuốt gốm và thử làm nghệ nhân"}],"prices":[{"label":"Vé tham quan làng gốm","amountMin":35000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (22, N'{"schemaVersion":1,"highlights":["Cách trung tâm Hội An 3 km, biển trong xanh, sạch; năm 2011 CNN bình chọn là một trong 50 bãi biển đẹp nhất thế giới."]}'),
        (23, N'{"schemaVersion":1,"highlights":["Làng hình thành vào thế kỷ XVI, cách trung tâm phố cổ khoảng 2,5 km về phía bắc."],"activities":[{"title":"Trải nghiệm làm nông dân trồng rau"},{"title":"Thưởng thức nước hạt é"}],"prices":[{"label":"Vé tham quan làng rau","amountMin":35000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (24, N'{"schemaVersion":1,"highlights":["Được UNESCO công nhận Di sản Văn hóa Thế giới năm 1999."],"activities":[{"title":"Xem biểu diễn dân ca Chăm","notes":"Thứ Hai, thứ Tư, thứ Sáu lúc 09:00 và 14:45, tại dốc tháp H."}],"bestTimes":["Mở cửa từ 06:00 đến 17:00 tất cả các ngày trong tuần, kể cả ngày lễ."],"prices":[{"label":"Khách Việt Nam (gồm phí tham quan và dịch vụ)","amountMin":100000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Khách nước ngoài (gồm phí tham quan và dịch vụ)","amountMin":150000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}]}'),
        (25, N'{"schemaVersion":1,"highlights":["Chùa Hải Tạng xây năm 1758; giếng cổ Chăm khoảng 200 năm tuổi ở xóm Cấm; bãi Chồng và bãi Ông có cát trắng."],"activities":[{"title":"Lặn ngắm san hô","notes":"200.000 đồng đến 1 triệu đồng mỗi lần tùy hình thức."}],"bestTimes":["Từ tháng 3 đến tháng 8: trời trong, biển lặng, ít mưa; các tháng khác thường có bão và hầu hết tàu du lịch không chạy."],"prices":[{"label":"Phí tham quan","amountMin":70000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Phí môi trường và an ninh","amountMin":20000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"},{"label":"Ca nô từ cửa Đại (15–20 phút)","amountMin":350000,"unit":"người","currency":"VND","validUntil":"2027-01-18T00:00:00+00:00"}],"rules":["Không nên dùng đồ nilon khi đến đảo; bảo vệ hệ sinh thái biển khi lặn ngắm san hô."]}');
    INSERT @Evidence (key_no, field_path, url, publisher) VALUES
        (1, N'highlights[0]', N'https://tuoitre.vn/le-2-9-bao-tang-co-nhieu-bao-vat-quoc-gia-nhat-da-nang-mo-cua-mien-phi-100260831121235207.htm', N'Tuổi Trẻ Online (31/8/2026)'),
        (1, N'activities[0]', N'https://chammuseum.vn/dich-vu/', N'Bảo tàng Điêu khắc Chăm Đà Nẵng – Dịch vụ'),
        (1, N'activities[1]', N'https://chammuseum.vn/dich-vu/', N'Bảo tàng Điêu khắc Chăm Đà Nẵng – Dịch vụ'),
        (1, N'prices[0]', N'https://chammuseum.vn/ve-tham-quan/', N'Bảo tàng Điêu khắc Chăm Đà Nẵng – Vé tham quan'),
        (1, N'prices[1]', N'https://chammuseum.vn/ve-tham-quan/', N'Bảo tàng Điêu khắc Chăm Đà Nẵng – Vé tham quan'),
        (1, N'rules[0]', N'https://chammuseum.vn/noi-quy-tham-quan/', N'Bảo tàng Điêu khắc Chăm Đà Nẵng – Nội quy tham quan'),
        (1, N'rules[1]', N'https://chammuseum.vn/noi-quy-tham-quan/', N'Bảo tàng Điêu khắc Chăm Đà Nẵng – Nội quy tham quan'),
        (1, N'rules[2]', N'https://chammuseum.vn/noi-quy-tham-quan/', N'Bảo tàng Điêu khắc Chăm Đà Nẵng – Nội quy tham quan'),
        (1, N'faq[0]', N'https://chammuseum.vn/ve-tham-quan/', N'Bảo tàng Điêu khắc Chăm Đà Nẵng – Vé tham quan'),
        (2, N'highlights[0]', N'https://baotangdanang.vn/danh-cho-du-khach/thong-tin-can-biet', N'Trung tâm Quản lý Di sản và Bảo tàng Đà Nẵng – Thông tin cần biết'),
        (2, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (2, N'prices[1]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (3, N'prices[0]', N'https://baotangdanang.vn/thong-bao-gia-ve-tham-quan-bao-tang-my-thuat-da-nang', N'Trung tâm Quản lý Di sản và Bảo tàng Đà Nẵng – Giá vé Bảo tàng Mỹ thuật'),
        (3, N'prices[1]', N'https://baotangdanang.vn/thong-bao-gia-ve-tham-quan-bao-tang-my-thuat-da-nang', N'Trung tâm Quản lý Di sản và Bảo tàng Đà Nẵng – Giá vé Bảo tàng Mỹ thuật'),
        (3, N'faq[0]', N'https://baotangdanang.vn/thong-bao-gia-ve-tham-quan-bao-tang-my-thuat-da-nang', N'Trung tâm Quản lý Di sản và Bảo tàng Đà Nẵng – Giá vé Bảo tàng Mỹ thuật'),
        (4, N'highlights[0]', N'https://danangfantasticity.com/en/di-san-canh-quan/danh-thang-ngu-hanh-son-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Danh thắng Ngũ Hành Sơn'),
        (4, N'highlights[1]', N'https://danangfantasticity.com/en/di-san-canh-quan/danh-thang-ngu-hanh-son-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Danh thắng Ngũ Hành Sơn'),
        (4, N'highlights[2]', N'https://danangfantasticity.com/en/di-san-canh-quan/danh-thang-ngu-hanh-son-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Danh thắng Ngũ Hành Sơn'),
        (4, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (4, N'prices[1]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (4, N'prices[2]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (4, N'access[0]', N'https://danangfantasticity.com/en/di-san-canh-quan/danh-thang-ngu-hanh-son-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Danh thắng Ngũ Hành Sơn'),
        (5, N'highlights[0]', N'https://sunworld.vn/vi/banahills/gioi-thieu', N'Sun World Ba Na Hills – Giới thiệu'),
        (5, N'highlights[1]', N'https://sunworld.vn/vi/banahills/gioi-thieu', N'Sun World Ba Na Hills – Giới thiệu'),
        (5, N'bestTimes[0]', N'https://sunworld.vn/vi/banahills/', N'Sun World Ba Na Hills'),
        (5, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (5, N'prices[1]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (5, N'prices[2]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (6, N'highlights[0]', N'https://nuithantai.vn/', N'Công viên suối khoáng nóng Núi Thần Tài'),
        (6, N'activities[0]', N'https://nuithantai.vn/', N'Công viên suối khoáng nóng Núi Thần Tài'),
        (6, N'activities[1]', N'https://nuithantai.vn/', N'Công viên suối khoáng nóng Núi Thần Tài'),
        (6, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (6, N'prices[1]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (7, N'highlights[0]', N'https://danangfantasticity.com/en/cac-cay-cau/cau-rong', N'Cổng thông tin du lịch Đà Nẵng – Cầu Rồng'),
        (7, N'highlights[1]', N'https://danangfantasticity.com/en/cac-cay-cau/cau-rong', N'Cổng thông tin du lịch Đà Nẵng – Cầu Rồng'),
        (7, N'activities[0]', N'https://tuoitre.vn/cau-rong-da-nang-phun-lua-lien-tiep-6-dem-trong-dip-le-quoc-khanh-100260824164014057.htm', N'Tuổi Trẻ Online (24/8/2026)'),
        (7, N'bestTimes[0]', N'https://danangfantasticity.com/en/cac-cay-cau/cau-rong', N'Cổng thông tin du lịch Đà Nẵng – Cầu Rồng'),
        (8, N'highlights[0]', N'https://danangfantasticity.com/en/bien-my-khe', N'Cổng thông tin du lịch Đà Nẵng – Biển Mỹ Khê'),
        (8, N'highlights[1]', N'https://danangfantasticity.com/en/bien-vi/bien-da-nang-2', N'Cổng thông tin du lịch Đà Nẵng – Biển Đà Nẵng'),
        (8, N'activities[0]', N'https://danangfantasticity.com/en/bien-my-khe', N'Cổng thông tin du lịch Đà Nẵng – Biển Mỹ Khê'),
        (8, N'rules[0]', N'https://danangfantasticity.com/en/bien-vi/bien-da-nang-2', N'Cổng thông tin du lịch Đà Nẵng – Biển Đà Nẵng'),
        (9, N'highlights[0]', N'https://danangfantasticity.com/kham-pha/chua-linh-ung-bai-but-da-nang.html', N'Cổng thông tin du lịch Đà Nẵng – Chùa Linh Ứng Bãi Bụt'),
        (9, N'highlights[1]', N'https://danangfantasticity.com/kham-pha/chua-linh-ung-bai-but-da-nang.html', N'Cổng thông tin du lịch Đà Nẵng – Chùa Linh Ứng Bãi Bụt'),
        (9, N'access[0]', N'https://danangfantasticity.com/kham-pha/chua-linh-ung-bai-but-da-nang.html', N'Cổng thông tin du lịch Đà Nẵng – Chùa Linh Ứng Bãi Bụt'),
        (10, N'highlights[0]', N'https://danangfantasticity.com/en/cho-khu-mua-sam/cho-han-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Chợ Hàn'),
        (10, N'highlights[1]', N'https://danangfantasticity.com/en/cho-khu-mua-sam/cho-han-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Chợ Hàn'),
        (10, N'activities[0]', N'https://danangfantasticity.com/en/cho-khu-mua-sam/cho-han-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Chợ Hàn'),
        (10, N'bestTimes[0]', N'https://danangfantasticity.com/en/cho-khu-mua-sam/cho-han-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Chợ Hàn'),
        (11, N'highlights[0]', N'https://danangfantasticity.com/en/di-san-canh-quan/deo-hai-van-thien-ha-de-nhat-hung-quan', N'Cổng thông tin du lịch Đà Nẵng – Đèo Hải Vân'),
        (11, N'highlights[1]', N'https://danangfantasticity.com/en/di-san-canh-quan/deo-hai-van-thien-ha-de-nhat-hung-quan', N'Cổng thông tin du lịch Đà Nẵng – Đèo Hải Vân'),
        (11, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (11, N'rules[0]', N'https://danangfantasticity.com/en/di-san-canh-quan/deo-hai-van-thien-ha-de-nhat-hung-quan', N'Cổng thông tin du lịch Đà Nẵng – Đèo Hải Vân'),
        (12, N'highlights[0]', N'https://danangfantasticity.com/en/cau-tau-tinh-yeu-voi-nhung-o-khoa-dac-biet-sap-co-tai-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Cầu tàu tình yêu'),
        (12, N'highlights[1]', N'https://danangfantasticity.com/en/kham-pha/timelapse-lap-dat-ca-chep-hoa-rong-tai-dhc-marina-da-nang', N'Cổng thông tin du lịch Đà Nẵng – Tượng Cá chép hóa Rồng'),
        (13, N'highlights[0]', N'https://danangfantasticity.com/en/co-so-ton-giao/nha-tho-giao-xu-chanh-toa-da-nang-vn', N'Cổng thông tin du lịch Đà Nẵng – Nhà thờ Chánh tòa Đà Nẵng'),
        (13, N'highlights[1]', N'https://danangfantasticity.com/en/co-so-ton-giao/nha-tho-giao-xu-chanh-toa-da-nang-vn', N'Cổng thông tin du lịch Đà Nẵng – Nhà thờ Chánh tòa Đà Nẵng'),
        (14, N'highlights[0]', N'https://danangfantasticity.com/en/bien-vi/bien-da-nang-2', N'Cổng thông tin du lịch Đà Nẵng – Biển Đà Nẵng'),
        (14, N'rules[0]', N'https://danangfantasticity.com/en/bien-vi/bien-da-nang-2', N'Cổng thông tin du lịch Đà Nẵng – Biển Đà Nẵng'),
        (15, N'highlights[0]', N'https://danangfantasticity.com/en/nghe-thu-cong-truyen-thong-da-nang/nghe-dieu-khac-da-my-nghe-non-nuoc', N'Cổng thông tin du lịch Đà Nẵng – Nghề điêu khắc đá mỹ nghệ Non Nước'),
        (15, N'highlights[1]', N'https://danangfantasticity.com/en/nghe-thu-cong-truyen-thong-da-nang/nghe-dieu-khac-da-my-nghe-non-nuoc', N'Cổng thông tin du lịch Đà Nẵng – Nghề điêu khắc đá mỹ nghệ Non Nước'),
        (15, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (16, N'activities[0]', N'https://vnexpress.net/cam-nang-du-lich-hoi-an-4446174.html', N'VnExpress – Cẩm nang du lịch Hội An (cập nhật 16/4/2026)'),
        (16, N'bestTimes[0]', N'https://vnexpress.net/cam-nang-du-lich-hoi-an-4446174.html', N'VnExpress – Cẩm nang du lịch Hội An (cập nhật 16/4/2026)'),
        (16, N'bestTimes[1]', N'https://vnexpress.net/cam-nang-du-lich-hoi-an-4446174.html', N'VnExpress – Cẩm nang du lịch Hội An (cập nhật 16/4/2026)'),
        (16, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (16, N'prices[1]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (16, N'prices[2]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (17, N'highlights[0]', N'https://www.hoianworldheritage.org.vn/vi/news/Diem-di-tich/Chua-Cau-8.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Chùa Cầu'),
        (17, N'highlights[1]', N'https://www.hoianworldheritage.org.vn/vi/news/Diem-di-tich/Chua-Cau-8.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Chùa Cầu'),
        (17, N'highlights[2]', N'https://www.hoianworldheritage.org.vn/vi/news/Diem-di-tich/Chua-Cau-8.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Chùa Cầu'),
        (17, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (17, N'prices[1]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (18, N'highlights[0]', N'https://danangfantasticity.com/en/kien-truc/hoi-quan-phuc-kien', N'Cổng thông tin du lịch Đà Nẵng – Hội quán Phúc Kiến'),
        (18, N'highlights[1]', N'https://danangfantasticity.com/en/kien-truc/hoi-quan-phuc-kien', N'Cổng thông tin du lịch Đà Nẵng – Hội quán Phúc Kiến'),
        (18, N'bestTimes[0]', N'https://danangfantasticity.com/en/kien-truc/hoi-quan-phuc-kien', N'Cổng thông tin du lịch Đà Nẵng – Hội quán Phúc Kiến'),
        (19, N'highlights[0]', N'https://danangfantasticity.com/en/nha-co-tan-ky', N'Cổng thông tin du lịch Đà Nẵng – Nhà cổ Tấn Ký'),
        (19, N'highlights[1]', N'https://danangfantasticity.com/en/nha-co-tan-ky', N'Cổng thông tin du lịch Đà Nẵng – Nhà cổ Tấn Ký'),
        (19, N'bestTimes[0]', N'https://danangfantasticity.com/en/nha-co-tan-ky', N'Cổng thông tin du lịch Đà Nẵng – Nhà cổ Tấn Ký'),
        (20, N'highlights[0]', N'https://www.hoianworldheritage.org.vn/vi/news/Danh-thang/Rung-dua-7-mau-346.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Rừng dừa 7 mẫu'),
        (20, N'highlights[1]', N'https://www.hoianworldheritage.org.vn/vi/news/Danh-thang/Rung-dua-7-mau-346.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Rừng dừa 7 mẫu'),
        (20, N'activities[0]', N'https://vnexpress.net/cam-nang-du-lich-hoi-an-4446174.html', N'VnExpress – Cẩm nang du lịch Hội An (cập nhật 16/4/2026)'),
        (20, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (21, N'highlights[0]', N'https://www.hoianworldheritage.org.vn/vi/news/Lang-nghe/Tham-quan-Lang-gom-Thanh-Ha-648.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Làng gốm Thanh Hà'),
        (21, N'activities[0]', N'https://www.hoianworldheritage.org.vn/vi/news/Lang-nghe/Tham-quan-Lang-gom-Thanh-Ha-648.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Làng gốm Thanh Hà'),
        (21, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (22, N'highlights[0]', N'https://vnexpress.net/cam-nang-du-lich-hoi-an-4446174.html', N'VnExpress – Cẩm nang du lịch Hội An (cập nhật 16/4/2026)'),
        (23, N'highlights[0]', N'https://www.hoianworldheritage.org.vn/vi/news/Lang-nghe/diem-tham-quan-lang-rau-tra-que-1902.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Làng rau Trà Quế'),
        (23, N'activities[0]', N'https://www.hoianworldheritage.org.vn/vi/news/Lang-nghe/diem-tham-quan-lang-rau-tra-que-1902.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Làng rau Trà Quế'),
        (23, N'activities[1]', N'https://www.hoianworldheritage.org.vn/vi/news/Lang-nghe/diem-tham-quan-lang-rau-tra-que-1902.hwh', N'Trung tâm Bảo tồn Di sản văn hóa thế giới Hội An – Làng rau Trà Quế'),
        (23, N'prices[0]', N'https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites', N'Cổng thông tin du lịch Đà Nẵng – Giá vé tham khảo 2026'),
        (24, N'highlights[0]', N'https://mysonsanctuary.com.vn/gioi-thieu.html', N'Ban Quản lý Di sản văn hóa Mỹ Sơn – Giới thiệu'),
        (24, N'activities[0]', N'https://mysonsanctuary.com.vn/tin-tuc/gio-mo-dong-cua-va-lich-bieu-dien-van-nghe.html', N'Ban Quản lý Di sản văn hóa Mỹ Sơn – Giờ mở cửa và lịch biểu diễn'),
        (24, N'bestTimes[0]', N'https://mysonsanctuary.com.vn/tin-tuc/gio-mo-dong-cua-va-lich-bieu-dien-van-nghe.html', N'Ban Quản lý Di sản văn hóa Mỹ Sơn – Giờ mở cửa và lịch biểu diễn'),
        (24, N'prices[0]', N'https://mysonsanctuary.com.vn/tin-tuc/gia-ve-tham-quan.html', N'Ban Quản lý Di sản văn hóa Mỹ Sơn – Giá vé tham quan'),
        (24, N'prices[1]', N'https://mysonsanctuary.com.vn/tin-tuc/gia-ve-tham-quan.html', N'Ban Quản lý Di sản văn hóa Mỹ Sơn – Giá vé tham quan'),
        (25, N'highlights[0]', N'https://vnexpress.net/cam-nang-du-lich-cu-lao-cham-4751193.html', N'VnExpress – Cẩm nang du lịch Cù Lao Chàm (cập nhật 14/7/2026)'),
        (25, N'activities[0]', N'https://vnexpress.net/cam-nang-du-lich-cu-lao-cham-4751193.html', N'VnExpress – Cẩm nang du lịch Cù Lao Chàm (cập nhật 14/7/2026)'),
        (25, N'bestTimes[0]', N'https://vnexpress.net/cam-nang-du-lich-cu-lao-cham-4751193.html', N'VnExpress – Cẩm nang du lịch Cù Lao Chàm (cập nhật 14/7/2026)'),
        (25, N'prices[0]', N'https://vnexpress.net/cam-nang-du-lich-cu-lao-cham-4751193.html', N'VnExpress – Cẩm nang du lịch Cù Lao Chàm (cập nhật 14/7/2026)'),
        (25, N'prices[1]', N'https://vnexpress.net/cam-nang-du-lich-cu-lao-cham-4751193.html', N'VnExpress – Cẩm nang du lịch Cù Lao Chàm (cập nhật 14/7/2026)'),
        (25, N'prices[2]', N'https://vnexpress.net/cam-nang-du-lich-cu-lao-cham-4751193.html', N'VnExpress – Cẩm nang du lịch Cù Lao Chàm (cập nhật 14/7/2026)'),
        (25, N'rules[0]', N'https://vnexpress.net/cam-nang-du-lich-cu-lao-cham-4751193.html', N'VnExpress – Cẩm nang du lịch Cù Lao Chàm (cập nhật 14/7/2026)');

    DECLARE @CategoryTips TABLE (category_id INT NOT NULL PRIMARY KEY, tips NVARCHAR(1000) NOT NULL);
    INSERT @CategoryTips (category_id, tips) VALUES
        (1, N'Nên dành khoảng 60–90 phút để xem các phòng trưng bày. Kiểm tra giờ mở cửa trước khi đi vì một số bảo tàng ngừng nhận khách trước giờ đóng cửa. Không chạm vào hiện vật; nhiều nơi không cho dùng đèn flash hoặc chân máy. Mang thẻ học sinh, sinh viên nếu có vì có thể được giảm giá vé.'),
        (2, N'Đi giày đế bám, mang nước, mũ và kem chống nắng. Nắng gắt nhất khoảng 10:00–15:00, nên đi vào sáng sớm hoặc chiều muộn. Mùa mưa miền Trung thường từ khoảng tháng 9 đến tháng 12: tránh đường núi, suối khi mưa lớn hoặc có cảnh báo thời tiết. Mang rác ra khỏi khu tham quan, không bẻ cây hái hoa.'),
        (3, N'Đến sớm sau giờ mở cửa để xếp hàng ít hơn, nhất là cuối tuần và dịp lễ. Kiểm tra giá vé, quy định chiều cao trẻ em và giờ đóng các trò chơi trên trang chính thức trước khi mua vé. Mang mũ, kem chống nắng và gửi đồ có giá trị ở tủ đồ.'),
        (4, N'Mang đồ bơi, khăn và đồ thay; hỏi trước quy định trang phục bơi của công viên. Kiểm tra giá vé theo ngày thường, cuối tuần và chiều cao trẻ em trước khi mua. Thoa kem chống nắng chống nước và gửi đồ có giá trị ở tủ đồ.'),
        (54, N'Mặc trang phục lịch sự, che vai và gối khi vào đình, chùa, đền, nhà thờ. Giữ yên lặng, không leo trèo lên hiện vật, bia đá hay tường cổ. Hỏi trước khi chụp ảnh người đang hành lễ. Một số di tích thu vé hoặc nghỉ trưa, nên kiểm tra giờ mở cửa trước khi đến.'),
        (59, N'Mang căn cước công dân hoặc hộ chiếu để làm thủ tục nhận phòng và khai báo lưu trú. Hỏi trước giờ nhận, trả phòng và chính sách hủy, nhất là vào mùa cao điểm và dịp lễ. Giá phòng thay đổi theo ngày và loại phòng, nên xác nhận lại với cơ sở lưu trú trước khi đến.'),
        (60, N'Kiểm tra lịch chiếu, lịch diễn hoặc giờ hoạt động trên kênh chính thức trước khi đi vì có thể thay đổi theo ngày. Đến sớm 15–20 phút với suất chiếu, suất diễn hoặc chuyến tàu đã đặt và giữ sẵn vé điện tử trên điện thoại.'),
        (65, N'Đi giày đế bám, mang nước, mũ và kem chống nắng. Nắng gắt nhất khoảng 10:00–15:00, nên đi vào sáng sớm hoặc chiều muộn. Mùa mưa miền Trung thường từ khoảng tháng 9 đến tháng 12: tránh đường núi, suối, ven sông khi mưa lớn hoặc có cảnh báo thời tiết. Mang rác ra khỏi khu tham quan.'),
        (66, N'Giờ mở cửa của điểm văn hóa, làng nghề và cơ sở nhỏ có thể đổi theo mùa và ngày lễ, nên kiểm tra trước khi đến. Mặc trang phục lịch sự khi vào nơi thờ tự và hỏi trước khi chụp ảnh người dân, nghệ nhân. Khi mua sản phẩm thủ công, hỏi rõ giá và chất liệu trước khi thanh toán.'),
        (67, N'Quán thường đông khoảng 11:00–13:00 và 18:00–20:00; đến sớm hơn hoặc đặt chỗ trước nếu đi nhóm đông. Hỏi giá trước với món tính theo cân như hải sản. Báo nhân viên nếu bạn dị ứng thực phẩm hoặc ăn chay. Giờ mở cửa có thể thay đổi vào dịp Tết và ngày lễ.'),
        (68, N'Chỉ tắm ở khu vực có cứu hộ và làm theo cờ, biển báo; không tắm khi có cờ cấm, khi trời tối hoặc biển động. Nắng gắt nhất khoảng 10:00–15:00, nên đi biển sáng sớm hoặc chiều muộn và dùng kem chống nắng. Giữ đồ có giá trị bên mình và bỏ rác đúng nơi quy định.'),
        (73, N'Nhiều công trình đẹp nhất lúc sáng sớm ít người hoặc khi lên đèn buổi tối. Chú ý an toàn giao thông khi dừng chụp ảnh trên cầu và vỉa hè. Với nhà thờ, chùa hay công trình đang sử dụng, mặc trang phục lịch sự và tránh làm phiền trong giờ lễ.'),
        (74, N'Giữ yên lặng và trang phục lịch sự tại di tích, nhất là khu tưởng niệm và nơi thờ tự. Không leo trèo, viết vẽ lên bia, tượng hay tường cổ. Nhiều di tích nhỏ không có người trực thường xuyên, nên kiểm tra giờ mở cửa trước khi đến.'),
        (75, N'Hỏi giá và so sánh vài gian hàng trước khi mua, nhất là ở chợ truyền thống. Kiểm tra hạn sử dụng khi mua đặc sản; nếu mang lên máy bay, hỏi người bán cách đóng gói kín và xem quy định hành lý của hãng bay. Giữ ví, điện thoại cẩn thận ở nơi đông người.'),
        (76, N'Kiểm tra giờ mở cửa trước khi đến. Với spa, massage, nên đặt lịch trước và hỏi rõ giá trọn gói, thời lượng và phụ phí. Với công viên công cộng, đi vào sáng sớm hoặc chiều mát để tránh nắng.');

    DECLARE @Match TABLE (key_no INT NOT NULL, poi_id BIGINT NOT NULL, status VARCHAR(10) NOT NULL, updated_at DATETIME2(7) NOT NULL);
    INSERT @Match (key_no, poi_id, status, updated_at)
    SELECT s.key_no, p.poi_id, p.status, p.updated_at
    FROM @Poi AS s
    INNER JOIN catalog.POIs AS p
        ON p.name COLLATE Latin1_General_100_CI_AI = s.name AND p.latitude = s.latitude AND p.longitude = s.longitude;
    IF EXISTS (SELECT 1 FROM @Match GROUP BY key_no HAVING COUNT(*) > 1)
        THROW 51260, N'POI-DETAIL-SEED: a curated POI (name + coordinates) matches more than one catalog POI. Nothing was changed.', 1;

    DECLARE @Touched TABLE (poi_id BIGINT NOT NULL);

    DECLARE @Removed TABLE (revision_id BIGINT NOT NULL, poi_id BIGINT NOT NULL);
    INSERT @Removed (revision_id, poi_id)
    SELECT r.revision_id, r.poi_id
    FROM catalog.PoiGuideRevisions AS r
    INNER JOIN @Match AS m ON m.poi_id = r.poi_id
    INNER JOIN @Guide AS g ON g.key_no = m.key_no
    WHERE r.version_no = 1 AND r.status = 'Published' AND r.payload_json COLLATE Latin1_General_100_BIN2 = g.payload COLLATE Latin1_General_100_BIN2
      AND NOT EXISTS (SELECT 1 FROM catalog.PoiGuideRevisions AS other WHERE other.poi_id = r.poi_id AND other.revision_id <> r.revision_id);
    DELETE e FROM catalog.PoiGuideEvidence AS e INNER JOIN @Removed AS x ON x.revision_id = e.revision_id;
    DELETE r FROM catalog.PoiGuideRevisions AS r INNER JOIN @Removed AS x ON x.revision_id = r.revision_id;
    INSERT dbo.AuditLogs (actor_user_id, action_type, affected_entity, affected_entity_id, before_data, after_data, result, created_at)
    SELECT (SELECT TOP (1) user_id FROM dbo.Users WHERE role = 'Administrator' AND status = 'Active' ORDER BY user_id),
           'POI_UPDATE', 'POI', x.poi_id,
           CONCAT(N'{"previousVersion":1,"RevisionId":', x.revision_id, N'}'),
           N'{"action":"Rollback","Source":"20261219_poi_detail_curated_seed"}', 'Success', SYSUTCDATETIME()
    FROM @Removed AS x;
    INSERT @Touched (poi_id) SELECT poi_id FROM @Removed;
    DECLARE @RemovedCount INT = (SELECT COUNT(*) FROM @Removed);
    PRINT CONCAT(N'POI-DETAIL-SEED rollback guides removed=', @RemovedCount);

    UPDATE p SET description = d.old_value
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Desc AS d ON d.key_no = m.key_no
    WHERE p.description COLLATE Latin1_General_100_BIN2 = d.new_value COLLATE Latin1_General_100_BIN2;

    UPDATE p SET estimated_visit_cost = c.old_value
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Cost AS c ON c.key_no = m.key_no
    WHERE p.estimated_visit_cost = c.new_value;

    UPDATE p SET avg_visit_duration_minutes = d.old_value
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Duration AS d ON d.key_no = m.key_no
    WHERE p.avg_visit_duration_minutes = d.new_value;

    -- Opening hours: restored per POI only when every staged day still holds the seeded value.
    DECLARE @HoursSeeded TABLE (key_no INT NOT NULL PRIMARY KEY);
    INSERT @HoursSeeded (key_no)
    SELECT h.key_no
    FROM @Hours AS h
    INNER JOIN @Match AS m ON m.key_no = h.key_no
    LEFT JOIN catalog.POIOpeningHours AS oh ON oh.poi_id = m.poi_id AND oh.day_of_week = h.day_of_week
    GROUP BY h.key_no
    HAVING SUM(CASE WHEN oh.poi_id IS NOT NULL AND oh.open_time = h.new_open AND oh.close_time = h.new_close
                     AND oh.is_closed = 0 THEN 0 ELSE 1 END) = 0;
    UPDATE oh SET open_time = h.old_open, close_time = h.old_close, is_closed = h.old_closed
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIOpeningHours AS oh
    INNER JOIN @Match AS m ON m.poi_id = oh.poi_id
    INNER JOIN @HoursSeeded AS r ON r.key_no = m.key_no
    INNER JOIN @Hours AS h ON h.key_no = m.key_no AND h.day_of_week = oh.day_of_week
    WHERE h.old_present = 1;
    DELETE oh
    OUTPUT deleted.poi_id INTO @Touched
    FROM catalog.POIOpeningHours AS oh
    INNER JOIN @Match AS m ON m.poi_id = oh.poi_id
    INNER JOIN @HoursSeeded AS r ON r.key_no = m.key_no
    INNER JOIN @Hours AS h ON h.key_no = m.key_no AND h.day_of_week = oh.day_of_week
    WHERE h.old_present = 0;

    UPDATE p SET visit_tips = NULL
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Tips AS t ON t.key_no = m.key_no
    WHERE p.visit_tips COLLATE Latin1_General_100_BIN2 = t.tips COLLATE Latin1_General_100_BIN2;

    UPDATE p SET phone_number = NULL
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Contact AS c ON c.key_no = m.key_no
    WHERE p.phone_number COLLATE Latin1_General_100_BIN2 = c.phone COLLATE Latin1_General_100_BIN2;
    UPDATE p SET website_url = NULL
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Contact AS c ON c.key_no = m.key_no
    WHERE p.website_url COLLATE Latin1_General_100_BIN2 = c.website COLLATE Latin1_General_100_BIN2;

    UPDATE p SET visit_tips = NULL
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @CategoryTips AS c ON c.category_id = p.category_id
    WHERE p.visit_tips COLLATE Latin1_General_100_BIN2 = c.tips COLLATE Latin1_General_100_BIN2;

    UPDATE p SET updated_at = SYSUTCDATETIME()
    FROM catalog.POIs AS p
    WHERE p.poi_id IN (SELECT poi_id FROM @Touched);
    DECLARE @PoisRestored INT = (SELECT COUNT(DISTINCT poi_id) FROM @Touched);
    PRINT CONCAT(N'POI-DETAIL-SEED rollback: POIs restored=', @PoisRestored);

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
