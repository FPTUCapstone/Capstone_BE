# Operator dashboard and traveler-facing consistency

Approved for OP01–OP05 and the partner dashboard on 21 December 2026.

Show only the authenticated approved operator’s data. Distinguish published packages with no scheduled future departure from bookable inventory. Show scheduled departures for today through the sixth following Vietnam date, still ahead of the query instant. Include the total and at most four earliest departures, with links to their booking lists. Keep the existing monthly paid order and revenue definitions. Distinguish pending payments, scheduled and processing payout totals, and upcoming refund deadlines from money already received. An unavailable service must not look like zero activity.

The web client retains the business profile route, payOS readiness and refund warnings. It aligns Vietnam departure defaults and the 72-hour cutoff, distinguishes historical tickets and warns on exhausted coupon limits. No schema changes, public profile creation, new dependencies or live writes.
