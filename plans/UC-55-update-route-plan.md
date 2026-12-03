# UC-55 Update Route Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let a Staff member edit, deactivate and activate an existing route (BE API + FE web screen) with audit, optimistic concurrency and no schema change.

**Architecture:** Extend the existing `Features/Routes` slice (UC-54): guarded domain methods on `RouteSegment`, three MediatR commands and one query run in a SERIALIZABLE transaction with the audit row, exposed by four new `RoutesController` actions. FE adds an edit page, service functions and `[id]` proxy handlers next to the Create Route feature.

**Tech Stack:** .NET 10, EF Core (SQL Server, database-first), MediatR, FluentValidation, xUnit + FluentAssertions; Next.js App Router, React, Vitest.

**Spec:** `specs/UC-55-update-route-spec.md` (BE worktree `_wt/Capstone_BE_uc55`, branch `feature/uc55-update-route`). FE worktree: `_wt/Capstone_FE_uc55`, same branch name.

## Global Constraints

- Staff only (active `Staff` account); other roles `403` MSG126; no token `401`. Re-checked in the handler inside the transaction.
- No schema change, no migration, no new package. Zero magic strings: new codes are constants on `RouteErrors` / `AuditActionTypes`.
- Messages: MSG01, MSG126, MSG127, MSG140 ("Route updated successfully."), MSG141 ("Select two different Active points of interest."), MSG143 ("Distance and estimated travel time must be positive values.").
- Status codes: MSG01 / MSG141 / MSG143 / `Routes.InvalidInput` = `400`; `Routes.NotFound` = `404`; `Routes.DuplicateRoute`, `Routes.StaleVersion`, `Routes.AlreadyActive`, `Routes.AlreadyInactive` = `409`; persistence failure MSG127 = `503`.
- Audit rows (`ROUTE_UPDATE`, `ROUTE_DEACTIVATE`, `ROUTE_ACTIVATE`, entity `RouteSegment`) are written in the same transaction as the change; none for rejected, failed or no-op attempts.
- Limits unchanged from Create: distance in (0, 9,999.99] with 2 decimals, duration positive int, note at most 2,000 chars, transport mode one of `TransportMode`.
- No itinerary-count area on the screen and no fake fallback values. Do not commit, push or open PRs until the developer asks (AGENTS.md 5.1); the "Commit" steps below are local commits on the feature branch and need that go-ahead first.
- Do not touch the TM-300 files in the main BE checkout.

## Review Focus

- Staff opens a route whose POI was deactivated (flagged, Inactive): non-endpoint edits must save; flag must stay while an endpoint is still Inactive.
- Two Staff save the same route: second save gets `409 Routes.StaleVersion`, nothing stored.
- Save changes nothing: `200`, `changedFields: []`, no audit row.
- Edited triple collides with another route: `409 Routes.DuplicateRoute`, and renaming a route onto its own triple is not a duplicate.
- Audit failure must roll back the route change (and a repeated Deactivate / Activate must not write a second audit row).

---

## BE tasks (worktree `_wt/Capstone_BE_uc55`)

### Task 1: Domain methods on `RouteSegment`

**Files:**
- Modify: `src/TripMate.Domain/Entities/RouteSegment.cs`
- Test: `tests/TripMate.Application.UnitTests/Domain/RouteSegmentUpdateTests.cs`

**Interfaces:**
- Produces on `RouteSegment`:
  - `void Update(PointOfInterest from, PointOfInterest to, decimal distanceKm, int estimatedDurationMinutes, TransportMode transportMode, string? routeNote)`
  - `void Deactivate()` and `void Activate()`

