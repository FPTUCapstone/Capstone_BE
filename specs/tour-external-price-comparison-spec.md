# Tour External Market Price Comparison — Specification

## 1. Objective & Approved Decisions
Replace TripMate's internal 2–3 tour side-by-side comparison flow (TM-249 Direction A) with an **external market price comparison flow** that compares each TripMate tour against equivalent tours sold on other platforms/agencies (Klook, Traveloka, iVIVU, GetYourGuide, Vietravel, Saigontourist, etc.).

Approved decisions (2026-12-22):
1. **Data source (Hybrid):** Store verified external market price references in SQL Server (`commerce.TourMarketPriceReferences`) with source name, external package title, verified URL, price in VND, duration days, inclusions summary, notes, and observed UTC date; supplement with deterministic quick-search links to external platforms (Klook, Traveloka, GetYourGuide, Google) so tours without references can still be checked directly.
2. **Traveler UX (Web):** Remove the legacy internal 2–3 tour checkbox comparison on `/tours` (keep hotel stay offer comparison on `/stays/requests` untouched). Add a dedicated **"So sánh giá với các nơi bán tour khác"** section on `/tours/[id]` plus a market-price summary badge and quick **"So sánh giá"** modal trigger on each `TourCard` on `/tours`.
3. **Management & Seed:** Provide Staff/Administrator CRUD endpoints and a Web Admin console screen (`/admin/tours/market-prices`) to manage verified references per tour, plus idempotent seed migration for existing Đà Nẵng / Hội An / Huế tours.
4. **Scope:** Backend (`Capstone_BE`) + Web (`Capstone_FE`). Existing `GET /api/v1/tours` and `GET /api/v1/tours/{tourId}` contracts remain untouched to preserve backward compatibility and zero-downtime deployment safety.

## 2. Database Schema (`commerce.TourMarketPriceReferences`)
- `reference_id BIGINT IDENTITY(1,1) PRIMARY KEY`
- `tour_id BIGINT NOT NULL FK -> commerce.Tours(tour_id) ON DELETE CASCADE`
- `source_name NVARCHAR(80) NOT NULL`
- `external_tour_title NVARCHAR(250) NOT NULL`
- `external_url NVARCHAR(1000) NOT NULL` (`http://` or `https://`)
- `price_vnd DECIMAL(12,2) NOT NULL` (`> 0`)
- `duration_days INT NOT NULL DEFAULT 1` (`1..60`)
- `inclusions_summary NVARCHAR(500) NULL`
- `notes NVARCHAR(500) NULL`
- `observed_at_utc DATETIME2 NOT NULL`
- `is_active BIT NOT NULL DEFAULT 1`
- `created_by BIGINT NULL FK -> dbo.Users(user_id)`
- `updated_by BIGINT NULL FK -> dbo.Users(user_id)`
- `created_at DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()`
- `updated_at DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()`
- Index: `IX_TourMarketPriceReferences_Tour_Active (tour_id, is_active, price_vnd, reference_id)`

## 3. API Endpoints
### Public (Anonymous / Traveler, `Cache-Control: no-store`)
- `GET /api/v1/tours/{tourId:long}/market-prices`
  - Returns `200 OK` with `TourMarketComparisonDto` for publicly visible tours (`TourVisibility.PublicTour(now)`), or `404 Not Found` (`tour.not_found`) for hidden/missing tours.
  - Includes `tripMatePrice`, `tripMatePricePerDay`, `summary`, active `references` sorted by `priceVnd ASC`, and `quickSearchLinks`.
- `GET /api/v1/tours/market-price-summaries?tourIds=1,2,3`
  - Batch reads active market-price summaries for up to 50 publicly visible tour IDs in one query. Returns `{ items: [...] }`.

### Staff / Administrator (`[Authorize(Roles = "Staff,Administrator")]`)
- `GET /api/v1/admin/tours/market-prices?keyword=&onlyMissing=false&page=1&pageSize=20`
  - Lists tours with reference counts and computed market-price summaries.
- `GET /api/v1/admin/tours/{tourId:long}/market-prices`
  - Returns tour metadata and all references (active + inactive) plus active summary.
- `POST /api/v1/admin/tours/{tourId:long}/market-prices`
  - Creates a verified reference (max 15 per tour), records `AuditLog` (`TOUR_MARKET_PRICE_CREATE`), returns `201 Created`.
- `PUT /api/v1/admin/tours/{tourId:long}/market-prices/{referenceId:long}`
  - Updates a reference (including `isActive`), records `AuditLog` (`TOUR_MARKET_PRICE_UPDATE`), returns `200 OK`.
- `DELETE /api/v1/admin/tours/{tourId:long}/market-prices/{referenceId:long}`
  - Removes a reference, records `AuditLog` (`TOUR_MARKET_PRICE_DELETE`), returns `204 No Content`.

## 4. Comparison Calculation Rules
- Whole VND pricing (`decimal.Round(..., 0, MidpointRounding.AwayFromZero)`).
- Per-reference delta:
  - `priceDiffVnd = externalPriceVnd - tripMatePrice` (positive = TripMate cheaper).
  - `priceDiffPercent = round(((externalPriceVnd - tripMatePrice) / externalPriceVnd) * 100, 1)`.
- Summary position against average external price (`±3%` parity band):
  - `NoReferences` when `referenceCount == 0`.
  - `Cheaper` when `savingsVsAveragePercent >= 3.0`.
  - `Higher` when `savingsVsAveragePercent <= -3.0`.
  - `Similar` otherwise.

## 5. Error Codes
- `tour_market_price.access_required` -> 403
- `tour_market_price.tour_not_found` -> 404
- `tour_market_price.not_found` -> 404
- `tour_market_price.invalid_request` -> 400
- `tour_market_price.limit_reached` -> 409
