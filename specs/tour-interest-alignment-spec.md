# Tour recommendations and saved interests

UC-25 must distinguish the themes offered by UC-09. Two travelers given the
same bookable tours should match their own interests even when the scheduler
groups those themes together. Entertainment and adventure are independent.
Nightlife and scenic views are independent of nature. Art and culture remain
separate, as do spirituality and heritage. Audience and price attributes
alone provide no evidence for relaxation or adventure. Use the preference
catalog for the parent theme of a detailed tag.

Calculate the interest component as the square root of matched credit
divided by the number of distinct traveler interests. With no other criteria
a single-theme tour matching one of two interests scores 70.71 and does not
qualify. Matching both scores 100, including tours with additional themes.

POST /api/v1/tour-recommendations/refresh uses the authenticated traveler's
normalized interests. Missing interests retain the existing 422 response.
GET /api/v1/tour-recommendations stays read-only. A snapshot for a different
set of interests is unusable, so return the existing empty page with null
criteria that triggers the clients' first-page refresh. Keep persisted scores
when only price, tag order, aliases or duplicate spelling change.

Existing snapshots have no scoring version. If the saved interests are
unchanged, use Refresh once after deploying to obtain scores from the new
formula. The page-one Web and Mobile clients already refresh automatically
when GET returns null criteria.

Preserve DTOs, audit rows, booking eligibility, optional criteria weights,
the strict score threshold above 80 and deterministic ordering. No change
to itinerary scheduling, search or database schema.