- [ ] **Step 1: Write failing tests** (`RouteSegmentUpdateTests`), one `[Fact]` each: `Update_ReplacesFieldsAndTrimsNote`; `Update_ChangedEndpointMustBeActive` (throws `ArgumentException`); `Update_OriginEqualToDestinationThrows`; `Update_ActiveRouteRejectsUnchangedInactiveEndpoint`; `Update_InactiveRouteKeepsUnchangedInactiveEndpointAndKeepsFlag`; `Update_ClearsReviewFlagWhenBothEndpointsActive` (flag set via `DeactivateForEndpointReview` first, then both POIs Active: `RequiresReview` false, `ReviewFlaggedAtUtc` and `ReviewFlagReason` null, `Status` still Inactive); `Update_RejectsDistanceAbove9999_99OrThreeDecimals`; `Deactivate_SetsInactiveAndLeavesFlagUntouched`; `Deactivate_WhenInactiveThrowsInvalidOperation`; `Activate_RequiresBothEndpointsActiveAndClearsFlag`; `Activate_WhenActiveThrowsInvalidOperation`.
- [ ] **Step 2: Run** `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~RouteSegmentUpdateTests"`. Expected: build FAIL (members missing).
- [ ] **Step 3: Implement** the three methods with the same invariants and exception types as `Create` (D3 to D7 of the spec; "changed endpoint" means id differs from the current `FromPoiId` / `ToPoiId`; `Activate` reads the loaded `FromPoi` / `ToPoi` navigations).
- [ ] **Step 4: Run** the same filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): add route update and status methods to RouteSegment`.

### Task 2: Contracts, error codes, audit constants, concurrency token

**Files:**
- Modify: `src/TripMate.Application/Features/Routes/RouteContracts.cs`, `src/TripMate.Domain/Common/AuditActionTypes.cs`, `src/TripMate.Api/Common/ApiControllerBase.cs` (status map next to the existing `RouteErrors.DuplicateRoute` line)
- Create: `src/TripMate.Application/Features/Routes/RouteConcurrencyToken.cs`
- Test: `tests/TripMate.Application.UnitTests/Features/Routes/RouteConcurrencyTokenTests.cs`

**Interfaces:**
- Produces:
  - `RouteErrors`: `Msg140`, `Updated`, `NotFound` (`"Routes.NotFound"`), `StaleVersion`, `AlreadyActive`, `AlreadyInactive` (all `Routes.*`).
  - `RouteDto` gains optional trailing params `string? ConcurrencyToken = null, IReadOnlyList<string>? ChangedFields = null` (plan-time simplification of the spec's `RouteDetailDto` / `RouteUpdateResultDto`: same JSON shape, one record; `RouteDto.From` stays unchanged, list responses leave both null).
  - `AuditActionTypes.RouteUpdate`, `RouteDeactivate`, `RouteActivate`.
  - `internal static class RouteConcurrencyToken { static string Compute(RouteSegment route) }`: SHA-256 hex over endpoints, distance, duration, mode, note, status, review flag (same style as `PoiReferenceSnapshot.CreateToken`).
  - Records: `UpdateRouteCommand` (`[JsonIgnore] long Id`, nullable fields as in `CreateRouteCommand`, `string? ConcurrencyToken`), `DeactivateRouteCommand(long Id, string? ConcurrencyToken)`, `ActivateRouteCommand(long Id, string? ConcurrencyToken)`, `RouteStatusRequest(string? ConcurrencyToken)` (body type), `GetRouteQuery(long Id)`, all `IRequest<Result<RouteDto>>`.

- [ ] **Step 1: Write failing tests**: `Token_IsStableForSameValues`, `Token_ChangesWhenAnyEditableFieldStatusOrFlagChanges` (Theory over each field).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~RouteConcurrencyTokenTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** the items above; map `NotFound` to 404 and `StaleVersion` / `AlreadyActive` / `AlreadyInactive` to 409 in `HandleFailure`.
- [ ] **Step 4: Run** the filter. Expected: PASS; `dotnet build` clean.
- [ ] **Step 5: Commit** `feat(api): add route update contracts and concurrency token`.

### Task 3: `GetRouteQueryHandler`

**Files:**
- Modify: `src/TripMate.Application/Features/Routes/RouteQueryHandlers.cs`
- Test: `tests/TripMate.Application.UnitTests/Features/Routes/GetRouteTests.cs`

**Interfaces:**
- Consumes: Task 2 contracts, `RouteAccess.IsActiveStaff`.
- Produces: `GetRouteQueryHandler : IRequestHandler<GetRouteQuery, Result<RouteDto>>` returning any-status route with `ConcurrencyToken`, review flag fields; `Routes.NotFound` when missing; `Msg126` for non-Staff.

- [ ] **Step 1: Write failing tests**: `Returns_RouteWithTokenAndReviewFlag_ForInactiveRoute`, `Unknown_Id_ReturnsNotFound`, `NonActiveStaff_ReturnsMsg126` (Theory like `CreateRouteTests.NonActiveStaffRejected`).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~GetRouteTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** with `AsNoTracking` and `Include(FromPoi/ToPoi)`.
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): add admin get route query`.

