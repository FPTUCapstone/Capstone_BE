using FluentAssertions;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Trips;

public sealed class TripEntityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Owner = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Fact]
    public void Reserve_IsAlreadyClaimedByItsOwner()
    {
        var trip = Reserve();

        trip.Status.Should().Be(TripStatus.Processing);
        trip.GenerationOwnerId.Should().Be(Owner);
        trip.GenerationLeaseExpiresAtUtc.Should().Be(Now.AddMinutes(1));
        trip.GenerationAttempt.Should().Be(1);
        trip.MandatoryPoiIdsJson.Should().Be("[7,9]");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Reserve_DayCountOutside2To4_Throws(int dayCount)
    {
        var reserve = () => Reserve(dayCount);

        reserve.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Claim_WhileLeaseIsActive_Throws()
    {
        var trip = Reserve();

        var claim = () => trip.Claim(Guid.NewGuid(), Now.AddMinutes(2), Now.AddSeconds(30));

        claim.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Claim_AfterAbandon_IncrementsAttempt()
    {
        var trip = Reserve();
        var other = Guid.NewGuid();
        trip.Abandon(Owner, Now.AddSeconds(10));

        trip.Claim(other, Now.AddMinutes(2), Now.AddSeconds(10));

        trip.GenerationOwnerId.Should().Be(other);
        trip.GenerationAttempt.Should().Be(2);
    }

    [Fact]
    public void Abandon_KeepsProcessingWithAnExpiredLease()
    {
        var trip = Reserve();

        trip.Abandon(Owner, Now.AddSeconds(10));

        trip.Status.Should().Be(TripStatus.Processing);
        trip.GenerationOwnerId.Should().Be(Owner);
        trip.GenerationLeaseExpiresAtUtc.Should().Be(Now.AddSeconds(10));
    }

    [Fact]
    public void Complete_ClearsOwnerAndLease()
    {
        var trip = Reserve();

        trip.Complete(Owner, Now.AddSeconds(20));

        trip.Status.Should().Be(TripStatus.Completed);
        trip.GenerationOwnerId.Should().BeNull();
        trip.GenerationLeaseExpiresAtUtc.Should().BeNull();
        trip.CompletedAtUtc.Should().Be(Now.AddSeconds(20));
    }

    [Fact]
    public void Fail_RecordsTheReason()
    {
        var trip = Reserve();

        trip.Fail(Owner, "planning.constraints_infeasible", "Day 2: no fit.", Now.AddSeconds(20));

        trip.Status.Should().Be(TripStatus.Failed);
        trip.FailureCode.Should().Be("planning.constraints_infeasible");
        trip.FailureMessage.Should().Be("Day 2: no fit.");
        trip.GenerationOwnerId.Should().BeNull();
    }

    [Fact]
    public void RenewLease_ByAnotherOwner_Throws()
    {
        var trip = Reserve();

        var renew = () => trip.RenewLease(Guid.NewGuid(), Now.AddMinutes(2), Now.AddSeconds(30));

        renew.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Complete_AfterTheLeaseExpired_Throws()
    {
        var trip = Reserve();

        var complete = () => trip.Complete(Owner, Now.AddMinutes(1));

        complete.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void AssignToTripDay_LinksTheRequest()
    {
        var trip = Reserve();
        trip.Id = 33;
        var request = Request(trip.TravelerUserId);

        request.AssignToTripDay(trip, 2);

        request.TripId.Should().Be(33);
        request.DayNo.Should().Be(2);
        request.Trip.Should().BeSameAs(trip);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void AssignToTripDay_DayBeyondDayCount_Throws(int dayNo)
    {
        var assign = () => Request(travelerUserId: 5).AssignToTripDay(Reserve(dayCount: 3), dayNo);

        assign.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void AssignToTripDay_AnotherTravelersTrip_Throws()
    {
        var assign = () => Request(travelerUserId: 6).AssignToTripDay(Reserve(), 1);

        assign.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ForgetChosenPlaces_DropsOnlyTheRemovedOnes()
    {
        var trip = Reserve();

        trip.ForgetChosenPlaces([9L, 123L]);

        trip.MandatoryPoiIdsJson.Should().Be("[7]");
    }

    private static Trip Reserve(int dayCount = 3) => Trip.Reserve(
        travelerUserId: 5,
        Guid.NewGuid(),
        new string('a', 64),
        "  Đà Nẵng 3 ngày  ",
        new DateOnly(2026, 12, 21),
        dayCount,
        "Asia/Ho_Chi_Minh",
        lodgingPoiId: null,
        budgetVnd: 900_000m,
        mandatoryPoiIds: [7L, 9L],
        Owner,
        Now.AddMinutes(1),
        Now);

    private static SchedulingRequest Request(long travelerUserId) => SchedulingRequest.Create(
        travelerUserId,
        Guid.NewGuid(),
        new string('b', 64),
        Now.AddDays(1),
        "Asia/Ho_Chi_Minh",
        16.05m,
        108.22m,
        16.05m,
        108.22m,
        endPointOfInterestId: null,
        returnToStart: true,
        availableMinutes: 720,
        TransportMode.Motorbike,
        searchRadiusKm: 10m,
        budgetVnd: null,
        mandatoryPoiIdsJson: "[]",
        RestPreference.Auto,
        Now);
}