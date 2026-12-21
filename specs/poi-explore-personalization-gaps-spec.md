# POI Explore "Dành cho bạn": visited places and "Không quan tâm"

Status: draft for approval, 2026-12-21.
Base: `origin/develop` at `bd824179`. Branch: `feat/poi-explore-recommendations`.
Companion specs: Web and Mobile repos, same file name.
No Jira ticket yet. Owner decision (2026-12-21): this is a supplementary feature, so Report 3 is not changed.

## 1. Context

`develop` already ships a personalized Explore feed:
- Backend `afcad416`: `GET /api/v1/pois/discover?feed=personalized&city=…` (Traveler only). `DiscoveryRanker`
  promotes the places that match the traveler's interest tags (or the chosen style chip) and gives each one a
  `recommendationReason`. The rest of the city follows in popular order. `hasPreferences` and
  `personalizedCount` are returned.
- Web `e3311e17` and Mobile `b3135d51`: a "Dành cho bạn" tab next to "Nổi bật / Gần bạn / Yêu thích", a city
  picker when GPS is not available, and the reason shown on each promoted card.

Production data, read-only check on 2026-12-21: 2,602 Active POIs, all of them with a city and at least one tag
(Đà Nẵng 2,374, Hội An 228). 46 of 48 traveler profiles have interest tags. Data is not a blocker.

The owner approved two ranking rules that the feed does not apply yet. This spec covers only those two rules.

## 2. Scope

### R1. Recently visited places come last among the matches

- A place is *recently visited* when the traveler has a `social.PoiVisitedMarks` row for it with
  `MarkedAtUtc >= now - PersonalizationRankingOptions.VisitedStopCooldownDays` (14 days by default, the same
  rest period the itinerary engine already uses, D19).
- A recently visited place that matches stays in the match group. It keeps its reason and still counts in
  `personalizedCount`. Within the match group it is ordered after every place that was not recently visited.
- After the cooldown the mark has no effect: the traveler may want to go back.
- `PoiVisitedMarks` is the only "visited" signal used here. Navigation arrivals are out of scope.

### R2. "Không quan tâm" removes a place from the match group

- The clients send the existing `POST /api/v1/recommendation-feedback` with `eventType = Dislike`,
  `source = Explore`, `itineraryId = null`. The endpoint already accepts this. No contract change.
- A place is *dismissed* when, among the traveler's `Like` / `Dislike` events with source `Explore` or
  `PoiDetail`, the latest one for that place (by `OccurredAtUtc`, then `Id`) is `Dislike`.
- A dismissed place is not promoted: it is left out of the match group, has no `recommendationReason`, and does
  not count in `personalizedCount`. This also applies when a style chip is selected.
- It is **not** removed from the catalogue. It still appears in the same response in popular order, in the
  "Nổi bật" and "Gần bạn" feeds, and in search (UC-12, BR-24).
- Events from other sources (itinerary edit, navigation) keep their current effect through the behaviour
  affinity score only.

### Known limitation (accepted)

`DiscoveryRanker` caches each traveler's promotion for 30 seconds per city and style. A place dismissed within
that window can still come back as promoted if the page is reloaded. The clients hide dismissed places for the
rest of the session, so the traveler does not see it. No cache-invalidation mechanism is added (YAGNI).

## 3. Design

All changes are in `TripMate.Application/Features/PointsOfInterest/Explore/`.

1. `DiscoveryMatch` gets `bool RecentlyVisited`.
2. `DiscoveryRanker.RankFromCandidatesAsync`, after it builds the ranked matches and only when there are any:
   - reads the dismissed set: `RecommendationBehaviorEvents` for the traveler, source in {`Explore`, `PoiDetail`},
     type in {`Like`, `Dislike`}, POI in the matched ids. Latest event per POI wins.
   - reads the recently visited set: `PoiVisitedMarks` for the traveler, POI in the matched ids, within the
     cooldown.
   - drops dismissed ids and flags recently visited ids.
   `DiscoveryRanker` needs `IDateTimeProvider` for "now". `DiscoverPoisQueryHandler` already has one and passes it.
3. `ExplorePoisQueryHandler`: in both ordering chains that use the promotion (with and without search text), add
   `ThenBy(recently visited)` right after `ThenByDescending(Matches.ContainsKey)`.
4. The cache key moves from `PoiDiscoveryPromotion.v2` to `.v3`, so a running instance does not reuse a
   promotion built by the old rules.

Not changed: `DiscoveryRanker.RankAsync` (it has no caller), the older `POST /api/v1/poi-recommendations`
endpoint (no client calls it), DTOs, controllers, database schema. No SQL migration.

## 4. Acceptance criteria (unit tests in `DiscoverPoisTests`)

1. Two matching places A (higher score) and B. A has a visited mark from 3 days ago. Order: B, A. Both have a
   reason and `personalizedCount = 2`.
2. Same, but A's mark is 20 days old. Order: A, B.
3. A matching place with an `Explore` `Dislike` event has no reason, `personalizedCount` excludes it, and it is
   still in `Items` and `TotalCount`.
4. `Dislike` then a later `Like` (source `Explore` or `PoiDetail`): the place is promoted again.
5. A `Dislike` from source `ItineraryEdit` alone does not dismiss the place.
6. Another traveler's events or visited marks have no effect.
7. Existing `DiscoverPoisTests` and the full `dotnet test` stay green.

## 5. Open points

None blocking. If the owner wants a "Hoàn tác" after the request has been sent, the backend would need a way to
withdraw a dismissal. The clients instead delay sending for 5 seconds so that undo needs no backend change.
