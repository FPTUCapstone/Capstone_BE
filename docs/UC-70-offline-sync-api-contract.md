# UC-70 Synchronize Offline Trip Data: API contract (Backend)

Audience: the Mobile and FE agent implementing the offline queue and the Synchronisation screens.
Authority: `specs/UC-70-offline-trip-data-sync-spec.md` (decisions D1-D10, R1-R4), SRS section 3.10.3.
Platform: **mobile only**. The web application has no part in this use case.

> **Numbering warning.** This is the SRS **UC-70 "Synchronize Offline Trip Data"** (renumbered from UC-68 on
> 03/11/2026). In this repository `specs/UC-70-spec.md`, `docs/UC-70-verification.md`,
> `docs/UC-70-tomorrow-webhook-runbook.md`, `plans/UC-70-plan.md` and the Emergency feature are the OLD "UC-70" =
> SRS UC-66 *Handle Weather Warning and Operator Cancellation*. Older UC-13/UC-16 text calls this use case "UC-72";
> that is numbering drift. Code is under `Features/OfflineSync`, errors use the `offline_sync.` prefix.

## What is synchronized in this release

| Record `type` | Meaning | Effect on the server |
| --- | --- | --- |
| `GpsPoint` | A position sample captured offline | A row in `trip.TripLocationLogs` (`is_offline_captured = 1`); the session's current position follows the newest point |
| `ItemReached` | The Traveler reached a stop | Same as `PUT .../reached-items/{itemId}` |
| `ItemSkipped` | The Traveler skipped a stop | Same as `PUT .../skipped-items/{itemId}` |
| `Departed` | The Traveler left a stop | Same as `PUT .../state` with `Navigating` |
| `Finished` | The Traveler stopped the trip | Same as `PUT .../completion`, at the captured time |

**Not in this release** (they come back `Rejected` with `unsupported_record_type`, never stored as data):
`CheckIn` (QR check-in is an Operator scan and needs server confirmation, BR-40), `Note`, `Photo`,
`ActivityCompleted`, visited-POI marks. Starting a session, booking and payment are never offline (BR-40).
The synchronization never creates an itinerary version (BR-26).

## Endpoints

All three need a Traveler token and act on the caller's own navigation session (`/api/v1/navigation-sessions/{sessionId}`).

### `POST /api/v1/navigation-sessions/{sessionId}/offline-sync`

```json
{
  "batchId": "6f1c2a38-0d5e-4a39-9b44-1b2f6a9e0c11",
  "deviceId": "android-3f9c",
  "records": [
    { "clientRecordId": "r-0001", "type": "GpsPoint", "capturedAtUtc": "2026-11-29T02:15:00Z",
      "localVersion": 1, "latitude": 16.0544, "longitude": 108.2022 },
    { "clientRecordId": "r-0002", "type": "ItemReached", "capturedAtUtc": "2026-11-29T02:20:00Z",
      "localVersion": 1, "itemId": 8812 },
    { "clientRecordId": "r-0003", "type": "ItemSkipped", "capturedAtUtc": "2026-11-29T03:05:00Z", "itemId": 8813 },
    { "clientRecordId": "r-0004", "type": "Departed", "capturedAtUtc": "2026-11-29T03:10:00Z" },
    { "clientRecordId": "r-0005", "type": "Finished", "capturedAtUtc": "2026-11-29T08:00:00Z" }
  ]
}
```

| Field | Rule |
| --- | --- |
| `batchId` | UUID, required. The retry key of the request; reuse it when you re-send the same records |
| `deviceId` | 1-150 characters |
| `records` | 1 to 500 records (`OfflineSync:MaxRecordsPerBatch`); chunk larger queues |
| `clientRecordId` | 1-100 characters, **unique per Traveler across every batch**. This is the idempotency key. Generate it once when the action is captured and never change it |
| `type` | One of the five types above, exact case |
| `capturedAtUtc` | UTC (`Z`), the device time when the action happened. Not later than server time + 2 minutes, not earlier than the session start - 2 minutes, not after the session end or expiry |
| `localVersion` | Optional integer >= 1. Stored and echoed, not used to decide conflicts. `0` or negative rejects **that record** only |
| `itemId` | Required for `ItemReached` / `ItemSkipped`, a navigation item id of this session |
| `latitude`, `longitude` | Required for `GpsPoint`, -90..90 and -180..180 |

