# UC-52 Update POI (Administrator / Staff) - Spec

Photo editing extension (2026-12-06): the developer requested adding and replacing POI photos
from the administrator editor. The photo exclusions in the original metadata-only scope below
are superseded by the extension at the end of this document. Other exclusions and role rules
remain applicable.

Status: **APPROVED by the developer on 2026-11-28** (decisions D1-D11 accepted, with three
notes: pipeline order wording, `expectedUpdatedAtUtc` precision, `dayOfWeek` wire format; all three
are now written into section 5). `AuditFailureBehaviour` is opt-in per request type and
`UpdatePoiCommand` must **not** be added to it (D4: no audit row for rejected attempts).

## 1. Context and numbering note

SRS Report 3, section 3.9.3.2 (UC-52 *Update Point of Interest*): an Administrator or Staff member
opens an existing POI, changes its master data and saves; the change becomes effective for later
planning and exploration, and the change event with the changed fields is written to the audit log.

Numbering: the SRS numbers *Create POI* as UC-51 and *Update POI* as UC-52 (also in the FE
`WEB_SCOPE_MATRIX.md`). Older BE artifacts (`TM-98-spec.md`, `UC-52-poi-catalogue-spec.md`) call
Create POI "UC-52". This spec is for **Update POI**; those older files are not changed.

No Jira key was supplied, so the task id used for files and branch is `UC-52-update-poi`.

Developer decisions already given in chat (2026-11-28):
- Scope **A**: Update edits only the fields Create POI (TM-98) already supports. Commercial
  information, images and contact information stay out, exactly as in Create.
- Add an admin "get POI detail" endpoint (the edit screen needs pre-filled values and the
  reference information area).
- Reuse the Deactivate (TM-100) reference check and snapshot token for the MSG194 warning.
- Spec must settle four points explicitly: roles, category change vs ProviderPoiLink / BR-87,
  Inactive POI, audit log changed fields. They are D1 to D4 below.

## 2. Scope

Included:
- `GET /api/v1/admin/pois/{id}`: admin detail for the edit screen (any status).
- `PUT /api/v1/admin/pois/{id}`: update the editable fields of an Active POI.
- New domain behaviour on `PointOfInterest`, command/query handlers, validators, DTOs, error codes,
  `AuditActionTypes.PoiUpdate`, OpenAPI contract, unit and API tests, SQL-backed persistence tests.
- Handoff document (outside the repository).

Editable fields (same set and same rules as Create POI): `name`, `categoryId`, `latitude`,
`longitude`, `address`, `description`, `indoorOutdoor`, `averageVisitDurationMinutes`,
`hasShelter`, `openingHours`, `tagIds`.

Not included (non-goals):
- Commercial information, `ProviderPoiLink` / `CommercialService` creation or edits, images and
  photo rows, contact information (all excluded from Create for the same reason: the commercial and
  photo data models are not approved). Update never writes `ProviderPoiLinks`, `CommercialServices`
  or `POIPhotos`.
- `status` changes and reactivation (Deactivate is UC-53 / TM-100, Administrator only; no
  reactivation use case exists).
- `scenicScore`, `photoRating`, `estimatedVisitCost`, `sourceUrl`, `verifiedAtUtc`,
  `tripadvisorLocationId` (system or seed managed; shown nowhere in Update).
- Recomputing or flagging `RouteSegments` (stored distance/duration) after a coordinate change,
  and any change to itineraries, bookings or notifications (SRS PC-02: existing itinerary
  versions stay unchanged; `ItineraryItems` reference the POI by id only).
- FE and Mobile work.
- Database schema change: **none** (no migration; all columns exist).

Anti-goals: silently flipping a POI in or out of the planning pool, storing a change without its
audit row, or serving a fake fallback when data is missing.

## 3. Decisions

