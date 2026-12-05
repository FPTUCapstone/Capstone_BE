# ISSUE-251 Implementation Plan: Tour Package Deposit & Balance Settlement (Backend)

Follows `specs/ISSUE-251-tour-deposit-balance-spec.md` on isolated worktree `feature/issue-251-tour-deposit-balance` branched from `origin/develop`.

## Atomic Tasks

1. **Task 1 — SQL Migration (Database-First)**
   - Add `database/migrations/20261202_add_booking_deposit_and_balance_payment.sql` (idempotent).
2. **Task 2 — Domain Enums, Entities & EF Core Configurations**
   - `BookingStatus.DepositPaid`, `PaymentStatus.DepositPaid`, `PaymentStatus.DepositForfeited`, `BookingPaymentPlan`, `PaymentInstallmentType`.
   - `TourSchedule` BR-154 72h cutoff helper.
   - `Booking` deposit fields & transitions (`ConfigureDepositPlan`, `MarkDepositPaid`, `MarkBalancePaid`, `ForfeitDepositOnOverdue`, `MarkBalanceReminderSent`).
   - `PaymentTransaction.InstallmentType`.
   - `AuditActionTypes.BookingBalanceOverdueCancelled`, `Notification` deposit/balance type constants.
   - `BookingConfiguration` & `PaymentTransactionConfiguration`.
3. **Task 3 — Quote, Create Booking & BR-154 Cutoff**
   - `TourBookingDepositCalculator`.
   - `TourBookingErrorCodes`, `PaymentErrorCodes`, `ApiControllerBase` mappings.
   - `QuoteTourBookingQuery` / `QuoteTourBookingQueryHandler`.
   - `CreateTourBookingCommand` / `CreateTourBookingCommandHandler`.
4. **Task 4 — Payment Link Creation, Webhook Completion & Read Models**
   - `CreateOrReusePaymentLinkCommand` / `CreateOrReusePaymentLinkCommandHandler`.
   - `PaymentCompletionProcessor`.
   - `GetBookingPaymentStatusQuery`, `TripHistoryClassifier`, `GetOperatorBookingQueryHandler`.
5. **Task 5 — Balance Reminder & Overdue Forfeiture Background Service**
   - `TourBookingOptions` & `appsettings.json`.
   - `BalancePaymentLifecycleProcessor` & `BalancePaymentLifecycleBackgroundService` + DI registration.
6. **Task 6 — Downstream Financial Subsystems**
   - `BookingCancellationPaymentVerifier`, `BookingCancelEligibility`, `BookingCancellationRefundRules`, `CancelBookingCommandHandler`, `GetBookingCancellationPreviewQueryHandler`, `EmergencyRefundHandoff`, `DecideStaffComplaintCommand`, `RespondToPartialRefundProposalCommand`.
   - `DirectCommissionStatementIssuer`.
   - `OperatorRevenueAggregator`.
   - `DailyPayoutEligibilityReader`.
7. **Task 7 — Unit & Integration Tests + Full Verification**
   - Comprehensive unit tests for all 10 scenarios in spec.
   - `dotnet build TripMate.slnx -c Release` (0 warnings, 0 errors).
   - Full `dotnet test` across Application, Infrastructure, and API Integration test suites.
