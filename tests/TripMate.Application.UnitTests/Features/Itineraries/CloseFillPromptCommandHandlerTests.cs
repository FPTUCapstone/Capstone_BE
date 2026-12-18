using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.FillPrompt;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

/// <summary>UC-10 fill prompt: the answer to the spare-time prompt is kept for the draft, so no device asks again.</summary>
public sealed class CloseFillPromptCommandHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_TheOwner_ClosesThePromptForTheDraft()
    {
        await using var dbContext = TestDbContext.Create();
        var (request, draft) = await AddDraftAsync(dbContext);

        var result = await new CloseFillPromptCommandHandler(dbContext, new ItineraryAccessService(dbContext))
            .Handle(new CloseFillPromptCommand(draft.Id, request.TravelerUserId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await dbContext.SchedulingRequests.AsNoTracking().SingleAsync(item => item.Id == request.Id))
            .FillPromptClosed.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_SomeoneElse_IsDeniedAndThePromptStaysOpen()
    {
        await using var dbContext = TestDbContext.Create();
        var (request, draft) = await AddDraftAsync(dbContext);

        var result = await new CloseFillPromptCommandHandler(dbContext, new ItineraryAccessService(dbContext))
            .Handle(new CloseFillPromptCommand(draft.Id, request.TravelerUserId + 1), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ItineraryErrorCodes.AccessDenied);
        (await dbContext.SchedulingRequests.AsNoTracking().SingleAsync(item => item.Id == request.Id))
            .FillPromptClosed.Should().BeFalse();
    }

    private static async Task<(SchedulingRequest Request, Itinerary Draft)> AddDraftAsync(TestDbContext dbContext)
    {
        var request = SchedulingRequest.Create(
            42, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), Now.AddHours(1),
            "Asia/Ho_Chi_Minh", 16.0471m, 108.2068m, 16.0471m, 108.2068m, null, true, 300,
            TransportMode.Motorbike, 10m, 800_000m, "[]", RestPreference.None, Now.AddHours(-12));
        var ownerId = Guid.NewGuid();
        request.ClaimGeneration(ownerId, Now.AddHours(-11), Now.AddHours(-12));
        request.CompleteGeneration(ownerId, Now.AddHours(-12));
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();

        var draft = Itinerary.CreateCspGenerated(request, "Draft trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(50), 1);
        dbContext.Itineraries.Add(draft);
        await dbContext.SaveChangesAsync();
        return (request, draft);
    }
}