# UC-55 Update Route (Staff) - Spec

Status: **APPROVED by the developer on 2026-12-01** (open points 1-4 in section 8 accepted as proposed).
Plan-time note: MSG141 failures return `400` (same as Create, because `HandleFailure` maps unlisted codes to 400),
not `409`; the `canDeactivate` metadata is unchanged. `Routes.NotFound` is `404`; `StaleVersion`, `AlreadyActive`,
`AlreadyInactive` are `409`.

## 1. Context

SRS Report 3, section 3.9.4.2 (UC-55 *Update Route*): a Staff member opens an existing route,
corrects its endpoints, distance, estimated travel time, transport mode or note, or deactivates /
activates it. This includes a route flagged for review because one of its endpoints was
deactivated. Valid changes become effective for later planning and navigation, and the change event
with the changed fields is written to the audit log.

UC-54 *Create Route* is already in `develop` (TM-101): `POST/GET /api/v1/admin/routes`,
`GET /api/v1/admin/routes/options`, entity `RouteSegment`, `RouteDto`, `RouteErrors`, audit action
`ROUTE_CREATE`. UC-55 builds on it and reuses its validation, error codes and transaction pattern.

Already true in code (nothing to build): `CatalogRouteDurationProvider`,
`TourItineraryWarningService` and `ActiveRouteNavigationProjection` already filter
`Status == Active` and both endpoint POIs Active, so an update or deactivation takes effect on the
next planning or navigation call (BR-24, PC-02).

## 2. Scope

Included:
- `GET /api/v1/admin/routes/{id}` (detail for the edit screen, any status).
- `PUT /api/v1/admin/routes/{id}` (change the editable fields).
- `POST /api/v1/admin/routes/{id}/deactivate` and `POST /api/v1/admin/routes/{id}/activate`.
- Domain methods on `RouteSegment`, handlers, validators, DTOs, error codes, three audit action
  constants, OpenAPI contract, unit / API / SQL-backed tests.
- FE web (Staff): Update Route screen, link from the Routes List, proxy routes (section 7).
- Handoff document outside the repository.

Not included (non-goals):
- **"Number of active itineraries that use the route"** (SRS Figure 85 reference area).
  Itineraries store POIs (`ItineraryItems.PointOfInterestId`), not route ids, so no truthful count
  exists today. The screen omits the area; it must not show a fake 0. Recorded as a deviation in the
  PR and handoff.
- Recomputing distance or duration from the map service, route polyline / map preview data
  (BR-35: guidance and geometry belong to the map provider).
- Any change to itineraries, bookings or notifications (BR-27: existing itinerary versions stay
  unchanged).
- Delete route, bulk edit, Mobile work.
- Database schema change: **none** (no migration; all columns exist).

Anti-goals: storing a change without its audit row, an Active route that connects an inactive POI,
silent overwrite between two Staff editing the same route, fake fallback values.

## 3. Decisions

### D1 Role: Staff only
Basis: SRS BR-115 (only Staff maintains routes), same as Create. Active Staff only. Everyone else
(Administrator, Traveler, TourOperator, locked Staff): `403` `RouteErrors.Msg126` / MSG126, no or
invalid token `401`. Enforced by the controller attribute and again in the handler by re-reading the
actor (role and `Active` status) inside the transaction, as Create does.

### D2 Editable fields and PUT semantics
`PUT /{id}` is a full replace of: `fromPoiId`, `toPoiId`, `distanceKm`, `estimatedDurationMinutes`,
`transportMode`, `routeNote`, plus `concurrencyToken` (D8). `routeNote` null or blank clears it.
Validation is identical to Create (reuse the rules: required fields MSG01, endpoints / distinct
MSG141, positive numbers MSG143, distance at most 9,999.99 with 2 decimals, supported transport
mode, note at most 2,000 characters). `status` is not in the PUT body; a client-sent `status` is
ignored and covered by a test.

### D3 Endpoint rules on update (BR-122)
- A **changed** endpoint must be an existing **Active** POI, else `400` MSG141
  `RouteErrors.InvalidEndpoints`. Origin must differ from destination (validator, `400`/MSG141).
- An **unchanged** endpoint is not re-validated for a route that is Inactive **[confirm]**, so Staff
  can still correct distance, duration or note on a route whose endpoint was deactivated.
- An **Active** route whose unchanged endpoint is no longer Active cannot be saved: `400` MSG141 with
  metadata `canDeactivate = true` (SRS 5.a1: the route cannot remain Active and the Staff is offered
  deactivation). Normally this cannot happen because POI deactivation already deactivates the
  connecting routes; it is the safety net.

### D4 Editing an Inactive route **[confirm]**
`PUT` on an Inactive route is allowed (the SRS purpose is to correct a route flagged because an
endpoint was deactivated, so it must be editable while Inactive). `PUT` never changes `status`;
status only changes through activate / deactivate (D6, D7).

### D5 Review flag
After a successful `PUT`, if both endpoints are now Active, the review flag is cleared
(`RequiresReview = false`, flagged-at and reason = null), per PC-01 **[confirm]**. The route stays
in its current status; reactivating is a separate explicit Staff action. If an endpoint is still
Inactive (Inactive route, unchanged endpoint), the flag is kept.

### D6 Deactivate
`POST /{id}/deactivate`: sets `Status = Inactive`. Already Inactive: `409`
`Routes.AlreadyInactive`, nothing stored. Does not touch the review flag (the flag belongs to the
endpoint-deactivation case). The confirmation dialog (CR-05) is a FE concern. Success: MSG140.

### D7 Activate
`POST /{id}/activate`: allowed only when both endpoints are distinct **Active** POIs, else `400`
MSG141. Already Active: `409` `Routes.AlreadyActive`. Sets `Status = Active` and clears the review
flag. Success: MSG140. (SRS shows `[Activate Route]` in the status control; the flow text only
describes deactivation, so activation rules are mine.)

