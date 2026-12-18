using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.Rerouting.Accept;
using TripMate.Application.Features.Rerouting.Common;
using TripMate.Application.Features.Rerouting.Engine;
using TripMate.Application.UnitTests.Features.Rerouting.Engine;
using TripMate.Application.UnitTests.Features.Trips;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.Rerouting;

public sealed class TripDayReroutingTests
{
    private static readonly DateTimeOffset ProposedAt = ReroutingTestKit.RequestStart.AddMinutes(30);
    private static readonly DateTimeOffset AcceptedAt = ProposedAt.AddMinutes(5);
    private const long CompanionId = 77;

    [Fact]
    public async Task Proposal_ForATripDay_DoesNotReplaceWithAPlaceOfAnotherDay()
    {
        await using var kit = await ReroutingTestKit.CreateAsync();
        var (a, b, c) = await ThreeStopsAsync(kit);
        var nearer = await kit.AddPoiAsync("Museum of day 2", ReroutingTestKit.NorthByKm(0.3));
        var farther = await kit.AddPoiAsync("Free museum", ReroutingTestKit.NorthByKm(0.6));
        var session = await kit.StartSessionAsync(a, b, c);
        await kit.JoinTripAsync(nearer);
        var incident = await kit.AddIncidentAsync(session, Incident.PoiClosureType, kit.ItemIdOf(session, b));

        var snapshot = await new ReroutingProposalBuilder(kit.Db, kit.Service, Options.Create(new ReroutingOptions()))
            .BuildAsync(incident.Id, ReroutingTestKit.Now, CancellationToken.None);

        snapshot!.ProposedStops.Select(stop => stop.PoiId).Should().Equal(a.Id, farther.Id, c.Id);
    }

    [Fact]
    public async Task Accept_WhenAnotherDayTookTheReplacementSinceTheProposal_ExpiresTheProposal()
    {
        await using var kit = await ReroutingTestKit.CreateAsync();
        var (session, proposalId, replacement) = await ProposeReplacementAsync(kit);
        await kit.JoinTripAsync(replacement);
        var versionsBefore = await VersionsOfDayOneAsync(kit);
        var routingCalls = kit.Routing.Calls.Count;

        var result = await AcceptAsync(kit, session.Id, proposalId);

        result.ErrorCode.Should().Be(ReroutingErrorCodes.ProposalInfeasible);
        kit.Routing.Calls.Should().HaveCount(routingCalls, "the place is already known to be taken");
        (await kit.Db.ReroutingEvents.AsNoTracking().SingleAsync()).Status.Should().Be(ReroutingEvent.StatusExpired);
        (await VersionsOfDayOneAsync(kit)).Should().Be(versionsBefore);
    }

    [Fact]
    public async Task Accept_OfAStaleProposal_StillReportsExpired_WhenAnotherDayAlsoTookThePlace()
    {
        await using var kit = await ReroutingTestKit.CreateAsync();
        var (session, proposalId, replacement) = await ProposeReplacementAsync(kit);
        await kit.JoinTripAsync(replacement);
        var firstStop = session.Items.OrderBy(item => item.SequenceNo).First();
        session.ReachItem(firstStop.ItineraryItemId, ProposedAt.AddMinutes(1));
        await kit.Db.SaveChangesAsync();

        var result = await AcceptAsync(kit, session.Id, proposalId);

        result.ErrorCode.Should().Be(ReroutingErrorCodes.ProposalExpired);
    }

