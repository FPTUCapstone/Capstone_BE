# UC-10 chuyến nhiều ngày, PR 1: kế hoạch migration

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (làm trong phiên này) to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Thêm schema cho chuyến nhiều ngày lên database, chưa có code nào đọc hay ghi nó.

**Architecture:** Một file migration cộng thêm, chạy lại được, kèm rollback và cập nhật `tripmate_schema_v7.sql`. Kiểm chứng bằng test SQL Server. Không đổi một file nào trong `src/`.

**Tech Stack:** SQL Server, xUnit + `SqlServerTestDatabase`, GitHub workflow `db-migrate`.

**Spec:** `specs/UC-10-multi-day-trips-spec.md`, mục 6 và 9.

## Global Constraints

- Database-First: không dùng EF migration.
- Chỉ cộng thêm: bảng mới, cột rỗng được trên bảng cũ. Bản BE đang chạy phải hoạt động y như trước trên schema mới.
- Không sửa file migration đã áp dụng.
- Tên constraint và index trong file schema và migration giống hệt nhau.
- File `.cs` xuống dòng LF, không có dòng trống cuối file.
- Không in hoặc ghi vào file mật khẩu SQL Server.
- Migration lên Azure chỉ qua `db-migrate.yml`, không chạy `sqlcmd` ghi bằng tay.

## Review Focus

1. CHECK ra UNKNOWN thì SQL Server cho qua: `trip_id` có giá trị mà `day_no` rỗng phải bị từ chối (Task 2).
2. Database đã có dữ liệu: request, lịch và nhóm cũ giữ nguyên, hai cột mới rỗng, constraint ở trạng thái tin cậy (Task 4).
3. `apply-schema.sh` chạy lại mọi migration mỗi lần khởi động: chạy hai lần không lỗi (Task 4).
4. Lịch đơn đang có thể có nhiều nhóm Active (tạo nhóm không kiểm tra): ràng buộc mới không được đụng tới (Task 3).
5. Cột `social.TravelGroups.status` chỉ có từ migration UC-21, không có trong file schema: index có lọc theo `status` chỉ nằm trong migration (Task 3, 4).

## File

| File | Việc |
| --- | --- |
| Create `database/migrations/20261213_uc10_multi_day_trips.sql` | Migration |
| Create `database/migrations/rollback/20261213_uc10_multi_day_trips.sql` | Rollback |
| Modify `database/tripmate_schema_v7.sql` | `planning.Trips` đặt trước `planning.SchedulingRequests`; cột mới trên hai bảng cũ |
| Create `tests/TripMate.Api.IntegrationTests/Infrastructure/MultiDayTripsMigrationSqlServerTests.cs` | Test |

Không cần sửa `.csproj`: `SqlServerTestDatabase.CreateAsync()` tự áp mọi file trong `database/migrations/`, và test đọc file migration qua `SqlServerTestDatabase.DefaultMigrationsDirectory()`.

## Cách chạy test

```bash
docker compose up -d sqlserver
# TRIPMATE_SQLSERVER_TEST_CONNECTION: Server=localhost,14330;User Id=sa;TrustServerCertificate=True; mật khẩu lấy từ .env cục bộ
dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~MultiDayTripsMigrationSqlServerTests"
```

Thiếu biến môi trường thì test bị bỏ qua mà không báo lỗi, nên mỗi lần chạy phải thấy `Skipped: 0`. Docker Desktop hiện đang tắt; cần bật trước Task 1.

Mọi test dùng `[SqlServerFact]` hoặc `[SqlServerTheory]`, `[Trait("Category", "SqlServer")]` và `[Collection(nameof(TripMateApiFactory))]`, theo mẫu `GroupLeaveMigrationSqlServerTests`.

---

### Task 1: Bảng `planning.Trips`

**Files:** migration, file schema, file test (tạo mới cả ba phần đầu).

**Interfaces:**
- Produces: `planning.Trips(trip_id BIGINT IDENTITY)`; test helper `Task<long> InsertTravelerAsync(SqlServerTestDatabase)` và `Task<long> InsertTripAsync(SqlServerTestDatabase, long travelerId, int dayCount = 3, Guid? key = null)` (mặc định `status = 'Completed'`).

- [ ] **Step 1: Viết test**
  - `Trips_DayCount_AllowsTwoToFourOnly` (theory): 2, 3, 4 lưu được; 1, 5 ném `SqlException`.
  - `Trips_RejectsSameTravelerAndKeyTwice`: cùng khách cùng key ném lỗi; khách khác cùng key lưu được.
  - `Trips_Reservation_OwnerAndLeaseExistOnlyWhileProcessing` (theory): `Processing` có owner, lease, attempt 1 → được; `Processing` thiếu owner hoặc lease → lỗi; `Completed` còn owner → lỗi; `status = 'Pending'` → lỗi.
  - `Trips_Defaults`: bỏ trống thì `time_zone_id = 'Asia/Ho_Chi_Minh'`, `mandatory_poi_ids_json = '[]'`, `generation_attempt = 0`, `created_at` có giá trị.
