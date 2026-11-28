# UC-52 Update POI Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add `GET` and `PUT /api/v1/admin/pois/{id}` so Staff and Administrators can read and update an existing POI's master data, with MSG194 reference warning, optimistic concurrency and an audit row listing the changed fields.

**Architecture:** Clean Architecture, CQRS with MediatR. New domain behaviour on `PointOfInterest` (normalized `PoiMasterData` snapshot, diff, in-place apply); Application handlers reuse `PoiReferenceSnapshot`, `IPoiDeactivationLock` and `ExecuteInSerializableTransactionAsync` from Deactivate; two new thin controllers. No schema change.

**Tech Stack:** .NET 10, EF Core (database-first, no migrations), FluentValidation, MediatR, xUnit + FluentAssertions, SQL Server integration tests.

**Spec:** `specs/UC-52-update-poi-spec.md` (approved 2026-11-28). Read it before any task; decisions D1-D11 and the section 5 contract are authoritative.

## Global Constraints

- Branch `feature/uc52-update-poi` in worktree `D:/Capstone_Project_Production/_wt/Capstone_BE_uc52`. Never touch the main `Capstone_BE` checkout (it holds uncommitted TM-300 work).
- Database-first: no EF migrations, no schema change. `Result<T>` + `HandleFailure`, no business exceptions, no generic repository.
- No magic strings (AGENTS 4.1): error codes, field names, action types are `const`s. New codes: `Poi.Inactive`, `Poi.StaleVersion`, `Poi.CategoryChangeBlocked` (409). Reuse `POI_MANAGEMENT_ACCESS_REQUIRED` (403), `Poi.NotFound` (404), `Poi.ReferenceNotFound` (404), `Poi.PossibleDuplicate` (409), `POI.ReferenceMismatch` (409), `POI.Unavailable` (503).
- `.cs` files have **no final newline** (`insert_final_newline = false`); run `dotnet format TripMate.slnx --verify-no-changes --no-restore --include <new/changed files>` (the repo has ~78 pre-existing format errors in untouched files; only our files must be clean).
- Change tracking stays ON in command handlers; `AsNoTracking()` only in pure reads. New `DateTimeOffset` mappings already exist (`AsUtcDateTime2`).
- Do not add `UpdatePoiCommand` to `AuditFailureBehaviour`. Do not modify Create, Deactivate behaviour, `ProviderPoiLinks`, `CommercialServices`, `RouteSegments`.
- Wire formats: `dayOfWeek` is a JSON **integer 0..6** (reuse `CreatePoiOpeningHourInput` / `PoiOpeningHourDto`); `indoorOutdoor` strict string enum; `expectedUpdatedAtUtc` is the verbatim 7-digit string from GET.
- Never commit secrets or `.env`. Commits are **local only** on feature branches; no push, no PR, no merge unless the developer asks.
- Reply and handoff language: Vietnamese for chat and the handoff; code, specs and commit messages in English. Commit trailer: `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.

## Execution Protocol (waves, worktrees, gates)

1. **Sequential waves** (Wave 1, 3) run in the main task worktree `_wt/Capstone_BE_uc52`, one task at a time.
2. **Parallel waves** (Wave 2, 4): each parallel task gets its **own sibling worktree** so no two `dotnet` processes ever share a `bin/obj`: `git worktree add -b feature/uc52-update-poi-<tN> ../Capstone_BE_uc52_<tN> feature/uc52-update-poi` (cut from the wave base commit). Inside one worktree, `dotnet` runs are strictly sequential. Parallel tasks touch **disjoint files** (listed per task).
3. **Integration**: when a task passes both review stages, the controller `git cherry-pick`s its commit(s) onto `feature/uc52-update-poi` in wave order, then runs `dotnet build TripMate.slnx --nologo -v q` plus the wave's test classes **once, in the main worktree**. A cherry-pick conflict means the file sets were not disjoint: stop and report. Afterwards `git worktree remove` and `git branch -d` the temporary worktree/branch.
4. **Two-stage review per task** (read-only reviewers, they must not run `dotnet`): stage 1 *spec compliance* (every spec rule and acceptance criterion the task owns is implemented and tested, nothing extra); stage 2 *code quality* (AGENTS.md rules, naming, DRY/YAGNI, tracking discipline, no magic strings). Critical findings block the task; Minor ones are fixed or deferred with a note. The implementer reports the exact `dotnet test` output; the controller re-runs it at integration.
5. **Final gate** (Wave 5): full serial verification, then the same two review stages over the whole branch before the handoff is marked final.
6. **Environment gotchas**: running `Application.UnitTests` rewrites five tracked files under `tests/TripMate.Application.UnitTests/Features/Scheduling/Golden`; run `git checkout -- tests/TripMate.Application.UnitTests/Features/Scheduling/Golden` before every commit. SQL Server tests need `TRIPMATE_SQLSERVER_TEST_CONNECTION` (Docker SQL container); without it they are skipped, which must be reported as **NOT RUN**, never as passed (CI runs them).

Common commands (from the worktree root):
- Unit: `dotnet test tests/TripMate.Application.UnitTests/TripMate.Application.UnitTests.csproj --nologo --filter "FullyQualifiedName~<Class>"`
- API: `dotnet test tests/TripMate.Api.IntegrationTests/TripMate.Api.IntegrationTests.csproj --nologo --filter "FullyQualifiedName~<Class>"`
- SQL: same project with `--filter "Category=SqlServer&FullyQualifiedName~<Class>"`.

## Review Focus

Failure modes the spec implies that no single rule row covers; each has a pinning test in the owning task:
1. Replacing opening hours or tags with the same day/tag, a subset, or `[]` must not hit a composite-key conflict (Task 1 unit, Task 9 SQL).
2. Update racing Deactivate, and two Updates racing each other, must never both win (Task 9 SQL).
3. Echoing `expectedUpdatedAtUtc` after JS-style truncation to milliseconds must give `409 Poi.StaleVersion`, verbatim echo must succeed (Task 8).
4. Re-sending the GET values untouched (extra spaces, whitespace-only address, coordinates with more than 6 decimals) must be a no-op: `changedFields: []`, no audit row, `updatedAtUtc` unchanged (Task 5).
5. Unknown or forbidden body members (`status`, `id`, `createdById`) are ignored and the route id wins; `null` lists are rejected, never treated as "clear" (Task 4 validator, Task 8).

## File Structure

| Path (under `src/` unless noted) | Responsibility |
|---|---|
| `TripMate.Domain/Entities/PoiMasterData.cs` (new) | Normalized editable snapshot, diff, planning-affecting test, field-name constants |
| `TripMate.Domain/Entities/PointOfInterest.cs` (modify) | `ToMasterData`, `ApplyMasterData` |
| `TripMate.Domain/Entities/AuditLog.cs`, `Common/AuditActionTypes.cs` (modify) | `POI_UPDATE`, `CreatePoiUpdated` |
| `TripMate.Application/Features/PointsOfInterest/Common/PoiErrorCodes.cs`, `PoiErrorMessages.cs` (modify) | new 409 codes and messages |
| `TripMate.Application/Features/PointsOfInterest/AdminDetail/*` (new) | `AdminPoiDetailDto`, `AdminPoiDetailReader`, `PoiManagementActor`, `GetAdminPoiDetailQuery` + handler |
| `TripMate.Application/Features/PointsOfInterest/Update/*` (new) | command, validator, result DTO, audit payload, handler |
| `TripMate.Api/Controllers/V1/PoiAdminDetailController.cs`, `PoiUpdateController.cs` (new) | thin GET and PUT endpoints |
| `TripMate.Api/Authorization/ManagedPoiAuthorizationFilter.cs` (new, moved) | Admin-or-Staff filter, `no-store`, MSG126 body |
| `TripMate.Api/Common/ApiControllerBase.cs` (modify) | map the three new codes to 409 |
| `TripMate.Api/OpenApi/PoiContractSchemaFilter.cs` (modify) | Update/detail schemas |
| `tests/...` | mirrors the above; shared seeds in `tests/TripMate.Application.UnitTests/Features/PointsOfInterest/PoiUpdateTestSeeds.cs` |
| `D:/Capstone_Project_Production/Handoff/UC-52-update-poi-be-handoff.md` (outside repo) | handoff |

---

## Wave 0 - Baseline (controller, no code)

- [ ] `git status` in `_wt/Capstone_BE_uc52` is clean on `feature/uc52-update-poi` at `develop` tip `9bfd8466` (spec commit may sit on top).
- [ ] `dotnet build TripMate.slnx --nologo -v q` passes; run `Application.UnitTests` filtered to `PointsOfInterest` and the API test classes `CreatePoiEndpointTests`, `ManagedPoiListEndpointTests`, `PointsOfInterestOpenApiTests`; record the pass counts as the baseline. Restore the Golden files.
- [ ] Commit spec and plan: `git add specs/UC-52-update-poi-spec.md plans/UC-52-update-poi-plan.md && git commit -m "docs(api): add UC-52 update POI spec and plan"`.

## Wave 1 - Foundation (sequential)

### Task 1: Domain update behaviour and audit factory

**Files:** Create `TripMate.Domain/Entities/PoiMasterData.cs`; Modify `PointOfInterest.cs`, `AuditLog.cs`, `Common/AuditActionTypes.cs`; Test `tests/TripMate.Application.UnitTests/Domain/PointOfInterestUpdateTests.cs`.

**Interfaces - Produces:**
```csharp
public sealed record PoiOpeningHourValue(byte DayOfWeek, TimeOnly? OpenTime, TimeOnly? CloseTime, bool IsClosed);
public sealed record PoiMasterData(string Name, int CategoryId, decimal Latitude, decimal Longitude,
    string? Address, string? Description, IndoorOutdoorType IndoorOutdoor, int AverageVisitDurationMinutes,
    bool HasShelter, IReadOnlyList<PoiOpeningHourValue> OpeningHours, IReadOnlyList<int> TagIds)
{
    public static PoiMasterData Normalize(string name, int categoryId, decimal latitude, decimal longitude,
        string? address, string? description, IndoorOutdoorType indoorOutdoor, int averageVisitDurationMinutes,
        bool hasShelter, IEnumerable<PoiOpeningHourValue> openingHours, IEnumerable<int> tagIds);
    public IReadOnlyList<string> ChangedFields(PoiMasterData requested);      // ordinal-sorted PoiMasterDataFields names
    public bool IsPlanningAffecting(PoiMasterData requested);                 // latitude/longitude/openingHours/categoryId
}
public static class PoiMasterDataFields { public const string Name = "name"; /* categoryId, latitude, longitude, address,
    description, indoorOutdoor, averageVisitDurationMinutes, hasShelter, openingHours, tagIds - exact camelCase request names */ }
