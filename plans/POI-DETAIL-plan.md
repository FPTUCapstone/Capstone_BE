# Kế hoạch triển khai · SQL/API

Theo thứ tự PLAN.md tại POI_DETAIL. A = src/TripMate.Application/Features/PointsOfInterest, C = src/TripMate.Api/Controllers/V1. Mỗi bước viết test đỏ trước, chạy dotnet test TripMate.slnx --filter FullyQualifiedName~PointsOfInterest và toàn bộ solution sau khi sửa.

| Task | Tệp | Đạt khi |
|---|---|---|
| T03–04 | POI_DETAIL/audit.sql | Đọc metadata trước, đối chiếu Active, khóa và quan hệ UAT |
| T05 | C/PublicPointsOfInterestController.cs, A/Categories/GetPoiCategoriesQueryHandler.cs, tests/TripMate.Api.IntegrationTests/PointsOfInterest/GetPoiCategoriesEndpointTests.cs | loại ngoài top 100 có mặt, tổng đúng, một GROUP BY |
| T07–08 | A/Guide/PoiGuideDto.cs, A/Guide/PoiGuideValidator.cs | fixture cũ, đủ, sai schema, giá, URL và nguồn |
| T09 | database/tripmate_schema_v7.sql, database/migrations/20261215_poi_guide.sql và rollback/20261215_poi_guide.sql, src/TripMate.Domain/Entities/PoiGuide{Revision,Evidence}.cs, src/TripMate.Infrastructure/Persistence/Configurations/PoiGuide{Revision,Evidence}Configuration.cs, src/TripMate.Application/Common/Interfaces/IApplicationDbContext.cs | sqlcmd -b trên DB thử mới và v7, lặp 2 lần, kiểm FK và rollback |
| T10 | A/Detail/PoiDetailDto.cs, A/Detail/GetPoiDetailQueryHandler.cs, GetPoiDetailEndpointTests.cs, GetPoiDetailQueryHandlerTests.cs | 404, hết hạn, không lộ nháp, query hữu hạn |
| T11 | C/PoiGuideController.cs, A/Guide/PoiGuideCommands.cs, A/Guide/GetPoiGuideQuery.cs | ma trận lỗi, hai người lưu, lỗi giữa giao dịch và retry |
| T12–13 | database/poi-enrichment/guide_import.py, test_guide_import.py | python -m unittest discover database/poi-enrichment, dry-run 345, đổi version bị chặn |
| T19–21 | A/Detail/GetPoiDetailQueryHandler.cs, A/Detail/GetPoiRelatedQuery.cs, tests/TripMate.Application.UnitTests/Features/Scheduling/PlanningPoiEligibilityTests.cs | review đúng aggregate, lọc catalogue, lịch và ngân sách trước sau giống nhau |

T22–26 chạy dotnet build TripMate.slnx, dotnet test TripMate.slnx và SQL integration riêng. Đối chiếu pilot, p95, rollback và manifest trước từng lô. Chỉ triển khai khi được duyệt.
T09 cập nhật cả src/TripMate.Infrastructure/Persistence/ApplicationDbContext.cs.

## Google Maps
1. Kiểm tra CID bằng SELECT. Thêm test vào UpdatePoiContactTests, UpdatePoiContactEndpointTests và migration SQL. Giữ tương thích client cũ.
2. Cập nhật schema v7, migration, rollback, PointOfInterest, EF config, Contact, AdminDetail và Detail. Chạy dotnet test cho POI và migration trên SQL tạm. Không ghi production.
