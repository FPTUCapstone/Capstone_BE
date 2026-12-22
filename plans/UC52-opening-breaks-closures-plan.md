# UC-52 · Lunch breaks and special closures (batch D) — plan

Spec: `specs/UC52-opening-breaks-closures-spec.md`. Branch `feature/uc52-opening-breaks-closures` from
`feature/uc52-opening-hours-status` (batch C). Approved with the spec on 22/12/2026.

| # | Task | Files | Done when |
| --- | --- | --- | --- |
| 1 | One opening rule (B4) | `Domain/Entities/PoiOpeningCalendar.cs`; `Scheduling/Common/GenerationOpeningSchedule.cs`; `GenerationCandidate` gets `OpeningBreaks`, `OpeningExceptions` (optional) | A special day wins (closed → no interval, open → its hours); else weekday hours split by the break; no weekday entry → unknown. Unit tests. |
| 2 | Foundation: planner reads intervals per date | `ItineraryScheduleEvaluator` (Align, Fits), `RoutingContext.BuildWindows`, `ItineraryGenerationService` (refusal reasons), `PlanFeasibilityAnalyzer` (StartLater, open days, closed that day), `FixedOrderDiagnosis`, `TripGeography` | Every existing test green; solver comparison report identical; new tests: a break splits the day, a visit never crosses it; a closed special day refuses the place |
| 3 | Break storage and master data (B1) | migration + rollback + schema; `PoiOpeningBreak` entity, EF config; `PoiMasterData.OpeningBreaks`; create/update commands, validators, handlers, audit payload; Admin detail DTO | Domain tests (inside open hours, one per day, closed day has none); handler tests (create, update keeps when absent, logs `openingBreaks`, is planning-affecting); SQL Server migration test |
| 4 | Special days (B2, B3) | migration + rollback + schema; `PoiOpeningException` entity; list/upsert/delete commands, validators, handlers, controller | Handler tests (past date 400, closed with times 400, upsert replaces, delete, audit row, 404, inactive 422); endpoint auth tests |
| 5 | Candidates carry breaks and special days | `CreateSchedulingRequestCommandHandler.ToCandidate`, `ItineraryVersionService`, POI loaders (`RelevantPoiQuery`, regenerate, trip, rerouting, spare-time fill, suggestions), `SchedulingGenerationSnapshot` (only when present) | A request whose place has a break or special day is planned around it; snapshot hash unchanged for places without them |
| 6 | Other "is it open" answers (B6, B7) | `PoiOpeningState` (+ on break now), `GetPoiDetailQueryHandler` + DTO, `SearchSelectablePoisQueryHandler` (visit day), `PreTripRiskRules.Closure`, `TripAlertScanner.IsClosedAt` | Tests for each |
| 7 | Verification | — | Application, Infrastructure unit tests; solver comparison report regenerated and identical; golden files restored |

Web (from `feature/uc52-opening-hours-status`): break inputs per day in the Staff form; "Lịch nghỉ đặc biệt" section on
the Staff POI page; breaks, special days and "Đang nghỉ trưa" on the public POI page and drawer.
Mobile (from `feature/uc52-opening-hours-status`): breaks, special days and "Đang nghỉ trưa" on the POI detail page.