// PointOfInterest
public PoiMasterData ToMasterData();
public void ApplyMasterData(PoiMasterData data, PoiCategory category, IReadOnlyCollection<Tag> tags, DateTimeOffset nowUtc);
// AuditLog
public static AuditLog CreatePoiUpdated(long actorUserId, long pointOfInterestId, string beforeData, string afterData, DateTimeOffset createdAtUtc);
// AuditActionTypes
public const string PoiUpdate = "POI_UPDATE";
```

- [ ] **Step 1: Write failing tests** in `PointOfInterestUpdateTests` (persist categories/tags through `TestDbContext` so ids are real):
  - `Normalize_TrimsRoundsAndSorts`: `"  A  "` -> `"A"`; `"   "` address -> `null`; `16.0612344m` -> `16.061234m`; hours given day 3,1 -> ordered 1,3; tags `[4,1,4]` -> `[1,4]`.
  - `Normalize_InvalidInput_Throws`: latitude 91, longitude -181, name blank, duration 0, day 7, closed day with times, open >= close, duplicate day -> `ArgumentException`/`ArgumentOutOfRangeException` (same types `PointOfInterest.Create` / `PoiOpeningHour.Create` use).
  - `ChangedFields_ReportsWholeFieldsSortedOrdinal`: lat + hours differ -> `["latitude","openingHours"]`; identical -> empty; tag order irrelevant after normalize.
  - `IsPlanningAffecting_TrueOnlyForLatLngHoursCategory`: name/description/tags/shelter changes -> false.
  - `ToMasterData_RoundTripsCreatedPoi` (Create + AddOpeningHour + AddTag).
  - `ApplyMasterData_UpdatesFieldsAndBumpsUpdatedAt`; `...KeepsReviewTimestampWhenIndoorOutdoorUnchanged`; `...SetsReviewTimestampWhenChanged`.
  - `ApplyMasterData_ReconcilesChildrenInPlace`: hours days {0,1} -> {1,2}: result days {1,2}, the day-1 `PoiOpeningHour` instance is the same object; tags {1,2} -> {2,3}; `[]` clears both; same data re-applied is stable.
  - `ApplyMasterData_OnInactivePoi_ThrowsInvalidOperationException_AndStatusStays`; `...CategoryMismatch_Throws` (`data.CategoryId != category.Id`).
  - `CreatePoiUpdated_SetsAuditShape`: `ActionType == AuditActionTypes.PoiUpdate`, entity `AuditEntityTypes.PointOfInterest`, `AffectedEntityId`, `Result == Success`, before/after stored; blank data or non-positive ids throw.
- [ ] **Step 2: Run** `... --filter "FullyQualifiedName~PointOfInterestUpdateTests"`. Expected: compile failure / FAIL (types missing).
- [ ] **Step 3: Implement** the interfaces above. Approach: `Normalize` reuses the same trimming/length/range rules as `PointOfInterest.Create` (extract nothing from Create; mirror its private helpers); `ChangedFields` compares scalars with `==` and lists with `SequenceEqual`; `ApplyMasterData` mutates scalars, sets `Category`, updates existing child rows in place by day / tag id, adds missing, removes absent from `_openingHours` / `_poiTags` (needs `PoiOpeningHour` internal update method `Update(openTime, closeTime, isClosed)` with the same invariants as `Create`), calls `ReviewIndoorOutdoor` only when the value changed, and sets `UpdatedAtUtc = nowUtc.ToUniversalTime()`.
- [ ] **Step 4: Run** the same filter. Expected: PASS. Also run `PointOfInterestRemovalTests` (regression).
- [ ] **Step 5: Format check** on the changed `.cs` files; restore Golden; **commit** `feat(api): add POI master-data update behaviour and audit factory`.

### Task 2: Application foundation (codes, detail read model, actor check, filter)

**Files:** Modify `PoiErrorCodes.cs`, `PoiErrorMessages.cs`, `ApiControllerBase.cs`, `PoiManagementController.cs` (remove inner filter class, rename usage); Create `AdminDetail/AdminPoiDetailDto.cs`, `AdminDetail/AdminPoiDetailReader.cs`, `AdminDetail/PoiManagementActor.cs`, `TripMate.Api/Authorization/ManagedPoiAuthorizationFilter.cs`; Test `tests/.../Features/PointsOfInterest/PoiUpdateTestSeeds.cs`, `.../AdminDetail/AdminPoiDetailReaderTests.cs`.

**Interfaces - Produces:**
```csharp
// PoiErrorCodes: Inactive = "Poi.Inactive", StaleVersion = "Poi.StaleVersion", CategoryChangeBlocked = "Poi.CategoryChangeBlocked"
// PoiErrorMessages: Inactive, StaleVersion, CategoryChangeBlocked (spec section 3 wording)
public sealed record AdminPoiDetailDto(long Id, string Name, int CategoryId, string CategoryName, string? Description,
    decimal Latitude, decimal Longitude, string? Address,
    [property: JsonConverter(typeof(StrictStringEnumJsonConverterFactory))] IndoorOutdoorType IndoorOutdoor,
    int AverageVisitDurationMinutes, bool HasShelter,
    [property: JsonConverter(typeof(StrictStringEnumJsonConverterFactory))] PointOfInterestStatus Status,
    IReadOnlyCollection<PoiOpeningHourDto> OpeningHours, IReadOnlyCollection<int> TagIds,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    AdminPoiCommercialLinksDto CommercialLinks, AdminPoiReferencesDto References);