- [ ] **Step 2: Chạy, mong đợi FAIL** với `Invalid object name 'planning.Trips'`, `Skipped: 0`.
- [ ] **Step 3: Viết DDL** (cùng nội dung ở migration, trong `IF OBJECT_ID(...) IS NULL`, và ở file schema)

```sql
CREATE TABLE planning.Trips (
    trip_id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Trips PRIMARY KEY,
    traveler_user_id   BIGINT NOT NULL CONSTRAINT FK_Trips_Traveler REFERENCES dbo.Users(user_id),
    title              NVARCHAR(200) NULL,
    start_date         DATE NOT NULL,
    day_count          INT NOT NULL CONSTRAINT CK_Trips_DayCount CHECK (day_count BETWEEN 2 AND 4),
    time_zone_id       VARCHAR(100) NOT NULL CONSTRAINT DF_Trips_TimeZoneId DEFAULT 'Asia/Ho_Chi_Minh',
    lodging_poi_id     BIGINT NULL CONSTRAINT FK_Trips_LodgingPoi REFERENCES catalog.POIs(poi_id),
    budget             DECIMAL(12,2) NULL,
    mandatory_poi_ids_json NVARCHAR(500) NOT NULL CONSTRAINT DF_Trips_MandatoryPoiIds DEFAULT (N'[]'),
    idempotency_key    UNIQUEIDENTIFIER NOT NULL,
    request_hash       CHAR(64) NOT NULL,
    status             VARCHAR(12) NOT NULL
        CONSTRAINT CK_Trips_Status CHECK (status IN ('Processing','Completed','Failed')),
    generation_owner_id UNIQUEIDENTIFIER NULL,
    generation_lease_expires_at DATETIME2 NULL,
    generation_attempt INT NOT NULL CONSTRAINT DF_Trips_GenerationAttempt DEFAULT 0,
    failure_code       VARCHAR(100) NULL,
    failure_message    NVARCHAR(500) NULL,
    created_at         DATETIME2 NOT NULL CONSTRAINT DF_Trips_CreatedAt DEFAULT SYSUTCDATETIME(),
    completed_at       DATETIME2 NULL,
    CONSTRAINT UQ_Trips_Traveler_Key UNIQUE (traveler_user_id, idempotency_key),
    CONSTRAINT CK_Trips_GenerationReservation CHECK (
        (status = 'Processing' AND generation_owner_id IS NOT NULL
            AND generation_lease_expires_at IS NOT NULL AND generation_attempt > 0)
        OR (status <> 'Processing' AND generation_owner_id IS NULL
            AND generation_lease_expires_at IS NULL AND generation_attempt >= 0))
);
```

Migration mở đầu như `20261025_uc21_group_leave_lifecycle.sql`: `SET XACT_ABORT ON; BEGIN TRANSACTION;`, `THROW 51213` nếu thiếu `dbo.Users`, `catalog.POIs`, `planning.SchedulingRequests` hoặc cột `social.TravelGroups.status`; một giao dịch trải qua các batch `GO`, `COMMIT` ở cuối.

- [ ] **Step 4: Chạy, mong đợi PASS**, `Skipped: 0`.
- [ ] **Step 5: Commit** `feat(db): add planning.Trips for multi-day trips`

### Task 2: `trip_id`, `day_no` trên `planning.SchedulingRequests`

**Interfaces:**
- Consumes: `InsertTravelerAsync`, `InsertTripAsync`.
- Produces: helper `Task<long> InsertRequestAsync(SqlServerTestDatabase, long travelerId, long? tripId, int? dayNo)`.

- [ ] **Step 1: Viết test**
  - `SchedulingRequests_TripDayLink` (theory, tham số `hasTrip, dayNo, accepted`): `(false, null, true)`, `(false, 1, false)`, `(true, null, false)`, `(true, 0, false)`, `(true, 1, true)`, `(true, 4, true)`, `(true, 5, false)`.
  - `SchedulingRequests_OneRequestPerTripDay`: hai request cùng `(trip, 1)` → lỗi; nhiều request `(null, null)` → được.
- [ ] **Step 2: Chạy, mong đợi FAIL** với `Invalid column name 'trip_id'`.
- [ ] **Step 3: Viết DDL**: cột `trip_id BIGINT NULL`, `day_no INT NULL`, rồi trong batch sau:

```sql
CONSTRAINT FK_SchedulingRequests_Trip FOREIGN KEY (trip_id) REFERENCES planning.Trips(trip_id)
CONSTRAINT CK_SchedulingRequests_TripDay CHECK (
    (trip_id IS NULL AND day_no IS NULL)
    OR (trip_id IS NOT NULL AND day_no IS NOT NULL AND day_no BETWEEN 1 AND 4))
CREATE UNIQUE INDEX UX_SchedulingRequests_Trip_Day
    ON planning.SchedulingRequests(trip_id, day_no) WHERE trip_id IS NOT NULL;
```

