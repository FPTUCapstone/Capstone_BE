# POI detail enrichment — spec

Status: implemented on `feat/poi-detail-enrichment-seed` (BE) and `feat/poi-detail-photo-credits` (Web), 2026-12-12.
No TM ticket was assigned; requested directly by the team member in the working session.

## Problem

The public POI detail page was nearly empty. The four curated POI seeds (2026-09-14, 2026-10-15,
2026-10-16, 2026-11-08) imported coordinates, hours and prices but deliberately no description, photo or
contact. The Tripadvisor block was shown to signed-in Travelers only.

## Decisions

| # | Decision | Why |
|---|----------|-----|
| 1 | Fill descriptions, photos and tags with a fill-only seed (`20261212_seed_poi_detail_enrichment.sql`). | No schema change needed for these; admin edits must never be overwritten. |
| 2 | Descriptions are written for TripMate. No Tripadvisor, Google or Wikipedia text is stored. | Tripadvisor display terms forbid persisting its content; scraping breaks site terms. |
| 3 | Photos are hotlinked Wikimedia Commons thumbnails (CC0 / PD / CC BY / CC BY-SA) with author and licence in the caption; the web lists the captions under the gallery. | CC BY / BY-SA require visible attribution. POIs without a correct free photo keep the category placeholder. |
| 4 | New nullable columns `catalog.POIs.phone_number` and `website_url` (`20261212_add_poi_contact.sql`, also in `tripmate_schema_v7.sql`). | Contact is the main missing fact on a place page. |
| 5 | Contact is edited through `PUT /api/v1/admin/pois/{id}/contact` (Staff, Administrator), not through the full-replace `PUT /api/v1/admin/pois/{id}`. | A full replace would clear the contact whenever an older client (or the mobile staff flow) sends the master data without it. |
| 6 | Contact data: OpenStreetMap tags (ODbL) of the same-named object at the POI, plus `madamelan.vn` from the existing seed source. Every website answered HTTP 200 on 2026-12-12; failing links were dropped. | Open licence that allows storage. |
| 7 | **Deviation from Review 2 D6:** `GET /api/v1/pois/{id}/external-reviews` is public (`AllowAnonymous`). Translation stays Traveler-only. | Requested by the team member ("Review TripAdvisor cho mọi người"). Needs confirmation by whoever owns the Review 2 decisions. |

## Tripadvisor quota with public reviews

Unchanged protections: per-location cache (`Tripadvisor:CacheMinutes`, default 720) and the daily budget
(`Tripadvisor:DailyCallBudget`, default 40 billed units per UTC day; an exhausted budget returns an empty
block, never an error). Added: per-IP fixed window `public-external-reviews`, 30 requests per minute (429).
The real Terra contract limit is not in the repository and is `NOT_VERIFIED`; check the partner portal
before raising `DailyCallBudget`.

## API contract changes

- `GET /api/v1/pois/{id}` and `GET /api/v1/admin/pois/{id}`: new optional `phoneNumber`, `websiteUrl` (string or null).
- `PUT /api/v1/admin/pois/{id}/contact` body `{ phoneNumber, websiteUrl, expectedUpdatedAtUtc }`; blank clears a
  field. Phone: 6–15 digits, only `+` (leading), spaces, dots, dashes, parentheses, ≤ 30 chars. Website:
  absolute http(s) URL without user info, ≤ 500 chars. Errors: 400 validation, 404 `Poi.NotFound`,
  409 `Poi.Inactive` / `Poi.StaleVersion`, 401/403 as the other admin POI endpoints. An unchanged contact
  writes no audit row and keeps the version; a change writes a `POI_UPDATE` audit row with `phoneNumber` /
  `websiteUrl` as changed fields.
- `GET /api/v1/pois/{id}/external-reviews`: no authentication; may return 429.
- `GET /api/v1/pois/{id}/external-reviews/{reviewId}/translation`: unchanged (Traveler only).

## Web

- Detail page: "Liên hệ" card (tel: link, website link only for `https:` per FEC §12), photo credit list,
  Vietnamese tag labels, Tripadvisor block for every visitor with "sign in to translate" for guests.
- Admin edit POI: "Thông tin liên hệ" card saved on its own; the main draft is kept and the next main save
  uses the new version token.

## Visit tips (follow-up, stacked on this branch)

Comparison with a similar Da Nang places site showed the TripMate detail page already has opening hours,
"open now", visit duration and estimated cost; what it lacked was practical advice per place.

- Schema: `catalog.POIs.visit_tips NVARCHAR(1000) NULL` (`migrations/20261212_add_poi_visit_tips.sql`,
  rerunnable, backward compatible). Deploy order unchanged: migrations → seeds → BE → FE.
- `GET /api/v1/pois/{id}` and `GET /api/v1/admin/pois/{id}`: new optional `visitTips` (string or null,
  line breaks as `
`).
- `PUT /api/v1/admin/pois/{id}/visit-tips` body `{ visitTips, expectedUpdatedAtUtc }`, Staff/Administrator,
  same errors and audit rules as `/contact`. Text is trimmed per line, CRLF becomes LF, at most one blank
  line in a row, no other control characters, ≤ 1000 chars; blank clears it.
- Seed `seeds/20261212_seed_poi_visit_tips.sql`: 20 attractions, fill-only, `@DryRun = 1` by default.
- Web: "Mẹo tham quan" block on the detail page (hidden when empty); admin edit POI card saved on its own.
  The opening-hours card no longer shows a POI without hours as closed all week.

## Not done

- Mobile app screens were not changed (`NOT_VERIFIED` whether they need the contact card or the credit list).
- 20 POIs still have no photo: no correct free-licence photo was found.