### D8 Optimistic concurrency without schema change
`RouteSegment` has no `updated_at` column. The detail returns `concurrencyToken`, a SHA-256 of the
editable fields plus status and review flag. `PUT`, `deactivate` and `activate` carry it
(`concurrencyToken` in the body for PUT and activate / deactivate); a mismatch returns `409`
`Routes.StaleVersion` and nothing is stored. Alternative not chosen: add `updated_at` +
`row_version` columns (needs a migration and Azure rollout; YAGNI for this task).

### D9 Duplicate check
Another route (different id) with the same (`fromPoiId`, `toPoiId`, `transportMode`) returns `409`
`Routes.DuplicateRoute` (the DB unique index `UQ_RouteSegments` is the backstop). Checked only when
one of the three changed.

### D10 Audit log (BR-130)
New constants `AuditActionTypes.RouteUpdate = "ROUTE_UPDATE"`, `RouteDeactivate =
"ROUTE_DEACTIVATE"`, `RouteActivate = "ROUTE_ACTIVATE"`; entity type `AuditEntityTypes.RouteSegment`;
`AffectedEntityId` = route id; created through `AuditLog.CreateRecordedOutcome`, `Result = Success`.
Granularity is whole field. `BeforeData` = `{ "changes": { "<field>": old } }` (changed fields only),
`AfterData` = `{ "changedFields": [...], "changes": { "<field>": new } }`, `changedFields` uses
camelCase request names sorted ordinally; status and review flag appear as `status` / `requiresReview`
when they change. Written in the **same SERIALIZABLE transaction** as the data change (audit
failure rolls the change back). No audit row for rejected, failed or no-op attempts.

### D11 No-op PUT
If nothing changed, `200`, `changedFields: []`, no write, no audit row. MSG140 is still returned.

### D12 Messages
Add `RouteErrors.Msg140` = "Route updated successfully." Reuse MSG01, MSG126, MSG127, MSG141,
MSG143. Persistence failure: MSG127, previous values unchanged (PC-05).

## 4. Contract

| Method | Path | Success | Errors |
|--------|------|---------|--------|
| GET | `/api/v1/admin/routes/{id:long}` | 200 `RouteDetailDto` | 401, 403, 404 `Routes.NotFound` |
| PUT | `/api/v1/admin/routes/{id:long}` | 200 `RouteUpdateResultDto` | 400, 401, 403, 404, 409 (`DuplicateRoute`, `StaleVersion`), 503 MSG127 (MSG141 / MSG143 are 400) |
| POST | `.../{id}/deactivate` | 200 `RouteUpdateResultDto` | 401, 403, 404, 409 (`AlreadyInactive`, `StaleVersion`), 503 |
| POST | `.../{id}/activate` | 200 `RouteUpdateResultDto` | 401, 403, 404, 409 (`AlreadyActive`, `StaleVersion`), 503 (MSG141 is 400) |

`RouteDetailDto` = existing `RouteDto` fields + `concurrencyToken`.
`RouteUpdateResultDto` = `RouteDetailDto` + `changedFields: string[]`, `messageCode = "MSG140"`,
`message`. All responses `Cache-Control: no-store`. PUT body:

```json
{ "fromPoiId": 1, "toPoiId": 2, "distanceKm": 4.5, "estimatedDurationMinutes": 18,
  "transportMode": "Car", "routeNote": null, "concurrencyToken": "..." }
```

## 5. Implementation notes (BE)

- `RouteSegment`: add `Update(from, to, distanceKm, duration, mode, note)`, `Deactivate()`,
  `Activate(now)` guarded methods with the same invariants as `Create`; no public setters.
- New files in `Features/Routes/`: `UpdateRouteCommand*`, `RouteStatusCommands*`, `GetRouteQuery*`.
  Reuse `RouteAccess.IsActiveStaff`, `ExecuteInSerializableTransactionAsync`, deadlock retry.
- `RoutesController`: add the four actions; update `RouteContractSchemaFilter` using `nameof`.
- No Redis, no new package, no migration.

## 6. Tests (TDD)

Domain (`RouteSegment`), validator, handler (happy path, each error code, no-op, flag clearing,
stale token, duplicate, audit row contents and rollback when audit fails), API integration
(authorization matrix, status codes, contract), SQL-backed persistence test for `UQ_RouteSegments`
on update.

## 7. FE (web, Staff) - for the FE branch

- Route `/admin/routes/[id]/edit`, link from the Routes List rows.
- Service: `loadRoute`, `updateRoute`, `deactivateRoute`, `activateRoute` in `route-api.ts`;
  proxy handlers under `app/api/admin/routes/[id]`, extending `route-proxy.ts` (same-origin check,
  Staff only).
- Screen: Create Route fields pre-filled, review-flag banner, status control with `[Deactivate Route]`
  (CR-05 confirmation dialog) and `[Activate Route]`, `[Save Changes]`, `[Cancel]`; messages MSG01 /
  MSG126 / MSG127 / MSG140 / MSG141 / MSG143; stale-version conflict message with a reload action.
- No itinerary-count area (non-goal). No map preview change.

## 8. Open points for you

1. D3 / D4: may Staff edit an Inactive (flagged) route, with unchanged inactive endpoints not blocking
   non-endpoint edits? (my proposal: yes)
2. D5: clear the review flag on save once endpoints are valid, while keeping the route Inactive until
   Staff presses Activate? (my proposal: yes)
3. D7: Activate rules and `AlreadyActive` / `AlreadyInactive` as `409`. (my proposal as written)
4. D8: concurrency token without a migration, instead of new columns. (my proposal: no migration)
