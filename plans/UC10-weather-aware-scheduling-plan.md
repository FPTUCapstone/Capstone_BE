# UC-10 · Weather-aware scheduling (batch A3) — plan

Spec: `specs/UC10-weather-aware-scheduling-spec.md`. Branch `feature/uc10-weather-aware-scheduling` from `develop`
`33f382bc` (after BE#388). Approved with the spec on 22/12/2026.

Verification command for every task:
`dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~SchedulingWeather|FullyQualifiedName~WeatherAdjustedTimeFit"`.

| # | Task | Files | Done when |
| --- | --- | --- | --- |
| 1 | Options and the per-hour rule (W1, W2) | `Scheduling/Weather/SchedulingWeatherOptions.cs`, `SchedulingWeatherRules.cs`; tests `SchedulingWeatherRulesTests` | Thunderstorm ×0.3, rain ×0.6, heat ×0.8 only 11:00–15:00 local, rain × heat multiply; sheltered, indoor and mixed places are never affected; options validator rejects factors outside (0, 1] and a timeout outside 1–10 s |
| 2 | Time-fit decorator (W3) | `Scheduling/Weather/SchedulingWeather.cs`, `WeatherAdjustedTimeFitProvider.cs`; tests `WeatherAdjustedTimeFitProviderTests` | A full bad hour multiplies the inner factor, a half overlap gets half the penalty, the result is clamped to [0.2, 1.5], `MaxFactor`/`MaxFactorFrom` equal the inner provider, an empty weather returns the inner provider itself |
| 3 | Forecast loader (W4, W6) | `Scheduling/Weather/SchedulingWeatherForecaster.cs`; tests `SchedulingWeatherForecasterTests` | No call when disabled, no affected place or start beyond 5 days; at most 3 cells, busiest first; provider error, null series and timeout give an empty weather; penalties keyed by POI id |
| 4 | Factory hook | `Personalization/WeightedRequestInputsFactory.cs`; test in `SchedulingWeatherForecasterTests` or factory tests | `Create(..., weather)` wraps the resolved time-fit factory only when the weather is not empty |
| 5 | Wiring (create, regenerate, trip days), DI and settings | `CreateSchedulingRequestCommandHandler.cs`, `ItineraryVersionService.cs`, `TripPlanner.cs`, `Infrastructure/DependencyInjection.cs`, `appsettings.json` | Handlers load the weather before building weighted inputs; DI resolves the forecaster; existing handler tests stay green (forecaster is optional) |
| 6 | Verification | — | Application, Infrastructure unit tests green; golden snapshots unchanged (`git status` clean outside the change); build has no new warnings |

No evaluator or solver code changes, so the solver comparison report is not regenerated (its scenarios run without a
forecast and the factor path is untouched when the weather is empty).