Trong migration: thêm FK và CHECK bằng `ALTER TABLE ... ADD`, mỗi thứ có `IF NOT EXISTS` theo tên.

- [ ] **Step 4: Chạy, mong đợi PASS**, `Skipped: 0`.
- [ ] **Step 5: Commit** `feat(db): link scheduling requests to a trip day`

### Task 3: `trip_id` trên `social.TravelGroups`

- [ ] **Step 1: Viết test**
  - `TravelGroups_OneActiveGroupPerTrip`: nhóm Active thứ hai cùng `trip_id` → lỗi; đóng nhóm đầu (`status = 'Closed'`, `closed_at`) thì tạo được nhóm Active mới.
  - `TravelGroups_WithoutTrip_KeepSeveralActiveGroups`: hai nhóm Active cùng `itinerary_id`, `trip_id` rỗng → được.
- [ ] **Step 2: Chạy, mong đợi FAIL** với `Invalid column name 'trip_id'`.
- [ ] **Step 3: Viết DDL**: `trip_id BIGINT NULL`, `FK_TravelGroups_Trip` (cả hai file); index chỉ trong migration:

```sql
CREATE UNIQUE INDEX UX_TravelGroups_Trip_Active
    ON social.TravelGroups(trip_id) WHERE trip_id IS NOT NULL AND status = 'Active';
```

- [ ] **Step 4: Chạy, mong đợi PASS**, `Skipped: 0`.
- [ ] **Step 5: Commit** `feat(db): allow one active travel group per trip`

### Task 4: Nâng cấp database cũ và rollback

**Interfaces:** Consumes mọi helper ở trên. `database.ExecuteScriptAsync(path)` chạy một file SQL.

- [ ] **Step 1: Viết test**
  - `Migration_OnExistingRows_KeepsThem_AndIsSafeToRerun`: chạy rollback để về schema cũ, chèn một request, một lịch, một nhóm, chạy migration hai lần. Kỳ vọng: số dòng giữ nguyên, `trip_id` và `day_no` rỗng; `FK_SchedulingRequests_Trip`, `CK_SchedulingRequests_TripDay`, `FK_TravelGroups_Trip` có `is_disabled = 0` và `is_not_trusted = 0`.
  - `Rollback_RemovesTripObjects_AndIsSafeToRerun`: chạy rollback hai lần; `OBJECT_ID('planning.Trips')` và `COL_LENGTH` của ba cột đều NULL.
  - `Rollback_RefusesWhileTripsExist`: có một dòng `Trips` thì rollback ném lỗi và bảng còn nguyên.
  - `SchemaFile_AloneCreatesTripObjects`: `CreateEmptyAsync()` + `DefaultSchemaPath()`; `planning.Trips`, ba cột và `UX_SchedulingRequests_Trip_Day` tồn tại.
- [ ] **Step 2: Chạy, mong đợi FAIL** vì chưa có file rollback.
- [ ] **Step 3: Viết rollback** theo mẫu `rollback/20261212_uc10_draft_overflow.sql` (idempotent, một giao dịch). `THROW 51214` nếu `planning.Trips` còn dòng nào. Thứ tự gỡ: index và FK, cột của `TravelGroups`; index, CHECK, FK, cột của `SchedulingRequests`; bảng `Trips`.
- [ ] **Step 4: Chạy cả class, mong đợi PASS**, `Skipped: 0`.
- [ ] **Step 5: Commit** `feat(db): add rollback for the multi-day trips migration`

### Task 5: Kiểm tra toàn bộ

- [ ] **Step 1:** `dotnet build TripMate.slnx` → 0 lỗi.
- [ ] **Step 2:** `dotnet test TripMate.slnx --filter "Category=SqlServer"` → 0 failed (khoảng 8 phút; test cần Redis được bỏ qua).
- [ ] **Step 3:** `dotnet test TripMate.slnx` → 0 failed, rồi `git checkout -- tests/TripMate.Application.UnitTests/Features/Scheduling/Golden`.
- [ ] **Step 4:** `git diff --stat origin/develop` chỉ có bốn file ở mục File, cộng spec và plan; không có file nào trong `src/`.
- [ ] **Step 5:** Báo kết quả cho người dùng, chờ đồng ý rồi mới push và mở PR.

## Sau khi mở PR (mỗi bước cần người dùng đồng ý)

1. PR vào `develop`, gắn nhãn `migration-coordinated` (đủ ba điều kiện ở CONTRIBUTING.md "Database migrations").
2. Người dùng merge, rồi chạy `db-migrate` trên `develop` với `dry_run=true`.
3. Đọc kế hoạch trong log: chỉ `20261213_uc10_multi_day_trips.sql` được `apply`. Có file khác `apply` hoặc `BLOCKED` thì dừng và xem lại.
4. Chạy `dry_run=false`.
5. Kiểm tra trên Azure bằng `SELECT` chỉ đọc (bảng, ba cột, hai index, dòng trong `dbo.SchemaMigrations`), và `/health` cùng log Railway không có lỗi.