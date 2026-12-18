# Database TripMate — Hướng dẫn Setup & Chạy trên Docker

Thư mục này chứa schema vật lý chính thức của TripMate (`tripmate_schema_v7.sql`) và script để
áp schema đó vào container SQL Server. Đọc kỹ trước khi đụng vào database.

## 1. Thư mục này có gì

| File                       | Vai trò                                                                                                                                                                                                                                                                                               |
| -------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `tripmate_schema_v7.sql` | Toàn bộ DDL: 8 schema (`dbo`, `catalog`, `commerce`, `planning`, `trip`, `payment`, `commercial`, `social`), 64 bảng, seed data cho `SystemConfigs` và `Messages` (130 message thật từ SRS §5.3, MSG01–MSG130).                                                           |
| `migrations/*.sql`       | Các nâng cấp cộng thêm, idempotent cho database đang ở v7. TM-70 thêm dữ liệu tìm kiếm Tour; TM-206 thêm `commerce.TourMedia`; TM-207 thêm alt text, upload-idempotency và cleanup-outbox metadata cho Cloudinary. Không migration nào lưu raw image binary hoặc credential. |
| `apply-schema.sh`        | Tạo `TripMateDb` nếu chưa có, áp full schema cho DB trống, rồi luôn chạy các migration idempotent. Với DB đã có v7, script bỏ qua full schema nhưng vẫn chạy migration; DB cũ hơn v7 vẫn bị chặn rõ ràng. |

## 2. Yêu cầu trước khi bắt đầu

