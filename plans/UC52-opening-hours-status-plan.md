# UC-51/52 · Estimated opening hours (batch C) — plan

Spec: `specs/UC52-opening-hours-status-spec.md`. Branch `feature/uc52-opening-hours-status`. Approved with the spec on
22/12/2026.

Verification command for every task:
`dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~OpeningHoursStatus|FullyQualifiedName~PointOfInterestUpdate|FullyQualifiedName~CreatePoi|FullyQualifiedName~UpdatePoi|FullyQualifiedName~PoiDetail|FullyQualifiedName~SelectablePoi"`.

| # | Task | Files | Done when |
| --- | --- | --- | --- |
| 1 | Migration (H1, H2) | `database/migrations/20261222_poi_opening_hours_status.sql`, `rollback/…`, `tripmate_schema_v7.sql`; SQL Server test `PoiOpeningHoursStatusSqlServerTests` | Idempotent; default `Verified`; marks only the six seeded places while every open day keeps the seeded window; rollback removes column and constraints |
| 2 | Domain (H3) | `Domain/Enums/OpeningHoursStatus.cs`, `PointOfInterest.cs`, `PoiMasterData.cs`, EF configuration | `PoiMasterData` carries the status, `ChangedFields` reports `openingHoursStatus`, it is not planning-affecting, `Create` defaults to `Verified` |
| 3 | Create and update (H3) | `CreatePoiCommand`, `UpdatePoiCommand`, validators, handlers, `PoiUpdateAuditPayload`, `PoiContractSchemaFilter` | Create without a status gives `Verified`; update without one keeps the stored status; an invalid value is a 400 |
| 4 | Read contracts (H5) | `PoiDetailDto`, `AdminPoiDetailDto`, `PoiResponseDto`, `SelectablePoiDto` and their readers | Each returns the stored status |
| 5 | Verification | — | Application, Infrastructure and API unit tests green; golden files restored; SQL Server tests run on CI |

Web and Mobile: one PR each, from `develop`: the Staff form select (Web only), the label "Giờ mở cửa ước tính" on the
POI page and in the place picker.
