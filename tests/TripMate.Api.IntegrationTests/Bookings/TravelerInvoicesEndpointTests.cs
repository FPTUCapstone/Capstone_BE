using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Invoices.Common;
using TripMate.Application.Features.Traveler.Payments.Create;
using TripMate.Application.Features.Traveler.Payments.Mock;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Bookings;

[Collection(nameof(TripMateApiFactory))]
public sealed class TravelerInvoicesEndpointTests
{
    [Fact]
    public async Task FullPaymentDemoFlow_Unpaid409_PayMock_AutoEmail_GetInvoice_DownloadPdf_ResendAndCooldown429()
    {
        var emailSpy = new RecordingInvoiceEmailSender();
        await using var factory = new TripMateApiFactory(
            configurationOverrides: new Dictionary<string, string?>
            {
                ["Payment:Provider"] = "Mock",
            },
            configureTestServices: services =>
            {
                services.RemoveAll<IBookingInvoiceEmailSender>();
                services.AddSingleton<IBookingInvoiceEmailSender>(emailSpy);
            });

        var seed = await SeedPendingBookingAsync(factory);

        using var anonymousClient = factory.CreateClient();
        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorUserId, UserRole.TourOperator);
        using var otherTravelerClient = factory.CreateAuthenticatedClient(seed.TravelerUserId + 99, UserRole.Traveler);
        using var travelerClient = factory.CreateAuthenticatedClient(seed.TravelerUserId, UserRole.Traveler);

        // 1. Auth & ownership checks
        (await anonymousClient.GetAsync($"/api/v1/traveler/bookings/{seed.BookingId}/invoice"))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await operatorClient.GetAsync($"/api/v1/traveler/bookings/{seed.BookingId}/invoice"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await otherTravelerClient.GetAsync($"/api/v1/traveler/bookings/{seed.BookingId}/invoice"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 2. Before payment -> 409 invoice.not_available
        var unpaidResp = await travelerClient.GetAsync($"/api/v1/traveler/bookings/{seed.BookingId}/invoice");
        unpaidResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var unpaidJson = await unpaidResp.Content.ReadFromJsonAsync<JsonElement>();
        unpaidJson.GetProperty("errorCode").GetString().Should().Be(InvoiceErrorCodes.NotAvailable);

        // 3. Create payment link & complete mock payment -> triggers automatic background invoice email!
        var createPayResp = await travelerClient.PostAsync(
            $"/api/v1/traveler/bookings/{seed.BookingId}/payments",
            content: null);
        createPayResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var paymentLink = await createPayResp.Content.ReadFromJsonAsync<CreatePaymentLinkResponse>();
        paymentLink.Should().NotBeNull();

        var completeResp = await travelerClient.PostAsJsonAsync(
            $"/api/v1/traveler/payments/{paymentLink!.PaymentId}/mock-outcome",
            new { outcome = "Success" });
        completeResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var outcome = await completeResp.Content.ReadFromJsonAsync<MockPaymentOutcomeResponse>();
        outcome!.BookingStatus.Should().Be(nameof(BookingStatus.Confirmed));

        // Wait for the background worker to dispatch the automatic invoice email + PDF
        var autoEmailDelivered = await emailSpy.WaitForCountAsync(1, TimeSpan.FromSeconds(15));
        autoEmailDelivered.Should().BeTrue("automatic invoice email should be dispatched right after payment succeeds");
        var autoEmail = emailSpy.Deliveries.First();
        autoEmail.Email.Should().Be("minh.le@test.local");
        autoEmail.InvoiceNumber.Should().Be($"INV-{seed.BookingCode}");
        Encoding.ASCII.GetString(autoEmail.PdfBytes, 0, 5).Should().Be("%PDF-");

        // 4. GET /invoice -> 200 OK canonical JSON
        var invoiceResp = await travelerClient.GetAsync($"/api/v1/traveler/bookings/{seed.BookingId}/invoice");
        invoiceResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var invoice = await invoiceResp.Content.ReadFromJsonAsync<BookingInvoiceResponse>();
        invoice.Should().NotBeNull();
        invoice!.InvoiceNumber.Should().Be($"INV-{seed.BookingCode}");
        invoice.InvoiceStatus.Should().Be(InvoiceStatusValues.Paid);
        invoice.TotalAmount.Should().Be(2_500_000m);
        invoice.PaidAmount.Should().Be(2_500_000m);
        invoice.RemainingAmount.Should().Be(0m);
        invoice.Seller.CompanyName.Should().Be("Công ty Lữ hành Sông Hàn");
        invoice.Buyer.FullName.Should().Be("Lê Hoàng Minh");
        invoice.Tour.Title.Should().Be("Tour Huế - Lăng Cô 2N1Đ");
        invoice.Transactions.Should().ContainSingle(t => t.PaymentStage == InvoicePaymentStageValues.Full);

        // 5. GET /invoice/pdf -> 200 OK PDF stream + headers
        var pdfResp = await travelerClient.GetAsync($"/api/v1/traveler/bookings/{seed.BookingId}/invoice/pdf");
        pdfResp.StatusCode.Should().Be(HttpStatusCode.OK);
        pdfResp.Content.Headers.ContentType?.MediaType.Should().Be("application/pdf");
        pdfResp.Content.Headers.ContentDisposition?.FileName.Should().Contain($"INV-{seed.BookingCode}");
        var pdfBytes = await pdfResp.Content.ReadAsByteArrayAsync();
        pdfBytes.Length.Should().BeGreaterThan(1000);
        Encoding.ASCII.GetString(pdfBytes, 0, 5).Should().Be("%PDF-");

        // 6. POST /invoice/email -> 200 OK, then immediate replay -> 429 with Retry-After header
        var resend1 = await travelerClient.PostAsync(
            $"/api/v1/traveler/bookings/{seed.BookingId}/invoice/email",
            content: null);
        resend1.StatusCode.Should().Be(HttpStatusCode.OK);
        var resendBody = await resend1.Content.ReadFromJsonAsync<ResendBookingInvoiceEmailResponse>();
        resendBody!.RecipientEmail.Should().Be("minh.le@test.local");
        emailSpy.Deliveries.Count.Should().Be(2);

        var resend2 = await travelerClient.PostAsync(
            $"/api/v1/traveler/bookings/{seed.BookingId}/invoice/email",
            content: null);
        resend2.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        resend2.Headers.RetryAfter.Should().NotBeNull();
        var cooldownJson = await resend2.Content.ReadFromJsonAsync<JsonElement>();
        cooldownJson.GetProperty("errorCode").GetString().Should().Be(InvoiceErrorCodes.EmailCooldown);
    }

    private static async Task<(long BookingId, string BookingCode, long TravelerUserId, long OperatorUserId)>
        SeedPendingBookingAsync(TripMateApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        var now = DateTimeOffset.UtcNow;

        var traveler = new User
        {
            Email = "minh.le@test.local",
            FullName = "Lê Hoàng Minh",
            PhoneNumber = "0912345678",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            CreatedAtUtc = now.AddDays(-10),
            UpdatedAtUtc = now.AddDays(-1),
        };
        var operatorUser = new User
        {
            Email = "ops@songhan.vn",
            FullName = "Đại diện Sông Hàn",
            Role = UserRole.TourOperator,
            Status = AccountStatus.Active,
            CreatedAtUtc = now.AddDays(-60),
            UpdatedAtUtc = now.AddDays(-1),
        };
        db.Users.AddRange(traveler, operatorUser);
        await db.SaveChangesAsync(CancellationToken.None);

        var opProfile = new OperatorProfile
        {
            UserId = operatorUser.Id,
            CompanyName = "Công ty Lữ hành Sông Hàn",
            TaxCode = "0409876543",
            BusinessLicenseNo = "48-999/2025/TCDL-GP",
            ContactAddress = "45 Trần Phú, Đà Nẵng",
            ContactPhone = "02363999888",
            CommissionRate = 10m,
            ApprovalStatus = OperatorApprovalStatus.Approved,
            CreatedAtUtc = now.AddDays(-50),
            UpdatedAtUtc = now.AddDays(-1),
        };
        db.OperatorProfiles.Add(opProfile);

        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        typeof(Tour).GetProperty(nameof(Tour.OperatorUserId))!.SetValue(tour, operatorUser.Id);
        typeof(Tour).GetProperty(nameof(Tour.OperatorProfile))!.SetValue(tour, opProfile);
        typeof(Tour).GetProperty(nameof(Tour.Title))!.SetValue(tour, "Tour Huế - Lăng Cô 2N1Đ");
        typeof(Tour).GetProperty(nameof(Tour.DestinationSummary))!.SetValue(tour, "Huế, Lăng Cô");
        typeof(Tour).GetProperty(nameof(Tour.BasePrice))!.SetValue(tour, 2_500_000m);
        typeof(Tour).GetProperty(nameof(Tour.DurationDays))!.SetValue(tour, 2);
        typeof(Tour).GetProperty(nameof(Tour.Status))!.SetValue(tour, TourStatus.Published);
        typeof(Tour).GetProperty(nameof(Tour.CreatedAtUtc))!.SetValue(tour, now.AddDays(-20));
        typeof(Tour).GetProperty(nameof(Tour.UpdatedAtUtc))!.SetValue(tour, now.AddDays(-1));

        var schedule = TourSchedule.Create(
            now.AddDays(10),
            now.AddDays(12),
            "Ga Đà Nẵng",
            20,
            now.AddDays(-10),
            adultPrice: 2_500_000m);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Tour))!.SetValue(schedule, tour);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync(CancellationToken.None);

