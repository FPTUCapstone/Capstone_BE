using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Invoices.Common;
using TripMate.Application.Features.Traveler.Invoices.Email;
using TripMate.Application.Features.Traveler.Invoices.Get;
using TripMate.Application.Features.Traveler.Invoices.Pdf;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Traveler.Invoices;

public sealed class BookingInvoiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 7, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetBookingInvoice_PaidBookingWithVoucherAndParticipants_ReturnsCompleteInvoice()
    {
        await using var db = CreateDbContext();
        var (travelerId, booking) = await SeedPaidBookingAsync(db, includeVoucher: true);

        var handler = new GetBookingInvoiceQueryHandler(
            new BookingInvoiceAssembler(db),
            new TestCurrentUserService(travelerId));

        var result = await handler.Handle(new GetBookingInvoiceQuery(booking.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var invoice = result.Value;
        invoice.InvoiceNumber.Should().Be($"INV-{booking.BookingCode}");
        invoice.BookingCode.Should().Be("BK-20261207-00001");
        invoice.InvoiceStatus.Should().Be(InvoiceStatusValues.Paid);
        invoice.SubtotalAmount.Should().Be(3_500_000m);
        invoice.DiscountAmount.Should().Be(500_000m);
        invoice.TotalAmount.Should().Be(3_000_000m);
        invoice.PaidAmount.Should().Be(3_000_000m);
        invoice.RemainingAmount.Should().Be(0m);
        invoice.VoucherCode.Should().Be("WINTER500");
        invoice.Seller.CompanyName.Should().Be("Công ty Du lịch Biển Xanh");
        invoice.Seller.TaxCode.Should().Be("0401234567");
        invoice.Buyer.FullName.Should().Be("Nguyễn Văn An");
        invoice.Buyer.Email.Should().Be("an.nguyen@test.local");
        invoice.Tour.Title.Should().Be("Tour Đà Nẵng - Hội An 3N2Đ");
        invoice.Tour.ParticipantCount.Should().Be(2);
        invoice.LineItems.Should().HaveCount(2);
        invoice.LineItems.Sum(x => x.LineTotal).Should().Be(3_500_000m);
        invoice.Transactions.Should().ContainSingle(t =>
            t.ReceiptNumber == "RCP-900001"
            && t.PaymentStage == InvoicePaymentStageValues.Full
            && t.Amount == 3_000_000m);
    }

    [Fact]
    public async Task GetBookingInvoice_UnpaidBooking_ReturnsNotAvailableConflict()
    {
        await using var db = CreateDbContext();
        var (travelerId, booking) = await SeedPaidBookingAsync(db, paid: false);

        var handler = new GetBookingInvoiceQueryHandler(
            new BookingInvoiceAssembler(db),
            new TestCurrentUserService(travelerId));

        var result = await handler.Handle(new GetBookingInvoiceQuery(booking.Id), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(InvoiceErrorCodes.NotAvailable);
    }

    [Fact]
    public async Task GetBookingInvoice_OtherTravelersBooking_ReturnsNotFound()
    {
        await using var db = CreateDbContext();
        var (_, booking) = await SeedPaidBookingAsync(db);

        var handler = new GetBookingInvoiceQueryHandler(
            new BookingInvoiceAssembler(db),
            new TestCurrentUserService(9999));

        var result = await handler.Handle(new GetBookingInvoiceQuery(booking.Id), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(InvoiceErrorCodes.NotFound);
    }

    [Fact]
    public async Task GetBookingInvoice_PartialDepositPayment_ReportsDepositPaidAndRemainingBalance()
    {
        await using var db = CreateDbContext();
        var (travelerId, booking) = await SeedPaidBookingAsync(db, paid: false);

        var depositTx = PaymentTransaction.Create(
            booking.Id,
            PaymentGateway.PayOS,
            amount: 1_000_000m,
            orderCode: 900010,
            createdAtUtc: Now.AddMinutes(-10));
        depositTx.MarkSuccess("PAYOS-DEP-1", "{}", Now.AddMinutes(-9), 10m);
        db.PaymentTransactions.Add(depositTx);
        await db.SaveChangesAsync();

        var handler = new GetBookingInvoiceQueryHandler(
            new BookingInvoiceAssembler(db),
            new TestCurrentUserService(travelerId));

        var result = await handler.Handle(new GetBookingInvoiceQuery(booking.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.InvoiceStatus.Should().Be(InvoiceStatusValues.DepositPaid);
        result.Value.PaidAmount.Should().Be(1_000_000m);
        result.Value.RemainingAmount.Should().Be(2_500_000m);
        result.Value.Transactions.Should().ContainSingle(t =>
            t.PaymentStage == InvoicePaymentStageValues.Deposit);
    }

    [Fact]
    public async Task GetBookingInvoicePdf_ReturnsPdfFileWithSafeFilename()
    {
        await using var db = CreateDbContext();
        var (travelerId, booking) = await SeedPaidBookingAsync(db);

        var renderer = new FakeInvoicePdfRenderer();
        var handler = new GetBookingInvoicePdfQueryHandler(
            new BookingInvoiceAssembler(db),
            renderer,
            new TestCurrentUserService(travelerId));

        var result = await handler.Handle(new GetBookingInvoicePdfQuery(booking.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ContentType.Should().Be("application/pdf");
        result.Value.FileName.Should().Be($"TripMate-Invoice-INV-{booking.BookingCode}.pdf");
        result.Value.Bytes.Should().NotBeEmpty();
    }

    [Fact]
    public async Task ResendBookingInvoiceEmail_SendsAndRespectsCooldown()
    {
        await using var db = CreateDbContext();
        var (travelerId, booking) = await SeedPaidBookingAsync(db);

        var renderer = new FakeInvoicePdfRenderer();
        var sender = new FakeInvoiceEmailSender(EmailDeliveryResult.Delivered);
        var cooldown = new FakeInvoiceCooldown();
        var clock = new FixedClock(Now);

        var handler = new ResendBookingInvoiceEmailCommandHandler(
            new BookingInvoiceAssembler(db),
            renderer,
            sender,
            cooldown,
            new TestCurrentUserService(travelerId),
            clock);

        var first = await handler.Handle(new ResendBookingInvoiceEmailCommand(booking.Id), CancellationToken.None);
        first.IsSuccess.Should().BeTrue();
        first.Value.RecipientEmail.Should().Be("an.nguyen@test.local");
        sender.SentCount.Should().Be(1);

        var second = await handler.Handle(new ResendBookingInvoiceEmailCommand(booking.Id), CancellationToken.None);
        second.IsSuccess.Should().BeFalse();
        second.ErrorCode.Should().Be(InvoiceErrorCodes.EmailCooldown);
        second.ErrorMetadata["retryAfterSeconds"].Should().Be(45);
        sender.SentCount.Should().Be(1);
    }

    [Fact]
    public async Task ResendBookingInvoiceEmail_WhenDeliveryFails_ReleasesCooldownForImmediateRetry()
    {
        await using var db = CreateDbContext();
        var (travelerId, booking) = await SeedPaidBookingAsync(db);

        var renderer = new FakeInvoicePdfRenderer();
        var sender = new FakeInvoiceEmailSender(EmailDeliveryResult.DefiniteFailure);
        var cooldown = new FakeInvoiceCooldown();
        var clock = new FixedClock(Now);

        var handler = new ResendBookingInvoiceEmailCommandHandler(
            new BookingInvoiceAssembler(db),
            renderer,
            sender,
            cooldown,
            new TestCurrentUserService(travelerId),
            clock);

        var first = await handler.Handle(new ResendBookingInvoiceEmailCommand(booking.Id), CancellationToken.None);
        first.IsSuccess.Should().BeFalse();
        first.ErrorCode.Should().Be(InvoiceErrorCodes.EmailDeliveryFailed);

        sender.NextResult = EmailDeliveryResult.Delivered;
        var retry = await handler.Handle(new ResendBookingInvoiceEmailCommand(booking.Id), CancellationToken.None);
        retry.IsSuccess.Should().BeTrue();
        sender.SentCount.Should().Be(2);
    }

    [Fact]
    public async Task PaymentCompletionProcessor_LatePaymentOnCancelledBooking_DoesNotEnqueueInvoiceEmail()
    {
        await using var db = CreateDbContext();
        var (_, booking) = await SeedPaidBookingAsync(db, paid: false);
        booking.Cancel(Now.AddMinutes(-1), "Traveler cancelled before payment completed");
        var tx = PaymentTransaction.Create(
            booking.Id,
            PaymentGateway.Mock,
            amount: booking.TotalAmount,
            orderCode: 900124,
            createdAtUtc: Now.AddMinutes(-2));
        db.PaymentTransactions.Add(tx);
        await db.SaveChangesAsync();

        var queue = new RecordingInvoiceEmailQueue();
        var processor = new PaymentCompletionProcessor(db, new FixedClock(Now), queue);

        var result = await processor.CompleteAsync(
            tx.Id,
            orderCode: null,
            PaymentTransactionStatus.Success,
            gatewayRef: "MOCK-900124",
            rawResponse: "{}",
            verifiedAmount: booking.TotalAmount,
            verifiedCurrency: "VND",
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        queue.Dispatches.Should().BeEmpty();
    }

    [Fact]
    public async Task PaymentCompletionProcessor_OnFirstSuccess_EnqueuesAutomaticInvoiceEmailOnce()
    {
        await using var db = CreateDbContext();
        var (_, booking) = await SeedPaidBookingAsync(db, paid: false);

        var tx = PaymentTransaction.Create(
            booking.Id,
            PaymentGateway.Mock,
            amount: booking.TotalAmount,
            orderCode: 900123,
            createdAtUtc: Now.AddMinutes(-2));
        db.PaymentTransactions.Add(tx);
        await db.SaveChangesAsync();

        var queue = new RecordingInvoiceEmailQueue();
        var processor = new PaymentCompletionProcessor(db, new FixedClock(Now), queue);

        var first = await processor.CompleteAsync(
            tx.Id,
            orderCode: null,
            PaymentTransactionStatus.Success,
            gatewayRef: "MOCK-900123",
            rawResponse: "{}",
            verifiedAmount: booking.TotalAmount,
            verifiedCurrency: "VND",
            CancellationToken.None);

        var replay = await processor.CompleteAsync(
            tx.Id,
            orderCode: null,
            PaymentTransactionStatus.Success,
            gatewayRef: "MOCK-900123",
            rawResponse: "{}",
            verifiedAmount: booking.TotalAmount,
            verifiedCurrency: "VND",
            CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        replay.IsSuccess.Should().BeTrue();
        queue.Dispatches.Should().ContainSingle(d => d.BookingId == booking.Id && d.TransactionId == tx.Id);
    }

    private static TestDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TestDbContext(options);
    }

    private static async Task<(long TravelerId, Booking Booking)> SeedPaidBookingAsync(
        TestDbContext db,
        bool paid = true,
        bool includeVoucher = false)
    {
        const long travelerId = 101;
        const long operatorId = 202;

        db.Users.Add(new User
        {
            Id = travelerId,
            Email = "an.nguyen@test.local",
            FullName = "Nguyễn Văn An",
            PhoneNumber = "0901234567",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
        });

        var operatorProfile = new OperatorProfile
        {
            UserId = operatorId,
            CompanyName = "Công ty Du lịch Biển Xanh",
            TaxCode = "0401234567",
            BusinessLicenseNo = "48-123/2025/TCDL-GP",
            ContactAddress = "123 Bạch Đằng, Đà Nẵng",
            ContactPhone = "02363888999",
            CommissionRate = 10m,
            ApprovalStatus = OperatorApprovalStatus.Approved,
            CreatedAtUtc = Now.AddDays(-30),
            UpdatedAtUtc = Now.AddDays(-1),
        };
        db.OperatorProfiles.Add(operatorProfile);

        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        typeof(Tour).GetProperty(nameof(Tour.Id))!.SetValue(tour, 301L);
        typeof(Tour).GetProperty(nameof(Tour.OperatorUserId))!.SetValue(tour, operatorId);
        typeof(Tour).GetProperty(nameof(Tour.OperatorProfile))!.SetValue(tour, operatorProfile);
        typeof(Tour).GetProperty(nameof(Tour.Title))!.SetValue(tour, "Tour Đà Nẵng - Hội An 3N2Đ");
        typeof(Tour).GetProperty(nameof(Tour.DestinationSummary))!.SetValue(tour, "Đà Nẵng, Hội An");
        typeof(Tour).GetProperty(nameof(Tour.BasePrice))!.SetValue(tour, 2_000_000m);
        typeof(Tour).GetProperty(nameof(Tour.DurationDays))!.SetValue(tour, 3);
        typeof(Tour).GetProperty(nameof(Tour.Status))!.SetValue(tour, TourStatus.Published);

        var schedule = TourSchedule.Create(
            Now.AddDays(10),
            Now.AddDays(13),
            "Cổng chính Sân bay Đà Nẵng",
            20,
            Now.AddDays(-5),
            adultPrice: 2_000_000m,
            childPrice: 1_500_000m);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Id))!.SetValue(schedule, 401L);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.TourId))!.SetValue(schedule, tour.Id);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Tour))!.SetValue(schedule, tour);

        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);

        long? voucherId = null;
        var discount = 0m;
        if (includeVoucher)
        {
            var voucher = Voucher.Create(
                operatorId,
                "WINTER500",
                "Ưu đãi mùa đông",
                VoucherDiscountType.Flat,
                500_000m,
                null,
                1_000_000m,
                100,
                1,
                Now.AddDays(-1),
                Now.AddDays(30),
                [tour],
                Now.AddDays(-2));
            typeof(Voucher).GetProperty(nameof(Voucher.Id))!.SetValue(voucher, 501L);
            db.Vouchers.Add(voucher);
            voucherId = voucher.Id;
            discount = 500_000m;
        }

        var adult = BookingParticipant.Create("Nguyễn Văn An", ParticipantType.Adult, "0901234567", "an.nguyen@test.local", null, null, "VNM");
        var child = BookingParticipant.Create("Nguyễn Bé Na", ParticipantType.Child, null, null, null, null, "VNM");

        var totalAmount = 3_500_000m - discount;
        var booking = Booking.Create(
            bookingCode: "BK-20261207-00001",
            travelerUserId: travelerId,
            tourScheduleId: schedule.Id,
            voucherId: voucherId,
            unitPrice: 2_000_000m,
            discountAmount: discount,
            totalAmount: totalAmount,
            participants: [adult, child],
            bookedAtUtc: Now.AddMinutes(-20),
            paymentExpiresAtUtc: Now.AddMinutes(30));

        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        if (paid)
        {
            booking.MarkPaid(Now.AddMinutes(-5));
            var tx = PaymentTransaction.Create(
                booking.Id,
                PaymentGateway.PayOS,
                amount: totalAmount,
                orderCode: 900001,
                createdAtUtc: Now.AddMinutes(-10));
            tx.MarkSuccess("PAYOS-REF-900001", "{}", Now.AddMinutes(-5), 10m);
            db.PaymentTransactions.Add(tx);
            await db.SaveChangesAsync();
        }

        return (travelerId, booking);
    }

    private sealed class FakeInvoicePdfRenderer : IBookingInvoicePdfRenderer
    {
        public byte[] Render(BookingInvoiceResponse invoice) => "%PDF-1.7\n%TripMate"u8.ToArray();
    }

    private sealed class FakeInvoiceEmailSender(EmailDeliveryResult result) : IBookingInvoiceEmailSender
    {
        public EmailDeliveryResult NextResult { get; set; } = result;
        public int SentCount { get; private set; }

        public Task<EmailDeliveryResult> SendInvoiceAsync(
            string destinationEmail,
            BookingInvoiceResponse invoice,
            byte[] pdfBytes,
            CancellationToken cancellationToken)
        {
            SentCount++;
            return Task.FromResult(NextResult);
        }
    }

    private sealed class FakeInvoiceCooldown : IBookingInvoiceEmailCooldown
    {
        private bool _used;

        public bool TryAcquire(long bookingId, DateTimeOffset nowUtc, out int retryAfterSeconds)
        {
            if (!_used)
            {
                _used = true;
                retryAfterSeconds = 0;
                return true;
            }

            retryAfterSeconds = 45;
            return false;
        }

        public void Release(long bookingId, DateTimeOffset acquiredAtUtc)
        {
            _used = false;
        }
    }

    private sealed class RecordingInvoiceEmailQueue : IBookingInvoiceEmailQueue
    {
        public List<BookingInvoiceEmailDispatch> Dispatches { get; } = [];

        public bool TryEnqueue(BookingInvoiceEmailDispatch dispatch)
        {
            Dispatches.Add(dispatch);
            return true;
        }
    }

    private sealed class TestCurrentUserService(long userId, string role = nameof(UserRole.Traveler)) : ICurrentUserService
    {
        public long? UserId => userId;
        public string? Email => "an.nguyen@test.local";
        public string? Role => role;
        public bool IsAuthenticated => true;
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => utcNow;
    }
}