public sealed record AdminPoiCommercialLinksDto(bool HasProviderLink, int CommercialServiceCount);
public sealed record AdminPoiReferencesDto(int ActiveItinerariesCount, int ActiveRoutesCount,
    int OpenCommercialBookingsCount, bool HasActiveReferences, string ReferenceSnapshotToken);
internal static class AdminPoiDetailReader { static Task<AdminPoiDetailDto?> ReadAsync(IApplicationDbContext db, long poiId, CancellationToken ct); } // AsNoTracking, any status
internal static class PoiManagementActor { static Task<bool> IsActiveStaffOrAdministratorAsync(IApplicationDbContext db, long userId, CancellationToken ct); }
// test seeds (internal static class PoiUpdateTestSeeds): SeedUser(db, role, status), SeedCategory(db, name), SeedTag(db, name),
//   SeedPoi(db, name, categoryId, hours?, tagIds?, status?), SeedReferences(db, poiId, itineraries, routes, pendingBookings), SeedProviderLink(db, poiId, serviceCount)
// filter: internal sealed class ManagedPoiAuthorizationFilter (renamed from ManagedPoiReadAuthorizationFilter, behaviour unchanged)
```

- [ ] **Step 1: Write failing tests** `AdminPoiDetailReaderTests` (copy reference-seeding approach from `DeactivatePoiHandlersTests`): `ReadAsync_ReturnsFullDetail` (hours ordered by day, tagIds sorted, `UpdatedAtUtc` equals the entity's); `ReadAsync_Missing_ReturnsNull`; `ReadAsync_CountsReferences` (1 active itinerary item, 1 Active route, 1 pending booking -> 1/1/1, `HasActiveReferences`, token equals the token `GetPoiDeactivationReferencesQueryHandler` returns for the same data); `ReadAsync_ReportsCommercialLinks` (provider link + 2 services -> `true`/2; none -> `false`/0); `ReadAsync_InactivePoi_StillReturned`; `IsActiveStaffOrAdministratorAsync` Theory: Staff/Admin Active -> true; Traveler, TourOperator, and Staff/Admin with every non-Active `AccountStatus` -> false.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~AdminPoiDetailReaderTests"`. Expected: FAIL (types missing).
- [ ] **Step 3: Implement** the interfaces. Reader uses `PoiReferenceSnapshot.ActiveRoutes/ReadAsync/CreateToken` unchanged. `HandleFailure`: add the three new codes -> `StatusCodes.Status409Conflict`. Move the filter class out of `PoiManagementController.cs` into its own file, rename, update the one `[TypeFilter]` usage; keep `Cache-Control: no-store` and the `ManagedPoiErrors.AccessRequired` 403 body.
- [ ] **Step 4: Run** the filter above plus `ManagedPoiListEndpointTests` (renamed filter regression). Expected: PASS.
- [ ] **Step 5: Format check, restore Golden, commit** `feat(api): add admin POI detail read model and shared authorization pieces`.