        var bookingCode = "BK-20261207-77777";
        var participant = BookingParticipant.Create(
            "Lê Hoàng Minh",
            ParticipantType.Adult,
            "0912345678",
            "minh.le@test.local",
            null,
            null,
            "VNM");

        var booking = Booking.Create(
            bookingCode: bookingCode,
            travelerUserId: traveler.Id,
            tourScheduleId: schedule.Id,
            voucherId: null,
            unitPrice: 2_500_000m,
            discountAmount: 0m,
            totalAmount: 2_500_000m,
            participants: [participant],
            bookedAtUtc: now.AddMinutes(-5),
            paymentExpiresAtUtc: now.AddMinutes(30));

        db.Bookings.Add(booking);
        await db.SaveChangesAsync(CancellationToken.None);

        return (booking.Id, bookingCode, traveler.Id, operatorUser.Id);
    }

    private sealed class RecordingInvoiceEmailSender : IBookingInvoiceEmailSender
    {
        public ConcurrentQueue<(string Email, string InvoiceNumber, byte[] PdfBytes)> Deliveries { get; } = new();

        public Task<EmailDeliveryResult> SendInvoiceAsync(
            string destinationEmail,
            BookingInvoiceResponse invoice,
            byte[] pdfBytes,
            CancellationToken cancellationToken)
        {
            Deliveries.Enqueue((destinationEmail, invoice.InvoiceNumber, pdfBytes));
            return Task.FromResult(EmailDeliveryResult.Delivered);
        }

        public async Task<bool> WaitForCountAsync(int expectedCount, TimeSpan timeout)
        {
            var deadline = DateTimeOffset.UtcNow + timeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (Deliveries.Count >= expectedCount)
                    return true;
                await Task.Delay(50);
            }
            return Deliveries.Count >= expectedCount;
        }
    }
}
