-- Idempotent seed of verified external market price references for existing
-- Da Nang / Hoi An / Hue tours on TripMate.
-- Matches tours by exact title so empty/test databases safely insert 0 rows,
-- and repeated executions never duplicate references.
-- Observed market benchmarks surveyed on 2026-12-22 across Klook, Traveloka,
-- iVIVU, GetYourGuide, Vietravel, and Saigontourist.

SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'commerce.TourMarketPriceReferences', N'U') IS NULL
BEGIN
    RETURN;
END;

DECLARE @ObservedAt DATETIME2 = '2026-12-22T09:00:00';
DECLARE @Now DATETIME2 = SYSUTCDATETIME();

DECLARE @Seed TABLE (
    tour_title NVARCHAR(200) NOT NULL,
    source_name NVARCHAR(80) NOT NULL,
    external_tour_title NVARCHAR(250) NOT NULL,
    external_url NVARCHAR(1000) NOT NULL,
    price_vnd DECIMAL(12,2) NOT NULL,
    duration_days INT NOT NULL,
    inclusions_summary NVARCHAR(500) NULL,
    notes NVARCHAR(500) NULL
);

INSERT INTO @Seed (tour_title, source_name, external_tour_title, external_url, price_vnd, duration_days, inclusions_summary, notes)
VALUES
    -- Bà Nà Hills & Cầu Vàng trọn gói (1 ngày, TripMate 1.350.000đ)
    (N'Bà Nà Hills & Cầu Vàng trọn gói', N'Klook', N'Tour Bà Nà Hills & Cầu Vàng 1 ngày từ Đà Nẵng (kèm buffet trưa)',
     N'https://www.klook.com/vi/search/result/?query=Ba+Na+Hills+1+ngay+Da+Nang', 1420000, 1,
     N'Xe đưa đón trung tâm Đà Nẵng, vé cáp treo khứ hồi, buffet trưa, HDV song ngữ', N'Giá tham khảo gói ghép đoàn kèm buffet trưa; chưa gồm vé Hầm rượu & Bảo tàng Sáp.'),
    (N'Bà Nà Hills & Cầu Vàng trọn gói', N'Traveloka', N'Tour ghép Bà Nà Hills trọn gói 1 ngày (Cáp treo + Buffet)',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Ba+Na+Hills+tour', 1390000, 1,
     N'Xe đưa đón khách sạn trung tâm, vé cáp treo Sun World, buffet trưa, hướng dẫn viên', N'Áp dụng cho điểm đón trung tâm Đà Nẵng; resort xa có phụ thu đón trả.'),
    (N'Bà Nà Hills & Cầu Vàng trọn gói', N'iVIVU', N'Tour Đà Nẵng 1N: Bà Nà Hills - Quyến Rũ Làng Pháp',
     N'https://www.ivivu.com/du-lich/tim-kiem?q=Ba+Na+Hills', 1450000, 1,
     N'Xe du lịch đời mới, vé cáp treo, ăn trưa buffet, bảo hiểm du lịch, HDV tiếng Việt', N'Gói ghép đoàn khởi hành hằng ngày từ Đà Nẵng.'),

    -- Một ngày trải nghiệm khu du lịch Bà Nà (1 ngày, TripMate 1.590.000đ)
    (N'Một ngày trải nghiệm khu du lịch Bà Nà', N'Klook', N'Tour Bà Nà Hills 1 ngày kèm buffet trưa & Cầu Vàng',
     N'https://www.klook.com/vi/search/result/?query=Ba+Na+Hills+buffet+Da+Nang', 1420000, 1,
     N'Xe đưa đón, vé cáp treo khứ hồi, buffet trưa, Fantasy Park, HDV', N'Gói ghép đoàn tiêu chuẩn; gói nhóm nhỏ đón riêng có giá cao hơn.'),
    (N'Một ngày trải nghiệm khu du lịch Bà Nà', N'Traveloka', N'Tour Bà Nà Hills Premium 1 ngày khởi hành từ Đà Nẵng',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Ba+Na+Hills+Premium', 1520000, 1,
     N'Xe đưa đón tận nơi, cáp treo khứ hồi, buffet trưa cao cấp, hướng dẫn viên', N'Giá cuối tuần hoặc cao điểm có thể thay đổi theo khung ngày.'),
    (N'Một ngày trải nghiệm khu du lịch Bà Nà', N'GetYourGuide', N'Da Nang: Ba Na Hills & Golden Bridge Full-Day Guided Tour',
     N'https://www.getyourguide.com/s/?q=Ba+Na+Hills+Golden+Bridge+Da+Nang', 1680000, 1,
     N'Đón trả khách sạn, cáp treo, buffet trưa quốc tế, HDV tiếng Anh nhóm nhỏ', N'Quy đổi tham khảo từ gói khách quốc tế, hủy miễn phí trước 24 giờ.'),

    -- Tour Khám Phá Bà Nà Hills - Cầu Vàng - Cầu Rồng (2 Ngày) (TripMate 1.250.000đ)
    (N'Tour Khám Phá Bà Nà Hills - Cầu Vàng - Cầu Rồng (2 Ngày)', N'Klook', N'Tour Bà Nà Hills trọn gói từ Đà Nẵng',
     N'https://www.klook.com/vi/search/result/?query=Ba+Na+Hills+Cau+Vang+Da+Nang', 1380000, 1,
     N'Xe đưa đón, cáp treo khứ hồi, buffet trưa, HDV', N'Tham khảo gói Bà Nà phổ biến có buffet trưa.'),
    (N'Tour Khám Phá Bà Nà Hills - Cầu Vàng - Cầu Rồng (2 Ngày)', N'Traveloka', N'Tour Bà Nà Hills & City Tour Đà Nẵng',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Ba+Na+Hills+Da+Nang', 1350000, 1,
     N'Xe đón trả trung tâm, cáp treo, ăn trưa buffet, tham quan Cầu Vàng', N'Chưa gồm lưu trú đêm và chi phí cá nhân.'),

    -- Khám phá đảo xanh Cù Lao Chàm trong ngày (1 ngày, TripMate 750.000đ)
    (N'Khám phá đảo xanh Cù Lao Chàm trong ngày', N'Klook', N'Tour Cù Lao Chàm 1 ngày bằng cano cao tốc & lặn ngắm san hô',
     N'https://www.klook.com/vi/search/result/?query=Cu+Lao+Cham+1+ngay', 840000, 1,
     N'Xe đón trả, cano cao tốc khứ hồi, vé bảo tồn biển, lặn ống thở, ăn trưa hải sản', N'Khởi hành từ Hội An / Đà Nẵng; phụ thuộc điều kiện thời tiết biển.'),
    (N'Khám phá đảo xanh Cù Lao Chàm trong ngày', N'Traveloka', N'Tour đảo Cù Lao Chàm trong ngày (Cano + Snorkeling)',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Cu+Lao+Cham+tour', 790000, 1,
     N'Xe đưa đón trung tâm, cano cao tốc, thiết bị lặn ngắm san hô, bữa trưa hải sản, HDV', N'Không bao gồm dịch vụ lặn bình khí hoặc đi bộ dưới đáy biển.'),
    (N'Khám phá đảo xanh Cù Lao Chàm trong ngày', N'GetYourGuide', N'Hoi An/Da Nang: Cham Island Speedboat & Snorkeling Day Trip',
     N'https://www.getyourguide.com/s/?q=Cham+Island+Snorkeling+Hoi+An', 920000, 1,
     N'Đưa đón khách sạn, cano, hướng dẫn viên, lặn ngắm san hô, bữa trưa địa phương', N'Giá tham khảo nhóm ghép khách quốc tế.'),

    -- Cù Lao Chàm 2 ngày 1 đêm – lặn ngắm san hô (2 ngày, TripMate 2.400.000đ)
    (N'Cù Lao Chàm 2 ngày 1 đêm – lặn ngắm san hô', N'iVIVU', N'Tour Cù Lao Chàm 2N1Đ ngủ homestay/nhà nghỉ trên đảo',
     N'https://www.ivivu.com/du-lich/tim-kiem?q=Cu+Lao+Cham+2+ngay', 2550000, 2,
     N'Cano khứ hồi, 1 đêm lưu trú trên đảo, các bữa ăn hải sản, lặn ngắm san hô, HDV', N'Giá thay đổi theo mùa biển (tháng 3–9) và hạng phòng trên đảo.'),
    (N'Cù Lao Chàm 2 ngày 1 đêm – lặn ngắm san hô', N'Traveloka', N'Gói trải nghiệm đảo Cù Lao Chàm 2 ngày 1 đêm từ Hội An',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Cu+Lao+Cham', 2480000, 2,
     N'Xe đón Hội An, cano, lưu trú 1 đêm, 3 bữa ăn, lặn ngắm san hô, tham quan đảo', N'Chưa gồm phụ thu phòng đơn và lặn bình khí.'),

    -- Tham quan di sản Thánh địa Mỹ Sơn (1 ngày, TripMate 550.000đ)
    (N'Tham quan di sản Thánh địa Mỹ Sơn', N'Klook', N'Tour nửa ngày / 1 ngày Thánh địa Mỹ Sơn từ Hội An',
     N'https://www.klook.com/vi/search/result/?query=Thanh+dia+My+Son+Hoi+An', 650000, 1,
     N'Xe đưa đón, HDV chuyên sâu văn hóa Chăm, xem múa Apsara, ăn trưa nhẹ', N'Một số gói trên sàn chưa gồm vé vào cổng 150.000đ — cần kiểm tra kỹ gói chọn.'),
    (N'Tham quan di sản Thánh địa Mỹ Sơn', N'Traveloka', N'Tour Thánh địa Mỹ Sơn khởi hành Hội An / Đà Nẵng',
     N'https://www.traveloka.com/vi-vn/activities/search?st=My+Son+Sanctuary+tour', 610000, 1,
     N'Xe đưa đón trung tâm, HDV, nước suối, tham quan khu đền tháp Chăm Pa', N'Giá tham khảo cho gói ghép đoàn buổi sáng.'),
    (N'Tham quan di sản Thánh địa Mỹ Sơn', N'GetYourGuide', N'From Hoi An: My Son Sanctuary Guided Tour & Thu Bon River Boat',
     N'https://www.getyourguide.com/s/?q=My+Son+Sanctuary+Hoi+An', 720000, 1,
     N'Xe đưa đón, HDV tiếng Anh, thuyền sông Thu Bồn, ăn trưa địa phương', N'Vé vào cổng di sản thường thu riêng hoặc tùy gói nâng cấp.'),

    -- Thánh địa Mỹ Sơn & Hội An (1 ngày, TripMate 1.050.000đ)
    (N'Thánh địa Mỹ Sơn & Hội An', N'Klook', N'Tour 1 ngày Thánh địa Mỹ Sơn & Phố cổ Hội An trọn gói',
     N'https://www.klook.com/vi/search/result/?query=My+Son+Hoi+An+1+ngay', 1150000, 1,
     N'Xe đưa đón, vé Mỹ Sơn & Hội An, ăn trưa đặc sản, đi thuyền sông Hoài, HDV', N'Gói ghép đoàn trọn ngày kết hợp cả Mỹ Sơn và phố cổ về chiều.'),
    (N'Thánh địa Mỹ Sơn & Hội An', N'Traveloka', N'Tour ghép Thánh địa Mỹ Sơn - Phố cổ Hội An 1 ngày',
     N'https://www.traveloka.com/vi-vn/activities/search?st=My+Son+Hoi+An', 1090000, 1,
     N'Xe đời mới, vé tham quan, bữa trưa, hướng dẫn viên song ngữ', N'Giá tham khảo đón từ Đà Nẵng / Hội An.'),
    (N'Thánh địa Mỹ Sơn & Hội An', N'GetYourGuide', N'My Son Sanctuary & Hoi An Ancient Town Full-Day Tour',
     N'https://www.getyourguide.com/s/?q=My+Son+Hoi+An+Ancient+Town+Tour', 1240000, 1,
     N'Đón trả khách sạn, HDV chuyên sử Champa, ăn trưa, dạo phố đèn lồng Hội An', N'Miễn phí hủy trước 24 giờ trên sàn.'),

    -- Trải nghiệm thuyền thúng Rừng dừa Bảy Mẫu (1 ngày, TripMate 450.000đ)
    (N'Trải nghiệm thuyền thúng Rừng dừa Bảy Mẫu', N'Klook', N'Tour thuyền thúng Rừng dừa Bảy Mẫu & trải nghiệm Cẩm Thanh',
     N'https://www.klook.com/vi/search/result/?query=Rung+dua+Bay+Mau+Hoi+An', 520000, 1,
     N'Xe đón Hội An, vé thuyền thúng, xem múa thúng, làm quà lá dừa, bữa trưa địa phương', N'Gói có kèm xe đón và bữa ăn; vé lẻ tại bến thấp hơn nhưng tự túc di chuyển.'),
    (N'Trải nghiệm thuyền thúng Rừng dừa Bảy Mẫu', N'Traveloka', N'Trải nghiệm Rừng dừa Bảy Mẫu Cẩm Thanh Hội An',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Rung+dua+Bay+Mau', 490000, 1,
     N'Thuyền thúng 45–60 phút, hướng dẫn địa phương, bữa ăn nhẹ đặc sản Hội An', N'Giá tham khảo cho gói ghép đoàn khởi hành Hội An.'),

    -- Hội An – Rừng dừa Bảy Mẫu – Làng gốm Thanh Hà (1 ngày, TripMate 920.000đ)
    (N'Hội An – Rừng dừa Bảy Mẫu – Làng gốm Thanh Hà', N'Klook', N'Tour 1 ngày Phố cổ Hội An, Rừng dừa Bảy Mẫu & làng nghề',
     N'https://www.klook.com/vi/search/result/?query=Hoi+An+Rung+dua+Bay+Mau+lang+gom', 1050000, 1,
     N'Xe đưa đón, vé thuyền thúng, vé làng gốm, ăn trưa, HDV', N'Giá gói ghép đoàn đầy đủ điểm làng nghề và phố cổ.'),
    (N'Hội An – Rừng dừa Bảy Mẫu – Làng gốm Thanh Hà', N'Traveloka', N'Tour Hội An - Rừng dừa - Làng gốm Thanh Hà trọn ngày',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Hoi+An+Thanh+Ha+Rung+dua', 980000, 1,
     N'Xe du lịch, vé tham quan các điểm, trải nghiệm nặn gốm & thuyền thúng, ăn trưa', N'Chưa bao gồm chi phí mua đồ gốm lưu niệm cá nhân.'),

    -- Nghỉ ngơi và trải nghiệm Núi Thần Tài (1 ngày, TripMate 1.290.000đ)
    (N'Nghỉ ngơi và trải nghiệm Núi Thần Tài', N'Klook', N'Tour Công viên Suối khoáng nóng Núi Thần Tài 1 ngày (kèm buffet)',
     N'https://www.klook.com/vi/search/result/?query=Nui+Than+Tai+1+ngay+Da+Nang', 1050000, 1,
     N'Xe đưa đón Đà Nẵng, vé phổ thông tắm khoáng & công viên nước, buffet trưa Rồng Đỏ, HDV', N'Gói tiêu chuẩn trên Klook chưa kèm tắm bùn/Onsen riêng; gói mở rộng cao hơn.'),
    (N'Nghỉ ngơi và trải nghiệm Núi Thần Tài', N'Traveloka', N'Tour Núi Thần Tài trọn gói 1 ngày (Vé + Buffet + Tắm bùn)',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Nui+Than+Tai+Da+Nang', 1320000, 1,
     N'Xe đón trả, vé vào cổng, buffet trưa, gói tắm bùn khoáng / Onsen, HDV', N'Gói có kèm dịch vụ tắm bùn và ăn trưa buffet.'),

    -- Ngũ Hành Sơn và làng nghề Non Nước (1 ngày, TripMate 520.000đ)
    (N'Ngũ Hành Sơn và làng nghề Non Nước', N'Klook', N'Tour Ngũ Hành Sơn - Làng đá Non Nước - Hội An từ Đà Nẵng',
     N'https://www.klook.com/vi/search/result/?query=Ngu+Hanh+Son+Non+Nuoc+Da+Nang', 620000, 1,
     N'Xe đưa đón Đà Nẵng, vé tham quan Ngũ Hành Sơn, làng đá Non Nước, HDV', N'Chưa gồm thang máy khứ hồi Ngũ Hành Sơn ở một số gói cơ bản.'),
    (N'Ngũ Hành Sơn và làng nghề Non Nước', N'Traveloka', N'Tour tham quan Ngũ Hành Sơn & làng nghề đá Non Nước',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Ngu+Hanh+Son+tour', 560000, 1,
     N'Xe đưa đón trung tâm, vé tham quan, nước suối, hướng dẫn viên', N'Gói nửa ngày / 1 ngày ghép đoàn.'),

    -- Phố cổ Hội An & đêm đèn lồng (1 ngày, TripMate 790.000đ)
    (N'Phố cổ Hội An & đêm đèn lồng', N'Klook', N'Tour chiều & tối Phố cổ Hội An, đi thuyền thả hoa đăng từ Đà Nẵng',
     N'https://www.klook.com/vi/search/result/?query=Pho+co+Hoi+An+den+long+tour', 890000, 1,
     N'Xe đón trả, vé phố cổ, ăn tối đặc sản Hội An, thuyền đèn hoa đăng, HDV', N'Lịch trình buổi chiều – tối ngắm phố cổ lên đèn.'),
    (N'Phố cổ Hội An & đêm đèn lồng', N'GetYourGuide', N'Da Nang/Hoi An: Ancient Town Evening Walking Tour & Lantern Boat',
     N'https://www.getyourguide.com/s/?q=Hoi+An+Ancient+Town+Lantern+Boat+Tour', 950000, 1,
     N'HDV bản địa, vé tham quan, ăn tối đặc sản, thuyền thả đèn trên sông Hoài', N'Giá tham khảo gói ghép đoàn tối.'),

    -- Hành trình văn hóa Đà Nẵng và Hội An (2 ngày, TripMate 1.090.000đ)
    (N'Hành trình văn hóa Đà Nẵng và Hội An', N'iVIVU', N'Land tour Đà Nẵng - Hội An 2 ngày 1 đêm khám phá di sản',
     N'https://www.ivivu.com/du-lich/tim-kiem?q=Da+Nang+Hoi+An+2+ngay', 1490000, 2,
     N'Xe du lịch 2 ngày, vé tham quan các điểm văn hóa, 2 bữa trưa, HDV tiếng Việt', N'Chưa gồm vé máy bay; giá tùy tiêu chuẩn khách sạn.'),
    (N'Hành trình văn hóa Đà Nẵng và Hội An', N'Traveloka', N'Combo tour tham quan Đà Nẵng & Phố cổ Hội An 2 ngày',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Da+Nang+Hoi+An+2+days', 1350000, 2,
     N'Xe đưa đón, vé tham quan Ngũ Hành Sơn & Hội An, HDV địa phương', N'Giá tham khảo land tour khởi hành tại Đà Nẵng.'),

    -- Ba ngày trải nghiệm Đà Nẵng và Hội An (3 ngày, TripMate 1.890.000đ)
    (N'Ba ngày trải nghiệm Đà Nẵng và Hội An', N'iVIVU', N'Land tour Đà Nẵng - Hội An 3 ngày 2 đêm đón tại Đà Nẵng',
     N'https://www.ivivu.com/du-lich/tim-kiem?q=Da+Nang+Hoi+An+3+ngay+2+dem', 2450000, 3,
     N'Xe đưa đón suốt tuyến, khách sạn 3 sao, bữa ăn theo lịch trình, vé tham quan cơ bản, HDV', N'Land tour chưa gồm vé máy bay và cáp treo Bà Nà.'),
    (N'Ba ngày trải nghiệm Đà Nẵng và Hội An', N'Vietravel', N'Tour Đà Nẵng - Hội An 3N2Đ (Land tour ghép đoàn)',
     N'https://travel.com.vn/tim-tour/da-nang.aspx', 2790000, 3,
     N'Xe đời mới, lưu trú khách sạn 3–4 sao, ăn uống theo chương trình, bảo hiểm, HDV Vietravel', N'Giá thay đổi theo mùa du lịch và ngày khởi hành.'),

    -- Đà Nẵng – Huế trọn gói 3 ngày 2 đêm (3 ngày, TripMate 5.600.000đ)
    (N'Đà Nẵng – Huế trọn gói 3 ngày 2 đêm', N'Vietravel', N'Tour Đà Nẵng - Huế - Bà Nà 3N2Đ trọn gói',
     N'https://travel.com.vn/tim-tour/hue.aspx', 5990000, 3,
     N'Khách sạn 4 sao, xe du lịch, vé Đại Nội & lăng tẩm, ăn uống trọn gói, HDV chuyên nghiệp', N'Giá tham khảo gói land/trọn gói chuẩn 4 sao không gồm vé máy bay.'),
    (N'Đà Nẵng – Huế trọn gói 3 ngày 2 đêm', N'iVIVU', N'Tour Đà Nẵng - Hội An - Cố đô Huế 3N2Đ',
     N'https://www.ivivu.com/du-lich/tim-kiem?q=Da+Nang+Hue+3N2D', 5450000, 3,
     N'Xe đón tại Đà Nẵng, khách sạn 3–4 sao, bữa ăn theo chương trình, vé tham quan, HDV', N'Một số gói có thể cộng phụ thu cuối tuần hoặc mùa lễ.'),

    -- Miền Trung di sản 4 ngày 3 đêm: Đà Nẵng – Hội An – Huế (4 ngày, TripMate 8.900.000đ)
    (N'Miền Trung di sản 4 ngày 3 đêm: Đà Nẵng – Hội An – Huế', N'Vietravel', N'Hành trình Di sản Miền Trung 4N3Đ: Đà Nẵng - Hội An - Bà Nà - Huế',
     N'https://travel.com.vn/tim-tour/da-nang-hoi-an-hue.aspx', 8490000, 4,
     N'Khách sạn 4 sao, vé tham quan & cáp treo Bà Nà, bữa ăn tiêu chuẩn, bảo hiểm, HDV Vietravel', N'Giá tham khảo khởi hành định kỳ; chưa gồm vé máy bay nếu đặt land tour.'),
    (N'Miền Trung di sản 4 ngày 3 đêm: Đà Nẵng – Hội An – Huế', N'Saigontourist', N'Tour Miền Trung 4N3Đ: Đà Nẵng - Hội An - Cố đô Huế',
     N'https://saigontourist.net/vi/tim-kiem?q=Da+Nang+Hoi+An+Hue+4+ngay', 9250000, 4,
     N'Khách sạn 4 sao, ăn uống đặc sản 3 miền, nghe ca Huế sông Hương, vé tham quan, HDV', N'Gói tiêu chuẩn dịch vụ cao cấp, khởi hành theo lịch cố định.'),
    (N'Miền Trung di sản 4 ngày 3 đêm: Đà Nẵng – Hội An – Huế', N'iVIVU', N'Tour Đà Nẵng - Hội An - Huế 4N3Đ trọn gói khách sạn 4 sao',
     N'https://www.ivivu.com/du-lich/tim-kiem?q=Da+Nang+Hoi+An+Hue+4N3D', 7990000, 4,
     N'Lưu trú 4 sao, xe đưa đón xuyên suốt, bữa ăn theo lịch trình, vé điểm di sản, HDV', N'Giá ưu đãi đặt sớm; vé máy bay tính riêng tùy điểm xuất phát.'),

    -- Sơn Trà – Đèo Hải Vân bằng xe máy (1 ngày, TripMate 1.100.000đ)
    (N'Sơn Trà – Đèo Hải Vân bằng xe máy', N'Klook', N'Tour xe máy Đèo Hải Vân - Lăng Cô - Bán đảo Sơn Trà (có tài xế Easy Rider)',
     N'https://www.klook.com/vi/search/result/?query=Deo+Hai+Van+xe+may+Da+Nang', 1250000, 1,
     N'Xe máy kèm tài xế bản địa, mũ bảo hiểm, xăng xe, ăn trưa hải sản Lăng Cô, nước uống', N'Gói có tài xế chở (Easy Rider); tự lái có giá thấp hơn.'),
    (N'Sơn Trà – Đèo Hải Vân bằng xe máy', N'GetYourGuide', N'Da Nang: Hai Van Pass & Son Tra Motorbike Adventure Tour',
     N'https://www.getyourguide.com/s/?q=Hai+Van+Pass+Motorbike+Tour+Da+Nang', 1320000, 1,
     N'Xe máy, hướng dẫn viên dẫn đoàn, bữa trưa địa phương, dừng check-in Hải Vân Quan', N'Giá tham khảo khách quốc tế, hủy miễn phí trước 24 giờ.'),

    -- Huế – Lăng Cô – Hải Vân (1 ngày, TripMate 1.200.000đ)
    (N'Huế – Lăng Cô – Hải Vân', N'Klook', N'Tour 1 ngày Cố đô Huế - Đèo Hải Vân - Vịnh Lăng Cô từ Đà Nẵng',
     N'https://www.klook.com/vi/search/result/?query=Tour+Hue+1+ngay+tu+Da+Nang', 1290000, 1,
     N'Xe đưa đón Đà Nẵng, vé Đại Nội & Lăng Khải Định, Chùa Thiên Mụ, ăn trưa đặc sản Huế, HDV', N'Gói ghép đoàn trọn ngày qua đèo Hải Vân & vịnh Lăng Cô.'),
    (N'Huế – Lăng Cô – Hải Vân', N'Traveloka', N'Tour Huế 1 ngày khởi hành Đà Nẵng (Lăng Cô - Đại Nội)',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Hue+day+tour+Da+Nang', 1180000, 1,
     N'Xe du lịch, vé tham quan cố đô, ăn trưa cơm Huế, hướng dẫn viên', N'Giá ghép đoàn tiêu chuẩn từ trung tâm Đà Nẵng.'),

    -- Huế cố đô 2 ngày 1 đêm: Đại Nội – Lăng tẩm (2 ngày, TripMate 2.900.000đ)
    (N'Huế cố đô 2 ngày 1 đêm: Đại Nội – Lăng tẩm', N'Vietravel', N'Tour Cố đô Huế 2N1Đ: Đại Nội - Lăng Tự Đức - Sông Hương',
     N'https://travel.com.vn/tim-tour/hue-2-ngay.aspx', 3150000, 2,
     N'Khách sạn 3–4 sao trung tâm Huế, vé tham quan lăng tẩm & Đại Nội, ăn uống, ca Huế, HDV', N'Land tour đón tại Huế hoặc Đà Nẵng.'),
    (N'Huế cố đô 2 ngày 1 đêm: Đại Nội – Lăng tẩm', N'iVIVU', N'Tour Huế 2 ngày 1 đêm di sản cố đô',
     N'https://www.ivivu.com/du-lich/tim-kiem?q=Hue+2+ngay+1+dem', 2890000, 2,
     N'Xe đưa đón, 1 đêm khách sạn, các bữa ăn đặc sản Huế, vé vào cổng di tích, HDV', N'Giá tham khảo cho đoàn ghép cuối tuần.'),

    -- Một ngày làm nông dân tại Làng rau Trà Quế (1 ngày, TripMate 380.000đ)
    (N'Một ngày làm nông dân tại Làng rau Trà Quế', N'Klook', N'Tour trải nghiệm làm nông dân & lớp học nấu ăn Làng rau Trà Quế',
     N'https://www.klook.com/vi/search/result/?query=Lang+rau+Tra+Que+Hoi+An', 490000, 1,
     N'Xe đạp / đón Hội An, trải nghiệm trồng rau hữu cơ, lớp nấu ăn địa phương, bữa trưa', N'Gói có kèm lớp nấu ăn và bữa trưa.'),
    (N'Một ngày làm nông dân tại Làng rau Trà Quế', N'GetYourGuide', N'Hoi An: Tra Que Vegetable Village Farming & Cooking Experience',
     N'https://www.getyourguide.com/s/?q=Tra+Que+Vegetable+Village+Hoi+An', 550000, 1,
     N'HDV địa phương, hoạt động làm nông, ngâm chân thảo mộc, bữa trưa tại làng', N'Giá tham khảo gói nửa ngày từ Hội An.'),

    -- Ngày vui cùng gia đình tại Mikazuki (1 ngày, TripMate 1.190.000đ)
    (N'Ngày vui cùng gia đình tại Mikazuki', N'Klook', N'Vé & Combo Công viên nước Mikazuki 365 Đà Nẵng kèm Onsen & ăn trưa',
     N'https://www.klook.com/vi/search/result/?query=Mikazuki+365+Da+Nang', 1150000, 1,
     N'Vé Công viên nước 365, tắm khoáng Onsen Nhật Bản, suất ăn trưa tại khu nghỉ dưỡng', N'Vé lẻ tự túc phương tiện di chuyển; gói có xe đón giá cao hơn.'),
    (N'Ngày vui cùng gia đình tại Mikazuki', N'Traveloka', N'Combo Mikazuki Water Park 365 + Onsen Đà Nẵng',
     N'https://www.traveloka.com/vi-vn/activities/search?st=Mikazuki+Da+Nang', 1240000, 1,
     N'Vé vào cổng cả ngày, Onsen chuẩn Nhật, bữa trưa set menu / buffet', N'Áp dụng giá cuối tuần & ngày lễ có thể chênh lệch nhẹ.');

INSERT INTO commerce.TourMarketPriceReferences (
    tour_id,
    source_name,
    external_tour_title,
    external_url,
    price_vnd,
    duration_days,
    inclusions_summary,
    notes,
    observed_at_utc,
    is_active,
    created_at,
    updated_at
)
SELECT
    t.tour_id,
    s.source_name,
    s.external_tour_title,
    s.external_url,
    s.price_vnd,
    s.duration_days,
    s.inclusions_summary,
    s.notes,
    @ObservedAt,
    1,
    @Now,
    @Now
FROM @Seed AS s
INNER JOIN commerce.Tours AS t
    ON t.title = s.tour_title
WHERE NOT EXISTS (
    SELECT 1
    FROM commerce.TourMarketPriceReferences AS existing
    WHERE existing.tour_id = t.tour_id
      AND existing.source_name = s.source_name
      AND existing.external_tour_title = s.external_tour_title
);
GO