---

## Wave 2 - Parallel (separate worktrees `_t3`, `_t4`; base = Wave 1 tip)

### Task 3: GET admin POI detail

**Files (disjoint from Task 4):** Create `AdminDetail/GetAdminPoiDetailQuery.cs`, `AdminDetail/GetAdminPoiDetailQueryHandler.cs`, `TripMate.Api/Controllers/V1/PoiAdminDetailController.cs`; Test `.../AdminDetail/GetAdminPoiDetailQueryHandlerTests.cs`.

**Interfaces - Consumes:** Task 2 reader, actor check, `PoiErrorCodes.NotFound`, `ManagedPoiErrors.AccessRequired`, `ManagedPoiAuthorizationFilter`. **Produces:** `public sealed record GetAdminPoiDetailQuery(long Id) : IRequest<Result<AdminPoiDetailDto>>;` handler `GetAdminPoiDetailQueryHandler(IApplicationDbContext db, ICurrentUserService currentUser)`; route `GET api/v1/admin/pois/{id:long}`.

- [ ] **Step 1: Failing tests**: `Handle_StaffAndAdministrator_ReturnDetail`; `Handle_TravelerTourOperatorOrNonActiveStaff_ReturnsAccessRequired` (code `ManagedPoiErrors.AccessRequired`); `Handle_NoUser_ReturnsAccessRequired`; `Handle_MissingPoi_ReturnsPoiNotFound`; `Handle_InactivePoi_ReturnsDetailWithInactiveStatus`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~GetAdminPoiDetailQueryHandlerTests"` -> FAIL.
- [ ] **Step 3: Implement** handler (actor check, then reader; null -> `Poi.NotFound` with `PoiErrorMessages.NotFound`) and controller: class `PoiAdminDetailController(ISender)` `[Route("api/v1/admin/pois")]`, action `[HttpGet("{id:long}")] [TypeFilter(typeof(ManagedPoiAuthorizationFilter))]`, `ProducesResponseType` for 200 `AdminPoiDetailDto`, 401, 403 `ErrorCodeProblemDetails`, 404 `ProblemDetails`, 503; copy the SQL-failure -> 503 `PoiDeactivationErrors.Unavailable` handling from `PoiManagementController.Deactivate`.
- [ ] **Step 4: Run** the filter -> PASS. Report output.
- [ ] **Step 5: Format check, restore Golden, commit** `feat(api): add admin POI detail endpoint (UC-52)`.

### Task 4: PUT contract (command, validator, result DTO, audit payload)

**Files (disjoint from Task 3):** Create `Update/UpdatePoiCommand.cs`, `Update/UpdatePoiCommandValidator.cs`, `Update/UpdatePoiResultDto.cs`, `Update/PoiUpdateMessages.cs`, `Update/PoiUpdateAuditPayload.cs`; Test `.../Update/UpdatePoiCommandValidatorTests.cs`, `.../Update/PoiUpdateAuditPayloadTests.cs`.

