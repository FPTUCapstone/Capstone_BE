# UC-35 / F2-TC10 Implementation Plan — Tour Travel-Time Feasibility Warnings

Branches (all branched from `origin/develop`):
- Backend: `feature/uc35-tour-travel-time-warnings` (`e:\A FPT\Capstone\Git\worktrees\uc35-travel-time-be`)
- Web: `feature/uc35-tour-travel-time-warnings-web` (`e:\A FPT\Capstone\Git\worktrees\uc35-travel-time-fe`)
- Mobile: `feature/uc35-tour-travel-time-warnings-mobile` (`e:\A FPT\Capstone\Git\worktrees\uc35-travel-time-mobile`)

## Phase 1 — Backend (TDD + Clean Architecture)

1. **Database schema & migration**
   - Add idempotent SQL migration `database/migrations/20261129_add_tour_transport_modes.sql` (`commerce.Tours.transport_mode`, `commerce.TourItineraryItems.transport_mode_to_next`).
   - Update canonical schema `database/tripmate_schema_v7.sql`.
2. **Domain & EF persistence mapping**
   - `Tour.cs`: add `TransportMode? TransportMode`, optional parameter on `CreateDraft` and `UpdateDraft`.
   - `TourItineraryItem.cs`: add `TransportMode? TransportModeToNext`, optional parameter on `Create`.
   - `TourConfiguration.cs`, `TourItineraryItemConfiguration.cs`: map `transport_mode` and `transport_mode_to_next` (`HasConversion<string>()`, `HasMaxLength(20)`, `IsUnicode(false)`).
3. **Pure evaluator + Application warning service + Cache port**
   - Extend `TourItineraryWarningCodes`, `OperatorTourWarningDto`, `TourItineraryItemFact`, and `TourItineraryWarningEvaluator` with pure leg travel-time evaluation (zero external deps, covers cases 1–16).
   - Add `ITourRouteDurationCache` (Application) + `MemoryTourRouteDurationCache` (Infrastructure, `IMemoryCache` with size limit & 15-min TTL).
   - Add `TourItineraryWarningService` (Application) that:
     - loads POI opening hours + POI coordinates/names + Active `RouteSegments` in batched queries (no N+1),
     - skips Mapbox for `PublicTransit` (returns `public_transit_route_unavailable`),
     - checks cache then batches missing `Walking`/`Motorbike`/`Car` legs by mode through `IRouteDurationProvider` (max 25 unique points per batch, 4 calls per evaluation),
     - catches provider failures cleanly (never caches failures, never throws 500, returns `route_provider_unavailable`).
   - Register `IMemoryCache`, `ITourRouteDurationCache`, and `TourItineraryWarningService` in DI (`Application` & `Infrastructure`).
4. **Commands, Queries, Preview Endpoint & Rate Limiting**
   - Update `CreateTourPackageCommand`, `CreateTourPackageCommandValidator`, `CreateTourPackageCommandHandler` (include `TransportMode` & `TransportModeToNext` in validation, entity creation, idempotency fingerprint; compute `Warnings` after serializable transaction commit, including idempotency replay).
   - Update `UpdateTourDraftCommand`, `UpdateTourDraftCommandValidator`, `UpdateTourDraftCommandHandler` (validate, persist, compute `Warnings` after commit).
   - Update `GetOperatorTourQuery`, `GetOperatorTourQueryHandler`, and `GetTourReviewQueries` (`GetTourReviewDetailQueryHandler`) to return `TransportMode`, `TransportModeToNext`, and unified `Warnings`.
   - Add `EvaluateTourItineraryWarningsCommand`, validator, handler, and controller action `POST /api/v1/operator/tours/itinerary-warnings` with operator authorization + per-user rate limiter (`TourItineraryWarningsRateLimiter`).