### Task 4: `UpdateRouteCommand` validator and handler

**Files:**
- Create: `src/TripMate.Application/Features/Routes/UpdateRouteCommandValidator.cs`, `src/TripMate.Application/Features/Routes/UpdateRouteCommandHandler.cs`
- Modify: `src/TripMate.Application/Features/Routes/CreateRouteCommandValidator.cs` only to share the field rules (internal helper); Create behavior and its tests must not change.
- Test: `tests/TripMate.Application.UnitTests/Features/Routes/UpdateRouteTests.cs`

**Interfaces:**
- Consumes: Tasks 1 and 2. Same constructor shape as `CreateRouteCommandHandler` (`IApplicationDbContext`, `ICurrentUserService`, `IDateTimeProvider`, optional logger).
- Produces: `UpdateRouteCommandHandler : IRequestHandler<UpdateRouteCommand, Result<RouteDto>>`. Success returns `RouteDto` with `MessageCode = Msg140`, `Message = Updated`, `ChangedFields` (camelCase, sorted ordinally), fresh `ConcurrencyToken`.
- Flow (spec D1 to D12): Staff re-check, validation, then inside `ExecuteInSerializableTransactionAsync` (deadlock retry and `Msg127` catch as in Create): load tracked route with POIs (`NotFound`) → token mismatch `StaleVersion` → resolve requested endpoints (changed endpoint not Active or missing: `Msg141`; Active route with unchanged inactive endpoint: `Msg141` with metadata `canDeactivate = true`) → duplicate triple on another id (only if triple changed): `DuplicateRoute` → compute changed fields; none: return success without write or audit → `route.Update(...)` → save → add `AuditLog.CreateRecordedOutcome(..., RouteUpdate, ...)` with `beforeData` / `afterData` per spec D10 → save.

- [ ] **Step 1: Write failing tests** (xUnit, `TestDbContext.Create()`): `ValidUpdate_PersistsChangesAndWritesAuditWithChangedFields`; `NoChange_ReturnsSuccessWithEmptyChangedFields_NoAuditRow`; `StaleToken_ReturnsStaleVersion_NothingStored`; `UnknownRoute_ReturnsNotFound`; `ChangedEndpointInactive_ReturnsMsg141`; `OriginEqualsDestination_ReturnsMsg141`; `NonPositiveNumbers_ReturnMsg143`; `EmptyRequiredField_ReturnsMsg01`; `DuplicateTripleOfAnotherRoute_ReturnsDuplicateRoute`; `SameTripleOnSameRoute_IsNotDuplicate`; `ActiveRouteWithInactiveEndpoint_ReturnsMsg141WithCanDeactivate`; `InactiveFlaggedRoute_SavesNoteEditAndKeepsFlagWhileEndpointInactive`; `InactiveFlaggedRoute_ClearsFlagAfterEndpointReplacedByActivePoi_StatusStaysInactive`; `ClientCannotChangeStatus` (status ignored); `NonStaff_ReturnsMsg126`; `AuditSaveFailure_RollsBackRouteChange_ReturnsMsg127` (use the failure-injection pattern already used in `CreateRouteTests`).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~UpdateRouteTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** validator + handler as described.
- [ ] **Step 4: Run** `--filter "FullyQualifiedName~Routes"` (includes CreateRouteTests). Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): add update route command`.

### Task 5: Deactivate and Activate handlers

**Files:**
- Create: `src/TripMate.Application/Features/Routes/RouteStatusCommandHandlers.cs` (both handlers, shared private helper for load/token/audit)
- Test: `tests/TripMate.Application.UnitTests/Features/Routes/RouteStatusTests.cs`

**Interfaces:**
- Consumes: Tasks 1, 2, 4 (same transaction pattern).
- Produces: `DeactivateRouteCommandHandler`, `ActivateRouteCommandHandler` (`Result<RouteDto>`, success `Msg140`, new token, `ChangedFields` = `["status"]`, plus `requiresReview` when the flag cleared).

- [ ] **Step 1: Write failing tests**: `Deactivate_SetsInactive_WritesRouteDeactivateAudit_KeepsFlag`; `Deactivate_AlreadyInactive_ReturnsAlreadyInactive_NoSecondAudit`; `Activate_ActivatesAndClearsFlag_WritesRouteActivateAudit`; `Activate_WithInactiveEndpoint_ReturnsMsg141_NothingStored`; `Activate_AlreadyActive_ReturnsAlreadyActive`; `StaleToken_ReturnsStaleVersion_ForBoth`; `NotFound_ForBoth`; `NonStaff_ReturnsMsg126_ForBoth`; `AuditFailure_RollsBackStatusChange`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~RouteStatusTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** both handlers.
- [ ] **Step 4: Run** `--filter "FullyQualifiedName~Routes"`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): add route deactivate and activate`.

