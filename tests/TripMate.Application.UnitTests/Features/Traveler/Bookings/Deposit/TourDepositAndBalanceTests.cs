using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Bookings.Cancel;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.Features.Operator.CommissionStatements;
using TripMate.Application.Features.Operator.Revenue.Common;
using TripMate.Application.Features.Payouts.DailySettlement;
using TripMate.Application.Features.Tickets.Common;
using TripMate.Application.Features.Tickets.Get;
using TripMate.Application.Features.Traveler.Bookings.Balance;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Application.Features.Traveler.Bookings.Create;
using TripMate.Application.Features.Traveler.Bookings.Expiry;
using TripMate.Application.Features.Traveler.Bookings.Quote;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.Features.Traveler.Payments.Create;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Traveler.Bookings.Deposit;

public sealed class TourDepositAndBalanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly TourBookingOptions Options = new()
    {
        PaymentExpiry = TimeSpan.FromMinutes(15),
        MaxUnpaidBookingsPerTraveler = 3,
        BalanceReminderFirstLead = TimeSpan.FromDays(3),
        BalanceReminderFinalLead = TimeSpan.FromDays(1),
    };

    [Fact]
    public void DepositCalculator_ComputesAfterVoucherWholeVnd_AndExactSum()
    {
        var tour = SeedDepositTour(operatorId: 2, basePrice: 1_000_000m, depositPercent: 33.33m, balanceDueDays: 5);
        var schedule = TourBookingTestData.SeedSchedule(tour, Now.AddDays(10), totalCapacity: 10, reservedCapacity: 0);

        // After 100,000 VND voucher -> 900,000 VND total
        var quote = TourBookingDepositCalculator.Evaluate(tour, schedule, 900_000m, Now);

        quote.AllowDeposit.Should().BeTrue();
        quote.DepositEligible.Should().BeTrue();
        quote.DepositAmount.Should().Be(299_970m);
        quote.BalanceAmount.Should().Be(600_030m);
        (quote.DepositAmount!.Value + quote.BalanceAmount).Should().Be(900_000m);
        quote.BalanceDueAtUtc.Should().Be(schedule.StartAtUtc.AddDays(-5));
    }

    [Fact]
    public void DepositCalculator_WhenZeroTotalAfterVoucher_MarksDepositIneligible()
    {
        var tour = SeedDepositTour(operatorId: 2, basePrice: 100_000m, depositPercent: 30m, balanceDueDays: 5);
        var schedule = TourBookingTestData.SeedSchedule(tour, Now.AddDays(10), totalCapacity: 10, reservedCapacity: 0);

        var quote = TourBookingDepositCalculator.Evaluate(tour, schedule, 0m, Now);

        quote.AllowDeposit.Should().BeTrue();
        quote.DepositEligible.Should().BeFalse();
        quote.DepositIneligibleReason.Should().Be(TourBookingDepositQuote.ReasonZeroOrMinimalTotal);
    }

    [Fact]
    public void DepositCalculator_EnforcesMinimum48HoursBeforeBalanceDeadline()
    {
        var tour = SeedDepositTour(operatorId: 2, basePrice: 1_000_000m, depositPercent: 30m, balanceDueDays: 5);
        // Balance due is 5 days before departure -> 7 days - 5 days = 48h (exact boundary, allowed).
        var exactBoundary = TourBookingTestData.SeedSchedule(tour, Now.AddDays(5).AddHours(48), totalCapacity: 10, reservedCapacity: 0);
        var tooSoon = TourBookingTestData.SeedSchedule(tour, Now.AddDays(5).AddHours(47), totalCapacity: 10, reservedCapacity: 0);
        var pastDeadline = TourBookingTestData.SeedSchedule(tour, Now.AddDays(4), totalCapacity: 10, reservedCapacity: 0);

        var exactQuote = TourBookingDepositCalculator.Evaluate(tour, exactBoundary, 1_000_000m, Now);
        exactQuote.DepositEligible.Should().BeTrue();

        var tooSoonQuote = TourBookingDepositCalculator.Evaluate(tour, tooSoon, 1_000_000m, Now);
        tooSoonQuote.AllowDeposit.Should().BeTrue();
        tooSoonQuote.DepositEligible.Should().BeFalse();
        tooSoonQuote.DepositIneligibleReason.Should().Be(TourBookingDepositQuote.ReasonBalanceDeadlineTooSoon);

        var pastQuote = TourBookingDepositCalculator.Evaluate(tour, pastDeadline, 1_000_000m, Now);
        pastQuote.DepositEligible.Should().BeFalse();
        pastQuote.DepositIneligibleReason.Should().Be(TourBookingDepositQuote.ReasonBalanceDeadlinePassed);
    }

    [Fact]
    public async Task QuoteAndCreate_WithDepositPlan_PersistsSnapshotAndSupportsFullChoice()
    {
        await using var db = TestDbContext.Create();
        var traveler = await TourBookingTestData.SeedTravelerAsync(db, 1);
        var tour = SeedDepositTour(operatorId: 2, basePrice: 1_000_000m, depositPercent: 30m, balanceDueDays: 5);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        var schedule = TourBookingTestData.SeedSchedule(tour, Now.AddDays(10), totalCapacity: 10, reservedCapacity: 0);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();

        var quoteHandler = new QuoteTourBookingQueryHandler(
            db,
            new FakeCurrentUserService { UserId = traveler.Id, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Now });

        var depositQuote = await quoteHandler.Handle(
            new QuoteTourBookingQuery(schedule.Id.ToString(), new QuoteParticipantCounts(1, 0, 0), null, BookingPaymentPlan.Deposit),
            CancellationToken.None);

        depositQuote.IsSuccess.Should().BeTrue();
        depositQuote.Value.DepositEligible.Should().BeTrue();
        depositQuote.Value.SelectedPaymentPlan.Should().Be(nameof(BookingPaymentPlan.Deposit));
        depositQuote.Value.AmountDueNow.Should().Be(300_000m);
        depositQuote.Value.DepositAmount.Should().Be(300_000m);
        depositQuote.Value.BalanceAmount.Should().Be(700_000m);

        var createHandler = NewCreateHandler(db, traveler.Id, Now);
        var depositCreate = await createHandler.Handle(
            new CreateTourBookingCommand(
                schedule.Id.ToString(),
                [new CreateTourBookingParticipantRequest("Nguyen Van A", ParticipantType.Adult, null, null, null, null, null)],
                null,
                Guid.NewGuid(),
                BookingPaymentPlan.Deposit),
            CancellationToken.None);

        depositCreate.IsSuccess.Should().BeTrue();
        depositCreate.Value.PaymentPlan.Should().Be(nameof(BookingPaymentPlan.Deposit));
        depositCreate.Value.AmountDueNow.Should().Be(300_000m);
        depositCreate.Value.DepositAmount.Should().Be(300_000m);
        depositCreate.Value.BalanceAmount.Should().Be(700_000m);
        depositCreate.Value.BalanceDueAtUtc.Should().Be(schedule.StartAtUtc.AddDays(-5));

        // Traveler can also explicitly choose Full payment on a deposit-enabled tour (D1)
        var fullCreate = await createHandler.Handle(
            new CreateTourBookingCommand(
                schedule.Id.ToString(),
                [new CreateTourBookingParticipantRequest("Tran Thi B", ParticipantType.Adult, null, null, null, null, null)],
                null,
                Guid.NewGuid(),
                BookingPaymentPlan.Full),
            CancellationToken.None);

        fullCreate.IsSuccess.Should().BeTrue();
        fullCreate.Value.PaymentPlan.Should().Be(nameof(BookingPaymentPlan.Full));
        fullCreate.Value.AmountDueNow.Should().Be(1_000_000m);
        fullCreate.Value.DepositAmount.Should().BeNull();
        fullCreate.Value.BalanceAmount.Should().Be(0m);
    }

    [Fact]
    public async Task Create_WhenPastBalanceDueButBefore72hCutoff_RejectsDepositAndAllowsFull()
    {
        await using var db = TestDbContext.Create();
        var traveler = await TourBookingTestData.SeedTravelerAsync(db, 1);
        // Balance due 5 days before departure; departure is 4 days away (> 72h cutoff, past balance due!)
        var tour = SeedDepositTour(operatorId: 2, basePrice: 1_000_000m, depositPercent: 30m, balanceDueDays: 5);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        var schedule = TourBookingTestData.SeedSchedule(tour, Now.AddDays(4), totalCapacity: 10, reservedCapacity: 0);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();

        var createHandler = NewCreateHandler(db, traveler.Id, Now);

        var depositAttempt = await createHandler.Handle(
            new CreateTourBookingCommand(
                schedule.Id.ToString(),
                [new CreateTourBookingParticipantRequest("A", ParticipantType.Adult, null, null, null, null, null)],
                null,
                Guid.NewGuid(),
                BookingPaymentPlan.Deposit),
            CancellationToken.None);
        depositAttempt.IsFailure.Should().BeTrue();
        depositAttempt.ErrorCode.Should().Be(TourBookingErrorCodes.DepositNotEligible);

        var fullAttempt = await createHandler.Handle(
            new CreateTourBookingCommand(
                schedule.Id.ToString(),
                [new CreateTourBookingParticipantRequest("A", ParticipantType.Adult, null, null, null, null, null)],
                null,
                Guid.NewGuid(),
                BookingPaymentPlan.Full),
            CancellationToken.None);
        fullAttempt.IsSuccess.Should().BeTrue();
        fullAttempt.Value.PaymentPlan.Should().Be(nameof(BookingPaymentPlan.Full));
        fullAttempt.Value.AmountDueNow.Should().Be(1_000_000m);
    }

    [Fact]
    public async Task QuoteCreateAndPayment_Within72HoursOfDeparture_EnforcesBR154Cutoff()
    {
        await using var db = TestDbContext.Create();
        var traveler = await TourBookingTestData.SeedTravelerAsync(db, 1);
        var tour = SeedDepositTour(operatorId: 2, basePrice: 10_000m, depositPercent: 30m, balanceDueDays: 5);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        // Mirrors Issue #251 example: departure only ~40 hours away
        var schedule = TourBookingTestData.SeedSchedule(tour, Now.AddHours(40), totalCapacity: 10, reservedCapacity: 0);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();

        var quoteHandler = new QuoteTourBookingQueryHandler(
            db,
            new FakeCurrentUserService { UserId = traveler.Id, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Now });
        var quoteResult = await quoteHandler.Handle(
            new QuoteTourBookingQuery(schedule.Id.ToString(), new QuoteParticipantCounts(1, 0, 0), null),
            CancellationToken.None);
        quoteResult.IsFailure.Should().BeTrue();
        quoteResult.ErrorCode.Should().Be(TourBookingErrorCodes.BookingCutoffReached);

        var createHandler = NewCreateHandler(db, traveler.Id, Now);
        var createResult = await createHandler.Handle(
            new CreateTourBookingCommand(
                schedule.Id.ToString(),
                [new CreateTourBookingParticipantRequest("A", ParticipantType.Adult, null, null, null, null, null)],
                null,
                Guid.NewGuid()),
            CancellationToken.None);
        createResult.IsFailure.Should().BeTrue();
        createResult.ErrorCode.Should().Be(TourBookingErrorCodes.BookingCutoffReached);

        // Existing PendingPayment booking that crossed into 72h cutoff before payment starts
        var pendingBooking = Booking.Create("BK-20261202-00004", traveler.Id, schedule.Id, null, 10_000m, 0m, 10_000m,
            [BookingParticipant.Create("A", ParticipantType.Adult, null, null, null, null, null)],
            Now.AddMinutes(-5), Now.AddMinutes(10));
        schedule.ReserveCapacity(1);
        db.Bookings.Add(pendingBooking);
        await db.SaveChangesAsync();

        var gateway = new StubPaymentGateway();
        var paymentHandler = NewPaymentLinkHandler(db, traveler.Id, Now, gateway);
        var payResult = await paymentHandler.Handle(new CreateOrReusePaymentLinkCommand(pendingBooking.Id), CancellationToken.None);

        payResult.IsFailure.Should().BeTrue();
        payResult.ErrorCode.Should().Be(PaymentErrorCodes.PaymentBookingCutoffReached);
        gateway.Calls.Should().BeEmpty();
        var updatedBooking = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == pendingBooking.Id);
        updatedBooking.Status.Should().Be(BookingStatus.Expired);
        (await db.TourSchedules.AsNoTracking().SingleAsync(s => s.Id == schedule.Id)).ReservedCapacity.Should().Be(0);
    }

    [Fact]
    public async Task TwoInstallmentPaymentFlow_DepositHoldsWithoutTicket_BalanceIssuesTicketAndItinerary()
    {
        await using var db = TestDbContext.Create();
        var traveler = await TourBookingTestData.SeedTravelerAsync(db, 1);
        var tour = SeedDepositTour(operatorId: 2, basePrice: 1_000_000m, depositPercent: 30m, balanceDueDays: 5);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        var schedule = TourBookingTestData.SeedSchedule(tour, Now.AddDays(10), totalCapacity: 10, reservedCapacity: 0);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();

        var createResult = await NewCreateHandler(db, traveler.Id, Now).Handle(
            new CreateTourBookingCommand(
                schedule.Id.ToString(),
                [new CreateTourBookingParticipantRequest("Nguyen Van A", ParticipantType.Adult, null, null, null, null, null)],
                null,
                Guid.NewGuid(),
                BookingPaymentPlan.Deposit),
            CancellationToken.None);
        createResult.IsSuccess.Should().BeTrue();
        long bookingId = long.Parse(createResult.Value.BookingId);

        // Step 1: Create Deposit payment link (300,000 VND)
        var gateway = new StubPaymentGateway();
        var paymentHandler = NewPaymentLinkHandler(db, traveler.Id, Now, gateway);
        var depositLink = await paymentHandler.Handle(new CreateOrReusePaymentLinkCommand(bookingId), CancellationToken.None);

        depositLink.IsSuccess.Should().BeTrue();
        depositLink.Value.Amount.Should().Be(300_000m);
        depositLink.Value.InstallmentType.Should().Be(nameof(PaymentInstallmentType.Deposit));
        gateway.Calls.Should().ContainSingle().Which.Amount.Should().Be(300_000m);

        // Complete Deposit payment
        var processor = new PaymentCompletionProcessor(db, new FakeDateTimeProvider { UtcNow = Now.AddMinutes(2) });
        var depositComplete = await processor.CompleteAsync(
            depositLink.Value.PaymentId, null, PaymentTransactionStatus.Success, "REF-DEP", "{}", 300_000m, "VND", CancellationToken.None);
        depositComplete.IsSuccess.Should().BeTrue();

        var afterDeposit = await db.Bookings.Include(b => b.Tickets).SingleAsync(b => b.Id == bookingId);
        afterDeposit.Status.Should().Be(BookingStatus.DepositPaid);
        afterDeposit.PaymentStatus.Should().Be(PaymentStatus.DepositPaid);
        afterDeposit.PaidAmount.Should().Be(300_000m);
        afterDeposit.RemainingBalanceAmount.Should().Be(700_000m);
        afterDeposit.Tickets.Should().BeEmpty();
        var depositNotice = await db.Notifications.AsNoTracking().SingleAsync(n => n.Type == Notification.DepositConfirmedType && n.UserId == traveler.Id);
        depositNotice.Body.Should().Contain("300.000 VNĐ").And.Contain("700.000 VNĐ").And.Contain("(giờ Việt Nam)");
        (await db.Itineraries.CountAsync(i => i.SourceBookingId == bookingId)).Should().Be(0);

        // Ticket cannot be issued while DepositPaid (D5)
        afterDeposit.IssueTicket(Now.AddMinutes(2)).Should().BeFalse();
        TicketSnapshot.IsConfirmedByPayment(afterDeposit.Status, afterDeposit.PaymentStatus).Should().BeFalse();

        // Step 2: Create Balance payment link (700,000 VND) before BalanceDueAtUtc
        var balanceTime = Now.AddDays(3);
        var balanceLink = await NewPaymentLinkHandler(db, traveler.Id, balanceTime, gateway)
            .Handle(new CreateOrReusePaymentLinkCommand(bookingId), CancellationToken.None);

        balanceLink.IsSuccess.Should().BeTrue();
        balanceLink.Value.Amount.Should().Be(700_000m);
        balanceLink.Value.InstallmentType.Should().Be(nameof(PaymentInstallmentType.Balance));

        var balanceComplete = await new PaymentCompletionProcessor(db, new FakeDateTimeProvider { UtcNow = balanceTime.AddMinutes(2) })
            .CompleteAsync(balanceLink.Value.PaymentId, null, PaymentTransactionStatus.Success, "REF-BAL", "{}", 700_000m, "VND", CancellationToken.None);
        balanceComplete.IsSuccess.Should().BeTrue();

        var afterBalance = await db.Bookings.Include(b => b.Tickets).SingleAsync(b => b.Id == bookingId);
        afterBalance.Status.Should().Be(BookingStatus.Confirmed);
        afterBalance.PaymentStatus.Should().Be(PaymentStatus.Paid);
        afterBalance.PaidAmount.Should().Be(1_000_000m);
        afterBalance.RemainingBalanceAmount.Should().Be(0m);
        afterBalance.Tickets.Should().ContainSingle();
        (await db.Itineraries.CountAsync(i => i.SourceBookingId == bookingId)).Should().Be(1);

        // Third payment attempt must be rejected
        var thirdAttempt = await NewPaymentLinkHandler(db, traveler.Id, balanceTime.AddMinutes(5), gateway)
            .Handle(new CreateOrReusePaymentLinkCommand(bookingId), CancellationToken.None);
        thirdAttempt.IsFailure.Should().BeTrue();
        thirdAttempt.ErrorCode.Should().Be(PaymentErrorCodes.PaymentBookingNotEligible);
    }

    [Fact]
    public async Task BalanceLifecycleProcessor_SendsRemindersIdempotently_AndForfeitsOverdueDeposit()
    {
        await using var db = TestDbContext.Create();
        var traveler = await TourBookingTestData.SeedTravelerAsync(db, 1);
        var tour = SeedDepositTour(operatorId: 2, basePrice: 1_000_000m, depositPercent: 30m, balanceDueDays: 5);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        var schedule = TourBookingTestData.SeedSchedule(tour, Now.AddDays(10), totalCapacity: 10, reservedCapacity: 1);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();

        var booking = Booking.Create("BK-20261202-00010", traveler.Id, schedule.Id, null, 1_000_000m, 0m, 1_000_000m,
            [BookingParticipant.Create("Nguyen Van A", ParticipantType.Adult, null, null, null, null, null)],
            Now, Now.AddMinutes(15));
        booking.ConfigureDepositPlan(30m, 300_000m, 700_000m, schedule.StartAtUtc.AddDays(-5));
        booking.MarkDepositPaid(300_000m, Now.AddMinutes(1));
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        // T-2.5d before due: triggers stage 1 reminder once
        var tMinus2Days = booking.BalanceDueAtUtc!.Value.AddDays(-2.5);
        var processor1 = new BalancePaymentLifecycleProcessor(db, new FakeDateTimeProvider { UtcNow = tMinus2Days }, Options);
        var r1 = await processor1.ProcessDueAsync(CancellationToken.None);
        r1.RemindedCount.Should().Be(1);
        r1.ForfeitedCount.Should().Be(0);
        var reminder = await db.Notifications.AsNoTracking().SingleAsync(n => n.UserId == traveler.Id && n.Title == "Nhắc hạn tất toán số dư đặt tour");
        reminder.Body.Should().Contain("700.000 VNĐ").And.Contain("(giờ Việt Nam)");
        // Running again at same time is idempotent
        var r1Repeat = await processor1.ProcessDueAsync(CancellationToken.None);
        r1Repeat.RemindedCount.Should().Be(0);

        // T-12h before due: triggers stage 2 urgent reminder
        var tMinus12h = booking.BalanceDueAtUtc.Value.AddHours(-12);
        var processor2 = new BalancePaymentLifecycleProcessor(db, new FakeDateTimeProvider { UtcNow = tMinus12h }, Options);
        var r2 = await processor2.ProcessDueAsync(CancellationToken.None);
        r2.RemindedCount.Should().Be(1);

        // Add a pending balance link right before due, then pass due date
        var pendingBalanceTx = PaymentTransaction.Create(
            booking.Id, PaymentGateway.PayOS, 700_000m, 999_001, tMinus12h,
            booking.BalanceDueAtUtc, "https://pay.test/bal", "pl-bal", "qr", "VND", PaymentInstallmentType.Balance);
        db.PaymentTransactions.Add(pendingBalanceTx);
        await db.SaveChangesAsync();

        var afterDue = booking.BalanceDueAtUtc.Value.AddMinutes(5);
        var processor3 = new BalancePaymentLifecycleProcessor(db, new FakeDateTimeProvider { UtcNow = afterDue }, Options);
        var r3 = await processor3.ProcessDueAsync(CancellationToken.None);
        r3.ForfeitedCount.Should().Be(1);

        var updatedBooking = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id);
        updatedBooking.Status.Should().Be(BookingStatus.Cancelled);
        updatedBooking.PaymentStatus.Should().Be(PaymentStatus.DepositForfeited);
        updatedBooking.CancelReason.Should().Be(Booking.BalanceOverdueCancelReason);
        (await db.TourSchedules.AsNoTracking().SingleAsync(s => s.Id == schedule.Id)).ReservedCapacity.Should().Be(0);
        (await db.PaymentTransactions.AsNoTracking().SingleAsync(t => t.Id == pendingBalanceTx.Id)).Status.Should().Be(PaymentTransactionStatus.Expired);
        (await db.Refunds.CountAsync(r => r.BookingId == booking.Id)).Should().Be(0);
        (await db.DirectRefundCases.CountAsync(c => c.BookingId == booking.Id)).Should().Be(0);
        (await db.AuditLogs.AnyAsync(a => a.ActionType == AuditActionTypes.BookingBalanceOverdueCancelled && a.AffectedEntityId == booking.Id)).Should().BeTrue();

        // Late balance webhook arriving after overdue cancellation must NOT reinstate booking
        var lateResult = await new PaymentCompletionProcessor(db, new FakeDateTimeProvider { UtcNow = afterDue.AddMinutes(10) })
            .CompleteAsync(pendingBalanceTx.Id, null, PaymentTransactionStatus.Success, "REF-LATE", "{}", 700_000m, "VND", CancellationToken.None);
        lateResult.IsSuccess.Should().BeTrue();
        (await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).Status.Should().Be(BookingStatus.Cancelled);
    }

    [Fact]
    public async Task VoluntaryCancellation_WhileDepositPaid_ComputesRefundOnDepositAmount()
    {
        await using var db = TestDbContext.Create();
        var traveler = await TourBookingTestData.SeedTravelerAsync(db, 1);
        var tour = SeedDepositTour(operatorId: 2, basePrice: 10_000_000m, depositPercent: 30m, balanceDueDays: 5);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        // 12 days before departure -> BR-135 50% tier
        var schedule = TourBookingTestData.SeedSchedule(tour, Now.AddDays(12), totalCapacity: 10, reservedCapacity: 1);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();

        var booking = Booking.Create("BK-20261202-00020", traveler.Id, schedule.Id, null, 10_000_000m, 0m, 10_000_000m,
            [BookingParticipant.Create("Nguyen Van A", ParticipantType.Adult, null, null, null, null, null)],
            Now, Now.AddMinutes(15));
        booking.ConfigureDepositPlan(30m, 3_000_000m, 7_000_000m, schedule.StartAtUtc.AddDays(-5));
        booking.MarkDepositPaid(3_000_000m, Now.AddMinutes(1));
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        var depositTx = PaymentTransaction.Create(
            booking.Id, PaymentGateway.PayOS, 3_000_000m, 888_001, Now.AddMinutes(1),
            installmentType: PaymentInstallmentType.Deposit);
        depositTx.MarkSuccess("GW-DEP", "{}", Now.AddMinutes(1), 10m);
        db.PaymentTransactions.Add(depositTx);
        await db.SaveChangesAsync();

        var cancelHandler = new CancelBookingCommandHandler(
            db,
            new FakeCurrentUserService { UserId = traveler.Id, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Now.AddMinutes(5) },
            new FakeBookingCancellationPersistenceErrorClassifier());

        var result = await cancelHandler.Handle(
            new CancelBookingCommand(booking.Id, Guid.NewGuid(), "ChangeOfPlans", "Busy", Confirmed: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        // 50% of 3,000,000 VND deposit = 1,500,000 VND (NOT 50% of 10,000,000 VND!)
        result.Value.RefundAmount.Should().Be(1_500_000m);
        (await db.Refunds.SingleAsync(r => r.BookingId == booking.Id)).Amount.Should().Be(1_500_000m);
    }

    [Fact]
    public async Task DownstreamFinancials_SupportTwoInstallmentAndForfeitedDepositBookings()
    {
        await using var db = TestDbContext.Create();
        var traveler = await TourBookingTestData.SeedTravelerAsync(db, 1);
        var tour = SeedDepositTour(operatorId: 2, basePrice: 1_000_000m, depositPercent: 30m, balanceDueDays: 5);
        tour.OperatorProfile.CommissionRate = 10m;
        db.Tours.Add(tour);
        await db.SaveChangesAsync();

        var periodStart = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(7)).ToUniversalTime();
        var schedule = TourBookingTestData.SeedSchedule(tour, periodStart.AddDays(10), totalCapacity: 10, reservedCapacity: 2);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();

        // Booking 1: OperatorDirect, paid in 2 installments (300k Deposit + 700k Balance = 1,000,000 VND)
        var b1 = Booking.Create("BK-20261101-00001", traveler.Id, schedule.Id, null, 1_000_000m, 0m, 1_000_000m,
            [BookingParticipant.Create("A", ParticipantType.Adult, null, null, null, null, null)],
            periodStart, periodStart.AddMinutes(15));
        b1.StampPaymentFlow(PaymentFlow.OperatorDirect);
        b1.ConfigureDepositPlan(30m, 300_000m, 700_000m, schedule.StartAtUtc.AddDays(-5));
        b1.MarkDepositPaid(300_000m, periodStart.AddMinutes(2));
        b1.MarkBalancePaid(700_000m, periodStart.AddDays(2));
        db.Bookings.Add(b1);

        // Booking 2: OperatorDirect, paid 300k Deposit then forfeited overdue
        var b2 = Booking.Create("BK-20261101-00002", traveler.Id, schedule.Id, null, 1_000_000m, 0m, 1_000_000m,
            [BookingParticipant.Create("B", ParticipantType.Adult, null, null, null, null, null)],
            periodStart, periodStart.AddMinutes(15));
        b2.StampPaymentFlow(PaymentFlow.OperatorDirect);
        b2.ConfigureDepositPlan(30m, 300_000m, 700_000m, schedule.StartAtUtc.AddDays(-5));
        b2.MarkDepositPaid(300_000m, periodStart.AddMinutes(3));
        b2.ForfeitDepositOnOverdue(schedule.StartAtUtc.AddDays(-4));
        db.Bookings.Add(b2);
        await db.SaveChangesAsync();

        var p1Dep = PaymentTransaction.Create(b1.Id, PaymentGateway.PayOS, 300_000m, 700_001, periodStart.AddMinutes(2), installmentType: PaymentInstallmentType.Deposit);
        p1Dep.MarkSuccess("REF-1D", "{}", periodStart.AddMinutes(2), 10m);
        var p1Bal = PaymentTransaction.Create(b1.Id, PaymentGateway.PayOS, 700_000m, 700_002, periodStart.AddDays(2), installmentType: PaymentInstallmentType.Balance);
        p1Bal.MarkSuccess("REF-1B", "{}", periodStart.AddDays(2), 10m);
        var p2Dep = PaymentTransaction.Create(b2.Id, PaymentGateway.PayOS, 300_000m, 700_003, periodStart.AddMinutes(3), installmentType: PaymentInstallmentType.Deposit);
        p2Dep.MarkSuccess("REF-2D", "{}", periodStart.AddMinutes(3), 10m);
        db.PaymentTransactions.AddRange(p1Dep, p1Bal, p2Dep);
        await db.SaveChangesAsync();

        // 1. OperatorRevenueAggregator sums BOTH installments of b1 (1,000,000) + forfeited deposit of b2 (300,000) = 1,300,000
        var revenue = await new OperatorRevenueAggregator(db).AggregateAsync(
            operatorId: 2, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), "monthly", null, CancellationToken.None);
        revenue.Summary.PaymentsReceived.Should().Be(1_300_000m);

        // 2. DirectCommissionStatementIssuer bills 10% on (1,000,000 + 300,000) = 130,000 VND
        var decClock = new FakeDateTimeProvider { UtcNow = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero) };
        var statementResult = await DirectCommissionStatementIssuer.IssueAsync(db, decClock, actorUserId: 99, tourOperatorUserId: 2, "2026-11", CancellationToken.None);
        statementResult.IsSuccess.Should().BeTrue();
        statementResult.Value.CommissionAmountVnd.Should().Be(130_000L);

        // 3. OperatorDirect bookings are excluded from the platform payout flow.
        var reader = new DailyPayoutEligibilityReader(db);
        var eligible = await reader.LoadEligibleBookingsAsync(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), CancellationToken.None);
        eligible.Should().NotContain(e => e.BookingId == b1.Id || e.BookingId == b2.Id,
            "operator-direct payments are settled outside the platform payout flow");
    }

    [Fact]
    public async Task LegacyDepositBookings_RemainEligibleForPlatformPayouts()
    {
        await using var db = TestDbContext.Create();
        var traveler = await TourBookingTestData.SeedTravelerAsync(db, 1);
        var tour = SeedDepositTour(operatorId: 2, basePrice: 1_000_000m, depositPercent: 30m, balanceDueDays: 5);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();

        var periodStart = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(7)).ToUniversalTime();
        var schedule = TourBookingTestData.SeedSchedule(tour, periodStart.AddDays(10), totalCapacity: 10, reservedCapacity: 2);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();

        // Legacy booking 1: two successful installments total 1,000,000 VND.
        var b1 = Booking.Create("BK-20261101-00011", traveler.Id, schedule.Id, null, 1_000_000m, 0m, 1_000_000m,
            [BookingParticipant.Create("A", ParticipantType.Adult, null, null, null, null, null)],
            periodStart, periodStart.AddMinutes(15));
        b1.StampPaymentFlow(PaymentFlow.PlatformCollectedLegacy);
        b1.ConfigureDepositPlan(30m, 300_000m, 700_000m, schedule.StartAtUtc.AddDays(-5));
        b1.MarkDepositPaid(300_000m, periodStart.AddMinutes(2));
        b1.MarkBalancePaid(700_000m, periodStart.AddDays(2));
        db.Bookings.Add(b1);

        // Legacy booking 2: the 300,000 VND deposit is forfeited after the balance deadline.
        var b2 = Booking.Create("BK-20261101-00012", traveler.Id, schedule.Id, null, 1_000_000m, 0m, 1_000_000m,
            [BookingParticipant.Create("B", ParticipantType.Adult, null, null, null, null, null)],
            periodStart, periodStart.AddMinutes(15));
        b2.StampPaymentFlow(PaymentFlow.PlatformCollectedLegacy);
        b2.ConfigureDepositPlan(30m, 300_000m, 700_000m, schedule.StartAtUtc.AddDays(-5));
        b2.MarkDepositPaid(300_000m, periodStart.AddMinutes(3));
        b2.ForfeitDepositOnOverdue(schedule.StartAtUtc.AddDays(-4));
        db.Bookings.Add(b2);
        await db.SaveChangesAsync();

        var p1Deposit = PaymentTransaction.Create(b1.Id, PaymentGateway.PayOS, 300_000m, 700_011, periodStart.AddMinutes(2), installmentType: PaymentInstallmentType.Deposit);
        p1Deposit.MarkSuccess("REF-11D", "{}", periodStart.AddMinutes(2), 10m);
        var p1Balance = PaymentTransaction.Create(b1.Id, PaymentGateway.PayOS, 700_000m, 700_012, periodStart.AddDays(2), installmentType: PaymentInstallmentType.Balance);
        p1Balance.MarkSuccess("REF-11B", "{}", periodStart.AddDays(2), 10m);
        var p2Deposit = PaymentTransaction.Create(b2.Id, PaymentGateway.PayOS, 300_000m, 700_013, periodStart.AddMinutes(3), installmentType: PaymentInstallmentType.Deposit);
        p2Deposit.MarkSuccess("REF-12D", "{}", periodStart.AddMinutes(3), 10m);
        db.PaymentTransactions.AddRange(p1Deposit, p1Balance, p2Deposit);
        await db.SaveChangesAsync();

        var eligible = await new DailyPayoutEligibilityReader(db).LoadEligibleBookingsAsync(
            new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), CancellationToken.None);

        eligible.Where(e => e.BookingId == b1.Id && e.Kind == PayoutSettlementKind.Advance)
            .Should().ContainSingle().Which.PaidAmount.Should().Be(1_000_000m);
        eligible.Where(e => e.BookingId == b2.Id && e.Kind == PayoutSettlementKind.Cancellation)
            .Should().ContainSingle().Which.PaidAmount.Should().Be(300_000m);
    }

    private static Tour SeedDepositTour(long operatorId, decimal basePrice, decimal depositPercent, int balanceDueDays)
    {
        var tour = TourBookingTestData.SeedBookableTour(operatorId, basePrice);
        TourBookingTestData.Set(tour, nameof(Tour.AllowDeposit), true);
        TourBookingTestData.Set(tour, nameof(Tour.DepositPercent), (decimal?)depositPercent);
        TourBookingTestData.Set(tour, nameof(Tour.BalanceDueDaysBeforeDeparture), (int?)balanceDueDays);
        return tour;
    }

    private static CreateTourBookingCommandHandler NewCreateHandler(TestDbContext db, long travelerId, DateTimeOffset utcNow) =>
        new(db,
            new FakeCurrentUserService { UserId = travelerId, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = utcNow },
            new PendingBookingExpiryProcessor(db, new FakeDateTimeProvider { UtcNow = utcNow }, Options),
            Options,
            new FakePiiProtector());

    private static CreateOrReusePaymentLinkCommandHandler NewPaymentLinkHandler(
        TestDbContext db, long travelerId, DateTimeOffset utcNow, IPaymentGateway gateway) =>
        new(db,
            new FakeCurrentUserService { UserId = travelerId, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = utcNow },
            gateway,
            new FakePaymentCredentialProtector(),
            new StubOperatorGatewayFactory(gateway),
            new PaymentOptions
            {
                PayOs = new PayOsOptions
                {
                    ReturnUrl = "https://app.test/return",
                    CancelUrl = "https://app.test/cancel",
                },
            },
            NullLogger<CreateOrReusePaymentLinkCommandHandler>.Instance);

    private sealed class StubPaymentGateway : IPaymentGateway
    {
        public List<PaymentLinkRequest> Calls { get; } = [];
        public PaymentGateway Gateway => PaymentGateway.PayOS;

        public Task<PaymentLinkResult> CreatePaymentLinkAsync(PaymentLinkRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add(request);
            return Task.FromResult(new PaymentLinkResult(
                PaymentLinkId: $"pl-{request.OrderCode}",
                CheckoutUrl: $"https://pay.test/{request.OrderCode}",
                ExpiresAtUtc: request.ExpiresAtUtc,
                QrCode: $"qr-{request.OrderCode}"));
        }
    }

    private sealed class StubOperatorGatewayFactory(IPaymentGateway gateway) : IOperatorPaymentGatewayFactory
    {
        public IPaymentGateway Create(OperatorChannelSnapshot channel) => gateway;
    }

    private sealed class FakePaymentCredentialProtector : IPaymentCredentialProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string ciphertext) => ciphertext;
    }

    private sealed class FakeBookingCancellationPersistenceErrorClassifier : IBookingCancellationPersistenceErrorClassifier
    {
        public bool IsIdempotencyKeyConflict(DbUpdateException exception) => false;
    }
}