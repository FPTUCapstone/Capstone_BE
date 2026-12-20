# Plan: POI-DETAIL-SEED — v1.0, ĐÃ DUYỆT 19/12/2026

Spec: `specs/POI-DETAIL-SEED-spec.md`. Mỗi task: test đỏ → code → xanh → tự rà hai lượt (đúng spec, chất lượng).

| # | Task | File | Kiểm chứng | Xong khi |
|---|---|---|---|---|
| T1 | Baseline | — | `dotnet build TripMate.slnx -c Release`; test như CI | Build/test xanh trên develop sạch |
| T2 | Dữ liệu + ghi chép nguồn | `database/poi-enrichment/poi-detail-seed/{curated.json,category-tips.json,snapshot/*.json,README.md}` | Rà tay với README | Mỗi chi tiết có URL đã đọc |
| T3 | Kiểm dữ liệu (Python, test trước) | `build_seed_migration.py`, `test_build_seed_migration.py` | `python -I -m unittest test_build_seed_migration.py` | Bắt mục thiếu nguồn, URL sai, mẹo quá dài, điện thoại sai, `<>` |
| T4 | Sinh payload guide + test C# validator (test trước) | `generated/guides.json`; `tests/TripMate.Application.UnitTests/.../PoiDetailSeedGuideTests.cs` | `dotnet test --filter PoiDetailSeedGuideTests` | Mọi mục qua `ToPublic` lúc 2026-12-19, không bị lọc |
| T5 | Test SQL Server (đỏ) | `tests/TripMate.Api.IntegrationTests/PointsOfInterest/PoiDetailSeedMigrationSqlServerTests.cs` | `--filter PoiDetailSeedMigration` | Đỏ vì chưa có migration |
| T6 | Sinh migration + rollback | `database/migrations/20261219_poi_detail_curated_seed.sql`, `rollback/…` | T5 xanh; `sqlcmd` parse | Đủ 6 ca của spec §6.3 |
| T7 | Xác minh tổng | — | build Release, test như CI, `Category=SqlServer` lọc POI, `dotnet format --verify-no-changes` | Xanh; khôi phục file golden nếu bị ghi đè |
| T8 | Bàn giao | handoff ở workspace | — | Trình chủ đồ án: merge / PR / giữ / bỏ |

Cần chủ đồ án: bật `MSSQL$MSSQLSERVER01` (PowerShell Admin: `net start MSSQL$MSSQLSERVER01`) để chạy T5–T7.
Sau merge: snapshot lại 25 POI ngay trước khi chạy; nếu `updated_at` đổi thì sinh lại migration; dry run workflow rồi mới chạy thật.