### Task 6: Controller actions, OpenAPI, endpoint tests

**Files:**
- Modify: `src/TripMate.Api/Controllers/V1/RoutesController.cs`, `src/TripMate.Api/OpenApi/RouteContractSchemaFilter.cs`
- Test: `tests/TripMate.Api.IntegrationTests/Routes/UpdateRouteEndpointTests.cs` (same factory and helpers as `CreateRouteEndpointTests`)

**Interfaces:**
- Consumes: Tasks 2 to 5.
- Produces: `GET {id:long}`, `PUT {id:long}` (binds `UpdateRouteCommand` then `command with { Id = id }`), `POST {id:long}/deactivate`, `POST {id:long}/activate` (body `RouteStatusRequest`); `[ProducesResponseType]` per spec table; `RouteContractSchemaFilter` marks the PUT required fields and reuses the Create limits via `nameof` / `RouteSegment` constants.

- [ ] **Step 1: Write failing tests**: `StaffUpdate_IsPersistedWithAuditAndReturnsMsg140`; `Get_ReturnsRouteWithConcurrencyTokenForInactiveRoute`; `OtherRoles_Get_Put_Deactivate_Activate_Return403` (Theory Administrator, Traveler, TourOperator); `NoToken_Returns401`; `StaleToken_Returns409_RoutesStaleVersion`; `UnknownId_Returns404`; `InvalidBodies_Return400WithExactCodes` (Theory MSG01 / MSG141 / MSG143 / `Routes.InvalidInput`); `Duplicate_Returns409`; `DeactivateThenDeactivate_Returns409AlreadyInactive`; `ActivateWithInactiveEndpoint_Returns400Msg141`; `ClientSentStatus_IsIgnored`; `OpenApi_DescribesUpdateContract` (like the existing OpenAPI test).
- [ ] **Step 2: Run** `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~UpdateRouteEndpointTests"`. Expected: FAIL (404 / missing actions).
- [ ] **Step 3: Implement** controller actions and schema filter.
- [ ] **Step 4: Run** `--filter "FullyQualifiedName~Routes"` on both test projects. Expected: PASS (SQL-gated tests report skipped when no SQL Server is configured; report that honestly).
- [ ] **Step 5: Commit** `feat(api): expose update route endpoints`.

### Task 7: SQL Server tests and consumer effect

**Files:**
- Test: `tests/TripMate.Api.IntegrationTests/Routes/UpdateRouteSqlServerTests.cs` (pattern: `CreateRouteSqlServerTests`, `[SqlServerFact]`, `SqlServerTestDatabase`; consumer check pattern: `RouteConsumersSqlServerTests`)

