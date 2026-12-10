# Planning POI seed data

`20260914_seed_danang_planning_pois.sql` is an idempotent, curated UC-10 seed.
It is intentionally not a catalogue of every place in Da Nang: automatic
itinerary selection must use only POIs with coordinates, a verified source and
date, recorded opening hours, realistic visit duration, and an estimated cost
or an explicit unknown cost.

Run the schema migration first, then apply the seed once to a local Docker SQL
Server database. Re-running the seed updates the same normalized POI/name and
coordinate rows and their seven daily opening-hour rows.

Coordinates and categories are derived from OpenStreetMap reference data. The
seed does not copy Google Maps/Places content, photos, ratings, or reviews.
Opening hours and admission prices are sourced from the Da Nang Tourism
Promotion Center's 2026 reference article, whose URL is stored in every seeded
POI row together with the UTC verification timestamp.

## UC-51 operator application fixtures

`20260928_seed_uc51_operator_applications.sql` is an idempotent manual seed for
development and test environments. It resets six `@tripmate.local` Tour
Operator fixtures: four independent PendingApproval records for ordinary,
500-character-boundary, whitespace-trimming, and extra manual tests, plus Approved and
Rejected records for conflict-state tests. This lets UC-51 flows run without
repeating registration or resetting a record between successful decisions.
It deliberately creates no usable passwords and is not included in the normal
schema application path. Use an existing development Administrator session to
review the seeded records.

## UC-59 active-trip detail fixtures

`20261001_seed_uc59_active_trip_details.sql` is a manual, idempotent development seed.
It adds two active sessions with itinerary progress, FSM history, weather-linked
incidents, rerouting proposals, and location trails. One is a group journey with
members and location-sharing flags; the other is a booked tour with an open
weather alert. Fixture users have `example.invalid` email addresses and no
passwords. The script does not reset existing trips or run during normal schema
initialization. Run it only against a local development database after v7 schema
setup; rerunning it reports the same two session IDs.

## City-centre and Hoi An planning POIs

`20261015_seed_danang_city_real_pois.sql` is an idempotent manual seed that adds
eleven real Da Nang / Hoi An places (bridges, APEC Park, My Khe Beach, Con Market,
Linh Ung Pagoda, Non Nuoc stone village, Kim Bong, My Son, VinWonders Nam Hoi An)
with seven daily opening-hour rows and tags. Coordinates come from Mapbox Search
Box; each row stores its own source URL. Public spaces and Non Nuoc have no
published hours, so their windows are TripMate planning estimates, as noted in
the script header. The seed also sets the hand-made `TM-213 Manual …` test POIs
to `Inactive` so they no longer enter generated itineraries. Apply it after the
2026-09-14 planning seed; rerunning it updates the same rows.

## UC-14 weather and closure sample POIs

`20261108_seed_uc14_weather_poi_sample.sql` is an idempotent manual seed that adds seven Da Nang POIs
taken from the team's POI dataset file for UC-14 alert testing: three Outdoor POIs (rain and thunderstorm
alerts), two Indoor museums (one closed on two weekdays) and two Mixed markets (one opens at 18:00 for
POIClosure checks). Only name, coordinates, address, category, cost, visit duration, opening hours and
Indoor/Outdoor are imported; no photos, ratings, reviews or place ids. The script stamps
`indoor_outdoor_reviewed_at_utc` for these rows only and refuses to run before
`20261028_uc14_tomorrow_weather.sql`. Apply it after the 2026-10-15 seed; rerunning updates the same rows.

## UC-26 tour detail fixtures

`20261017_seed_uc26_view_tour_details_development.sql` is a manual, **development/UAT-only**
seed for the public "View Tour Details" page. It publishes fake tours (one fully populated, one
minimal, one sold out, one with a large Int64 id), a fake approved operator, fake published reviews
and a set of hidden tours (draft, pending, rejected, inactive, not yet published, unapproved or
locked operator) that the public API must answer with 404. It refuses to run unless the database
name contains `UAT`, `Dev`, `Test` or `Local`, and a second run aborts, so it cannot be applied to
a production database by mistake. Fixture users use `example.invalid` addresses and have no
passwords. Apply it once after schema v7 and all migrations (`sqlcmd -I -f 65001`); recreate the
database to reset it.


## UC-15 demo rerouting proposal

`20261125_seed_uc15_demo_rerouting_proposal.sql` adds one fresh rerouting proposal (drop the second Pending stop after
a severe-weather alert) to an existing open navigation session, so the Re-routing Suggestion screen can be reviewed
without waiting for the scan job. Set `@SessionId` at the top; the script refuses a session that is not open, has no
scheduling request, or has fewer than two Pending stops, and does nothing while a proposal for that session is still
open. It adds only an `Incident`, its `Notification` and a `ReroutingEvent`; no itinerary, session item or navigation
state changes. A proposal can be answered for 15 minutes, so run it right before the demo. `@DryRun = 1` (the default)
rolls everything back after printing what would be created. It was written offline and has not been executed: dry-run
it on Azure UAT first, never on a local database. `ReroutingDemoSeedContractTests` checks that it still writes every
field of the snapshot schema.

## Google Maps clean Da Nang & Hoi An / Quang Nam POIs (2026-12-09)

`20261209_seed_google_maps_danang_hoian_pois.sql` is an idempotent seed adding 174 verified, deduplicated Google Maps POIs across Da Nang, Hoi An, and Quang Nam (covering `Ẩm thực`, `Văn hóa`, `Bãi biển`, `Thiên nhiên`, `Điểm tham quan thiên nhiên`, `Công viên chủ đề`, `Bảo tàng`, and `Công viên nước`). Each POI includes its canonical Google Maps CID `source_url`, 7-day `catalog.POIOpeningHours`, relevant `catalog.POITagMap` entries, and 6 verified `.jpg` photos hosted on Cloudinary (`1,044` photos total). Apply with `sqlcmd -I -f 65001` after `TripMateDB` schema setup; rerunning matches existing rows without creating duplicates.

`20261209_seed_google_maps_other_places.sql` is a companion idempotent seed adding 138 verified, deduplicated Google Maps places across non-sightseeing and civic categories (`Giáo dục`, `Lưu trú`, `Y tế`, `Mua sắm`, `Thể thao`, `Giao thông`, `Giải trí`, `Dịch vụ công cộng`, plus 2 book cafés in `Ẩm thực`) with 827 Cloudinary-hosted photos (>= 5 per POI), 7-day opening hours, and tags. Civic/utility/stay categories keep `verified_at = NULL` so they are searchable/visible on Map & Explore while AI itinerary generation never auto-schedules schools or hospitals as sightseeing stops.

`20261209_seed_google_maps_hotels_with_stars.sql` (requires migration `20261209_add_poi_star_rating.sql`) backfills verified Google Maps `star_rating` (`1..5`) and star tags onto existing real `Lưu trú` POIs and seeds 66 additional 2★–5★ hotels/resorts across Da Nang and Hoi An with `star_rating`, 396 Cloudinary-hosted photos (`6` per hotel), 24/7 opening hours, and star tags.

`20261209_seed_google_maps_other_stays.sql` seeds 67 non-hotel accommodation POIs across Da Nang and Hoi An/Quang Nam (`Homestay`, `Farmstay / Glamping`, `Hostel`, `Villa`, `Căn hộ dịch vụ`) under `category_id = 59` (`Lưu trú`) with `star_rating = NULL`, 402 Cloudinary-hosted photos (`6` per POI), 24/7 opening hours, and stay-type tags.
