# POI-DETAIL-SEED — dữ liệu, cách sinh migration và ghi chép nguồn

Spec: `specs/POI-DETAIL-SEED-spec.md`. Không sửa tay file SQL sinh ra.

| File | Nội dung |
|---|---|
| `curated.json` | 25 POI: mẹo, liên hệ chính thức, sửa giờ/giá/mô tả lệch nguồn, guide; mỗi mục guide có `src` trỏ tới `sources` |
| `category-tips.json` | Mẹo chung theo `category_id`, đúng với mọi POI cùng loại |
| `snapshot/<id>.json` | `GET /api/v1/pois/{id}` production (rút gọn) — giá trị cũ và `updatedAtUtc` dùng làm điều kiện ghi. Chụp 19/12/2026; làm mới 20/12/2026 cho 5, 7, 356, 357, 358, 366 |
| `generated/guides.json` | Payload guide + evidence, dùng cho test `PoiDetailSeedGuideTests` |

```
python -B -m unittest test_build_seed_migration.py   # kiểm dữ liệu + file sinh ra còn mới
python -B build_seed_migration.py                    # sinh migration, rollback, guides.json
python -B build_seed_migration.py --check            # chỉ kiểm, exit 1 nếu lệch
```

Trước khi chạy trên Azure: lấy lại snapshot 25 POI; nếu `updatedAtUtc` đổi thì cập nhật `snapshot/` và sinh lại.

Làm mới 20/12/2026: 6 POI đổi `updatedAtUtc` sau lần chụp đầu. Chùa Cầu, Hội quán Phúc Kiến, Nhà cổ Tấn Ký
được sửa giá 0 → 80.000 và Cù Lao Chàm 0 → 100.000 lúc 2026-12-19 08:17 UTC (không qua migration); Thủy Sơn và
Bà Nà chỉ đổi `updatedAtUtc` (2026-12-20 09:43 UTC), các trường seed dùng không đổi. Seed không sửa giá bốn POI
này; Cù Lao Chàm bỏ `cost` 90.000 khỏi `curated.json` để giữ giá đã sửa trên production (chủ đồ án quyết 20/12).
Guide Cù Lao Chàm vẫn ghi phí tham quan 70.000 + môi trường 20.000 theo nguồn.
Guide: giá và "thời điểm nên đi" tự ẩn sau 30 ngày kể từ `checkedAtUtc` (theo `PoiGuideValidator`); muốn giữ thì kiểm lại nguồn và xuất bản lại trên màn quản trị guide.

---

## Ghi chép tra cứu (19/12/2026) — chỉ ghi chi tiết đọc trực tiếp trên trang nguồn

## 1 Bảo tàng Điêu khắc Chăm — nguồn chính thức chammuseum.vn (email @danang.gov.vn)
- https://chammuseum.vn/ve-tham-quan/ : 7h00–17h00 hằng ngày kể cả Lễ Tết; 60.000đ/người/lượt; ưu đãi 20.000đ cho cư dân thường trú Đà Nẵng, sinh viên/học viên; miễn: trẻ em dưới 16 tuổi & học sinh, người từ 60 tuổi (công dân VN), người khuyết tật VN, khách ngoại giao; miễn cho mọi người: mùng 1 Tết, 29/3, 10/3 âm lịch, 2/9.
- https://chammuseum.vn/noi-quy-tham-quan/ : trang phục lịch sự kín đáo; hành lý >3kg gửi; không chạm hiện vật; không ăn uống/hút thuốc trong khu trưng bày; không flash, không chân máy.
- https://chammuseum.vn/dich-vu/ : audio guide qua Wi-Fi bảo tàng tại chamaudio.com (Việt/Anh/Pháp); thuyết minh đoàn ≥15 người 07:30–11:00, 14:00–17:00, ĐT 0236 3572 935; tiếng Anh/Pháp đặt trước ≥3 ngày.
- Trang chủ: số 02 đường 2 Tháng 9; ĐT (0236) 3574801 / 3572935.
- Cảnh báo: chammuseum.danang.vn là trang công ty du lịch, KHÔNG dùng.

