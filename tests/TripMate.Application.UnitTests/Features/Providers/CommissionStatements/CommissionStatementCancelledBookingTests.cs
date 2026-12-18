using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Providers.CommissionStatements;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Providers.CommissionStatements;

/// <summary>TM-231 plan D5 (spec §12.4 D6): cancelled and refunded bookings never reach a commission statement.</summary>
public sealed class CommissionStatementCancelledBookingTests
{
    [Fact]
    public async Task Cancelled_paid_bookings_are_left_out_and_only_the_completed_one_is_billed()
    {
        var context = TestDbContext.Create();
        var user = new User
        {
            Id = 100,
            FullName = "Provider",
            Email = "p@test.com",
            PhoneNumber = "0900000001",
            PasswordHash = "hash",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
        };
        context.Users.Add(user);
        var provider = ServiceProvider.Create("Hoi An Stay", CommercialService.CategoryHotel, "Active", "p@test.com", "0900000001");
        provider.AssignAccount(user);
        typeof(ServiceProvider).GetProperty(nameof(ServiceProvider.Id))!.SetValue(provider, 10L);
        context.ServiceProviders.Add(provider);
        var service = CommercialService.Create(provider, CommercialService.CategoryHotel, "Deluxe", 1_000_000m,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null,
            DateTimeOffset.UtcNow);
        typeof(CommercialService).GetProperty(nameof(CommercialService.Id))!.SetValue(service, 50L);
        context.CommercialServices.Add(service);
        await context.SaveChangesAsync();

        var submitted = DateTimeOffset.Parse("2026-10-01T03:00:00Z");
        var accepted = submitted.AddHours(1);
        ServiceBooking Paid(DateTimeOffset start, long traveler)
        {
            var booking = ServiceBooking.CreatePendingRequest(traveler, service.Id, start, start.AddDays(1), 1, 1_000_000m,
                submitted, paymentPolicy: CommercialService.PaymentPolicyFull);
            booking.TryAccept(100, accepted).Should().BeTrue();
            booking.ApplyVerifiedPayment(1_000_000m, accepted.AddHours(1), false, accepted.AddHours(1));
            return booking;
        }

        var completed = Paid(DateTimeOffset.Parse("2026-10-10T07:00:00Z"), 501);
        completed.TryRecordOutcome(ServiceBooking.Completed, null, 100, DateTimeOffset.Parse("2026-10-11T17:00:00Z"))
            .Should().BeTrue();
        var byTraveler = Paid(DateTimeOffset.Parse("2026-10-12T07:00:00Z"), 502);
        byTraveler.TryCancelByTraveler(DateTimeOffset.Parse("2026-10-05T03:00:00Z")).Should().BeTrue();
        var byProvider = Paid(DateTimeOffset.Parse("2026-10-14T07:00:00Z"), 503);
        byProvider.TryCancelByProvider("Hết phòng", DateTimeOffset.Parse("2026-10-13T03:00:00Z")).Should().BeTrue();
        byProvider.TryConfirmRefund("FT-1", DateTimeOffset.Parse("2026-10-13T05:00:00Z")).Should().BeTrue();
        context.ServiceBookings.AddRange(completed, byTraveler, byProvider);
        await context.SaveChangesAsync();

        var summary = await new CommissionStatementService(context).GenerateStatementsAsync("2026-10");

        summary.GeneratedCount.Should().Be(1);
        var statement = await context.ServiceCommissionStatements.SingleAsync();
        statement.TotalRequests.Should().Be(1);
        statement.CommissionAmount.Should().Be(100_000m);
        completed.CommissionStatementId.Should().Be(statement.Id);
        byTraveler.CommissionStatementId.Should().BeNull();
        byProvider.CommissionStatementId.Should().BeNull();
    }
}