    [Fact]
    public async Task Proposal_ForACompanionOnATripDay_IsNotMade()
    {
        await using var kit = await ReroutingTestKit.CreateAsync();
        var (a, b, c) = await ThreeStopsAsync(kit);
        _ = await kit.AddPoiAsync("Another museum", ReroutingTestKit.NorthByKm(0.4));
        kit.SessionTravelerId = CompanionId;
        var session = await kit.StartSessionAsync(a, b, c);
        await kit.JoinTripAsync();
        var incident = await kit.AddIncidentAsync(session, Incident.PoiClosureType, kit.ItemIdOf(session, b));

        var created = await ReroutingProposalGeneratorTests.Generator(kit)
            .TryGenerateAsync(incident.Id, ProposedAt, CancellationToken.None);

        created.Should().BeFalse("only the owner changes a day of a trip");
        (await kit.Db.ReroutingEvents.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Accept_ByACompanionOnATripDay_LeavesTheOwnersDayUnchanged()
    {
        await using var kit = await ReroutingTestKit.CreateAsync();
        kit.SessionTravelerId = CompanionId;
        var (session, proposalId, _) = await ProposeReplacementAsync(kit);
        await kit.JoinTripAsync();
        await AddCompanionGroupAsync(kit);
        var versionsBefore = await VersionsOfDayOneAsync(kit);

        var result = await AcceptAsync(kit, session.Id, proposalId, CompanionId);

        result.ErrorCode.Should().Be(ReroutingErrorCodes.NotFound);
        (await VersionsOfDayOneAsync(kit)).Should().Be(versionsBefore);
    }

    [Fact]
    public async Task Accept_ByTheOwnerOfATripDay_StillCreatesTheNewVersion()
    {
        await using var kit = await ReroutingTestKit.CreateAsync();
        var (session, proposalId, _) = await ProposeReplacementAsync(kit);
        await kit.JoinTripAsync();
        var versionsBefore = await VersionsOfDayOneAsync(kit);

        var result = await AcceptAsync(kit, session.Id, proposalId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await VersionsOfDayOneAsync(kit)).Should().Be(versionsBefore + 1);
    }

    [Fact]
    public async Task Accept_ByACompanionOfASingleDayGroup_WorksAsBefore()
    {
        await using var kit = await ReroutingTestKit.CreateAsync();
        kit.SessionTravelerId = CompanionId;
        var (session, proposalId, _) = await ProposeReplacementAsync(kit);
        await AddCompanionGroupAsync(kit);
        var versionsBefore = await VersionsOfDayOneAsync(kit);

        var result = await AcceptAsync(kit, session.Id, proposalId, CompanionId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await VersionsOfDayOneAsync(kit)).Should().Be(versionsBefore + 1);
    }

    private static async Task AddCompanionGroupAsync(ReroutingTestKit kit)
    {
        var group = TravelGroup.Create(
            kit.Itinerary.Id, ReroutingTestKit.TravelerId, "Group", ReroutingTestKit.Now, kit.Request.TripId);
        group.AddMember(GroupMember.CreateMember(group, CompanionId, ReroutingTestKit.Now));
        kit.Db.TravelGroups.Add(group);
        await kit.Db.SaveChangesAsync();
    }

    private static async Task<(PointOfInterest A, PointOfInterest B, PointOfInterest C)> ThreeStopsAsync(
        ReroutingTestKit kit)
    {
        var a = await kit.AddPoiAsync("Stop A", ReroutingTestKit.NorthByKm(0));
        var b = await kit.AddPoiAsync("Stop B", ReroutingTestKit.NorthByKm(0.1));
        var c = await kit.AddPoiAsync("Stop C", ReroutingTestKit.NorthByKm(0.2));
        await kit.AddRequestAsync();
        return (a, b, c);
    }

    private static async Task<(TripSession Session, long ProposalId, PointOfInterest Replacement)>
        ProposeReplacementAsync(ReroutingTestKit kit)
    {
        var (a, b, c) = await ThreeStopsAsync(kit);
        var replacement = await kit.AddPoiAsync("Another museum", ReroutingTestKit.NorthByKm(0.4));
        var session = await kit.StartSessionAsync(a, b, c);
        var incident = await kit.AddIncidentAsync(session, Incident.PoiClosureType, kit.ItemIdOf(session, b));
        (await ReroutingProposalGeneratorTests.Generator(kit)
                .TryGenerateAsync(incident.Id, ProposedAt, CancellationToken.None))
            .Should().BeTrue();
        var proposalId = (await kit.Db.ReroutingEvents.AsNoTracking().SingleAsync()).Id;
        return (session, proposalId, replacement);
    }

    private static Task<int> VersionsOfDayOneAsync(ReroutingTestKit kit) =>
        kit.Db.Itineraries.CountAsync(itinerary => itinerary.SchedulingRequestId == kit.Request.Id);

    private static Task<Result<NavigationSessionResponse>> AcceptAsync(
        ReroutingTestKit kit,
        long sessionId,
        long proposalId,
        long travelerId = ReroutingTestKit.TravelerId) =>
        new AcceptReroutingProposalCommandHandler(
            kit.Db,
            new FakeDateTimeProvider { UtcNow = AcceptedAt },
            Options.Create(new ReroutingOptions()),
            kit.Service,
            new ItineraryAccessService(kit.Db),
            new TripDays.RecordingLock()).Handle(
                new AcceptReroutingProposalCommand(sessionId, proposalId, travelerId),
                CancellationToken.None);
}