## 2 Bảo tàng Đà Nẵng — baotangdanang.vn (email @danang.gov.vn)
- https://baotangdanang.vn/danh-cho-du-khach/thong-tin-can-biet : cơ sở 1 (31 Trần Phú) 08h00–17h00 HẰNG NGÀY; cơ sở 2 281 Phan Bội Châu 07h30–11h30, 13h30–16h30; ĐT 0236 3886236 – 0796.544.369; Zalo 0796544369.
- DB hiện ghi nghỉ CN + T2 → SAI so với trang chính thức, sửa thành mở hằng ngày.
- Giá vé: bảng giá từ 03/7/2025 (NQ 10/2025/NQ-HĐND) chỉ có dạng ảnh, tải bị chặn → KHÔNG ghi giá vào guide, giữ estimatedVisitCost hiện tại.
- Tuổi Trẻ 31/8/2026: địa chỉ 42–44 Bạch Đằng; miễn phí ngày 2/9.

## 3 Bảo tàng Mỹ thuật Đà Nẵng — baotangdanang.vn
- 78 Lê Duẩn, 08h00–17h00 hằng ngày.
- https://baotangdanang.vn/thong-bao-gia-ve-tham-quan-bao-tang-my-thuat-da-nang : 20.000đ/người, học sinh-sinh viên 10.000đ; miễn: người dưới 18 tuổi, người từ 60 tuổi, người khuyết tật, đối tượng chính sách.

## (bổ sung 1) Tuổi Trẻ 31/8/2026: Bảo tàng Chăm có 12 bảo vật quốc gia, nhiều nhất Đà Nẵng (bàn thờ Trà Kiệu, tượng Bồ tát Tara).

## NGUỒN CHUNG: Cổng Danang Fantasticity (Sở Du lịch ĐN), đăng 22/01/2026 "Reference Ticket Prices 2026"
https://danangfantasticity.com/en/news/plan-your-da-nang-journey-2026-updated-admission-prices-for-attractions-and-tourist-sites
- Hội An phố cổ 08:00–17:00 (giờ bán vé); VN 80.000, quốc tế 120.000, trẻ 1–1,4m 50.000, dưới 1m miễn
- Mỹ Sơn 06:00–18:00; VN 100.000, quốc tế 150.000
- Cù Lao Chàm 07:00–16:00; tham quan 70.000 + phí vệ sinh đảo 20.000
- Bảo tàng Chăm 07:30–17:00 (trang bảo tàng ghi 07:00 → dùng trang bảo tàng); 60.000; cư dân & SV 20.000
- Bảo tàng Đà Nẵng 08:00–17:00; 50.000; cư dân & SV 20.000
- Bảo tàng Mỹ thuật 08:00–17:00; 20.000; SV 10.000; NCT & học sinh miễn
- Ngũ Hành Sơn – Thủy Sơn 07:00–17:00; NL 40.000; SV 10.000; dưới 6 tuổi miễn. Động Âm Phủ 20.000 riêng
- Làng rau Trà Quế 08:00–18:00; 35.000
- Làng gốm Thanh Hà 08:00–17:30; 35.000
- Rừng dừa Cẩm Thanh 08:00–18:00; 30.000 (DB ghi 150.000 → sửa, đi thúng tính riêng)
- Sun World Bà Nà 08:00–22:00; không thường trú NL 1.000.000, NCT/trẻ em 800.000; thường trú NL 650.000, NCT/trẻ 550.000
- Núi Thần Tài 08:30–17:30; NL 490.000; trẻ 245.000
- Mikazuki 09:00–19:00; ngày thường NL 350.000; cuối tuần 400.000
- Miễn phí: Hải Vân Quan, Làng đá mỹ nghệ Non Nước, Làng nước mắm Nam Ô