- Đã cài [Docker Desktop](https://www.docker.com/products/docker-desktop/) và **đang mở/chạy**
  (icon cá voi ở khay hệ thống chuyển sang trạng thái "Running").
- Đã clone repo `Capstone_BE`.
- Chưa có gì khác cần cài thêm — không cần cài SQL Server, sqlcmd, hay `dotnet-ef` để chạy DB.

Kiểm tra Docker đã sẵn sàng chưa:

```bash
docker info
```

Nếu lệnh trên báo lỗi kiểu "cannot connect to the Docker daemon" → mở ứng dụng Docker Desktop lên,
đợi vài chục giây tới khi icon chuyển "Running" rồi thử lại.

## 3. Bắt đầu nhanh (khuyên dùng — tự động hoàn toàn)

```bash
cd Capstone_BE
cp .env.example .env      # chỉ làm 1 lần đầu tiên, chỉnh giá trị nếu cần
docker compose up -d
```

Chỉ vậy thôi. `docker compose` sẽ tự khởi động lần lượt theo đúng thứ tự phụ thuộc:

1. **`sqlserver`** — container SQL Server 2022, chờ tới khi healthy (healthcheck tự ping DB).
2. **`db-init`** — chạy `apply-schema.sh` đúng 1 lần rồi thoát (exit code 0 = thành công). Bước
   này chỉ chạy sau khi `sqlserver` đã healthy.
3. **`api`** — chỉ khởi động sau khi `db-init` báo thành công.

Nói cách khác, bạn không cần tự canh thời gian chờ SQL Server khởi động rồi mới chạy API — Compose
lo hết phần đó.

Kiểm tra mọi thứ đã lên đúng:

```bash
docker compose ps                 # cả 3 service phải "Up" (db-init sẽ show "Exited (0)")
docker compose logs db-init       # phải thấy "Schema applied successfully."
curl http://localhost:5000/health # phải trả {"status":"healthy"}
```

Chạy `docker compose up -d` lần thứ 2 trở đi, `db-init` sẽ in ra
`TripMate schema (v7) already present — skipping.` rồi chạy lại các file trong `migrations/`.
Đây là điều **bình thường**: migration bắt buộc idempotent nên không nhân đôi cột/constraint.

Nếu DB đang có bản **cũ hơn v7** (ví dụ bạn đã chạy stack này từ trước khi có v7), `db-init` sẽ
**báo lỗi và dừng lại** thay vì âm thầm bỏ qua hoặc chạy đè gây lỗi "object already exists" — làm
việc với data owner để backup và lập migration từ version thực tế. **Không reset volume** để vượt lỗi.

## 4. Áp schema thủ công (không cần restart cả stack)

Dùng `db-init` để tạo DB trống hoặc nâng cấp DB đã có v7; script tự chọn full schema hay migration:

```bash
docker compose run --rm db-init
```

Chỉ nếu **TripMateDb hoàn toàn trống** và bạn chủ động khởi tạo thủ công, có thể chạy full schema
bằng `sqlcmd` bên trong container. **Không chạy lại file full schema trên DB có bảng/dữ liệu**:

```bash
docker compose exec sqlserver bash -lc \
  '/opt/mssql-tools18/bin/sqlcmd -b -V 11 -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d TripMateDb -i /scripts/tripmate_schema_v7.sql'
```

Nếu database đã có v7 và chỉ cần nâng cấp TM-70, chạy đúng migration (không chạy lại full schema):

```bash
docker compose exec sqlserver bash -lc \
  '/opt/mssql-tools18/bin/sqlcmd -b -V 11 -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d TripMateDb -i /scripts/migrations/20260915_add_tour_search_fields.sql'
```

Migration TM-70 sẽ dừng và rollback nếu `base_price` cũ có phần lẻ hoặc bảng/index/constraint cùng tên
đang có shape khác. Phải audit và phối hợp data owner; không sửa bằng cách làm tròn âm thầm.
`Tours.destination` do bản nháp cũ thêm (nếu có) được giữ lại để không mất dữ liệu nhưng API mới
**không đọc cột này**. Việc gắn vùng cho tour cũ là thao tác backfill nghiệp vụ riêng, không tự suy
đoán từ tên tour, điểm hẹn hoặc POI.

Để nâng cấp database đã có TM-206 sang persistence contract TM-207, backup/snapshot trước rồi chạy
`migrations/20260927_add_tour_media_management.sql`. Migration backfill `alt_text = N'Tour image'`
chỉ cho row TM-206 cũ, sau đó chuyển cột về `NOT NULL`; upload mới phải cung cấp alt text hợp lệ ở
application workflow. Migration cũng thêm unique provider ID, bảng upload-idempotency và cleanup
outbox, có thể chạy lại, và rollback toàn transaction khi gặp object cùng tên sai shape. Giới hạn
10 active images vẫn thuộc application workflow, không phải SQL count/CHECK constraint.

### Nếu TripMateDb đang chạy trên cloud

Các lệnh `docker compose` ở trên chỉ áp dụng cho SQL Server container của repo; **không tự
động nâng cấp cloud DB**. Sau khi backup/snapshot cloud DB và xác nhận chính xác server, database,
quyền DDL và phiên bản schema v7, data owner kiểm tra giá lẻ và danh sách tour chưa gắn vùng:

```sql
SELECT tour_id, base_price FROM commerce.Tours
WHERE base_price <> FLOOR(base_price);

SELECT t.tour_id, t.title
FROM commerce.Tours AS t
WHERE NOT EXISTS (
    SELECT 1 FROM commerce.TourDestinations AS td WHERE td.tour_id = t.tour_id
);
```

Truy vấn thứ hai chỉ chạy **sau migration**. Migration phải được thử trên bản sao DB cloud
trước, rồi mới áp đúng file `migrations/20260915_add_tour_search_fields.sql` lên cloud DB qua
công cụ SQL đã được cấp quyền. Không chạy `tripmate_schema_v7.sql` trên DB có dữ liệu; không
chạy `docker compose down -v`. Migration có thể chạy lại nhưng **không backfill tự động**. Sau đó
data owner tạo danh mục vùng và mapping `tour_id → destination_id, sequence_no` đã được duyệt,
kiểm tra tìm Đà Nẵng/Hội An trên dữ liệu thật; tour chưa gắn vùng vẫn hiện khi không lọc nhưng
không xuất hiện khi lọc điểm đến. Không lưu credential/connection string trong repo hoặc ticket.

Cờ `-I` quan trọng: nó bật `QUOTED_IDENTIFIER` cho session. Thiếu cờ này, 4 unique/filtered index
trong script (`UX_Users_Email`, `UX_Users_Phone`, `UX_Itineraries_ShareToken`,
`UX_TicketQrCodes_OneActivePerTicket`) sẽ tạo lỗi `Msg 1934` — `sqlcmd` mặc định tắt setting này,
khác với SSMS tự bật sẵn. `apply-schema.sh` đã có sẵn cờ này rồi; chỉ cần quan tâm nếu bạn tự gõ
`sqlcmd` tay.

## 5. Làm sạch lại từ đầu (chỉ DB test có thể bỏ)

```bash
docker compose down -v   # -v = xoá luôn volume dữ liệu SQL Server — MẤT HẾT DATA hiện có
docker compose up -d
```

⚠️ `-v` xoá vĩnh viễn volume `tripmate-sqlserver-data` — **không dùng để nâng cấp schema hoặc xử lý
lỗi migration trên DB có dữ liệu cần giữ**. Chỉ thực hiện với DB test/disposable đã xác nhận đúng
volume và có quyền xoá. Nếu chỉ muốn dừng container mà giữ data, dùng `docker compose down`
(không có `-v`) hoặc `docker compose stop`.

## 6. Xác minh schema đã lên đúng

```bash
docker compose exec sqlserver bash -lc \
  '/opt/mssql-tools18/bin/sqlcmd -b -V 11 -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d TripMateDb -Q "SELECT s.name AS schema_name, COUNT(*) AS tables FROM sys.tables t JOIN sys.schemas s ON t.schema_id = s.schema_id GROUP BY s.name ORDER BY s.name;"'
```

Kết quả theo schema hiện tại: `catalog` (9), `commerce` (17), `commercial` (4), `dbo` (11),
`payment` (4), `planning` (3), `social` (8), `trip` (8) — tổng 64 bảng.

Kiểm tra riêng bảng message catalog đã có đủ 130 message thật (không phải 5 dòng placeholder cũ):

```bash
docker compose exec sqlserver bash -lc \
  '/opt/mssql-tools18/bin/sqlcmd -b -V 11 -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d TripMateDb -Q "SELECT COUNT(*) AS total_messages FROM dbo.Messages;"'
```

Kết quả kỳ vọng: `130`.

## 7. Kết nối bằng công cụ GUI (Azure Data Studio / DBeaver / SSMS)

Nếu muốn xem/duyệt dữ liệu bằng tay thay vì `sqlcmd`, dùng thông tin kết nối sau (giá trị mặc định
lấy từ `.env.example`, chỉnh lại nếu bạn đổi trong `.env`):

| Trường                           | Giá trị                                                                    |
| ---------------------------------- | ---------------------------------------------------------------------------- |
| Server / Host                      | `localhost`                                                                |
| Port                               | `14330` (giá trị `DB_HOST_PORT` trong `.env`, không phải `1433`) |
| Authentication                     | SQL Login                                                                    |
| User                               | `sa`                                                                       |
| Password                           | giá trị `SA_PASSWORD` trong `.env` (xem `.env.example`)     |
| Database                           | `TripMateDb`                                                               |
| Encrypt / Trust server certificate | Bật "Trust server certificate" (container dùng self-signed cert)           |

Container phải đang chạy (`docker compose ps` thấy `sqlserver` là `Up`) thì mới kết nối được.

## 8. Các lỗi thường gặp

| Triệu chứng                                                                                                                                                                            | Nguyên nhân & cách xử lý                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                    |
| ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `docker compose up` báo "cannot connect to the Docker daemon"                                                                                                                         | Docker Desktop chưa mở. Mở app lên, đợi icon "Running" rồi chạy lại.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                    |
| `sqlserver` mãi không "Healthy", `db-init` không bao giờ chạy                                                                                                                   | Port`14330` (giá trị `DB_HOST_PORT`) trên máy bạn đang bị chương trình khác chiếm. Đổi `DB_HOST_PORT` trong `.env` sang port khác.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                        |
| Chạy code local (`dotnet run`, ngoài Docker) gọi API bị lỗi 500, log báo `Login failed for user 'sa'` — trong khi `db-init` log lại báo áp schema **thành công** | Đây**không phải sai mật khẩu**. Máy bạn có SQL Server cài native (Windows service `sqlservr.exe`) đang chiếm sẵn port `1433` trên host — kiểm tra bằng `netstat -ano \| findstr :1433`, nếu thấy 2 dòng LISTENING là đúng tình huống này. `db-init` connect qua mạng nội bộ Docker (`sqlserver,1433`) nên không bị ảnh hưởng, nhưng `dotnet run` chạy trên host lại nối nhầm vào SQL Server native đó thay vì container. Repo đã mặc định map SQL Server container ra port `14330` (không phải `1433`) đúng để tránh việc này — kiểm tra `ConnectionStrings:Default` trong `appsettings.Development.json` có đang trỏ đúng `localhost,14330` không, và `.env` có `DB_HOST_PORT=14330` khớp với nó không. |
| `db-init` báo lỗi `Msg 1934` khi tạo index                                                                                                                                        | Đang tự chạy`sqlcmd` tay mà quên cờ `-I` (xem mục 4) — `apply-schema.sh` đã tự có cờ này nên không gặp lỗi này nếu chạy qua script.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                   |
| Sửa `tripmate_schema_v7.sql` rồi chạy `docker compose up -d` mà không thấy áp lại | Full schema chỉ chạy với DB trống. DB đã có v7 cần migration SQL additive/idempotent tương ứng; cập nhật full schema và migration trong cùng thay đổi. Không reset volume có dữ liệu để áp thay đổi. |
| `db-init` báo lỗi "has an older schema version applied" | Script chủ động dừng để tránh ghi đè schema cũ. Giữ nguyên volume; nhờ data owner xác định version, backup và lập migration phù hợp. Không dùng migration TM-70/v7 trực tiếp trên v6. |
| Trên Windows, sau khi sửa`apply-schema.sh` thì chạy báo lỗi khó hiểu trong container                                                                                           | Editor lưu file với line ending CRLF thay vì LF, script Linux không chạy được. Repo đã có`.gitattributes` ép LF cho `.sh`/`.sql` — đảm bảo bạn không tắt/bypass nó, và nếu tự tạo file `.sh` mới nhớ lưu LF.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                  |
| Muốn xem log chi tiết một service                                                                                                                                                     | `docker compose logs -f <tên-service>` (ví dụ `docker compose logs -f sqlserver`, `docker compose logs -f api`).                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                        |
| Muốn dừng hẳn mà giữ data để hôm sau chạy tiếp                                                                                                                                 | `docker compose stop` (khác với `down -v` — không xoá container lẫn volume).                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |

## 9. ⚠️ Quan trọng — đây là Database-First, không dùng EF Core migrations

`tripmate_schema_v7.sql` là **nguồn chân lý của DB tạo mới**; `migrations/*.sql` là đường nâng cấp
được kiểm thử cho DB v7 đang tồn tại. Cả hai phải được cập nhật cùng một thay đổi. `TripMate.Infrastructure` map
thủ công vào đó — `Domain/Entities/User.cs`, `RefreshToken.cs`, và các class
`IEntityTypeConfiguration<T>` trong `Persistence/Configurations/` phản ánh đúng từng cột của
`dbo.Users` và `dbo.RefreshTokens` (tên cột snake_case, khoá `BIGINT`, mọi cột `DATETIME2` được
map qua `AsUtcDateTime2()`).

Repo có SQL scripts trong `database/migrations/`, nhưng **không có EF Core `Migrations`** và
không nên thêm EF migrations — **tuyệt đối không chạy
`dotnet ef migrations add` hay `dotnet ef database update`** trong project này. Khi cần đổi bảng
hoặc thêm bảng mới: sửa/thêm file `.sql` ở đây trước, rồi mới cập nhật tay `Domain` entity và
configuration tương ứng cho khớp. Xem `AGENTS.md` để biết đầy đủ quy tắc, gồm 2 lỗi dễ dính đã gặp
và fix (đều đã verify thật trên schema này, trên chính Docker Compose stack này, và trên database
thật — không phải đoán):

- `DATETIME2` không có offset, nên property `DateTimeOffset` bắt buộc phải qua `AsUtcDateTime2()`,
  nếu không `SqlClient` sẽ ném `InvalidCastException` khi đọc lại.
- Khoá `BIGINT IDENTITY` vẫn còn là giá trị mặc định CLR (`0`) cho tới khi `SaveChangesAsync` chạy
  xong — thứ gì cần dùng giá trị thật (claim `sub` trong JWT, một FK copy tay) chỉ được đọc **sau**
  khi save; và một FK trỏ tới row mới khác tạo trong cùng transaction phải gán qua navigation
  property, không copy `Id`.

## 10. Đóng gói SQL Server đã có sẵn schema qua file `.tar` — hướng dẫn từ đầu đến cuối

**Phạm vi của mục này chỉ là database.** Docker trong toàn bộ quy trình này **chỉ dùng để chạy SQL
Server** — code (`.NET`) không hề đóng gói qua Docker ở đây, luôn chạy trực tiếp bằng `dotnet run`
(hoặc F5 trong Visual Studio/Rider) trên máy mỗi người, và sau này đưa thẳng lên production/cloud
theo cách riêng (không liên quan gì tới file `.tar` hay image ở mục này).

**Phân vai:**

- **Leader (1 người)** — build image, xuất file `.tar`, gửi cho team. Làm mục 10.2 → 10.4.
- **Thành viên team** — chỉ cần nhận file, load, chạy container. Làm mục 10.5 → 10.7. Không cần
  biết `Docker Compose`, không cần chạy `apply-schema.sh`, không cần cài `sqlcmd`.

Toàn bộ lệnh dưới đây đã được tự tay build, chạy, đóng gói, xoá, nạp lại và verify thật (không
phải suy đoán) — số liệu (604 MB, 56 bảng, 130 message) là số đo thật.

### 10.1 Điểm xuất phát — chỉ có file `.sql`

Giả sử bạn chỉ có đúng 1 file `database/tripmate_schema_v7.sql` (DDL thuần, không tự chạy được).
Để biến nó thành 1 image Docker "chạy phát ăn ngay", cần thêm 2 file cấu hình (repo đã có sẵn,
không cần tạo lại — nhưng hiểu vai trò của chúng để biết mình đang làm gì):

**`database/seed-image.sh`** — script chỉ chạy **lúc build image** (không chạy lúc container khởi
động sau này). Việc nó làm: tự khởi động tạm 1 tiến trình SQL Server, chờ nó sẵn sàng, tạo database
`TripMateDb`, áp file `.sql` vào, rồi tắt SQL Server đi.

**`database/Dockerfile.seeded`** — định nghĩa cách build: bắt đầu từ image SQL Server gốc
(`mcr.microsoft.com/mssql/server:2022-latest`), copy file `.sql` và `seed-image.sh` vào, rồi chạy
`seed-image.sh`. Kết quả của bước "tạo DB + áp schema rồi tắt" đó được Docker lưu lại thành 1 layer
**cố định trong chính image** — khác hẳn cách chạy container bình thường (mục 3), nơi database nằm
trong volume rời, tách biệt khỏi image.

```dockerfile
FROM mcr.microsoft.com/mssql/server:2022-latest
ENV ACCEPT_EULA=Y
COPY database/tripmate_schema_v7.sql /tmp/tripmate_schema_v7.sql
COPY database/migrations /tmp/migrations
COPY database/seed-image.sh /tmp/seed-image.sh
RUN --mount=type=secret,id=sa_password,uid=10001,gid=10001,mode=0400 \
  MSSQL_SA_PASSWORD="$(cat /run/secrets/sa_password)" /tmp/seed-image.sh
```

⚠️ Mật khẩu `sa` được BuildKit mount như một secret chỉ trong lệnh seed. Nó không được lưu vào
`ENV`, layer, `docker history`, `docker inspect` hoặc file `.tar`. Khi chạy image, mỗi máy phải
truyền lại cùng mật khẩu từ `.env` của chính máy đó; image seed chỉ dùng cho **local dev**, tuyệt đối
không dùng cho production/cloud.

---

### 10.2 [LEADER] Bước 1 — Build image từ file `.sql`

```bash
cd Capstone_BE
# SA_PASSWORD phải có trong environment (ví dụ lấy từ .env), không truyền qua build-arg:
DOCKER_BUILDKIT=1 docker build --secret id=sa_password,env=SA_PASSWORD \
  -f database/Dockerfile.seeded -t tripmate-db:v7 .
```

Theo dõi log build: sẽ thấy SQL Server khởi động, `CREATE DATABASE`, rồi log tương tự `(8 rows affected)` / `(130 rows affected)` (đúng số schema + message của `tripmate_schema_v7.sql`), cuối
cùng là dòng `Schema seeded...`. Nếu không thấy các dòng này, build đã lỗi — kiểm tra lại log phía
trên để biết bước nào fail.

### 10.3 [LEADER] Bước 2 — Xuất ra file `.tar`

```bash
docker save -o tripmate-db.tar tripmate-db:v7
ls -lh tripmate-db.tar     # thực tế: ~604 MB
```

`docker save` đóng gói toàn bộ image (SQL Server engine + database đã seed) thành 1 file di động
được. Nặng hơn nhiều so với đóng gói riêng code (chỉ vài trăm MB) vì đây là cả 1 hệ quản trị CSDL,
không chỉ vài file — nhưng 604 MB vẫn upload lên Google Drive bình thường, chỉ lâu hơn chút.

### 10.4 [LEADER] Bước 3 — Gửi file cho team

Upload `tripmate-db.tar` lên Google Drive (khuyên dùng vì dung lượng ~600 MB, Zalo dễ giới hạn),
gửi link cho team. Team vẫn cần `git pull` code repo như bình thường — file `.tar` chỉ thay cho
phần database, không thay code.

---

### 10.5 [TEAM] Bước 4 — Nạp (load) image từ file `.tar`

```bash
docker load -i tripmate-db.tar
docker images tripmate-db          # phải thấy dòng: tripmate-db   v7   2.51GB
```

Nếu không thấy dòng `tripmate-db` sau khi load → file `.tar` tải bị lỗi/thiếu, tải lại từ đầu.

### 10.6 [TEAM] Bước 5 — Tạo và chạy container từ image

```bash
docker run -d --name tripmate-sqlserver -p 14330:1433 \
  -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD="$SA_PASSWORD" tripmate-db:v7
```

Đây là bước "tạo container" — `docker run` tạo container mới từ image `tripmate-db:v7` và khởi
động nó ngay, map port `14330` trên máy bạn vào port `1433` bên trong container. Phải truyền
`MSSQL_SA_PASSWORD` lúc chạy từ `.env` của máy bạn; password không nằm trong image hay file `.tar`.
Không cần `docker-compose.yml`, không cần chạy `apply-schema.sh` — schema đã có sẵn trong image rồi.

Kiểm tra container đã chạy:

```bash
docker ps    # thấy "tripmate-sqlserver" đang "Up"
```

### 10.7 [TEAM] Bước 6 — Xác nhận database đã sẵn sàng ngay

```bash
docker exec tripmate-sqlserver /opt/mssql-tools18/bin/sqlcmd \
  -C -S localhost -U sa -P "$SA_PASSWORD" -d TripMateDb \
  -Q "SELECT COUNT(*) AS tables FROM sys.tables;"
```

Kỳ vọng: `56` — ngay từ container **đầu tiên** vừa `docker run`, chưa hề chạy bất kỳ bước áp schema
nào. Từ đây, mở project trong Visual Studio/Rider (hoặc `dotnet run --project src/TripMate.Api`) và
code chạy bình thường, kết nối vào `localhost,14330` — xem mục 2-5 của [`README.md`](../README.md)
chính nếu chưa quen phần chạy code local.

---

### 10.8 Dọn dẹp

```bash
docker rm -f tripmate-sqlserver     # dừng + xoá container
docker rmi tripmate-db:v7           # xoá image
```

Lưu ý khác cách compose ở mục 3: container này **không dùng volume rời**, dữ liệu (kể cả data code
ghi vào lúc chạy thật — user đăng ký, refresh token...) nằm trong layer riêng của container đó.
Nghĩa là:

- `docker stop` rồi `docker start` lại → **giữ nguyên** data đã ghi thêm lúc chạy.
- `docker rm` rồi `docker run` lại từ **cùng image** → mất data đã ghi thêm, quay về đúng trạng thái
  seed ban đầu (56 bảng, chưa có user nào) — tiện để test lại từ đầu mà không cần lệnh reset nào.

Muốn data sống sót cả qua `docker rm` (persistence thật), mount thêm volume khi `docker run`
(`-v tripmate-db-data:/var/opt/mssql`) — nhưng khi đó mất luôn tính năng "chạy container mới là về
trạng thái sạch" ở trên, phải tự quản lý volume như cách compose đang làm ở mục 3.

### 10.9 [LEADER] Khi nào cần build và gửi lại file `.tar`

Chỉ khi `database/tripmate_schema_v7.sql` đổi (thêm bảng, đổi cột, lên `v8`...) — leader build lại
từ mục 10.2 và gửi file `.tar` mới cho team. Image này là ảnh chụp cố định tại thời điểm build,
không tự đồng bộ theo `.sql` — sửa `.sql` xong mà không build lại thì file `.tar` cũ vẫn y nguyên.

## 11. SQL integration test: database template và file `.bak`

- Mỗi lần chạy test SQL, schema chỉ được build **một lần** vào database tạm `TripMate_Template_<guid>`,
  sau đó được BACKUP ra file `.bak` trên máy chạy SQL Server rồi DROP database này ngay. Mỗi test lấy
  database riêng `TripMate_Test_<guid>` bằng RESTORE từ file `.bak` đó và DROP khi test xong.
- File `TripMate_Template_<guid>.bak` **không được tự xoá**: T-SQL không có cách an toàn để xoá đúng một
  file, còn `xp_delete_file` (không tài liệu hoá) cố ý không dùng vì nó xoá theo thư mục/đuôi file/tuổi
  file và có thể xoá nhầm backup khác. Mỗi file nặng khoảng 7 MB (đo được 7.041.024 byte, không nén);
  mỗi lần chạy test local tạo vài file (một lần chạy đầy đủ để lại khoảng 7-8 file), và BACKUP lỗi có thể
  để lại file dở dang. File nằm trong thư mục backup mặc định của SQL Server, xem bằng
  `SELECT SERVERPROPERTY('InstanceDefaultBackupPath')`; dev xoá tay `TripMate_Template_*.bak` ở đó khi cần.
- Trên CI, SQL Server chạy trong service container và bị huỷ sau job nên không còn gì sót lại.
- Nếu tiến trình test bị kill giữa chừng: sau khi build template xong thì template đã bị DROP nên chỉ còn `.bak` của nó; kill đúng lúc đang build template có thể để sót cả database `TripMate_Template_<guid>`; kill lúc test đang chạy có thể để sót các database `TripMate_Test_<guid>` của test chạy dở. Dev xoá tay các database sót này bằng `DROP DATABASE`.
- Instance Windows trả đường dẫn backup **không** có dấu `\` ở cuối, trong khi đường dẫn data/log thì có;
  vì vậy fixture ghép đường dẫn bằng ký tự phân cách của chính SQL Server.

## TM-79 staged parent schema

`migrations/20260928_add_trip_review_parent.sql` adds only `social.TripReviews`
for the approved commerce.Bookings first delivery. Full schema contains the
same parent definition. Reruns validate complete affected parent inventory
against a transaction-local canonical comparison table; incompatible shape
fails and rolls back without repair. Existing `social.Reviews` stays unchanged.
Published parent FKs use NO ACTION, not cascade removal of review history.
Review-media/POI evidence/legacy edit gates are not implemented by this script.
Do not apply to shared/production data without the ordinary reviewed rollout.

## TM-79 media-only schema (Task 8b)

`migrations/20260929_add_trip_review_media.sql` adds review-owned operation
journal and media links, after the parent migration. Fresh schema and upgrade
must match. Correct reruns preserve rows and rowversions; incompatible full
inventory fails atomically without drop/recreate repair. Foreign keys are
restrictive. Input bytes are capped at 5,000,000; stored re-encoded size is
positive but not capped at that input limit. SQL stores metadata, never binaries.
This is not Cloudinary upload/deletion, a cleanup worker or a publication API.
Cleaned is a schema state for later provider-confirmed recovery, not an exposed
Task 8b production operation. POI/visit/legacy work remains separately gated.

## TM-231 unified service booking schema

`migrations/20261208_tm231_unified_service_booking.sql` adds the payment policy
(`PayAtVenue` / `Full` / `Deposit` 10–90%) to `commercial.Services`, the payment,
cancellation and refund snapshot to `commercial.ServiceBookings`, the statuses
`AwaitingPayment` and `PaymentExpired`, and the tables `commercial.ServiceOffers`
and `commercial.ServicePaymentAttempts` (order codes `7_000_000_000_000_000` +
`1e12`). Run it after `20261125_direct_operator_payment_refund_foundation.sql`;
it stops with 51230 otherwise. Existing rows become `PayAtVenue` / `Unpaid` /
`None`, so the current request flow is unchanged. Reruns are no-ops.
Like other recent migrations, it is not folded into `tripmate_schema_v7.sql`:
a fresh database gets it through the migration loop.
`migrations/rollback/20261208_tm231_unified_service_booking.sql` restores the
previous shape and refuses (51231) while any offer, payment attempt, new-status
booking or non-legacy payment data exists.

`migrations/20261209_tm231_service_operation_types.sql` (slice D) widens the CHECK
`CK_ServiceProviderRequestOperations_Type` to `Decision`, `Outcome`, `Cancel`,
`Refund`, so provider cancellations and refund confirmations are stored in the
idempotency journal. It is idempotent and needs no data change; the TM-225
migration now declares the same four values, so a `REAPPLY_CHANGED` of it keeps
them. `migrations/rollback/20261209_tm231_service_operation_types.sql` refuses
(51233) while a `Cancel` or `Refund` operation exists.

`migrations/20261210_tm231_retire_deposit_policy.sql` retires the percentage deposit: services still on `Deposit` go back to `PayAtVenue` with no percent, so no new Deposit request can be made. It is a forward-only, idempotent data change (no rollback: the old percentages are not kept). Bookings keep their policy snapshot and the CHECK constraints are untouched, so a Deposit booking already in flight is still read and finished.