### D1 Roles: Staff and Administrator
Basis: SRS BR-115 (Update: Administrator or Staff), `TM-228-role-boundaries-spec.md` ("Both roles
may update POIs"), FE scope matrix screens #16/#18.
- Both `GET /api/v1/admin/pois/{id}` and `PUT /api/v1/admin/pois/{id}` accept an authenticated,
  **Active** user whose role is `Administrator` or `Staff`. Same field permissions for both roles;
  no per-field restriction.
- Everyone else (Traveler, TourOperator, locked/inactive Staff or Administrator): `403`
  ProblemDetails with `errorCode = POI_MANAGEMENT_ACCESS_REQUIRED` (existing `ManagedPoiErrors`
  code, same as the list endpoint) and message MSG126 *"You do not have permission to access this
  function."*. No or invalid token: `401`.
- Message text note (ruling 2026-11-29): the MVC filter's 403 title is the existing generic text of the
  list endpoint ("You do not have permission to access this resource."); the handler DB re-check uses the
  MSG126 text. The contract clients rely on is the `errorCode`; the filter text is left unchanged so the
  shipped list endpoint does not change.
- Enforced twice: an MVC authorization filter (same pattern as `ManagedPoiReadAuthorizationFilter`,
  `Cache-Control: no-store`) and again inside the handler by re-reading the actor from the database
  (role and `Active` status), inside the transaction, as Deactivate does.
- Unchanged: Create stays Staff-only, Deactivate stays Administrator-only.
- Catalogue (decision 2026-11-29): `GET /api/v1/admin/pois/catalogue` (categories and tags for the Create and Update forms) is now readable by Active Staff **and** Administrator, so an Administrator can use the full Update POI form. Its 403 body is unchanged (`Poi.AdminAccessRequired`, for Traveler and TourOperator); `POST /api/v1/admin/pois` stays Staff-only. Supersedes the Staff-only catalogue rule of PR 81 and `UC-52-poi-catalogue-spec.md`.

### D2 Category change vs ProviderPoiLink / BR-87
Facts found in the code:
- `POICategories` is a free lookup (`Id`, `Name`, `Description`); BR-87's three categories
  (Hotel / Vehicle Rental / Restaurant) are `CommercialService.ServiceCategory` values, not POI
  category rows.
- A POI is linked to commercial data by `CommercialServices.PoiId` and `ProviderPoiLinks`
  (unique per POI, `UX_ProviderPoiLinks_Poi`).
- Planning derives meaning from the category: `PlanningPoiEligibility` treats a POI as
  accommodation when its category name is a stay name **or** it has a Hotel commercial service,
  and food-and-drink categories are not auto-scheduled. So a category change can silently change
  planning eligibility.

Decision (**proposal, needs your confirmation**):
1. The new `categoryId` must exist, else `404` `Poi.ReferenceNotFound` (same as Create).
2. Unchanged `categoryId`: always allowed, even when commercial data is attached.
3. Changed `categoryId` while the POI has a `ProviderPoiLink` **or** at least one
   `CommercialService` with `PoiId = this POI`: rejected with `409`
   `Poi.CategoryChangeBlocked`, nothing stored. Reason: BR-87 keeps commercial information only
   while the category stays commercial, and this use case does not manage commercial data (non-goal),
   so it must not change a category underneath data it cannot reconcile. Metadata:
   `hasProviderLink` (bool), `commercialServiceCount` (int).
4. Changed `categoryId` on a POI with no commercial data: allowed, and counted as a
   planning-affecting change (see D5 / MSG194).
5. `GET` returns `commercialLinks { hasProviderLink, commercialServiceCount }` so the screen can
   disable the category control up front.
Alternative not chosen: allow the change and leave commercial rows untouched (risks a Hotel
service attached to, say, a Museum POI, and a changed accommodation flag).

### D3 Inactive POI
- `GET` returns an Inactive POI normally (status shown, so the screen can render it read-only).
- `PUT` on an Inactive POI: `409` `Poi.Inactive` (new code), message *"An inactive point of
  interest cannot be updated."*, nothing stored. Checked inside the serialized transaction, after
  taking the per-POI lock, so it also wins a race against a concurrent Deactivate.
- `PUT` can never change `status` (the request has no status field; a client-sent `status` is
  ignored and covered by a test). Reactivation is out of scope.
Basis: BR-121 (Inactive POIs leave planning), SRS Update trigger says "existing POI" and offers
only a `[Deactivate]` status control, and no reactivation use case exists, so editing a withdrawn
record has no downstream effect. Alternative not chosen: allow edits while Inactive.

### D4 Audit log: changed fields
- New constant `AuditActionTypes.PoiUpdate = "POI_UPDATE"`; entity type
  `AuditEntityTypes.PointOfInterest`; `AffectedEntityId` = POI id; actor = the signed-in user;
  `Result = Success`; created through `AuditLog.CreateRecordedOutcome` (a small
  `AuditLog.CreatePoiUpdated` factory validates arguments like `CreatePoiCreated`).
- Granularity: **whole field**. A field is "changed" when its normalized stored value differs
  from the normalized requested value. Normalization: strings trimmed (empty optional string
  becomes null), coordinates rounded to 6 decimals (away from zero), `tagIds` sorted/distinct,
  `openingHours` ordered by day with `TimeOnly` values. Opening hours and tags are compared and
  logged as a whole list, not per row.
- `BeforeData` = `{ "changes": { "<field>": <old value>, ... } }` (changed fields only).
- `AfterData` = `{ "changedFields": ["<field>", ...], "changes": { "<field>": <new value>, ... },
  "acknowledgedReferences": { "activeItinerariesCount": n, "activeRoutesCount": n,
  "openCommercialBookingsCount": n, "referenceSnapshotToken": "..." } | null }`.
  `changedFields` uses camelCase request names, sorted ordinally. `acknowledgedReferences` is
  non-null only when the MSG194 confirmation was required and given.
- Written in the **same transaction** as the data change (fail-closed: if the audit row cannot be
  saved, the POI change rolls back and the call fails). Immutable per BR-130; Update never edits or
  deletes audit rows.
- No audit row for rejected, failed or declined attempts, and none for a no-op (see D6).

## 4. Other design calls (mine, correct any)

D5 **MSG194 warning reuses Deactivate's reference check.** `PoiReferenceSnapshot` (active
itineraries, active routes, open commercial bookings, SHA-256 token) is reused unchanged.
"Planning-affecting" = any change to `latitude`, `longitude`, `openingHours` or `categoryId`
(SRS names coordinates and opening hours; category is added because it changes the planning pool).
Rule, evaluated inside the lock: if the change is planning-affecting **and** the snapshot has any
reference, the request must carry `referenceSnapshotToken` equal to the current token; missing or
different returns `409` `POI.ReferenceMismatch` (existing Deactivate code and status mapping) with
metadata `messageCode = "MSG194"`, the three counts and the current token. The client shows the
MSG194 dialog (CR-05) and resubmits with that token. Otherwise the token is ignored. Declining the
dialog sends no request (SRS 6.a1).

