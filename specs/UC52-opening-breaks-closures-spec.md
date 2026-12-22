# UC-52 · Lunch breaks and special closures (batch D)

Status: **approved by the developer (datmnt-dev) on 22/12/2026**, option "full" of the workspace note
`TRIPMATE_UC10_CSP_PHAN_CONG.md` §3.2 D. Report 3 (Drive revision 26/11/2026) asks for "an opening hours table per
day of the week" (UC-51, UC-52) and that a generated itinerary respects the opening hours (BR-25). Many museums and
pagodas in Đà Nẵng close at noon, and most places close for Tết; today the catalogue cannot say either, so an
itinerary may send a traveler to a closed door. No Jira ticket yet.

Stacked on `feature/uc52-opening-hours-status` (batch C): both edit the POI master data and the Staff POI form.

## 1. Scope

Backend: two tables, the POI master data (break), Staff endpoints (special days), every place that decides whether a
place is open at a time (planner, preview, edit, rerouting candidates, pre-trip check, trip alerts, POI detail, place
picker). Web: the Staff POI form (break per day), a "Lịch nghỉ đặc biệt" section on the Staff POI edit page, the
public POI page and drawer. Mobile: the POI detail page.

Out of scope: more than one break a day, hours past midnight (decision 5: not supported), recurring yearly holidays
(Staff enters each date), notifying travelers whose saved itineraries hit a new closure (the pre-trip check already
warns before the trip).

## 2. Decisions

| # | Decision |
| --- | --- |
| B1 | At most one break per weekday: `catalog.POIOpeningBreaks(poi_id, day_of_week, break_start, break_end)`, key `(poi_id, day_of_week)`. A break lies strictly inside that day's open hours of an open day. It is part of the POI master data, edited in the create and update forms, logged as `openingBreaks`, and changes planning (it asks to acknowledge referencing itineraries, MSG194). |
| B2 | A special day overrides the weekly hours of one date: `catalog.POIOpeningExceptions(poi_id, exception_date, is_closed, open_time, close_time, note)`, key `(poi_id, exception_date)`. Closed all day, or open with its own hours and no break. Optional note up to 200 characters (e.g. "Tết Nguyên đán"). |
| B3 | Staff and Administrators manage special days on the Staff POI page: list the upcoming ones, add or replace one date, remove one date. Past dates cannot be added or removed. Each change writes a `POI_UPDATE` audit row with the field `openingExceptions`. |
| B4 | One rule decides the open intervals of a place on a local date: a special day wins; otherwise the weekday hours, split by the break. Every place that asks "is it open then" uses it. With today's data (no break, no special day) every answer is the same as before. |
| B5 | The planner never places a visit across a break or on a closed special day; a visit fits inside one interval. The preview reports a chosen place closed by a special day as `ClosedThatDay`. |
| B6 | POI detail returns the breaks, the special days of the next 60 days and whether the place is on its break now. Web and Mobile show the break in the weekly table ("07:30–11:30, 13:30–17:00"), the upcoming special days, and "Đang nghỉ trưa". The place picker uses the special day of the visit date. |
| B7 | The pre-trip check and the trip alert scanner treat a stop that overlaps a break, or falls on a closed special day, as closed. |

## 3. Contract

```diff
 POST /api/v1/admin/pois[/with-photos], PUT /api/v1/admin/pois/{id}[/with-photos]
+  openingBreaks: [{ dayOfWeek, breakStart, breakEnd }]          optional; update without it keeps the stored breaks
 GET /api/v1/admin/pois/{id}                                     AdminPoiDetailDto
+  openingBreaks: [...], upcomingOpeningExceptions: [...]
+GET    /api/v1/admin/pois/{id}/opening-exceptions               upcoming special days (Staff, Administrator)
+PUT    /api/v1/admin/pois/{id}/opening-exceptions/{yyyy-MM-dd}  { isClosed, openTime, closeTime, note }
+DELETE /api/v1/admin/pois/{id}/opening-exceptions/{yyyy-MM-dd}
 GET /api/v1/pois/{id}                                           PoiDetailDto
+  openingBreaks: [...], upcomingOpeningExceptions: [{ date, isClosed, openTime, closeTime, note }], isOnBreakNow
```

Errors: unknown POI 404 `Poi.NotFound`; inactive POI 409 `Poi.Inactive`; a past date, a closed day with times, an open day without
times or with open ≥ close: 400.

## 4. Acceptance criteria

1. Migrations are idempotent, have rollbacks, and change no existing row.
2. With no break and no special day, every existing test and the solver comparison report are unchanged.
3. A museum open 07:30–17:00 with a 11:30–13:30 break never gets a visit that overlaps 11:30–13:30; a 60-minute visit
   arriving at 11:00 waits until 13:30.
4. A place closed on a special date is never planned that day; the preview names it `ClosedThatDay`.
5. Special hours on a date replace that weekday's hours and break.
6. The pre-trip check warns for a stop on a closed special day or across a break.
7. The Staff form saves breaks; the Staff page adds, replaces and removes special days; travelers see them.

## 5. Rollout

Migrations `20261222_poi_opening_breaks.sql` and `20261222_poi_opening_exceptions.sql` run **before** the Backend
deploy (label `migration-coordinated`). Web and Mobile read the new fields as optional.