- [ ] **Step 1: Write tests**: `Put_PersistsChangeAndAudit_InOneTransaction`; `Put_ToExistingTriple_Returns409_AndUniqueIndexHolds`; `ConcurrentPutsWithSameToken_OneSucceedsOneStale`; `Deactivate_RemovesRouteFromCatalogRouteDurationProvider`; `Update_DistanceDuration_IsSeenByCatalogRouteDurationProvider`.
- [ ] **Step 2: Run** `dotnet test tests/TripMate.Api.IntegrationTests --filter "Category=SqlServer&FullyQualifiedName~UpdateRouteSqlServerTests"` with the repo's SQL Server test setting (see `SqlServerFactAttribute`). Expected: PASS. If no SQL Server is available, say "not run", never "passed".
- [ ] **Step 3: Commit** `test(api): add update route SQL Server tests`.

### Task 8: BE verification

- [ ] **Step 1:** `dotnet build TripMate.slnx -c Release` and `dotnet test TripMate.slnx` from the worktree. Expected: 0 failures except known environment-gated skips; list any pre-existing flake by name (e.g. PasswordReset, Golden) instead of hiding it.
- [ ] **Step 2:** `git status` shows only UC-55 files; no secrets.

---

## FE tasks (worktree `_wt/Capstone_FE_uc55`)

### Task 9: Service layer (`route-api.ts`)

**Files:**
- Modify: `src/features/admin/routes/services/route-api.ts`
- Test: `src/features/admin/routes/services/route-api.test.ts`

**Interfaces:**
- Produces: `routeMessages.MSG140`; `RouteDto` gains `concurrencyToken?: string; changedFields?: string[]`; `UpdateRouteInput = CreateRouteInput & { concurrencyToken: string }`; `loadRoute(id: number, signal?: AbortSignal): Promise<RouteDto>` (requires token); `updateRoute(id, input): Promise<RouteDto>`; `deactivateRoute(id, token)` and `activateRoute(id, token)` (return `RouteDto`); conflict messages for `Routes.StaleVersion`, `Routes.AlreadyActive`, `Routes.AlreadyInactive`, `Routes.NotFound`. Response must have `messageCode === 'MSG140'` else `RouteApiError(502, MSG127)`; reuse `validateRoute`.

- [ ] **Step 1: Write failing tests**: `loadRoute rejects a response without concurrencyToken`; `updateRoute sends PUT /api/admin/routes/{id} with token and returns MSG140`; `updateRoute maps 409 Routes.StaleVersion to a reload message`; `deactivateRoute / activateRoute POST the token`; `network failure maps to MSG127`.
- [ ] **Step 2: Run** `npx vitest run src/features/admin/routes/services/route-api.test.ts`. Expected: FAIL.
- [ ] **Step 3: Implement** with the existing `request` helper.
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(admin): add update route service functions`.

### Task 10: Proxy handlers

**Files:**
- Modify: `src/features/admin/routes/services/route-proxy.ts`, `route-proxy.test.ts`
- Create: `app/api/admin/routes/[id]/route.ts` (GET, PUT), `app/api/admin/routes/[id]/deactivate/route.ts`, `app/api/admin/routes/[id]/activate/route.ts` (POST), plus a handler test beside them (pattern: `app/api/admin/pois/[id]/route.test.ts`)

**Interfaces:**
- Produces: `proxyRouteById(request: Request, id: string, action?: 'deactivate' | 'activate'): Promise<Response>`: Staff-only, same-origin check for non-GET, id must match `^[1-9]\d*$` else `400`, JSON content type for PUT / POST, forwards body, maps `401 / 403 / 5xx` like `proxyRoutes`, passes 400 / 404 / 409 JSON through. No `Idempotency-Key` for these.

- [ ] **Step 1: Write failing tests**: `rejects non-Staff with 403 MSG126`; `rejects cross-origin PUT`; `rejects a non-numeric id with 400`; `forwards PUT body and bearer token to /api/v1/admin/routes/{id}`; `passes 409 body through`; `maps upstream 5xx to 503 MSG127`.
- [ ] **Step 2: Run** `npx vitest run src/features/admin/routes/services/route-proxy.test.ts "app/api/admin/routes"`. Expected: FAIL.
- [ ] **Step 3: Implement** `proxyRouteById` and the three handler files.
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(admin): proxy update route endpoints`.