D6 **PUT is full replace; no-op is a success.** All editable fields are sent. Required: `name`,
`categoryId`, `latitude`, `longitude`, `indoorOutdoor`, `averageVisitDurationMinutes`,
`hasShelter`, `openingHours`, `tagIds`, `expectedUpdatedAtUtc`. `address` / `description` null or
blank clears the field. `openingHours: []` / `tagIds: []` clear them (null is rejected, so a client
cannot wipe them by omission). If nothing changed: `200`, `changedFields: []`, no write, no audit
row, `updatedAtUtc` not bumped.

D7 **Validation parity with Create** (SRS: "same rules as the creation"): reuse the
`CreatePoiOpeningHourInput` record and its validator, same length constants
(`PointOfInterest.NameMaxLength` etc.), same coordinate range, distinct tag ids, one entry per
day, open before close. Violations return the standard validation `400` (field errors; the screen
maps empty-field errors to MSG01 and range errors to MSG143).

D8 **Duplicate check** (BR from Create, MSG138): when `name` or coordinates changed, another
**Active** POI (not this one) with the same case-insensitive name and the same 6-decimal
coordinates returns `409` `Poi.PossibleDuplicate` with `existingPoiId`, unless
`confirmDuplicate = true`. Not checked when neither changed, so a legacy duplicate does not block
unrelated edits.

D9 **Optimistic concurrency without schema change**: `expectedUpdatedAtUtc` must equal the POI's
current `UpdatedAtUtc` (value from GET), else `409` `Poi.StaleVersion` and nothing stored. Two
people editing the same shared catalogue record must not overwrite each other silently.