## Hội An — Trung tâm Bảo tồn Di sản VH thế giới Hội An (hoianworldheritage.org.vn, email @danang.gov.vn, hotline 0843 42 8888, 10B Trần Hưng Đạo)
- https://www.hoianworldheritage.org.vn/vi/news/Diem-di-tich/Chua-Cau-8.hwh : do thương nhân Nhật xây đầu thế kỷ 17; năm 1653 dựng thêm phần chùa; hai đầu cầu tượng chó và tượng khỉ bằng gỗ; không thờ Phật mà thờ Bắc Đế Trấn Võ; ít nhất sáu lần trùng tu.
- Trang tin về vé trên site này là năm 2011 → không dùng.
- VnExpress cẩm nang Hội An (cập nhật 16/4/2026) https://vnexpress.net/cam-nang-du-lich-hoi-an-4446174.html :
  vé 80.000đ/người, giá trị 24h, chọn 3 điểm như Chùa Cầu, hội quán Phúc Kiến, nhà cổ Tấn Ký; 3 tháng đầu năm lý tưởng; T4–T6 cao điểm; 3 tháng cuối năm mùa mưa; sông Hoài nhộn nhịp 18h–22h; thuyền 200.000đ/chiếc, hoa đăng 10.000đ/chiếc;
  An Bàng cách trung tâm 3km, CNN 2011 top 50 bãi biển đẹp nhất thế giới;
  Rừng dừa Bảy Mẫu: thúng 200.000đ ~1 tiếng, tối đa 2 người/thúng;
  Trà Quế: xã Cẩm Hà, cách trung tâm 3km; Thanh Hà: có từ cuối thế kỷ 15, cách phố cổ ~3km về phía tây;
  Cù Lao Chàm: ca nô từ Cửa Đại ~20 phút, vé 150.000–200.000đ/người.
- Mâu thuẫn số điểm/vé (3 hay 5) giữa các nguồn → KHÔNG ghi số điểm; chỉ ghi giá theo cổng Sở DL + "chọn vào một số di tích".
- VnExpress: Chùa Cầu trùng tu xong, khai thác lại từ 7–8/2024; bị ngập trong lũ lịch sử cuối 2025.

## 365 Mỹ Sơn — BQL Di sản VH Mỹ Sơn (mysonsanctuary.com.vn, hotline 0235.3731.309, thôn Mỹ Sơn xã Thu Bồn TP Đà Nẵng)
- https://mysonsanctuary.com.vn/tin-tuc/gio-mo-dong-cua-va-lich-bieu-dien-van-nghe.html : mở T2–CN kể cả lễ, 06:00–17:00 hè và đông; dân ca Chăm T2, T4, T6 tại dốc Tháp H lúc 9h00 và 14h45.
- https://mysonsanctuary.com.vn/tin-tuc/gia-ve-tham-quan.html : nước ngoài 150.000, Việt Nam 100.000 (gồm phí tham quan và dịch vụ). Đặt vé online mysonticketonline.vn.
- Cổng Sở DL ghi 06:00–18:00 → dùng trang BQL 06:00–17:00 (đóng sớm hơn, an toàn hơn).

## 366 Cù Lao Chàm — VnExpress cẩm nang (cập nhật 14/7/2026) https://vnexpress.net/cam-nang-du-lich-cu-lao-cham-4751193.html
- Lý tưởng T3–T8; tháng khác bão, hầu hết tàu du lịch không chạy.
- Cách cửa Đại 18km; cano 15–20 phút, 350.000đ/người.
- Phí tham quan 70.000 + môi trường & an ninh 20.000; dưới 12 tháng miễn; 1–<8 tuổi 50%.
- Hạn chế nilon/đồ nhựa; bảo vệ san hô khi lặn; lặn 200.000–1.000.000đ.
- Chùa Hải Tạng xây 1758; giếng cổ Chăm ~200 năm ở xóm Cấm; Bãi Chồng, Bãi Ông cát trắng; Bãi Làng nhiều homestay.
- Nhân Dân/VOV 2025–2026: gió cấp 5 trở lên cảng dừng tàu ra đảo; nay thuộc xã Tân Hiệp, TP Đà Nẵng.

## 7 Sun World Bà Nà Hills — https://sunworld.vn/vi/banahills/ và /gioi-thieu
- Mở cửa 08:00–22:00 (có thể thay đổi); hotline 1800 1000 / 0905 766 777; banahills@sunworld.vn
- Độ cao 1.487m; cáp treo nhiều lần xác lập kỷ lục Guinness; "khí hậu 4 mùa trong một ngày"; Cầu Vàng, Làng Pháp, khu vui chơi trong nhà, xưởng bia; Thác Thần Mặt trời, Quảng trường Nhật thực; vườn tulip, cẩm tú cầu; cách trung tâm ĐN hơn 20km.
- Giá: cổng Sở DL 2026 (NL không thường trú 1.000.000).

