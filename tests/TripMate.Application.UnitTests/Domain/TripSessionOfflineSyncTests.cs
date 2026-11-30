using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Domain;

/// <summary>UC-70: the session primitives the offline synchronization uses (spec 6, R3, D6).</summary>
public sealed class TripSessionOfflineSyncTests
{
    private static readonly DateTimeOffset StartedAtUtc =
        new(2026, 10, 20, 1, 30, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ExpiresAtUtc = StartedAtUtc.AddHours(12);

    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    [Fact]
    public void RecordPosition_SetsTheCurrentPositionAndLeavesTheStateUntouched()
    {
        var session = CreateSession();
        session.ReachItem(1001, StartedAtUtc.AddMinutes(30));
        var historyCount = session.StateHistory.Count;

        session.RecordPosition(16.054400m, 108.202200m);

        session.CurrentLatitude.Should().Be(16.054400m);
        session.CurrentLongitude.Should().Be(108.202200m);
        session.FsmState.Should().Be(TripSession.ExploringState);
        session.ExploringItemId.Should().Be(1001);
        session.StateHistory.Should().HaveCount(historyCount);
        session.Items.Single(item => item.ItineraryItemId == 1001).Status.Should().Be(TripSessionItem.ReachedStatus);
    }

    [Theory]
    [InlineData(90.000001, 0)]
    [InlineData(-90.000001, 0)]
    [InlineData(0, 180.000001)]
    [InlineData(0, -180.000001)]
    public void RecordPosition_RejectsOutOfRangeCoordinates(double latitude, double longitude)
    {
        var session = CreateSession();

        var act = () => session.RecordPosition((decimal)latitude, (decimal)longitude);

        act.Should().Throw<ArgumentOutOfRangeException>();
        session.CurrentLatitude.Should().BeNull();
        session.CurrentLongitude.Should().BeNull();
    }

    [Fact]
    public void RecordPosition_AcceptsTheExactBoundaries()
    {
        var session = CreateSession();

        session.RecordPosition(-90m, 180m);

        session.CurrentLatitude.Should().Be(-90m);
        session.CurrentLongitude.Should().Be(180m);
    }

    [Fact]
    public void MarkSynced_StampsTheLastSyncTimeAndRejectsNonUtc()
    {
        var session = CreateSession();
        var now = StartedAtUtc.AddHours(2);

        session.MarkSynced(now);

        session.LastSyncedAtUtc.Should().Be(now);
        var act = () => session.MarkSynced(now.ToOffset(TimeSpan.FromHours(7)));
        act.Should().Throw<ArgumentException>();
        session.LastSyncedAtUtc.Should().Be(now);
    }

    [Fact]
    public void ResolveOfflineEventTime_BeforeExpiry_BehavesLikeResolveEventTime()
    {
        var session = CreateSession();
        var now = StartedAtUtc.AddHours(2);
        DateTimeOffset?[] captured =
        [
            null,
            StartedAtUtc.AddMinutes(10),
            StartedAtUtc,
            StartedAtUtc.AddTicks(-1),
            now.AddMinutes(1),
            now.AddMinutes(3),
        ];

        foreach (var occurredAt in captured)
        {
            session.ResolveOfflineEventTime(occurredAt, now, Tolerance)
                .Should().Be(session.ResolveEventTime(occurredAt, now, Tolerance));
        }
    }

    [Fact]
    public void ResolveOfflineEventTime_KeepsACapturedTimeAtExactlyTheExpiry()
    {
        var session = CreateSession();
        var now = ExpiresAtUtc.AddHours(3);

        session.ResolveOfflineEventTime(ExpiresAtUtc, now, Tolerance).Should().Be(ExpiresAtUtc);
    }

    [Fact]
    public void ResolveOfflineEventTime_FallbackToNowOnAnExpiredSession_IsCappedAtTheExpiry()
    {
        var session = CreateSession();
        session.ReachItem(1001, StartedAtUtc.AddMinutes(30));
        var now = ExpiresAtUtc.AddHours(2);

        // Below the causal watermark: ResolveEventTime falls back to now, which is after the expiry.
        session.ResolveEventTime(StartedAtUtc.AddMinutes(10), now, Tolerance).Should().Be(now);
        session.ResolveOfflineEventTime(StartedAtUtc.AddMinutes(10), now, Tolerance).Should().Be(ExpiresAtUtc);
    }

    [Fact]
    public void ResolveOfflineEventTime_MissingOrFutureDeviceTimeOnAnExpiredSession_IsCappedAtTheExpiry()
    {
        var session = CreateSession();
        var now = ExpiresAtUtc.AddHours(2);

        session.ResolveOfflineEventTime(null, now, Tolerance).Should().Be(ExpiresAtUtc);
        session.ResolveOfflineEventTime(now.AddMinutes(5), now, Tolerance).Should().Be(ExpiresAtUtc);
    }

    [Fact]
    public void ResolveOfflineEventTime_KeepsTheEarlierDeviceTimeEvenAfterTheExpiry()
    {
        var session = CreateSession();
        var now = ExpiresAtUtc.AddHours(2);
        var captured = StartedAtUtc.AddHours(5);

        session.ResolveOfflineEventTime(captured, now, Tolerance).Should().Be(captured);
    }

    private static TripSession CreateSession() =>
        TripSession.Start(
            itineraryId: 91,
            requestedItineraryId: 80,
            travelerUserId: 7,
            startIdempotencyKey: Guid.Parse("11111111-1111-1111-1111-111111111111"),
            startedAtUtc: StartedAtUtc,
            expiresAtUtc: ExpiresAtUtc,
            items:
            [
                Snapshot(1001, 1),
                Snapshot(1002, 2),
                Snapshot(1003, 3),
            ]);

    private static TripSessionItem Snapshot(long itemId, int sequenceNo) =>
        TripSessionItem.Snapshot(
            itemId,
            sequenceNo,
            poiId: 10 + sequenceNo,
            "Stop " + sequenceNo,
            16.05m,
            108.20m,
            StartedAtUtc.AddHours(sequenceNo),
            StartedAtUtc.AddHours(sequenceNo).AddMinutes(90),
            isMandatory: sequenceNo == 1);
}