D10 **Serialization**: reuse `IPoiDeactivationLock` (per-POI SQL application lock) and
`ExecuteInSerializableTransactionAsync`, so Update and Deactivate cannot interleave. The name is
historical; no rename in this task (YAGNI), noted in the handoff.

D11 **Domain**: add a guarded method on `PointOfInterest` that applies the validated values
(same invariants as `Create`), updates `UpdatedAtUtc`, calls `ReviewIndoorOutdoor` only when
`indoorOutdoor` changed, and reconciles `OpeningHours` and `PoiTags` in place (update existing day
rows, add new, remove missing; same for tags) because both child tables use composite keys
(`PointOfInterestId + DayOfWeek` / `+ TagId`) and a remove-then-add of the same key in one
`SaveChanges` would conflict. No public setters.

## 5. Contract

### 5.1 `GET /api/v1/admin/pois/{id:long}`
Authorization D1. `Cache-Control: no-store`. `200`:

```json
{
  "id": 42,
  "name": "My Khe Beach",
  "categoryId": 3,
  "categoryName": "Beach",
  "description": "…",
  "latitude": 16.061234,
  "longitude": 108.247654,
  "address": "…",
  "indoorOutdoor": "Outdoor",
  "averageVisitDurationMinutes": 90,
  "hasShelter": false,
  "status": "Active",
  "openingHours": [
    { "dayOfWeek": 0, "openTime": "08:00:00", "closeTime": "18:00:00", "isClosed": false }
  ],
  "tagIds": [1, 4],
  "createdAtUtc": "2026-10-01T03:00:00+00:00",
  "updatedAtUtc": "2026-11-20T09:15:30.1234567+00:00",
  "commercialLinks": { "hasProviderLink": false, "commercialServiceCount": 0 },
  "references": {
    "activeItinerariesCount": 3,
    "activeRoutesCount": 1,
    "openCommercialBookingsCount": 0,
    "hasActiveReferences": true,
    "referenceSnapshotToken": "9F2C…"
  }
}
```
Errors: `401`; `403` D1; `404` `Poi.NotFound`; `503` MSG127 on SQL failure (same handling as Deactivate).

### 5.2 `PUT /api/v1/admin/pois/{id:long}`
Authorization D1. `Cache-Control: no-store`. Body (flat camelCase, enums as strings, `TimeOnly` as
`HH:mm:ss`):

```json
{
  "name": "My Khe Beach",
  "categoryId": 3,
  "latitude": 16.061234,
  "longitude": 108.247654,
  "address": "…",
  "description": "…",
  "indoorOutdoor": "Outdoor",
  "averageVisitDurationMinutes": 90,
  "hasShelter": false,
  "openingHours": [{ "dayOfWeek": 0, "openTime": "08:00:00", "closeTime": "18:00:00", "isClosed": false }],
  "tagIds": [1, 4],
  "expectedUpdatedAtUtc": "2026-11-20T09:15:30.1234567+00:00",
  "confirmDuplicate": false,
  "referenceSnapshotToken": null
}
```
There is no `id` in the body (the route id is authoritative) and no `status`.

Wire formats (verified against Create):
- `dayOfWeek` is a **JSON integer 0..6**, never an enum string. The request reuses
  `CreatePoiOpeningHourInput` (`int? DayOfWeek`) and the response reuses `PoiOpeningHourDto`
  (`int DayOfWeek`); `PoiEnumSchemaFilter` only handles `IndoorOutdoorType` and
  `PointOfInterestStatus`, and `PoiContractSchemaFilter` documents `dayOfWeek` as integer
  minimum 0 maximum 6. OpenAPI for Update must keep exactly that.
- `indoorOutdoor` uses the existing strict string enum converter (`Indoor`, `Outdoor`, `Mixed`).
- `expectedUpdatedAtUtc` precision: `catalog.POIs.updated_at` is `DATETIME2` (7 fractional digits)
  and `UpdatedAtUtc` is a `DateTimeOffset`, so GET returns up to 7 digits
  (for example `2026-11-20T09:15:30.1234567+00:00`). The client must echo that string
  **verbatim**. Re-formatting it through a JavaScript `Date` (3 fractional digits) changes the
  instant and produces `409 Poi.StaleVersion`. Comparison is on the instant (UTC), so an
  equivalent offset spelling is accepted. This goes in the FE section of the handoff.