5. **Backend Verification Gates**
   - Unit tests covering all 20 cases (boundary 119/120/121, stay duration, negative available / past midnight, direction A→B vs B→A, mode switch, Catalog vs Mapbox fallback, PublicTransit missing, missing fields, provider timeout/429/5xx, reorder/add/delete, multi-day, 1-stop, cache hit/invalidation, auth/ownership).
   - Integration tests (`TripMate.Api.IntegrationTests`) for Create/Update/Get/Preview/Auth/ProviderFailure/SQL Server migration.
   - Run `dotnet build` and `dotnet test`.

## Phase 2 — Web (`uc35-travel-time-fe`)

1. **Types & API service**
   - Update `TourTransportMode`, `TourWarning`, `TourItineraryActivity`, `TourPackageDto`, `CreateTourPackagePayload` in `tourLifecycle.ts`.
   - Update `operatorTourApi.ts` with structured warning fields, `transportMode`, `transportModeToNext`, and `evaluateTourItineraryWarnings(body, signal)`.
   - Update `operatorTourService.ts`: map `transportMode` / `transportModeToNext` cleanly (separating structured transport mode from `notes`), relax client-side overlap blocking per decision A4, add structured Vietnamese warning formatter (never raw codes, never claiming feasible when unverifiable/loading).
2. **Live debounced preview hook + UI components**
   - Add `useTourItineraryWarnings` hook with debounce (500ms), `AbortController`, monotonic request sequence guard (stale slow response never overwrites newer edits), retry support, and syncing with server-saved warnings.
   - Update `TourCataloguePickers.tsx` (`TourTransportModeSelect` for tour-level & per-leg override), `TourExtraFields.tsx` (`TourReadinessPanel` with structured messages + scroll-to-leg links + checking/retry state), `CreateTourPackageView.tsx`, and `UpdateTourPackageView.tsx` (inline leg warning banner right between stop A and stop B + summary panel + preserving Draft save when warnings exist).
3. **Web Verification Gates**
   - Unit/component tests covering structured warning formatting, inline leg rendering, stale-response race protection, Draft save with warnings, and clearing warnings when fixed.
   - Run `npm test`, `npm run lint`, `npm run typecheck`, `npm run build`.

## Phase 3 — Mobile (`uc35-travel-time-mobile`)

1. **Domain & Data layers**
   - Add `TourTransportMode` enum and structured fields on `TourWarning`, `TourItineraryItemDetail`, `TourPackageDetail`, `TourItineraryStopDraft`, `TourPackageDraft`.
   - Update `tour_package_parsers.dart`, `operator_tour_remote_data_source.dart`, `operator_tour_repository.dart`, `operator_tour_repository_impl.dart`, and add `EvaluateTourItineraryWarningsUseCase` (register in `service_locator.dart`).
2. **Presentation (Cubit & Pages/Widgets)**
   - Update `CreateTourPackageState` and `CreateTourPackageCubit` with debounced `evaluateItineraryWarnings(...)` guarded by monotonic `_warningEpoch` + retry + clearing on fix.
   - Update `tour_package_widgets.dart` with structured Vietnamese warning formatter (never raw codes) and inline leg warning card widget.
   - Update `create_tour_package_page.dart`: add tour-level transport mode picker in Step 2 (Itinerary), per-stop `transportModeToNext` override in stop editor dialog, reorder up/down controls, inline per-leg warnings between stops in Step 2, and updated summary in Step 5 with jump-to-step-2.
3. **Mobile Verification Gates**
   - Parser, Cubit (including stale slow response race test), and Widget tests.
   - Run `flutter pub get`, `dart format --set-exit-if-changed .`, `flutter analyze`, `flutter test`, `flutter build apk --debug`.

## Phase 4 — Real E2E QA & Handover

1. Apply idempotent SQL migration to local QA SQL Server.
2. Start real Backend against SQL Server QA; verify Web first in browser (create infeasible tour → verify inline & summary warning → save Draft → reload → edit time/mode/order to clear warning → simulate provider failure & retry → small viewport/long POI names/a11y).
3. Stop Web, run Mobile on Android emulator against real Backend QA and verify the full flow with real screenshots/traces.
4. Update `UC-35-create-tour-package-spec.md` Amendment C status to IMPLEMENTED after all gates pass; produce complete Vietnamese handover report.
