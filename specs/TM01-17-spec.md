# TripMate traveler web regression fixes · TM01–TM17

TM02 was subsequently excluded by the developer. Leave the tour data and content checks unchanged.

Scope and implementation plan approved together by the developer. Source: the 19–20 December 2026 traveler QA report in the shared workspace. Scope is the existing web product and supporting API. Do not change the live database, deploy, or edit mobile clients.

## Acceptance criteria

- TM17, TM16. After a successful recall, the conversation preview, active chat, pinned list and search cannot show recalled content. Reply previews omit internal markers. Persisted recalls survive reload. Only participants receive change events. The two active sessions converge after pin and reaction changes, including removal and reconnect.
- TM14, TM15. Refresh the relationship in the friend list and direct conversation after a request, cancellation, rejection, acceptance, and a stale action returning 409. All offered reactions must match the existing API contract. The picker must remain reachable in a narrow chat.
- TM01. Compare displayed stop times with the correct booking schedule and distinguish historical data from the current tour template. Prevent misleading out-of-window information.
- TM06, TM13. Keep the selected departure in the URL without losing the party when selecting another schedule. On reload use that departure. Respect existing sale status, cutoff, operator eligibility and capacity. End quote loading on failure, show the reason, and prevent checkout on an invalid quote.
- TM03, TM05. Each selectable interest has one stable identity. Presets, chips, counters and limits agree. Preserve existing stored keys and aliases. Search examples exist in the current dictionary.
- TM04, TM07. Warn before losing a review draft on navigation. Keep support chat clear of compare and scroll controls at the reported narrow width and on desktop.
- TM08, TM09. Separate matches from vehicles accepting requests. Preserve keyword and page on return. Link to the accepting stays filter and distinguish loaded records from the full catalog.
- TM10–TM12. Do not silently reinterpret negative or malformed amounts. Preserve correct grouped VND input and remainder handling. Prefer exact city matches after accent folding without changing the chosen coordinates. Guide phone-only search using the existing 10–11 digit rule.

## Boundaries and verification

Keep existing routes and DTOs unless an additive contract change is separately justified. Check direct conversation summaries, existing chat-images action endpoints, friendship queries, traveler preference options and tour detail/quote handlers. Preserve access control, 400 for invalid values, 409 for stale actions and the existing server-side booking rules. No schema change or new dependencies planned.

Use isolated branches from current develop. Add focused failing tests before fixes, verify success and error paths with local fixtures and run repository checks. Resume browser QA after the fixes are ready, separately identifying the tested build. Do not claim a live fix from a local result.