`200`:
```json
{
  "messageCode": "MSG192",
  "message": "Point of interest updated successfully.",
  "changedFields": ["latitude", "openingHours"],
  "poi": { "...same shape as 5.1, with the new updatedAtUtc and fresh references...": "" }
}
```

Error table (all ProblemDetails; `errorCode` extension unless noted):

| Condition | Status | errorCode | Notes |
|---|---|---|---|
| No / invalid token | 401 | none | |
| Not Active Staff or Administrator | 403 | `POI_MANAGEMENT_ACCESS_REQUIRED` | MSG126 |
| Body or field invalid (empty required field, range, length, duplicate tag, day clash, open >= close, null list) | 400 | validation ProblemDetails | MSG01 / MSG143 mapped by client |
| POI not found | 404 | `Poi.NotFound` | |
| Category or tag id does not exist | 404 | `Poi.ReferenceNotFound` | |
| POI is Inactive | 409 | `Poi.Inactive` | D3 |
| `expectedUpdatedAtUtc` differs from current | 409 | `Poi.StaleVersion` | D9 |
| Category change blocked by commercial data | 409 | `Poi.CategoryChangeBlocked` | D2, metadata |
| Same name and location as another Active POI | 409 | `Poi.PossibleDuplicate` | D8, `existingPoiId` |
| Reference confirmation missing or stale | 409 | `POI.ReferenceMismatch` | D5, MSG194 metadata |
| SQL / transient failure | 503 | `POI.Unavailable` | MSG127, nothing stored |

Evaluation order (first failing rule wins), matching the real pipeline: MVC authorization filter
(401 / 403) -> request validation in `ValidationBehaviour` (400) -> handler: per-POI lock +
serializable transaction -> **DB actor re-check, role and `Active` status (403)** -> load POI
(404) -> Inactive (409) -> stale version (409) -> category/tags exist (404) -> category change
blocked (409) -> compute changes (none: return no-op 200) -> duplicate (409) -> reference
confirmation (409) -> apply, write audit, save, commit. (Corrected 2026-11-28: the DB actor
re-check runs inside the transaction, as D1 says, not before validation.)

New code constants live in `PoiErrorCodes` / `PoiErrorMessages` (no raw strings, AGENTS 4.1);
`ApiControllerBase.HandleFailure` gets the 404/409 mappings.

## 6. Acceptance criteria

1. Staff and Administrator each get `200` on a valid update; Traveler, TourOperator, locked Staff
   and locked Administrator get `403`; no token gets `401`; for both endpoints.
2. After a successful update the stored POI equals the requested values, `updatedAtUtc` is bumped,
   `status` and all non-editable columns are unchanged, and `GET /api/v1/pois/{id}` /
   explore / planning read the new values.
3. `openingHours` and `tagIds` are fully replaced, including clearing to empty and re-adding the
   same day or tag, with no key conflict.
4. Exactly one `POI_UPDATE` audit row per effective update, in the same transaction, with
   `changedFields`, old/new values per D4; zero rows for no-op, rejected, failed or declined
   attempts. Forcing the audit save to fail rolls the POI change back.
5. Name or coordinate clash with another Active POI returns `409` `Poi.PossibleDuplicate`;
   `confirmDuplicate = true` proceeds. Unchanged name and coordinates never trigger it.
6. A planning-affecting change on a referenced POI without the current token returns `409`
   `POI.ReferenceMismatch` with MSG194 counts and the current token; the same request with that
   token succeeds and records `acknowledgedReferences`. A non-planning change, or an unreferenced
   POI, needs no token.
7. Changed category on a POI with a provider link or commercial service returns `409`
   `Poi.CategoryChangeBlocked`; unchanged category with such data succeeds; commercial rows are
   never modified.
8. Inactive POI: `GET` `200` with `status = "Inactive"`, `PUT` `409` `Poi.Inactive`, including when
   Deactivate wins a race.