### Task 11: Update Route screen and page

**Files:**
- Create: `src/features/admin/routes/components/UpdateRouteView.tsx` (+ `.test.tsx`), `app/admin/(console)/routes/[id]/edit/page.tsx` (+ `page.test.tsx`, pattern: `routes/create/page.tsx`)
- Modify: `src/features/admin/routes/resources/en.ts` (screen copy)

**Interfaces:**
- Consumes: Task 9 functions, `loadRouteOptions`, `validateRoute`, `ConfirmationDialog` (`src/components/ui/ConfirmationDialog.tsx`), `RouteMapPreview`, `FeedbackAlert`, `TextField`.
- Produces: `UpdateRouteView({ routeId }: { routeId: number })`. Page validates `params.id` (positive integer, else `notFound()`), same session / Staff guard as the create page, title `Update Route | TripMate Administration`.
- Behavior: loads route and options; fields pre-filled; the current endpoints are selectable even when no longer in the Active options (shown as "name (inactive)"), a changed endpoint must come from the Active options (MSG141); review-flag banner with `reviewFlagReason`; status control: `[Deactivate Route]` (confirmation dialog, CR-05) when Active, `[Activate Route]` when Inactive; `[Save Changes]` / `[Cancel]`; success shows MSG140 and refreshes values and token; 409 stale shows the reload message with a Reload button; 404 shows not-found with link back; double-submit guarded.

- [ ] **Step 1: Write failing tests**: `prefills the current values and shows the review flag banner`; `blocks save with MSG01 for a cleared required field`; `blocks save with MSG143 for non-positive numbers`; `a changed endpoint outside the Active options shows MSG141`; `saves with the token and shows MSG140`; `deactivate asks for confirmation and cancels without a request`; `confirmed deactivate calls deactivateRoute and switches the control to Activate`; `activate failure with MSG141 keeps the route Inactive and shows the error`; `stale conflict shows reload and refetches`; `MSG127 on network failure keeps entered values`; `does not render any itinerary count`; page tests: `redirects without a session`, `shows access denied for non-Staff`, `invalid id -> notFound`.
- [ ] **Step 2: Run** `npx vitest run src/features/admin/routes/components/UpdateRouteView.test.tsx "app/admin/(console)/routes"`. Expected: FAIL.
- [ ] **Step 3: Implement** the view and page, following `CreateRouteView` structure and DESIGN.md tokens.
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(admin): add update route screen`.

### Task 12: Routes List entry point

**Files:**
- Modify: `src/features/admin/routes/components/RouteDirectoryView.tsx`, `RouteDirectoryView.test.tsx`

- [ ] **Step 1: Write failing test**: `each row has an "Edit" link to /admin/routes/{id}/edit` (accessible name includes origin and destination).
- [ ] **Step 2: Run** `npx vitest run src/features/admin/routes/components/RouteDirectoryView.test.tsx`. Expected: FAIL.
- [ ] **Step 3: Implement** an Actions column with `next/link`.
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(admin): link routes list rows to update route`.

### Task 13: FE verification and handoff

- [ ] **Step 1:** In `_wt/Capstone_FE_uc55` run `npm install`, `npm test`, `npm run lint`, `npm run typecheck`, `npm run build`. Expected: all pass; report any pre-existing failure by name (FE vitest pool quirk is known), never skip a test to get green.
- [ ] **Step 2:** Copy `UC-55-update-route-spec.md` to the FE worktree `specs/` and write the handoff to `D:/Capstone_Project_Production/Handoff/UC-55-update-route-be-handoff.md` (contract, error codes, deviation: no itinerary count, no migration, decisions D1 to D12). Do not push or open PRs until the developer says so.
