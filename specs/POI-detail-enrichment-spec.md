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
| 6 | Contact data: OpenStreetMap tags (ODbL) of the same-named object at the POI, plus `madamelan.vn` from the existing seed source; on 2026-12-13 five more from the place's own official website (phone as published there). Every website answered HTTP 200; failing links were dropped. | Open licence that allows storage. |
| 7 | `GET /api/v1/pois/{id}/external-reviews` is public (`AllowAnonymous`); translation stays Traveler-only. Review 2 D6 itself only puts Tripadvisor behind `Tripadvisor__Enabled`; the Traveler-only access came from the Review 2 implementation (`[Authorize(Roles = Traveler)]` on `develop` `d65afdd7`). | Confirmed by the team member on 2026-12-12 ("Review TripAdvisor cho mọi người"). |

## More Tripadvisor links (2026-12-13)

Only 11 of the 41 curated POIs had a `tripadvisor_location_id`, so the review block stayed hidden on most
detail pages. `seeds/20261213_seed_poi_tripadvisor_links.sql` links 24 more (35 of 41). Ids are taken from
the public listing URL and checked by name and address; only the id is stored. Left unlinked: Am Phu Cave
(part of the Marble Mountains listing), Bảo tàng Hồ Chí Minh (same complex and listing as Military Zone 5
Museum), Sơn Trà Tịnh Viên, Bãi tắm Liên Chiểu, Bánh Xèo 76 (no listing), Suoi Luong (operator listing
only). Each id should be re-checked with a Terra location details call once a key is at hand (`NOT_VERIFIED`).

Data issue found: "Bảo tàng Hồ Chí Minh" (3 Duy Tân) and "Military Zone 5 Museum" (01 Duy Tan, coordinates
about 1.8 km south) describe the same museum complex. Not changed here; merging or deactivating one is a
master-data decision.

Quota effect: the first view of a POI in a cache window costs 2 billed units (ratings + reviews). With 35
linked POIs and the 12-hour cache the worst case is about 140 units a day, above the default
`Tripadvisor:DailyCallBudget` of 40. When the budget runs out the block is hidden, not broken. Raise
`DailyCallBudget` in the hosting settings once the contract limit is known.

## Tripadvisor quota with public reviews

Unchanged protections: per-location cache (`Tripadvisor:CacheMinutes`, default 720) and the daily budget
(`Tripadvisor:DailyCallBudget`, default 40 billed units per UTC day; an exhausted budget returns an empty
block, never an error). Added: per-IP fixed window `public-external-reviews`, 30 requests per minute (429).
The real Terra contract limit is not in the repository and is `NOT_VERIFIED`; check the partner portal
before raising `DailyCallBudget`.

## Tripadvisor (Terra) terms check, 2026-12-12

Read: docs.terra.tripadvisor.com display-requirements (2026-11-02), linking-policy (2026-02-18),
caching-policy (2026-04-30), api-master-terms (2026-06-16). The Master Terms cover the "Discover" tier;
other customers follow their own signed terms, and the TripMate contract is not in the repository
(`NOT_VERIFIED`).

| Rule (source) | TripMate today | Status |
|---|---|---|
| Not indexable by search engines (MT 3.4.3(c)) | Reviews load in the browser; web `robots.ts` disallows `/api/v1/pois/*/external-reviews`; API now sends `X-Robots-Tag: noindex, nofollow`; the web block carries `data-nosnippet`. | Done |
| No selective display or re-sorting of reviews (MT 3.4.2(d)(e)) | Reviews shown in API order, no rating filter. | OK |
| Tripadvisor content kept apart from other ratings (MT 3.4.2(f)(h)) | Own rating badge at the top; Tripadvisor block is its own card. | OK |
| Mark + link back: property name, review count, "Read more…", "More on Tripadvisor", "Write a review" (MT 3.4.2(a), linking policy) | Plain-text attribution, no logo, no outbound link (Review 2 choice, FEC §12 URL rule). | **Open: owner decision** |
| No caching except the location ID (caching policy) | Rating and reviews cached `Tripadvisor:CacheMinutes` = 720. | **Open: owner decision** (dropping the cache multiplies billed calls) |
| No modification of content without permission; AI use needs a separate agreement (MT 3.4.4(a), 3.1.2) | Gemini translation for Travelers. | **Open: owner decision** |
| Truncation only with a "Read more" link, never below 200 chars (MT 3.4.4(a)) | Reviews are not truncated. | OK |

Public access adds load, so the per-address limit now gives signed-in users their own window
(`user:{id}`); guests share `ip:{address}`. Whether the API sees the visitor address or the web proxy
address depends on the hosting forwarded-headers setup (`NOT_VERIFIED`).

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
- Seed `seeds/20261212_seed_poi_visit_tips.sql`: all 41 curated POIs (restaurant tips added 2026-12-13), fill-only,
  `@DryRun = 1` by default.
- Web: "Mẹo tham quan" block on the detail page (hidden when empty); admin edit POI card saved on its own.
  The opening-hours card no longer shows a POI without hours as closed all week.

## Not done

- Mobile app screens were not changed (`NOT_VERIFIED` whether they need the contact card or the credit list).
- 19 POIs still have no photo: no correct free-licence photo was found on Wikimedia Commons or Openverse
  (Flickr CC) on 2026-12-13; they keep the category placeholder. Mostly restaurants and small venues.
- 27 POIs have no phone or website: no open-licence or official source was found.
- 6 POIs have no Tripadvisor link (listed above).
