# UC-51/52 · Estimated opening hours (batch C)

Status: **approved by the developer (datmnt-dev) on 22/12/2026**, option "Staff enters estimated hours" of the
workspace note `TRIPMATE_UC10_CSP_PHAN_CONG.md` §3.2 C and decision 4. Report 3 (Drive revision 26/11/2026) asks for
"an opening hours table per day of the week" (UC-51 step 5, UC-52) and says nothing about how sure the hours are.
This batch adds that, so a traveler can tell a published opening time from a TripMate estimate. No Jira ticket yet.

Stacked on `fix/uc10-same-day-travel-realism` (BE#388) because batch D builds on both; this batch itself does not
depend on BE#388.

## 1. Scope

Backend: one column, the create/update/detail contracts of a POI, the public POI detail, the place picker. Web: the
Staff POI form, the public POI page and drawer, the place picker. Mobile: the POI detail page and the place picker.

Out of scope: planning a place without opening hours (rejected in decision 4: the catalogue has no bridge, square or
viewpoint category, so a category rule would plan the wrong places); a third "unknown" status; changing how the
planner uses the hours.

## 2. Decisions

| # | Decision |
| --- | --- |
| H1 | `catalog.POIs.opening_hours_status VARCHAR(10) NOT NULL DEFAULT 'Verified'`, values `Verified` and `Estimated`. |
| H2 | Every existing row becomes `Verified`, as today's screens already present the hours as facts. The migration marks `Estimated` only the six seeded places whose hours the seed file calls a "planning window" or a "planning estimate", and only while every open day still has the seeded window: Cầu Rồng, Cầu Sông Hàn, Cầu Tình Yêu & Tượng Cá Chép Hóa Rồng, Công viên APEC, Bãi biển Mỹ Khê (05:00–23:00) and Làng đá mỹ nghệ Non Nước (08:00–17:30). |
| H3 | Staff chooses the status in the create and update POI forms (UC-51, UC-52). Create without a status stores `Verified`. Update without a status keeps the stored one, so a client that does not send the field never resets it. A change is logged as the field `openingHoursStatus`. It does not change planning, so it does not ask to acknowledge referencing itineraries. |
| H4 | The planner uses estimated hours like verified ones. A place without opening hours is still never planned; Staff enters an estimated window instead. |
| H5 | `openingHoursStatus` is returned by the public POI detail, the Staff POI detail, the create and update responses and the place picker. Web and Mobile show "Giờ mở cửa ước tính" next to the hours when it is `Estimated`, and nothing new when it is `Verified`. |

## 3. Contract

```diff
 POST /api/v1/admin/pois[/with-photos]          CreatePoiCommand (Staff)
 PUT  /api/v1/admin/pois/{id}[/with-photos]     UpdatePoiCommand (Staff, Administrator)
+  openingHoursStatus: "Verified" | "Estimated"     optional
 GET  /api/v1/pois/{id}                         PoiDetailDto (public)
 GET  /api/v1/admin/pois/{id}                   AdminPoiDetailDto
 GET  /api/v1/points-of-interest/search         SelectablePoiDto (place picker)
 POST/PUT responses                             PoiResponseDto, UpdatePoiResultDto
+  openingHoursStatus: "Verified" | "Estimated"
```

An unknown value is rejected with 400, like the other strict enums of the POI form (`indoorOutdoor`).

## 4. Acceptance criteria

1. The migration is idempotent, has a rollback, and marks only the six places of H2 while they keep the seeded hours.
2. Create without a status gives `Verified`; create with `Estimated` stores it.
3. Update without a status keeps `Estimated`; update with `Verified` changes it and logs `openingHoursStatus`; that
   change alone needs no reference acknowledgement.
4. The three read contracts above return the stored status.
5. Web and Mobile show the label only for `Estimated`.

## 5. Rollout

Migration `20261222_poi_opening_hours_status.sql` must run **before** the Backend deploy (label
`migration-coordinated`). Web and Mobile read the field as optional, so either order works for them.