**Interfaces - Produces:**
```csharp
public sealed record UpdatePoiCommand(string Name, int CategoryId, decimal? Latitude, decimal? Longitude,
    string? Address, string? Description,
    [property: JsonConverter(typeof(StrictStringEnumJsonConverterFactory))] IndoorOutdoorType? IndoorOutdoor,
    int? AverageVisitDurationMinutes, bool? HasShelter,
    IReadOnlyCollection<CreatePoiOpeningHourInput>? OpeningHours, IReadOnlyCollection<int>? TagIds,
    DateTimeOffset? ExpectedUpdatedAtUtc, bool ConfirmDuplicate = false, string? ReferenceSnapshotToken = null)
    : IRequest<Result<UpdatePoiResultDto>> { [JsonIgnore] public long PoiId { get; init; } }
public sealed record UpdatePoiResultDto(string MessageCode, string Message, IReadOnlyList<string> ChangedFields, AdminPoiDetailDto Poi);
public static class PoiUpdateMessages { public const string Msg192 = "MSG192"; public const string Msg192Message = "Point of interest updated successfully."; }
public sealed record PoiReferenceAcknowledgement(int ActiveItinerariesCount, int ActiveRoutesCount, int OpenCommercialBookingsCount, string ReferenceSnapshotToken);
internal static class PoiUpdateAuditPayload { static (string BeforeData, string AfterData) Build(PoiMasterData before, PoiMasterData after,
    IReadOnlyList<string> changedFields, PoiReferenceAcknowledgement? acknowledged); }
```

- [ ] **Step 1: Failing tests**. Validator: a valid full command passes (including `OpeningHours = []`, `TagIds = []`); each failing case yields an error on the named property: empty name; name 201 chars after trim; `CategoryId` 0; `Latitude` null / 91 / -91; `Longitude` null / 181; address 401; description 2001; `IndoorOutdoor` null and undefined enum value; duration 0 and **null**; `HasShelter` **null**; `TagIds` **null**, containing 0, or duplicated; `OpeningHours` **null**, day 7, `DayOfWeek` null, two entries same day, open >= close, closed day with times; `ExpectedUpdatedAtUtc` **null**; `PoiId` 0; token longer than 64 chars. Payload: `Build_UsesOnlyChangedFieldsInBeforeAndAfter`; `Build_AfterDataHasChangedFieldsChangesAndAcknowledgedReferences` (`null` when no acknowledgement, object with the three counts and token otherwise); `Build_SerializesOpeningHoursWithIntegerDayAndTimeStrings` (`"dayOfWeek": 1`, `"openTime": "08:00:00"`); `Build_SerializesIndoorOutdoorAsName`; property names are camelCase.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~UpdatePoiCommandValidatorTests|FullyQualifiedName~PoiUpdateAuditPayloadTests"` -> FAIL.
- [ ] **Step 3: Implement.** Validator mirrors `CreatePoiCommandValidator` rule by rule (same length constants, trimmed-length helper), reuses `CreatePoiOpeningHourInputValidator` via `RuleForEach(...).SetValidator(...)`, adds the new NotNull rules above. Payload builder uses `JsonSerializerDefaults.Web`; values taken from `PoiMasterData` by field name through a `switch` on `PoiMasterDataFields` constants.
- [ ] **Step 4: Run** the filter -> PASS. Report output.
- [ ] **Step 5: Format check, restore Golden, commit** `feat(api): add UC-52 update command, validator and audit payload`.

**Wave 2 integration (controller):** review both tasks (two stages), cherry-pick Task 3 then Task 4, build in main worktree, run `GetAdminPoiDetailQueryHandlerTests|UpdatePoiCommandValidatorTests|PoiUpdateAuditPayloadTests`.

---

## Wave 3 - PUT handler and endpoint

### Task 5: Handler core (sequential, main worktree)

**Files:** Create `Update/UpdatePoiCommandHandler.cs`; Test `.../Update/UpdatePoiCommandHandlerTests.cs`.

**Interfaces - Consumes:** Tasks 1-4. **Produces:** `public sealed class UpdatePoiCommandHandler(IApplicationDbContext dbContext, ICurrentUserService currentUserService, IDateTimeProvider dateTimeProvider, IPoiDeactivationLock poiLock) : IRequestHandler<UpdatePoiCommand, Result<UpdatePoiResultDto>>` implementing, in this order inside `ExecuteInSerializableTransactionAsync` after `poiLock.AcquireAsync(command.PoiId, ct)`: DB actor re-check (`ManagedPoiErrors.AccessRequired`, `PoiDeactivationErrors.Msg126Message`) -> load POI **tracked** with `OpeningHours`, `PoiTags` (`Poi.NotFound`) -> `Poi.Inactive` -> `Poi.StaleVersion` (`ExpectedUpdatedAtUtc != poi.UpdatedAtUtc`, instant compare) -> category and tags exist (`Poi.ReferenceNotFound`) -> D2 block (`Poi.CategoryChangeBlocked`, metadata `hasProviderLink`, `commercialServiceCount`, only when `categoryId` changed) -> build `PoiMasterData.Normalize` from the command, `ChangedFields`; empty -> success no-op (`changedFields: []`, no write) -> `ApplyMasterData`, `AuditLog.CreatePoiUpdated` from `PoiUpdateAuditPayload.Build`, one `SaveChangesAsync` -> result `UpdatePoiResultDto(Msg192, Msg192Message, changedFields, await AdminPoiDetailReader.ReadAsync(...))`. Duplicate and reference confirmation are added in Task 6 at the marked points (leave a clearly named private method stub `CheckDuplicateAsync`/`CheckReferencesAsync` returning success).