9. Stale `expectedUpdatedAtUtc` returns `409` `Poi.StaleVersion`; two concurrent updates cannot both
   succeed.
10. Validation parity with Create (every Create validator rule has an Update test).
11. Existing tests stay green (`dotnet test`), `dotnet format --verify-no-changes` is clean for the
    new files, OpenAPI shows both routes with their response types.

## 7. Test plan (outline, detailed in the plan)

- Domain unit tests: update method invariants, indoor/outdoor review timestamp only on change,
  opening-hour and tag reconciliation.
- Validator and handler unit tests: each row of the error table, no-op, normalization, audit JSON
  shape, planning-affecting detection, role re-check.
- API tests (in-process host): authorization matrix, status/body mapping, `no-store`,
  route-id-only identity, ignored `status` field.
- SQL Server persistence tests using the existing CI SQL test template: real child-table
  reconciliation, audit rollback on failure, serializable race against Deactivate, stale version.

## 8. Risks and follow-ups (for the handoff)

- Coordinate changes do not recompute `RouteSegments` distance/duration or flag them for review;
  MSG194 only warns. Follow-up: route review flag.
- Commercial info, photos, contact edits need their own spec once the commercial/photo model is
  approved.
- `IPoiDeactivationLock` is reused under its historical name.
- FE Update POI screen does not exist (`MISSING_IMPLEMENTATION`); the FE must show the MSG194
  dialog before it sends `referenceSnapshotToken`, and must send `expectedUpdatedAtUtc`.
- Role constants differ between older POI endpoints (`Poi.AdminAccessRequired` Staff-only,
  `POI.Forbidden` Administrator-only, `POI_MANAGEMENT_ACCESS_REQUIRED` Administrator or Staff);
  this spec uses the last one, consistent with the other Administrator-or-Staff endpoint.

## 9. Photo editing extension (2026-12-06)

The developer requested adding and replacing photos in the existing administrator POI editor,
including editing imported POIs that already have five photos. This supersedes the photo-only
exclusions in sections 1, 2, and 8; commercial/contact edits remain excluded.

- The admin detail response includes `photos` with each photo's `id`, `url`, `caption`, and
  `sortOrder`. Clients must preserve 64-bit IDs without JavaScript number rounding.
- The existing JSON `PUT /api/v1/admin/pois/{id}` remains compatible. An omitted/null
  `retainedPhotoIds` preserves existing photos. Explicit retained IDs must be distinct and
  belong to this POI; omitted IDs from an explicit selection are removed from its photo rows.
- `PUT /api/v1/admin/pois/{id}/with-photos` accepts multipart field `poi` containing update JSON
  and repeated file fields `photos`. It uses the same active Staff/Administrator authorization,
  reference checks, confirmation flow, and exact `expectedUpdatedAtUtc` concurrency guard.
  The route ID is authoritative; body values cannot supply upload streams or change the POI ID.
- A changed group may contain at most `max(4, existing photo count)` photos. This preserves
  existing five-photo groups without allowing their count to grow further. Uploads must be
  nonempty JPG, PNG, or WebP, at most 4 MiB per file, and pass the existing image inspector.
  The multipart request limit is 22 MiB. The web client/proxy additionally limits the combined
  new file bytes to 4 MiB.
- The configured `IPoiPhotoStorage` uploads accepted images before database persistence.
  Photo rows, POI version, and changed-field audit are written in the same transaction.
  Known failures before a successful save clean up attempted uploads. An uncertain commit
  acknowledgement must retain new uploads for reconciliation rather than deleting images
  that may already be referenced by committed rows. Old remote image assets are retained.
- An upload/storage failure returns the existing POI photo error contract and does not replace
  existing photo rows. Invalid retained IDs and invalid files are rejected before persistence.
- No database schema, migration, or new configuration keys are required. Existing Cloudinary
  configuration stays outside source control. The one-time image import and its credentials,
  data backups, receipts, and source images are not part of this feature's code changes.

Regression coverage includes metadata-only compatibility, retained-ID validation, upload
failure cleanup, audit/transaction behavior, five-photo replacement, sixth-photo rejection,
multipart binding/authorization, and the new admin detail/OpenAPI photo contract.