## 8 Núi Thần Tài — https://nuithantai.vn (Thôn Phú Túc, xã Hòa Vang; hotline/Zalo 0941 530 777)
- Tắm bùn 200.000đ/khách, tối thiểu 2 khách/bồn; tắm khoáng nóng, công viên nước, Jura Park, Đền Thần Tài, onsen Nhật, phim 9D–12D miễn phí, dòng sông lười.
- Giá vé/giờ: cổng Sở DL 2026 (08:30–17:30, NL 490.000, trẻ 245.000).

## 13 Cầu Rồng
- https://danangfantasticity.com/en/cac-cay-cau/cau-rong : dài 666m, rộng 37,5m, 6 làn xe + 2 làn đi bộ; đưa vào sử dụng 29/3/2013; dầm thép hình rồng bay hướng ra biển; phun lửa/nước 21h T6, T7, CN và dịp lễ lớn; phun lửa 2 phút rồi phun nước 3 phút.
- Tuổi Trẻ 24/8/2026 https://tuoitre.vn/cau-rong-da-nang-phun-lua-lien-tiep-6-dem-trong-dip-le-quoc-khanh-100260824164014057.htm : T6, T7, CN, 21:00; lửa 2 lượt x 9 lần, nước 3 lượt; khoảng 15 phút.
- Danang Fantasticity tin 2023: show có thể dừng trong đêm Lễ hội pháo hoa quốc tế (DIFF).
- Cầu sông Hàn quay 23h–24h tối T7, CN (nguồn tổng hợp, chưa đọc trực tiếp → không dùng).

## 338 Chùa Linh Ứng Bãi Bụt — https://danangfantasticity.com/kham-pha/chua-linh-ung-bai-but-da-nang.html (27/11/2018)
- Khởi công 4/7/2004, khánh thành 30/7/2010; tượng Quán Thế Âm dự kiến 32m, hoàn thành cao 67m; bên trong 12 tầng; đường kính tòa sen 35m; diện tích 20ha; vườn Lâm Tỳ Ni, vườn Lộc Uyển; cách trung tâm ~10km về phía đông bắc. ĐN có 3 chùa Linh Ứng (Ngũ Hành Sơn, Bà Nà, Sơn Trà).

## 344 Nhà thờ Chính Tòa — https://danangfantasticity.com/en/co-so-ton-giao/nha-tho-giao-xu-chanh-toa-da-nang-vn
- Xây 1923, cao gần 70m, linh mục Louis Vallet; Gothic; nhà thờ duy nhất xây trong nội thành thời Pháp; phía sau có hang đá Đức Mẹ mô phỏng Lộ Đức; con gà trên nóc tháp; tên chính thức từ 1963 "Giáo xứ Chánh tòa Đà Nẵng".
- Giờ lễ: trang giáo phận tải bằng JS, không đọc được → không ghi giờ lễ cụ thể; chỉ khuyên tránh giờ thánh lễ.