- [ ] **Step 1: Failing tests** (in-memory `TestDbContext`, `StubPoiDeactivationLock` pattern from `DeactivatePoiHandlersTests`; use `PoiUpdateTestSeeds`): `Handle_StaffAndAdministrator_UpdateAllFieldsAndWriteOneAuditRow` (assert stored values, `UpdatedAtUtc == now`, `Status` unchanged, one `POI_UPDATE` row whose `AfterData` lists exactly the changed fields, `TransactionExecutionCount == 1`); `Handle_NonActiveOrWrongRole_ReturnsAccessRequiredAndWritesNothing` (Traveler, TourOperator, inactive Staff, inactive Admin); `Handle_MissingPoi_ReturnsNotFound`; `Handle_InactivePoi_ReturnsInactiveAndWritesNothing`; `Handle_StaleVersion_ReturnsStaleVersionAndWritesNothing`; `Handle_MissingCategoryOrTag_ReturnsReferenceNotFound`; `Handle_CategoryChangeWithProviderLinkOrCommercialService_IsBlockedWithMetadata`; `Handle_UnchangedCategoryWithCommercialData_Succeeds`; `Handle_CategoryChangeWithoutCommercialData_Succeeds`; `Handle_ResendingCurrentValues_IsNoOp` (spaces around name, whitespace-only address, coordinates with 7 decimals -> `changedFields` empty, zero audit rows, `UpdatedAtUtc` unchanged); `Handle_ClearsOpeningHoursAndTagsWhenEmptyListsSent`; `Handle_IgnoresRequestStatus` is covered at API level (Task 8); `Handle_AuditFailure_LeavesPoiUnchanged` using the unit `TestDbContext` completion-failure hook if available, otherwise covered by Task 9.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~UpdatePoiCommandHandlerTests"` -> FAIL.
- [ ] **Step 3: Implement** the handler per the Interfaces order. Tracking stays on; never use `AsNoTracking` for the POI load; call `db.ClearTrackedEntities()` before the final read only if the in-transaction reader needs fresh data.
- [ ] **Step 4: Run** the filter -> PASS.
- [ ] **Step 5: Format check, restore Golden, commit** `feat(api): implement UC-52 update POI handler core`.

### Task 6 and Task 7 - Parallel (separate worktrees `_t6`, `_t7`; base = Task 5 tip)

### Task 6: Duplicate check and MSG194 reference confirmation

**Files (disjoint from Task 7):** Modify `Update/UpdatePoiCommandHandler.cs` (only `CheckDuplicateAsync` and `CheckReferencesAsync` bodies); Test `.../Update/UpdatePoiCommandHandlerGuardTests.cs`.

- [ ] **Step 1: Failing tests**: `Handle_NameOrCoordinateChangeMatchingOtherActivePoi_ReturnsPossibleDuplicateWithExistingId`; `...WithConfirmDuplicate_Succeeds`; `Handle_MatchIgnoresThisPoiAndInactivePois`; `Handle_NeitherNameNorCoordinatesChanged_SkipsDuplicateCheck`; `Handle_PlanningAffectingChangeOnReferencedPoiWithoutToken_ReturnsReferenceMismatchWithMsg194Metadata` (Theory over latitude, longitude, one opening-hour, category change; metadata `messageCode == PoiDeactivationErrors.Msg194`, the three counts, current token); `...WithStaleToken_ReturnsReferenceMismatch`; `...WithCurrentToken_SucceedsAndAuditAfterDataHasAcknowledgedReferences`; `Handle_NonPlanningChangeOnReferencedPoi_NeedsNoToken` (name/description/tags/shelter); `Handle_PlanningChangeOnUnreferencedPoi_NeedsNoToken` (and `acknowledgedReferences` is null).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~UpdatePoiCommandHandlerGuardTests"` -> FAIL.
- [ ] **Step 3: Implement** `CheckDuplicateAsync` (same query as `CreatePoiCommandHandler`: Active, same 6-decimal lat/lng, `Name.ToUpper()` equal, `Id != this`; only when name or coordinates changed) and `CheckReferencesAsync` (`PoiReferenceSnapshot.ActiveRoutes` + `ReadAsync` + `CreateToken` as in `DeactivatePoiCommandHandler`; required only when `PoiMasterData.IsPlanningAffecting` and any count > 0; mismatch uses `PoiDeactivationErrors.ReferenceMismatch` with the same metadata keys as Deactivate; on success pass the acknowledgement to `PoiUpdateAuditPayload.Build`). Wire the results into the core pipeline order (duplicate, then references, before apply).
- [ ] **Step 4: Run** both `UpdatePoiCommandHandlerGuardTests` and `UpdatePoiCommandHandlerTests` -> PASS.
- [ ] **Step 5: Format check, restore Golden, commit** `feat(api): add duplicate and reference confirmation to POI update`.

### Task 7: PUT controller and endpoint authorization

**Files (disjoint from Task 6):** Create `TripMate.Api/Controllers/V1/PoiUpdateController.cs`; Test `tests/TripMate.Api.IntegrationTests/PointsOfInterest/UpdatePoiAuthorizationEndpointTests.cs`.

