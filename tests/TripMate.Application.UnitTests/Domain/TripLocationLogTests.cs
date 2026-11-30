using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Domain;

public sealed class TripLocationLogTests
{
    private static readonly DateTimeOffset RecordedAtUtc = new(2026, 10, 20, 2, 15, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SyncedAtUtc = RecordedAtUtc.AddHours(3);

    [Fact]
    public void Create_AssignsTheSessionNavigationAndMarksTheOfflineSample()
    {
        var session = CreateSession();

        var log = TripLocationLog.Create(session, 16.054400m, 108.202200m, RecordedAtUtc, SyncedAtUtc, isOfflineCaptured: true);

        log.Session.Should().BeSameAs(session);
        log.Latitude.Should().Be(16.054400m);
        log.Longitude.Should().Be(108.202200m);
        log.RecordedAtUtc.Should().Be(RecordedAtUtc);
        log.SyncedAtUtc.Should().Be(SyncedAtUtc);
        log.IsOfflineCaptured.Should().BeTrue();
    }

    [Theory]
    [InlineData(90.000001, 0)]
    [InlineData(-90.000001, 0)]
    [InlineData(0, 180.000001)]
    [InlineData(0, -180.000001)]
    public void Create_RejectsOutOfRangeCoordinates(double latitude, double longitude)
    {
        var act = () => TripLocationLog.Create(
            CreateSession(), (decimal)latitude, (decimal)longitude, RecordedAtUtc, SyncedAtUtc, true);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Create_RejectsNonUtcTimes()
    {
        var session = CreateSession();
        var local = TimeSpan.FromHours(7);

        var recorded = () => TripLocationLog.Create(session, 1m, 1m, RecordedAtUtc.ToOffset(local), SyncedAtUtc, true);
        var synced = () => TripLocationLog.Create(session, 1m, 1m, RecordedAtUtc, SyncedAtUtc.ToOffset(local), true);

        recorded.Should().Throw<ArgumentException>();
        synced.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Create_RequiresASession()
    {
        var act = () => TripLocationLog.Create(null!, 1m, 1m, RecordedAtUtc, SyncedAtUtc, true);

        act.Should().Throw<ArgumentNullException>();
    }

    private static TripSession CreateSession() =>
        TripSession.Start(
            itineraryId: 91,
            requestedItineraryId: 80,
            travelerUserId: 7,
            startIdempotencyKey: Guid.Parse("11111111-1111-1111-1111-111111111111"),
            startedAtUtc: RecordedAtUtc.AddHours(-1),
            expiresAtUtc: RecordedAtUtc.AddHours(10),
            items:
            [
                TripSessionItem.Snapshot(
                    1001, 1, 12, "Stop", 16.05m, 108.20m,
                    RecordedAtUtc, RecordedAtUtc.AddMinutes(90), isMandatory: true),
            ]);
}