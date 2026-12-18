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

## POI detail enrichment

`20261212_seed_poi_detail_enrichment.sql` fills the public POI detail page for the 41 curated POIs of the
2026-09-14, 2026-10-15, 2026-10-16 and 2026-11-08 seeds, which were imported without text or photos.
It only fills gaps: a Vietnamese description when the POI has none (or only UAT placeholder text),
Wikimedia Commons photos when the POI has no photo, and existing tags when the POI has no tag. Admin
edits are never overwritten and no tag is created. Descriptions are written for TripMate; nothing is
copied from Tripadvisor, Google or Wikipedia. Each photo is a free-licence Commons thumbnail checked
to show the place, with author and licence in the caption (the web shows it under the gallery).
It also fills empty `phone_number` / `website_url` of 14 POIs from OpenStreetMap (ODbL), the
existing restaurant source and the official website of the place; that part needs `migrations/20261212_add_poi_contact.sql` and is skipped
with a message without it.
`@DryRun = 1` (the default) prints the counts and rolls back; set it to `0` to apply. Apply it after
the four POI seeds above (`sqlcmd -I -f 65001`); a second run changes nothing.

`20261212_seed_poi_visit_tips.sql` fills empty `visit_tips` of the 41 curated POIs with short,
practical advice written for TripMate (best time, what to bring, getting around, how to order). No price
or opening time is stated there. It needs `migrations/20261212_add_poi_visit_tips.sql`
and changes nothing without it. Same `@DryRun` and fill-only rules as above; a second run changes nothing.

`20261213_seed_poi_tripadvisor_links.sql` links 24 more of those POIs to their Tripadvisor listing
(`tripadvisor_location_id` only), so the public review block shows for 35 of the 41 POIs. Ids come from
the public listing URL (`-d<number>-`), checked by name and address; the header lists the POIs left
unlinked and why. Fill-only: a POI that already has an id keeps it, and an id already used by another
POI is skipped with a message. `@DryRun = 1` by default; a second run changes nothing.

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