- [ ] **Step 1: Failing tests** (`TripMateApiFactory`, `CreateAuthenticatedClient(userId, role)`, seeds via the factory services like `CreatePoiEndpointTests.SeedAsync`): `Put_ActiveStaff_Returns200WithMsg192AndChangedFields`; `Put_ActiveAdministrator_Returns200`; `Put_TravelerAndTourOperator_Return403WithAccessRequiredCodeAndNoStore`; `Put_NoToken_Returns401`; `Put_JwtRoleStaffButDbUserLocked_WithValidBody_Returns403` and `...WithInvalidBody_Returns400` (pins D1/§5.2 order: validation before the DB actor re-check); `Get_StaffAdministrator_Return200WithNoStore` (GET from Task 3); `Put_RouteIdWinsAndBodyStatusAndIdAreIgnored` (body has `status: "Inactive"`, `id: 999`, `createdById: 5` -> 200, POI stays Active, id from route).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~UpdatePoiAuthorizationEndpointTests"` -> FAIL.
- [ ] **Step 3: Implement** `PoiUpdateController(ISender)`, `[Route("api/v1/admin/pois")]`, `[HttpPut("{id:long}")]`, `[TypeFilter(typeof(ManagedPoiAuthorizationFilter))]`, `command with { PoiId = id }`, `result.IsSuccess ? Ok(result.Value) : HandleFailure(result)`, SQL/transient failure -> 503 `PoiDeactivationErrors.Unavailable` + MSG127 (same catch as `PoiManagementController.Deactivate`), `ProducesResponseType` for 200, 400 `ValidationProblemDetails`, 401, 403, 404, 409 `ErrorCodeProblemDetails`, 503.
- [ ] **Step 4: Run** the filter -> PASS.
- [ ] **Step 5: Format check, restore Golden, commit** `feat(api): add admin POI update endpoint (UC-52)`.

**Wave 3 integration:** two-stage review of Tasks 6 and 7, cherry-pick 6 then 7, build, run `UpdatePoiCommandHandlerTests|UpdatePoiCommandHandlerGuardTests|UpdatePoiAuthorizationEndpointTests|GetAdminPoiDetailQueryHandlerTests` in the main worktree.

---

## Wave 4 - Verification tasks (parallel, separate worktrees `_t8` to `_t10`; Task 11 needs no build)

### Task 8: API tests for the error table

**Files:** Test `tests/TripMate.Api.IntegrationTests/PointsOfInterest/UpdatePoiEndpointTests.cs`.

- [ ] **Step 1: Write tests** (each asserts status, `errorCode`, and that nothing was stored): validation `400` for empty name / out-of-range coordinates / `null` `openingHours` / `null` `tagIds` / missing `expectedUpdatedAtUtc` / `dayOfWeek` sent as string `"Monday"` (-> 400, pins integer wire format); `404 Poi.NotFound`; `404 Poi.ReferenceNotFound`; `409 Poi.Inactive`; `409 Poi.StaleVersion`; `409 Poi.CategoryChangeBlocked` (metadata present); `409 Poi.PossibleDuplicate` with `existingPoiId`, then 200 with `confirmDuplicate: true`; `409 POI.ReferenceMismatch` with `messageCode MSG194` and counts, then 200 resubmitting the returned token; `Put_EchoingUpdatedAtVerbatim_Succeeds` and `Put_UpdatedAtTruncatedToMilliseconds_Returns409StaleVersion` (GET, then PUT with `updatedAtUtc` re-formatted to 3 fractional digits); `Put_ThenGet_ReflectsNewValuesAndNewUpdatedAt`; `Put_NoOp_Returns200WithEmptyChangedFields`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~UpdatePoiEndpointTests"`. Expected: PASS (product code exists). Any FAIL is a product bug: stop and report instead of editing product files here.
- [ ] **Step 3: Format check, restore Golden, commit** `test(api): cover UC-52 update POI endpoint contract`.

### Task 9: SQL Server tests

**Files:** Test `tests/TripMate.Api.IntegrationTests/PointsOfInterest/UpdatePoiSqlServerTests.cs` (`[SqlServerFact]` + `[Trait("Category","SqlServer")]`, `SqlServerTestDatabase.CreateAsync()`, pattern from `CreatePoiSqlServerTests`).

- [ ] **Step 1: Write tests**: `Handle_ReplacesOpeningHoursAndTagsInPlace` (same day kept, day removed, day added, tags changed, then both cleared to `[]` and re-added; rows verified by raw SQL); `Handle_PersistsAuditRowInSameTransaction` (`POI_UPDATE`, `AfterData.changedFields`); `Handle_WhenAuditSaveFails_RollsBackPoiChange` (force failure with an invalid audit payload length or a test `SaveChanges` interceptor already used in the SQL tests); `TwoConcurrentUpdates_OnlyOneWins` (both with the same `expectedUpdatedAtUtc`: one 200, one `Poi.StaleVersion`); `UpdateRacingDeactivate_NeverBothSucceed` (final state either Inactive with old data or updated+Active, never updated+Inactive); `Handle_PreservesNonEditableColumns` (scenic score, photo rating, source URL, verified at, tripadvisor id, created by/at unchanged).
- [ ] **Step 2: Run** with `TRIPMATE_SQLSERVER_TEST_CONNECTION` set: `--filter "Category=SqlServer&FullyQualifiedName~UpdatePoiSqlServerTests"`. Expected: PASS. If the variable is not available, report **NOT RUN** (do not claim pass).
- [ ] **Step 3: Format check, restore Golden, commit** `test(api): add UC-52 SQL Server persistence and concurrency tests`.

### Task 10: OpenAPI contract

