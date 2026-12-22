# TM-253 · Agreed terms after a change: extension units and the confirmation slip

Status: **approved by the project owner on 22/12/2026**. Source: `TM-253_CLAUDE_FIX_SERVICE_TERMS.md` in the workspace root (TM253-A, TM253-B). This builds on D3 of `TM-253-service-terms-and-deadlines-spec.md`: the terms the traveler agreed to are frozen in `ServiceUse.Terms`.

## 1. Problems

| # | Severity | Problem | Cause on `develop` `b98dbe05` |
|---|---|---|---|
| A | P0 | A vehicle booked at 200.000 đ/day for 24 h is extended by 24 h after the provider switched the service from `PerDay` to `PerItem`. The extension costs 0 instead of 200.000 đ. The reverse switch charges an extension the traveler never agreed to. | `ServiceChangesHandler.PriceFor` computes the old and the new period with the service's **current** unit (`CalculateBillingUnits(target, …)`). |
| B | P1 | After a change from room A to room B is accepted, the traveler's slip still shows A's name, unit, pickup point, instructions, address, coordinates and note. | `ServiceBooking.DecideChange` replaces `ServiceId` and `ServiceOption` but keeps `ServiceUse.Terms` of A. A proposal only stores `ReturnTerms` (security and late fee). |

Only vehicles can change their unit: hotels are always `PerNight`, and a restaurant is always billed as one unit. Restaurants and hotels are still covered by the B rules.

## 2. Rules

### 2.1 Unit of an existing booking (A)

- `ServiceBooking.AgreedTerms()` returns `ServiceUse.Terms` only when they belong to the booking's current service (§2.3). Otherwise it returns null.
- `PriceFor` for the **same** service bills both the old and the new period with `AgreedTerms().PriceUnit`. A booking without agreed terms uses the live unit, as before (D3 compatibility).
- The unit price stays the booking's own: `TotalPrice / (oldQuantity × oldUnits)`, rounded down to whole VND. A negotiated stay price, which only has a total, is never replaced by the list price.
- Capacity and published pickup slots still follow the service as it is now (fleet size, current unit for daily pickups). Billing follows what was agreed. When capacity or the schedule refuses the change, the booking and its amounts stay as they are.
- Unchanged: the 24 h rule (`ceil(hours / 24)`, so exactly 24 h is one day), extension money (`Added += new − old`, paid at the venue, nothing charged online, nothing re-collected), version check, role checks, capacity and slot checks.

### 2.2 Terms of a change to another service (B)

- When a proposal moves the booking to another service, `ServiceChange.TargetTerms` stores the full `ServiceTerms` of the target, captured with the same rules as a new request (`ServiceTermsCapture`) when the proposal is recorded. A price quoted by the provider is stored as `PriceAmount = null`, like a stay offer.
- Accepting the change sets `ServiceUse.Terms = TargetTerms` in the same transaction that changes `ServiceId`, the amount and the return terms. Edits of the target service made while the proposal is pending are **not** applied: both parties agreed to the captured terms.
- Rejecting, withdrawing, an expired proposal, no capacity, a stale version, a second accept and another account change nothing: no service, terms, amount, refund or due.
- A pending switch recorded before this release has no `TargetTerms`. When the booking has agreed terms, accepting it returns the existing stale result (`ServiceChange.Stale` → "Đơn đã thay đổi sau khi đề xuất được tạo. Hãy tạo đề xuất mới."). A booking without terms (made before D3) keeps the old behaviour.
- A change that keeps the service (time, end, count, guests, extension) keeps `ServiceUse.Terms`. A later extension of a booking that moved to B uses B's agreed unit.
- `Terms` are never removed. The provider hotline stays live.

### 2.3 Which terms apply

`ServiceTerms.ServiceId` (new, optional) records the service the terms describe. `AgreedTerms()` returns the terms when:

- `Terms.ServiceId` equals the booking's `ServiceId`; or
- `Terms.ServiceId` is null (written by `b98dbe05`) and no accepted change moved the booking to another service.

Otherwise the booking is one that switched service before this release. Its stored terms describe A. The slip then shows the live service, like a booking made before D3 (`termsSavedAtUtc = null`, legacy note). Its data is not rewritten (§4).

### 2.4 Where agreed terms are read

- Traveler booking item and slip (`GetTravelerServiceBooking`, list): name, unit, location label, instructions, provider note, security, address and coordinates come from `AgreedTerms()`, or from the live service.
- The change view (`GET …/service-ops/{id}/changes`): `serviceName` is the agreed name. Web and Mobile show only that name for the booked service ("· Đã đặt"), never its list price, so the options are unchanged.

## 3. Contract

Only additions, all optional:

- `ServiceChange.targetTerms` (in the change view and in `fulfilment_json`): the captured `ServiceTerms` of the target, or null.
- `ServiceTerms.serviceId` inside `fulfilment_json`.

No schema change and no migration: everything lives in `fulfilment_json`. Older records read with the defaults.

## 4. Bookings that changed service before this release

How to find them (read-only, SQL Server):

```sql
SELECT b.service_booking_id, b.service_id, b.status,
       JSON_VALUE(b.fulfilment_json, '$.Terms.ServiceName') AS frozen_name,
       JSON_VALUE(b.fulfilment_json, '$.Terms.SavedAt')     AS frozen_at
FROM commercial.ServiceBookings AS b
WHERE ISJSON(b.fulfilment_json) = 1
  AND JSON_VALUE(b.fulfilment_json, '$.Terms.SavedAt') IS NOT NULL
  AND JSON_VALUE(b.fulfilment_json, '$.Terms.ServiceId') IS NULL
  AND EXISTS (SELECT 1 FROM OPENJSON(b.fulfilment_json, '$.Changes')
              WITH (Status VARCHAR(16) '$.Status', ServiceId BIGINT '$.ServiceId', OldServiceId BIGINT '$.OldServiceId') AS c
              WHERE c.Status = 'Accepted' AND c.ServiceId <> c.OldServiceId);
```

The terms of B at acceptance time were never stored, so they cannot be rebuilt with certainty. After this release such bookings show the live service B with the legacy note (§2.3). This needs no data change. If the owner wants a frozen record, a separate, reviewed data script would stamp B's current terms after both parties confirm them. That script is not part of this change.

## 5. Acceptance

1. A: `PerDay` 200.000 đ, 24 h, 1 vehicle, in use; the provider switches to `PerItem`; a +24 h extension is accepted. Total 400.000 đ, extension 200.000 đ (`Added`), nothing refunded or re-collected. A second accept or a retried request does not add it again. A new booking is priced with `PerItem`.
2. The reverse (`PerItem` agreed, the service now `PerDay`): the same extension keeps 200.000 đ.
3. Reschedule before pickup, a second extension (600.000 đ), exactly 24 h, prepaid and pay at venue, and a booking without terms are covered by tests.
4. B: A → B proposed (by the traveler and by the provider). Pending: the slip shows A. Accepted: id, name, total, unit, location, instructions, address, coordinates, security, late fee and note are B's as captured. Edits to B while pending or afterwards do not change the slip; the hotline does.
5. Reject, withdraw, expiry, no capacity, stale version, double accept, another account and a legacy pending switch leave the service, terms and money unchanged.
6. Switching to B and then extending bills with B's agreed unit.
