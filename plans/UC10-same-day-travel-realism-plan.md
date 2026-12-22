# UC-10 · Same-day plans, realistic travel time and clearer refusals: implementation plan

Spec: `specs/UC10-same-day-travel-realism-spec.md`. Approved with the spec by the project owner on 22/12/2026.

Branch `fix/uc10-same-day-travel-realism` from `develop` `b98dbe05`.

Every task is red, then green, then refactor, verified with
`dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~Scheduling|FullyQualifiedName~Itineraries|FullyQualifiedName~Trips"`,
and the whole solution at the end.

| # | Task | Files | Test first |
|---|---|---|---|
| 1 | Same-day rule: `AlignToOpeningHours(arrival, candidate, input)`, one CSP day window, validator alignment | `ItineraryScheduleEvaluator.cs`, `RoutingContext.cs`, `GeneratedItineraryInvariantValidator.cs` | `SameDayPlanTests` |
| 2 | Buffers by transport mode: `Copy()`, `ForTransportMode`, options validation, admin override through `Copy()` | `SchedulingGenerationOptions.cs`, `SchedulingGenerationOptionsValidator.cs`, `EffectiveSchedulingSettings.cs`, `appsettings.json` | `TransportModeBufferTests` |
| 3 | Rush hour: `TrafficOptions`, factor lookup, evaluator legs, validator through the evaluator | `TrafficOptions.cs` (new), `ItineraryScheduleEvaluator.cs`, `GeneratedItineraryInvariantValidator.cs`, `SchedulingGenerationOptionsValidator.cs`, `appsettings.json` | `RushHourTravelTests` |
| 4 | Chosen place with unknown price under a budget | `ItineraryScheduleEvaluator.cs`, `GeneratedItineraryInvariantValidator.cs`, `ItineraryGenerationService.cs`, `OvertimeDraft.cs`, `PlanFeasibilityAnalyzer.cs`, `TripPlanner.cs`, `SchedulingMessages.cs` | `UnknownPriceChosenPlaceTests`, updated `PlanFeasibilityAnalyzerTests` |
| 5 | Preview: `OpenDays` on `ClosedThatDay`, `StartLater` offer | `PlanFeasibility.cs`, `PlanFeasibilityAnalyzer.cs` | `PlanFeasibilityAnalyzerTests` |
| 6 | Reasons when no place was chosen | `ItineraryGenerationService.cs`, `SchedulingMessages.cs` | `OpenRequestRefusalTests` |
| 7 | Refresh the solver comparison report, full build, test and format | `docs/benchmarks/…` | `SolverComparisonReportTests` |

Definition of done: all tasks green, `dotnet format --verify-no-changes` clean, every existing test unchanged except the
two that pinned the old unknown-price refusal.
