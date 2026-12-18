# Favorites tab in the planning place picker (Backend Spec)

Cross-repo spec (Web, Mobile, Backend): `.scratch/favorites-picker-tab/spec.md` in the workspace root.
This file covers the backend part only.

## Goal

When planning, a Traveler opens the place picker for "Khu vực khám phá" or "Điểm nhất định ghé" and picks from the
places they hearted. The picker must show only places the planner can use, nearest first, with no radius limit.

## API change

`GET /api/v1/points-of-interest/search` (Traveler, Tour Operator) gains one query parameter:

| Parameter | Type | Default | Meaning |
| --- | --- | --- | --- |
| `favoritesOnly` | bool | `false` | Only places in the signed-in user's favorites (`catalog.PoiFavorites`). |

With `favoritesOnly=true`:

- Every existing filter still applies: active, opening hours known, source URL and verification set,
  `excludeAccommodation`, `excludeFoodAndDrink`, `query`.
- `latitude` + `longitude` may be sent **without** `radiusKm`. Results are then ordered by distance (then name,
  then id) with no radius limit. With `radiusKm` the existing radius filter applies.
- The response adds `hiddenFavoriteCount`: active favorites removed by the planner filters (stay, excluded
  restaurant, missing hours or verification). The name `query` does not count as hiding.
- A user with no favorites (for example a Tour Operator) gets an empty page.

Without `favoritesOnly` the behaviour is unchanged, except that the response carries `hiddenFavoriteCount: null`.
A location without `radiusKm` is still a 400.

## Not in scope

No table, migration or new endpoint. Removing the radius limit for the normal search tab belongs to UC-10 1a.

## Merge order

Merge after UC-10 1a backend (`feature/uc10-flexible-planning`) and its migration: until then the planner still
rejects a mandatory place outside the radius, and this tab lists such places.

## Tests

- Unit: per-user filter, planner filters kept, hidden count, distance order without radius, no user → empty,
  `hiddenFavoriteCount` null without `favoritesOnly`; validator rules for location without radius.
- Integration: endpoint isolates two travelers' favorites; location without radius is 400 unless `favoritesOnly`;
  OpenAPI lists `favoritesOnly`; SQL Server executes the distance order without a radius.
