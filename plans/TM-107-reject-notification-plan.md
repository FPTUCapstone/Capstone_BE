# TM-107 rejection notice: implementation plan

Spec: `specs/TM-107-reject-notification-spec.md`. Branch: `fix/uc60-reject-tour-notice`.
TDD: each task writes its test first and sees it fail for the expected reason.

SQL tests need, inside the same command:
`TRIPMATE_SQLSERVER_TEST_CONNECTION="Server=localhost;Database=master;Integrated Security=True;Encrypt=False;TrustServerCertificate=True"`

## Task 1: the reject handler records a pending notice

Files:
- `src/TripMate.Domain/Entities/TourRejectionNotice.cs` (new)
- `src/TripMate.Application/Common/Interfaces/IApplicationDbContext.cs` (`DbSet<TourRejectionNotice>`)
- `src/TripMate.Application/Features/Admin/Tours/Review/TourReviewCommandHandlers.cs`
- `src/TripMate.Infrastructure/Persistence/ApplicationDbContext.cs`
- `src/TripMate.Infrastructure/Persistence/Configurations/TourRejectionNoticeConfiguration.cs` (new)
- `database/migrations/20261202_tm107_tour_rejection_notice_outbox.sql` (new)
- Test doubles that implement the interface: `TestDbContext.cs`, `TripMateApiFactory.cs`,
  `ConfirmPasswordResetFlowTests.cs`
- Test: `tests/TripMate.Application.UnitTests/Features/Admin/Tours/Review/RejectTourCommandHandlerTests.cs`
  (acceptance 1, 2, and the second rejection of acceptance 5)

Verify: `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~Features.Admin.Tours.Review"`

## Task 2: the worker delivers the notice

Files:
- `src/TripMate.Domain/Entities/Notification.cs` (`TourRejectedType`, `TourRejectedTitle`)
- `src/TripMate.Infrastructure/Services/TourRejectionNoticeDeliveryProcessor.cs` (new)
- `src/TripMate.Infrastructure/Services/TourRejectionNoticeDeliveryBackgroundService.cs` (new)
- `src/TripMate.Infrastructure/DependencyInjection.cs`
- `tests/TripMate.Api.IntegrationTests/Infrastructure/TripMateApiFactory.cs` (exclude the timer in tests)
- Test: `tests/TripMate.Api.IntegrationTests/Admin/RejectTourNoticeSqlServerTests.cs` (new, real SQL
  Server: acceptance 3, 4, 5, 6)

Verify: `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~RejectTourNotice|FullyQualifiedName~ApproveTour"`

## Task 3: whole-solution verification and review

- `dotnet build -c Release` with no new warnings.
- `dotnet test TripMate.slnx` with the SQL variable set.
- Review the diff against the spec and this plan.

Done when: all acceptance criteria have a passing test, the suite is green (any failure is reported by
name), and nothing is committed or pushed until the developer asks.

## After this branch (not part of it)

1. Apply the migration to Azure before merging, only after asking the developer. The `db-migrate`
   workflow only runs from `develop`, so run the script with `sqlcmd`. Do **not** insert a row into
   `dbo.SchemaMigrations` by hand: a hand-computed SHA-256 can differ from the one computed on Linux
   and later block the workflow with `BLOCKED-changed`. After the merge, run `db-migrate` from
   `develop` (normal apply, since the script is idempotent, or `stamp_only`) so the workflow records
   the checksum itself.
2. Web: open the tour edit page from a `TourRejected` notification; align the Staff success message
   with MSG195.
3. Mobile: same destination for `TourRejected`.
4. Retest `UC-60 F12-TC4` and update the report.