**Files:** Modify `TripMate.Api/OpenApi/PoiContractSchemaFilter.cs`; Test `tests/TripMate.Api.IntegrationTests/PointsOfInterest/UpdatePoiOpenApiTests.cs`.

- [ ] **Step 1: Failing test** (pattern of `PointsOfInterestOpenApiTests`): `/api/v1/admin/pois/{id}` has `get` (200 `AdminPoiDetailDto`, 401, 403, 404) and `put` (200 `UpdatePoiResultDto`, 400, 401, 403, 404, 409, 503); `UpdatePoiCommand` schema: required `name`, `categoryId`, `latitude`, `longitude`, `indoorOutdoor`, `averageVisitDurationMinutes`, `hasShelter`, `openingHours`, `tagIds`, `expectedUpdatedAtUtc`; no `status`/`id`/`poiId` property; `openingHours.items` -> `CreatePoiOpeningHourInput` whose `dayOfWeek` is `integer` with minimum 0 and maximum 6; `PoiOpeningHourDto.dayOfWeek` is `integer`; `indoorOutdoor` enum equals `Indoor/Outdoor/Mixed`; `expectedUpdatedAtUtc` is `date-time`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~UpdatePoiOpenApiTests"` -> FAIL.
- [ ] **Step 3: Implement** schema branches for `UpdatePoiCommand`, `UpdatePoiResultDto`, `AdminPoiDetailDto` (+ nested DTOs) in `PoiContractSchemaFilter` using `nameof`/constants, no literal bounds (AGENTS 4.1).
- [ ] **Step 4: Run** the filter plus `PointsOfInterestOpenApiTests` -> PASS.
- [ ] **Step 5: Format check, restore Golden, commit** `feat(api): document UC-52 update POI in OpenAPI`.

### Task 11: Handoff document (no dotnet)

**Files:** Create `D:/Capstone_Project_Production/Handoff/UC-52-update-poi-be-handoff.md` (outside the repo, never committed). Vietnamese, same structure as `UC-34-update-operator-profile-be-handoff.md` (A task là gì, B đã làm xong, C còn lại, D quyết định thiết kế, E điểm kỹ thuật, F kết quả xác minh, G chạy lại, H file thay đổi, I lưu ý khác).

- [ ] **Step 1: Draft** from the spec while Tasks 8-10 run: A (UC-52 text, SRS §3.9.3.2, BR-87/115/120/121/130, MSG01/126/127/143/192/194, numbering note UC-51/UC-52), C (follow-ups: commercial/photo/contact edits, route review flag, FE Update screen, `IPoiDeactivationLock` name), D (D1-D11), E must contain: FE must echo `updatedAtUtc` **verbatim** (7 fractional digits; never via `new Date().toISOString()`), `dayOfWeek` is an integer 0..6, MSG194 flow (send the token only after the dialog, CR-05), error-code table, `status` not editable, category control disable hint from `commercialLinks`, the validation-before-DB-recheck order.
- [ ] **Step 2: Fill in section B, F, H after Wave 4 integration** with real counts, commit hashes and files; mark every unrun check (for example SQL tests) as **NOT RUN** with the reason. Do not state a result that was not produced.

**Wave 4 integration:** two-stage review of Tasks 8-10, cherry-pick 8, 9, 10, build once, run their three test classes serially. If a test exposes a product bug, the controller fixes it in the main worktree with a failing-test-first commit.

---

## Wave 5 - Final gate (controller, serial)

- [ ] `dotnet build TripMate.slnx --nologo -v q`; `dotnet test TripMate.slnx --nologo --filter "Category!=SqlServer&Category!=Redis"` (CI parity; long run) and the SQL classes if the connection variable is available. Record exact counts. Restore Golden.
- [ ] `dotnet format TripMate.slnx --verify-no-changes --no-restore --include <all files changed on the branch>` is clean.
- [ ] `git diff develop...HEAD --stat`: confirm no changes to Create, Deactivate, commercial or route files; confirm acceptance criteria 1-11 of the spec each map to a passing test (list the mapping in the handoff, section F).
- [ ] Two-stage whole-branch review (spec compliance, then code quality and security); fix Critical findings with new commits.
- [ ] Finalize the handoff (Task 11 step 2), then present merge / PR / keep / discard options. Do not push or open a PR unless asked.
- [ ] Clean up leftover temporary worktrees; keep `_wt/Capstone_BE_uc52`.

## Self-Review

- **Spec coverage:** D1 -> Tasks 2, 3, 5, 7; D2 -> Tasks 2, 5; D3 -> Tasks 5, 9; D4 -> Tasks 1, 4, 5, 9; D5 -> Task 6; D6 -> Tasks 4, 5; D7 -> Task 4; D8 -> Task 6; D9 -> Tasks 5, 8, 9; D10 -> Tasks 5, 9; D11 -> Tasks 1, 9; contract and error table -> Tasks 7, 8, 10; spec notes 1-3 -> Tasks 7, 8, 10, 11. Acceptance criteria 1-11 mapped in Wave 5.
- **Type consistency:** `PoiMasterData`, `PoiMasterDataFields`, `AdminPoiDetailDto`, `UpdatePoiCommand`, `UpdatePoiResultDto`, `PoiUpdateAuditPayload.Build`, `ManagedPoiAuthorizationFilter` are defined once (Tasks 1, 2, 4) and only consumed afterwards.
- **Open risk to watch:** EF removal of `PoiTag` rows through the collection (orphan deletion) is only proven by Task 9; if it fails there, fix in Task 1's `ApplyMasterData` with an explicit removal path and add a regression test.