Response `200` (also when some records are rejected):

```json
{
  "batchId": "6f1c2a38-0d5e-4a39-9b44-1b2f6a9e0c11",
  "status": "Completed",
  "syncedAtUtc": "2026-11-29T09:00:03Z",
  "summary": { "total": 5, "applied": 3, "replayed": 0, "conflicts": 1, "rejected": 1 },
  "results": [
    { "index": 0, "clientRecordId": "r-0001", "type": "GpsPoint", "outcome": "Applied" },
    { "index": 2, "clientRecordId": "r-0003", "type": "ItemSkipped", "outcome": "Conflict",
      "conflict": { "conflictId": 991, "field": "ItemStatus", "localValue": "Skipped",
                    "serverValue": "Reached", "appliedValue": "Reached" } },
    { "index": 5, "clientRecordId": "r-0006", "type": "Note", "outcome": "Rejected",
      "reasonCode": "unsupported_record_type" }
  ],
  "session": { "...": "the NavigationSessionResponse after the batch" }
}
```

`results` has one entry per request record, in request order. `session` is the same shape as `GET /navigation-sessions/{id}`.

#### Outcomes: what the client does with each

| `outcome` | Meaning | Local copy |
| --- | --- | --- |
| `Applied` | The record changed the server | Release it |
| `Replayed` | The effect is already on the server (an earlier send, a live call, a duplicate) | Release it |
| `Conflict` | The server value prevailed; the local intent is kept as a conflict entry | Release it, show the entry (see below) |
| `Rejected` | Not applied; `reasonCode` says why | **Keep it** and report it (PC-05); do not retry unchanged |

#### `reasonCode` values

| Code | Cause |
| --- | --- |
| `unsupported_record_type` | Type is not one of the five (includes `CheckIn`, `Note`, `Photo`) |
| `incomplete_record` | A required field is missing or invalid (also a bad `localVersion`, a non-UTC time, a missing/oversized `clientRecordId`) |
| `invalid_coordinates` | Latitude or longitude out of range |
| `captured_in_future` | `capturedAtUtc` is later than server time + 2 minutes (fix the device clock) |
| `captured_before_session_start` | Captured earlier than the session start - 2 minutes |
| `captured_after_session_end` | Captured after the session ended or expired |
| `session_interrupted` | The departure was emergency-stopped by the Operator; nothing is backfilled |
| `session_completed` | The session is already Completed and the record is a new state change |
| `item_not_in_snapshot` | `itemId` is not part of this session (SRS: the activity no longer exists) |
| `client_record_id_reused` | The same `clientRecordId` was already used for another session |

A record without a usable `clientRecordId` is reported by its `index` as `incomplete_record`, with `clientRecordId: null`,
and is not stored.

#### Retry and resume (idempotency, BR-166)

- Re-send the same records with the same `batchId` after a timeout or a lost response: records already stored are
  **not** evaluated again. `Applied` comes back as `Replayed`; `Conflict` comes back as `Conflict` with the original
  `conflictId`; `Rejected` comes back as `Rejected` with the **original** `reasonCode`.
- The same `clientRecordId` in another batch behaves the same way.
- Batch counters are recomputed from the stored rows, so retries never double count.
- When connectivity drops (MSG106) keep the records not yet answered and resume with the same `batchId`.
- On `5xx` nothing of that request was stored: re-send it unchanged.
- Order: send the oldest captured records first. The server sorts one request by `capturedAtUtc`.
- Do not call the live `PUT .../reached-items` for a record that you also queued; queue **or** call live.

