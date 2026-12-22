# TM-253 · Service terms and deadlines: implementation plan

Spec: `specs/TM-253-service-terms-and-deadlines-spec.md`. The project owner approved the spec and plan on 22/12/2026 and asked for the whole flow in one pass.

Baseline on `develop` `f240bd5b`: `CommercialServices|ServiceProviderRequests` unit tests 600/600.

Every task is red, then green, then refactor. Each task is verified with
`dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~CommercialServices|FullyQualifiedName~ServiceProviderRequests"`.

| # | Task | Files | Test first |
|---|---|---|---|
| 1 | Response deadline `min(+24 h, start − 30 min)`. Bookings accepted at creation bypass it. Expiry notice text | `ServiceBooking.cs`, `ProviderRequestMutationService.cs`, `CommercialServiceBookingHandler.cs` (suggestion accept) | `ServiceResponseDeadlineTests` (domain) |
| 2 | The expiry job picks requests that are 30 min from their start | `ServiceRequestLifecycleProcessor.cs` | `ServiceResponseDeadlineTests` (processor) |
| 3 | Minimum lead of 1 h on submission, `ServiceBooking.TooSoon` mapped to 422 | `ServiceBooking.cs`, `CommercialServiceErrorCodes.cs`, `CommercialServiceBookingHandler.cs`, `CommercialServiceBookingController.cs` | `ServiceTermsSubmissionTests` |
| 4 | Restaurant pay-at-venue only, domain guard and data script | `CommercialService.cs`, `ServicePaymentPolicy.cs`, `database/migrations/20261222_restaurant_pay_at_venue.sql` | `RestaurantPaymentPolicyTests` |
| 5 | `ServiceTerms` captured in `PlanUse` on the three creation paths, projection, expected price check | `ServiceTerms.cs` (new), `ServiceBooking.Fulfilment.cs`, `CommercialServiceBookingHandler.cs`, `StayInquiryHandler.Offers.cs`, `ServiceTermsCapture.cs` (new) | `ServiceTermsSubmissionTests`, `ServiceRecordCompatibilityTests` |
| 6 | `CanCancelByProvider` and `ProviderRequestDetail.CanCancel` | `ServiceBooking.cs`, `ProviderRequestContracts.cs` | `ServiceUseCancellationTests` |
| 7 | Handover ignores closed slots | `ServiceCapacity.cs` | `ServiceCapacityAndChangesTests` |
| 8 | Provider note wording in validation | `ProviderCommercialServiceHandler.cs` | — |

## Verification before the PR

- `dotnet build` with 0 errors.
- The filter above, plus `Infrastructure.UnitTests`.
- `dotnet format --verify-no-changes` on the changed files.
- SQL Server category, if a container is available; otherwise CI.
- Restore `tests/**/Scheduling/Golden/*` if the run rewrote them.
- Never add `src/TripMate.Api/App_Data/`.

## Release

The script is data only and idempotent, so the label `migration-coordinated` applies and `db-migrate` runs on `develop` after the merge.

The code reads the policy whatever it is, so the deploy order does not matter. Merge the Backend before the Web and Mobile changes that read the new fields. Those changes tolerate missing fields.