## 339 Chợ Hàn — https://danangfantasticity.com/en/cho-khu-mua-sam/cho-han-da-nang : 119 Trần Phú; 6h–19h00 mỗi ngày (tham khảo); chả bò, mắm, hải sản khô, trà, bánh kẹo; áo dài may lấy liền hơn nửa giờ; bún chả cá. Hotline hỗ trợ du khách ĐN: *8899 / 1022 (trang nhà thờ).
## 336/345 Biển ĐN — https://danangfantasticity.com/en/bien-vi/bien-da-nang-2 (04/05/2024): cứu hộ 4h30–19h00 hằng ngày; Mỹ Khê cách trung tâm ~2km; Non Nước gần 5km; bờ biển ĐN gần 60km. https://danangfantasticity.com/en/bien-my-khe (16/04/2026): Forbes "một trong những bãi biển quyến rũ nhất hành tinh"; luôn có cứu hộ trực.
## 341 Hải Vân — https://danangfantasticity.com/en/di-san-canh-quan/deo-hai-van-thien-ha-de-nhat-hung-quan (01/08/2025): Hải Vân Quan ở điểm cao nhất đèo gần 496m; Minh Mạng xây 1826; cổng bắc "Hải Vân Quan", cổng nam "Thiên hạ đệ nhất hùng quan"; di tích quốc gia QĐ 1531/QĐ-BVHTTDL 14/4/2017; trùng tu hoàn thành 12/2024. Hải Vân Quan miễn phí (cổng Sở DL 2026).
## 343 Cầu Tình Yêu — https://danangfantasticity.com/en/cau-tau-tinh-yeu-voi-nhung-o-khoa-dac-biet-sap-co-tai-da-nang ; https://danangfantasticity.com/en/kham-pha/timelapse-lap-dat-ca-chep-hoa-rong-tai-dhc-marina-da-nang : thuộc bến du thuyền DHC Marina, cạnh tượng Cá chép hóa Rồng; tượng cao 7,5m, gần 200 tấn, 5 khối đá cẩm thạch trắng, tạc tại làng đá Non Nước.
## 346 Làng đá Non Nước — https://danangfantasticity.com/en/nghe-thu-cong-truyen-thong-da-nang/nghe-dieu-khac-da-my-nghe-non-nuoc (13/08/2025): di sản VH phi vật thể quốc gia 2014; khởi nguồn thế kỷ 17, ông tổ Huỳnh Bá Quát (Thanh Hóa); miễn phí (cổng Sở DL).
## 5 Ngũ Hành Sơn — https://danangfantasticity.com/en/di-san-canh-quan/danh-thang-ngu-hanh-son-da-nang : Thủy, Kim, Hỏa, Thổ, Mộc Sơn; Thủy Sơn có chùa Tam Thai, chùa Linh Ứng, động Huyền Không, Vân Thông, Tàng Chơn, Vọng Giang Đài, Vọng Hải Đài; di tích quốc gia đặc biệt (bằng 20/01/2019); lễ hội Quán Thế Âm di sản phi vật thể quốc gia; có cổng 01 và 02; có thang máy (vé riêng; giá trên trang có thể cũ → không ghi giá).
## Hội An bổ sung
- Trà Quế https://www.hoianworldheritage.org.vn/vi/news/Lang-nghe/diem-tham-quan-lang-rau-tra-que-1902.hwh : hình thành thế kỷ XVI; xã Cẩm Hà, cách trung tâm phố cổ ~2,5km về phía Bắc; trải nghiệm làm nông dân trồng rau, nước hạt é. (DB "hơn 300 năm", "rong sông Cổ Cò" không có trên trang → sửa mô tả)
- Thanh Hà https://www.hoianworldheritage.org.vn/vi/news/Lang-nghe/Tham-quan-Lang-gom-Thanh-Ha-648.hwh : hình thành thế kỷ 16; cách phố cổ 3km về phía Tây Nam; xem nghệ nhân chuốt gốm, tự thử chuốt gốm.
- Rừng dừa Bảy Mẫu https://www.hoianworldheritage.org.vn/vi/news/Danh-thang/Rung-dua-7-mau-346.hwh : thôn 2 xã Cẩm Thanh, cách phố cổ ~3km phía đông; xưa ~7 mẫu dừa nước, nay gần gấp đôi; căn cứ địa cách mạng thời chiến.
- Tấn Ký https://danangfantasticity.com/en/nha-co-tan-ky (01/01/2026): cuối thế kỷ XVIII; 7 thế hệ; Việt–Trung–Nhật; mái ngói âm dương; mở T2–CN 8:00–11:30, 13:30–17:45; nằm trong vé phố cổ. Năm công nhận di tích lệch (1985 vs 1990) → bỏ.
- Phúc Kiến https://danangfantasticity.com/en/kien-truc/hoi-quan-phuc-kien (01/01/2026): 1697 thương nhân Phúc Kiến mua lại; tên Phúc Kiến hội quán từ 1757; di tích quốc gia 1990; thờ Thiên Hậu Thánh Mẫu, Thiên Lý Nhãn, Thuận Phong Nhĩ, Lục Tánh Vương Gia, Thập Nhị Bà Mụ; mô hình thuyền buồm cổ thế kỷ 19; lễ Nguyên tiêu (15/1 ÂL), vía Bà Thiên Hậu (23/3 ÂL); 7h–17h; trong vé phố cổ.
- Mỹ Sơn https://mysonsanctuary.com.vn/gioi-thieu.html : UNESCO 1999.