#### Request-level failures (nothing stored)

| Status | `errorCode` | When |
| --- | --- | --- |
| 400 | (validation) | Empty `records`, empty `batchId`, bad `deviceId` |
| 400 | `offline_sync.batch_too_large` | More than the record limit |
| 401 | | No or expired token: refresh the session first and keep every record until it succeeds |
| 403 | `navigation.access_denied` | Not the owner, or the itinerary access was lost (MSG32) |
| 404 | `navigation.session_not_found` | |
| 409 | `offline_sync.batch_id_conflict` | The `batchId` belongs to another Traveler or another session |
| 500 | | System failure (MSG127): keep the records and retry |

### `GET /api/v1/navigation-sessions/{sessionId}/offline-sync/conflicts?includeAcknowledged=false`

Returns the conflict entries of the session, oldest capture first. Default: only the ones not acknowledged.

```json
[
  { "conflictId": 991, "clientRecordId": "r-0003", "type": "ItemSkipped", "itemId": 8813, "field": "ItemStatus",
    "localValue": "Skipped", "serverValue": "Reached", "appliedValue": "Reached",
    "capturedAtUtc": "2026-11-29T03:05:00Z", "resolvedAtUtc": "2026-11-29T09:00:03Z", "acknowledgedAtUtc": null }
]
```

`appliedValue` is always the server value (BR-165). Errors: `403 navigation.access_denied`, `404 navigation.session_not_found`.

### `PUT /api/v1/navigation-sessions/{sessionId}/offline-sync/conflicts/{conflictId}/acknowledgement`

Marks the entry as reviewed (SRS alternative flow "Review the resolved conflicts"). **`204 No Content`**, empty body, like the
alert acknowledgement. Idempotent: a second call is also `204` and keeps the first time. `403 navigation.access_denied`,
`404 navigation.session_not_found`, `404 offline_sync.conflict_not_found` (not the caller's, not in that session, or not a conflict).

## Conflict rules (what "the server wins" means here)

The only server-side field a record can contradict is the item status.

| Local record | Server item | Result |
| --- | --- | --- |
| reach | Pending | Applied |
| reach | Reached | Replayed (first time kept) |
| reach | Skipped before the captured time | Applied (a revisit) |
| reach | Skipped **after** the captured time | **Conflict** (the skip stands) |
| skip | Pending | Applied |
| skip | Skipped | Replayed |
| skip | Reached | **Conflict** (the reach is final) |
| depart | session Exploring / not Exploring | Applied / Replayed |
| finish | session open / already finished | Applied / Replayed |

On a session already `Completed` only `GpsPoint` is backfilled (captured up to the end). A new reach/skip/depart is
`Rejected` `session_completed`; idempotent cases stay `Replayed`; a skip of a Reached item is still a `Conflict`.

## Time rules

- A device time is kept only when it is not earlier than the session's latest recorded event; otherwise the server
  time is used, and a time is never stored after the session's expiry.
- The server does not expire a session before it has applied the batch: records captured before `expiresAtUtc` are valid
  even when the phone synchronizes hours later. The session expires right after the batch if it is due.

## What the Mobile side has to build

1. A local queue that gives every action and GPS sample a stable `clientRecordId` and `capturedAtUtc` (and optionally a
   `localVersion`), and keeps it until the server answers.
2. On connectivity: refresh the session if needed, send chunks of at most 500 records with a fixed `batchId` per chunk,
   release `Applied`/`Replayed`/`Conflict` records, keep `Rejected` ones and show them (Rejected Records).
3. The Synchronisation banner and result screen: pending count, [Sync Now], [Later], progress, result counters from
   `summary`, and the conflict list from the `Conflict` results or `GET .../conflicts`; acknowledge with the `PUT`.
4. The 150 MB offline budget release (BR-37) is local: free the storage of the released records.

Photographs, notes, visited POIs and activity completion are a later task; the `type` field is the extension point.