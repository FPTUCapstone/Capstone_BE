using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.TravelGroups.Common;
using TripMate.Application.Features.TravelGroups.CreateTravelGroup;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Api.IntegrationTests.Trips;

[Collection(nameof(TripMateApiFactory))]
public sealed class TripGroupSqlServerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TwoConcurrentCreates_GiveOneGroupAndOneConflict()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var ownerId = await InsertTravelerAsync(database, "owner");
        var friendId = await InsertTravelerAsync(database, "friend");
        var itineraryIds = await SeedTripAsync(database, ownerId, friendId);

        for (var round = 0; round < 5; round++)
        {
            var meeting = new Meeting(2);
            var results = await Task.WhenAll(
                CreateGroupAsync(database, itineraryIds[0], ownerId, friendId, meeting),
                CreateGroupAsync(database, itineraryIds[1], ownerId, friendId, meeting));

            results.Count(result => result.IsSuccess).Should().Be(1);
            results.Single(result => result.IsFailure).ErrorCode
                .Should().Be(TravelGroupErrorCodes.TripAlreadyGrouped);

            await database.ExecuteScalarAsync<int>("""
                DELETE social.TravelGroupCreationRequests;
                DELETE social.GroupMembers;
                DELETE social.TravelGroups;
                SELECT 0;
                """);
        }
    }

    private static Task<long> InsertTravelerAsync(SqlServerTestDatabase database, string name) =>
        database.ExecuteScalarAsync<long>($"""
            INSERT dbo.Users(role, email, full_name)
            VALUES ('Traveler', N'{name}-{Guid.NewGuid():N}@example.com', N'{name}');
            SELECT CONVERT(BIGINT, SCOPE_IDENTITY());
            """);

    private static async Task<long[]> SeedTripAsync(SqlServerTestDatabase database, long ownerId, long friendId)
    {
        await using var context = database.CreateDbContext();
        var friendship = new Friendship(ownerId, friendId, Now);
        friendship.Apply(friendId, Friendship.Accept);
        context.Friendships.Add(friendship);

        var owner = Guid.NewGuid();
        var trip = Trip.Reserve(
            ownerId, Guid.NewGuid(), new string('a', 64), null, new DateOnly(2026, 12, 21), 2,
            "Asia/Ho_Chi_Minh", null, null, [], owner, Now.AddMinutes(1), Now);
        context.Trips.Add(trip);
        await context.SaveChangesAsync();

        var itineraries = new List<Itinerary>(2);
        for (var dayNo = 1; dayNo <= 2; dayNo++)
        {
            var request = SchedulingRequest.Create(
                ownerId, Guid.NewGuid(), new string('b', 64), Now.AddDays(dayNo), "Asia/Ho_Chi_Minh",
                16.05m, 108.22m, 16.05m, 108.22m, null, true, 720, TransportMode.Motorbike, 10m, null,
                "[]", RestPreference.Auto, Now);
            request.AssignToTripDay(trip, dayNo);
            request.ClaimGeneration(owner, Now.AddMinutes(1), Now);
            request.CompleteGeneration(owner, Now.AddSeconds(5));
            context.SchedulingRequests.Add(request);
            var itinerary = Itinerary.CreateCspGenerated(
                request, $"Day {dayNo}", Now.AddDays(dayNo), Now.AddDays(dayNo).AddHours(8));
            context.Itineraries.Add(itinerary);
            itineraries.Add(itinerary);
        }

        trip.Complete(owner, Now.AddSeconds(10));
        await context.SaveChangesAsync();
        return [.. itineraries.Select(itinerary => itinerary.Id)];
    }

    private static async Task<Result<CreateTravelGroupResponse>> CreateGroupAsync(
        SqlServerTestDatabase database,
        long itineraryId,
        long ownerId,
        long friendId,
        Meeting meeting)
    {
        await using var context = database.CreateDbContext();
        var handler = new CreateTravelGroupCommandHandler(
            context, new FixedClock(), new MeetingLock(new SqlServerTravelGroupCreationLock(context), meeting));
        return await handler.Handle(
            new CreateTravelGroupCommand(itineraryId, "Nhóm", ownerId, Guid.NewGuid(), [friendId]),
            CancellationToken.None);
    }

    /// <summary>Holds the callers until all of them have arrived, so their transactions overlap.</summary>
    private sealed class Meeting(int expected)
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public Task ArriveAsync()
        {
            if (Interlocked.Increment(ref _arrived) == expected)
            {
                _all.SetResult();
            }

            return _all.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    private sealed class MeetingLock(ITravelGroupCreationLock inner, Meeting meeting) : ITravelGroupCreationLock
    {
        public async Task AcquireAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken)
        {
            await inner.AcquireAsync(travelerUserId, idempotencyKey, cancellationToken);
            await meeting.ArriveAsync();
        }

        public Task AcquireTripAsync(long tripId, CancellationToken cancellationToken) =>
            inner.AcquireTripAsync(tripId, cancellationToken);
    }

    private sealed class FixedClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => Now;
    }
}