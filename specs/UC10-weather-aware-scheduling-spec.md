# UC-10 · Weather-aware scheduling (batch A3)

Status: **approved by the developer (datmnt-dev) on 22/12/2026**, rules as proposed in the workspace note
`TRIPMATE_UC10_CSP_PHAN_CONG.md` §3.2 A3. Report 3 (Drive revision 26/11/2026) has no rule for weather at planning
time: UC-10 only asks for opening hours, travel time and budget (BR-25). This is a new soft preference, not a
constraint, so every itinerary that is feasible today stays feasible. No Jira ticket yet.

## 1. Scope

Backend only, no database change, no API contract change. The weighted CSP objective (`Csp:Mode = WeightedUtility`,
the production mode) scores an outdoor place lower during hours with bad weather, so the solver prefers another hour
or another place when one exists.

Out of scope: excluding places because of weather, showing the forecast in the scheduling form, the lexicographic
objective (it has no time-of-day factor), the preview (it does not run the solver), the shadow runner, rerouting.

## 2. Decisions

| # | Decision |
| --- | --- |
| W1 | Applies to a candidate with `IndoorOutdoor = Outdoor` and `HasShelter = false`. Indoor, mixed and sheltered places are never changed. |
| W2 | Per forecast hour: a thunderstorm gives ×0.3; otherwise a rain probability ≥ 60 % or a rain intensity ≥ 2 mm/h gives ×0.6. An apparent temperature ≥ 37 °C in an hour that starts between 11:00 and 15:00 local time gives ×0.8. The rain and heat factors multiply. All thresholds and factors are configuration. |
| W3 | The factor is a soft score through `ITimeFitProvider`. No place is excluded, no constraint changes. A visit that overlaps part of a bad hour gets the share of the penalty that overlaps (same rule as the existing time-of-day windows). The combined factor stays in the existing range [0.2, 1.5]. |
| W4 | No forecast means today's behaviour: integration off, no API key, provider error, timeout, a trip that starts more than 5 days ahead, or an hour the forecast does not cover. A weather failure never fails the request. |
| W5 | The forecast is read at generation time and never stored. A regenerated itinerary reads the forecast again. The idempotency snapshot hash does not include it, so replaying the same request returns the stored result. |
| W6 | One forecast per 0.1° cell (about 11 km), the same cells as the itinerary weather tips, so nearby places share one cached Tomorrow.io call. At most 3 cells per generation, the cells with the most affected candidates first; places in other cells keep factor 1. |

## 3. Behaviour

- Configuration section `SchedulingWeather`: `Enabled` (code default `false`, `appsettings.json` `true`),
  `TimeoutSeconds` (3, range 1–10), `MaxLeadDays` (5), `MaxLocationCells` (3), `RainProbabilityPercent` (60),
  `RainMmPerHour` (2), `RainFactor` (0.6), `ThunderstormFactor` (0.3), `HeatApparentTemperatureC` (37),
  `HeatStart` (11:00), `HeatEnd` (15:00), `HeatFactor` (0.8). It also needs `Tomorrow:Enabled` and its API key, the
  integration the itinerary weather tips already use (`IDayForecastProvider`).
- The forecast is applied where the weighted solver runs: create (`CreateSchedulingRequestCommandHandler`), regenerate
  (`ItineraryVersionService`) and every day of a trip (`TripPlanner`).
- The visit reason that mentions a good time of day reads the same factor, so it never praises an hour with rain.

## 4. Acceptance criteria

1. An outdoor place without shelter scores ×0.6 for a visit fully inside a rainy hour, ×0.3 inside a thunderstorm hour
   and ×0.8 inside a hot hour between 11:00 and 15:00; a visit half inside a rainy hour scores ×0.8.
2. Indoor, mixed and sheltered places, and hours that are not covered, keep factor 1.
3. The upper bounds the solver uses (`MaxFactor`, `MaxFactorFrom`) do not change.
4. With the integration off, a provider error, a timeout or a trip more than 5 days ahead, generation gives the same
   itinerary as today and no forecast call is made when it can be avoided.
5. At most 3 forecast calls per generation.
6. The golden scheduling tests and the solver comparison report are unchanged (they run without a forecast).

## 5. Rollout

No migration. Production needs `Tomorrow__Enabled=true` and its API key, which the weather tips already use. Turning
the feature off: `SchedulingWeather__Enabled=false`.
