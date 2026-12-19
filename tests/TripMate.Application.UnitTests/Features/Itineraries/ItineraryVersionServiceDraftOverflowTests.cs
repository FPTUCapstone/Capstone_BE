using FluentAssertions;

using TripMate.Application.Features.Admin.SystemConfigs.Common;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

/// <summary>UC-10 draft overflow: typed stays (5.3) and filling spare time with "New" places (5.4, 5.5).</summary>
public sealed class ItineraryVersionServiceDraftOverflowTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);

    // Zero buffers and 10-minute legs make every plan easy to count.
    private static readonly SchedulingGenerationOptions NoBufferOptions =
        new() { TransitionBufferMinutes = 0, FinalReturnBufferMinutes = 0 };

    // The start of every test trip; places this close lie along any leg.
    private const decimal StartLatitude = 16.0471m;
    private const decimal StartLongitude = 108.2068m;

    [Fact]
    public async Task CreateAdjustedVersion_TypedStay_IsUsedAndMarkedCustom()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = await AddPoiAsync(dbContext, "Culture", "Dragon Bridge", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (bridge.Id, 60, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 45), new ItineraryStop(bridge.Id)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var museumItem = Visit(result.Value, museum.Id);
        museumItem.StayDurationMinutes.Should().Be(45);
        museumItem.IsStayCustom.Should().BeTrue();
        Visit(result.Value, bridge.Id).IsStayCustom.Should().BeFalse();
    }

    [Fact]
    public async Task CreateAdjustedVersion_TypedStay_IsNeverCompressedAndTheTripRunsLonger()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 120);
        var pagoda = await AddPoiAsync(dbContext, "Culture", "Linh Ung Pagoda", 16.0475m, 108.2069m, visitMinutes: 90);
        var request = await AddRequestAsync(dbContext, availableMinutes: 180);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 120, false));

        // 300 + 90 + 3 legs = 420 minutes; only the pagoda may be compressed (to 68), so the trip runs 398 minutes.
        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 300), new ItineraryStop(pagoda.Id)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, museum.Id).StayDurationMinutes.Should().Be(300);
        result.Value.ValidToUtc.Should().BeAfter(request.StartAtUtc.AddMinutes(180));
    }

    [Fact]
    public async Task CreateAdjustedVersion_ExtendsPastSixteenHoursUpToMidnight()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", openUntil: new TimeOnly(23, 59));
        // Starts at 06:00 local: midnight is 18 hours away.
        var request = await AddRequestAsync(dbContext, availableMinutes: 480, startAtUtc: new DateTimeOffset(2026, 10, 19, 23, 0, 0, TimeSpan.Zero));
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 600)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, museum.Id).StayDurationMinutes.Should().Be(600);
    }

    [Fact]
    public async Task CreateAdjustedVersion_AfterAShorterStay_DoesNotAutoFill_AndSuggestSpareTimeFillReturnsPlaceAlongRoute()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 240);
        var nearby = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var farAway = await AddPoiAsync(dbContext, "Nature", "Far Island", 16.2000m, 108.5000m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 300);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240, false));
        var service = new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions);

        var adjusted = await service.CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 45)],
            CancellationToken.None);

        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);
        Visit(adjusted.Value, museum.Id).AddedByFill.Should().BeFalse();
        adjusted.Value.Items.Should().NotContain(item => item.PointOfInterestId == nearby.Id);
        adjusted.Value.Items.Should().NotContain(item => item.PointOfInterestId == farAway.Id);
        adjusted.Value.ValidToUtc.Should().BeOnOrBefore(request.StartAtUtc.AddMinutes(300));

        await dbContext.SaveChangesAsync();
        var suggestions = await service.SuggestSpareTimeFillAsync(
            adjusted.Value,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 45)],
            CancellationToken.None);

        suggestions.SpareMinutes.Should().BeGreaterThanOrEqualTo(SpareTimeFill.MinSpareMinutes);
        suggestions.Candidates.Select(candidate => candidate.Poi.Id).Should().Equal(nearby.Id);
        suggestions.Candidates[0].InsertIndex.Should().BeInRange(0, 1);
        suggestions.Candidates[0].StayDurationMinutes.Should().Be(60);
    }

    [Fact]
    public async Task CreateAdjustedVersion_WithoutFreedTime_AddsNothing()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var nearby = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Should().NotContain(item => item.PointOfInterestId == nearby.Id);
    }

    [Fact]
    public async Task CreateAdjustedVersion_RemovingANewPlace_DismissesItAndDoesNotRefill()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var added = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var other = await AddPoiAsync(dbContext, "Nature", "Han Market Square", 16.0478m, 108.2069m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (added.Id, 60, true));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        request.FillDismissedPoiIds().Should().Equal(added.Id);
        result.Value.Items.Should().NotContain(item => item.PointOfInterestId == added.Id || item.PointOfInterestId == other.Id);
    }

    [Fact]
    public async Task SuggestSpareTimeFill_ADismissedPlaceIsNeverSuggestedAgain()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 240);
        var dismissed = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var other = await AddPoiAsync(dbContext, "Nature", "Han Market Square", 16.0478m, 108.2069m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 300);
        request.DismissFillPois([dismissed.Id]);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240, false));
        var service = new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions);

        var adjusted = await service.CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 45)],
            CancellationToken.None);
        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);
        await dbContext.SaveChangesAsync();

        var suggestions = await service.SuggestSpareTimeFillAsync(
            adjusted.Value,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 45)],
            CancellationToken.None);

        suggestions.Candidates.Select(candidate => candidate.Poi.Id).Should().NotContain(dismissed.Id);
        suggestions.Candidates.Select(candidate => candidate.Poi.Id).Should().Contain(other.Id);
    }

    [Fact]
    public async Task SuggestSpareTimeFill_SuggestsThePlaceThatMatchesTheTravelersInterestsFirst()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Nature", "Son Tra Viewpoint", visitMinutes: 240);
        var bar = await AddPoiAsync(dbContext, "Nightlife", "Sky Bar", 16.0480m, 108.2070m);
        var pagoda = await AddPoiAsync(dbContext, "Culture", "Linh Ung Pagoda", 16.0478m, 108.2069m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 150);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(request.TravelerUserId, "[\"culture\"]", Now));
        await dbContext.SaveChangesAsync();
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240, false));
        var service = new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions);

        // 30 + 2 legs = 50 minutes leaves 100; one more place (60 + 1 leg) fits, a second does not.
        var adjusted = await service.CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 30)],
            CancellationToken.None);
        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);
        await dbContext.SaveChangesAsync();

        var suggestions = await service.SuggestSpareTimeFillAsync(
            adjusted.Value,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 30)],
            CancellationToken.None);

        suggestions.Candidates.Select(candidate => candidate.Poi.Id).Should().Equal(pagoda.Id);
        suggestions.Candidates.Select(candidate => candidate.Poi.Id).Should().NotContain(bar.Id);
    }

    [Fact]
    public async Task SuggestSpareTimeFill_EnforcesDiversityCaps_SkipsSecondBeachAndExtraHeritage()
    {
        await using var dbContext = TestDbContext.Create();
        var temple1 = await AddPoiAsync(dbContext, "Danh lam & Di sản", "Chùa Linh Ứng", visitMinutes: 30);
        var temple2 = await AddPoiAsync(dbContext, "Danh lam & Di sản", "Chùa Đà Sơn", 16.0475m, 108.2069m, visitMinutes: 30);
        var extraTemple = await AddPoiAsync(dbContext, "Danh lam & Di sản", "Chùa Tam Thai", 16.0476m, 108.2069m, visitMinutes: 30);
        var beach1 = await AddPoiAsync(dbContext, "Bãi biển", "Bãi Tắm Tân Trà", 16.0477m, 108.2070m, visitMinutes: 30);
        var beach2 = await AddPoiAsync(dbContext, "Bãi biển", "Bãi biển Non Nước", 16.0478m, 108.2071m, visitMinutes: 30);
        var park = await AddPoiAsync(dbContext, "Thiên nhiên", "Công viên Biển Đông", 16.0479m, 108.2072m, visitMinutes: 30);
        var request = await AddRequestAsync(
            dbContext,
            availableMinutes: 480,
            mandatoryPoiIdsJson: $"[{temple1.Id},{temple2.Id}]");
        var draft = Itinerary.CreateCspGenerated(
            request,
            "Draft trip",
            request.StartAtUtc,
            request.StartAtUtc.AddMinutes(90),
            1);
        draft.AddItem(ItineraryItem.CreateVisit(1, temple1.Id, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(40), true, null, "Chosen"));
        draft.AddItem(ItineraryItem.CreateVisit(2, temple2.Id, request.StartAtUtc.AddMinutes(50), request.StartAtUtc.AddMinutes(80), true, null, "Chosen"));
        dbContext.Itineraries.Add(draft);
        await dbContext.SaveChangesAsync();

        var suggestions = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .SuggestSpareTimeFillAsync(
                draft,
                request,
                [new ItineraryStop(temple1.Id, StayMinutes: 30), new ItineraryStop(temple2.Id, StayMinutes: 30)],
                CancellationToken.None);

        var suggestedIds = suggestions.Candidates.Select(candidate => candidate.Poi.Id).ToArray();
        suggestedIds.Should().NotContain(extraTemple.Id);
        suggestedIds.Count(id => id == beach1.Id || id == beach2.Id).Should().Be(1);
        suggestedIds.Should().Contain(park.Id);
    }

    [Fact]
    public async Task SuggestSpareTimeFill_WhenActive_OrUnderSixtyMinutesSpare_ReturnsEmpty()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 60);
        await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m, visitMinutes: 30);
        var request = await AddRequestAsync(dbContext, availableMinutes: 120);
        var tightDraft = Itinerary.CreateCspGenerated(
            request, "Tight", request.StartAtUtc, request.StartAtUtc.AddMinutes(80), 1);
        tightDraft.AddItem(ItineraryItem.CreateVisit(1, museum.Id, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(70), true, null, "Chosen"));
        var active = Itinerary.CreateCspGenerated(
            request, "Active", request.StartAtUtc, request.StartAtUtc.AddMinutes(40), 2);
        active.AddItem(ItineraryItem.CreateVisit(1, museum.Id, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(30), true, null, "Chosen"));
        active.Accept(Now);
        dbContext.Itineraries.AddRange(tightDraft, active);
        await dbContext.SaveChangesAsync();
        var service = new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions);

        var tightResult = await service.SuggestSpareTimeFillAsync(tightDraft, request, [new ItineraryStop(museum.Id)], CancellationToken.None);
        var activeResult = await service.SuggestSpareTimeFillAsync(active, request, [new ItineraryStop(museum.Id)], CancellationToken.None);

        tightResult.SpareMinutes.Should().Be(40);
        tightResult.Candidates.Should().BeEmpty();
        activeResult.Candidates.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAdjustedVersion_KeepsTheNewMarkOnAPlaceThatStays()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var added = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (added.Id, 60, true));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(added.Id), new ItineraryStop(museum.Id)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, added.Id).AddedByFill.Should().BeTrue();
        Visit(result.Value, museum.Id).AddedByFill.Should().BeFalse();
    }

    /// <summary>QA 2026-12-18: an over-time draft could never be regenerated (422), although creating one works.</summary>
    [Fact]
    public async Task CreateRegeneratedVersion_OfAnOverTimeDraft_GivesAnOverTimeDraft()
    {
        await using var dbContext = TestDbContext.Create();
        var market = await AddPoiAsync(
            dbContext, "Shopping", "Night Market", visitMinutes: 90, openFrom: new TimeOnly(17, 0), openUntil: new TimeOnly(23, 0));
        _ = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        // Starts at 09:00 local and should be back at 18:00; the market opens at 17:00, so it ends at 18:30.
        var request = await AddRequestAsync(dbContext, availableMinutes: 540, mandatoryPoiIdsJson: $"[{market.Id}]");
        var original = await AddItineraryAsync(dbContext, request, (market.Id, 90, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, market.Id).IsMandatory.Should().BeTrue();
        result.Value.ValidToUtc.Should().Be(request.StartAtUtc.AddMinutes(580));
        result.Value.Items.Count(item => item.Kind == ItineraryItemKind.Visit).Should().Be(2);
    }

    /// <summary>
    /// QA 2026-12-18: creating uses the buffer an admin set, editing used the one of the configuration file, so changing
    /// one stay moved every other stop.
    /// </summary>
    [Fact]
    public async Task CreateAdjustedVersion_UsesTheBufferTheAdminSet()
    {
        await using var dbContext = TestDbContext.Create();
        dbContext.SystemConfigs.Add(new SystemConfig(AlgorithmParameterDefinitions.BufferTimeMinutesKey, "20", null, null, Now));
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, museum.Id).PlannedArrivalUtc.Should().Be(request.StartAtUtc.AddMinutes(30));
    }

    [Fact]
    public async Task CreateRegeneratedVersion_KeepsATypedStay()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 120);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480, mandatoryPoiIdsJson: $"[{museum.Id}]");
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 45, false));
        original.Items.Single().MarkOrigin(isStayCustom: true, addedByFill: false);
        await dbContext.SaveChangesAsync();
        _ = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var museumItem = Visit(result.Value, museum.Id);
        museumItem.StayDurationMinutes.Should().Be(45);
        museumItem.IsStayCustom.Should().BeTrue();
    }

    // UC-10 fill prompt: "Add" or "No" closes the spare-time prompt for the whole draft; only an edit that frees time,
    // or a regeneration, opens it again.
    [Fact]
    public async Task CreateAdjustedVersion_AShorterStay_ReopensTheFillPrompt()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 120);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 120, false));
        request.CloseFillPrompt();

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 45)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        request.FillPromptClosed.Should().BeFalse();
    }

    [Fact]
    public async Task CreateAdjustedVersion_RemovingAChosenPlace_ReopensTheFillPrompt()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480, mandatoryPoiIdsJson: $"[{museum.Id},{park.Id}]");
        var original = Itinerary.CreateCspGenerated(
            request, "Generated trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(150), 1);
        original.AddItem(ItineraryItem.CreateVisit(
            1, museum.Id, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(70), true, 60_000m, "Chosen"));
        original.AddItem(ItineraryItem.CreateVisit(
            2, park.Id, request.StartAtUtc.AddMinutes(80), request.StartAtUtc.AddMinutes(140), true, 60_000m, "Chosen"));
        dbContext.Itineraries.Add(original);
        await dbContext.SaveChangesAsync();
        request.CloseFillPrompt();
        // The AdjustItems handler drops the removed place from the chosen list before the new version is built.
        request.KeepOnlyMandatoryPois([museum.Id]);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        request.FillPromptClosed.Should().BeFalse();
    }

    [Fact]
    public async Task CreateAdjustedVersion_AddingAPlace_KeepsTheFillPromptClosed()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));
        request.CloseFillPrompt();

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id), new ItineraryStop(park.Id)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        request.FillPromptClosed.Should().BeTrue();
    }

    [Fact]
    public async Task CreateRegeneratedVersion_ReopensTheFillPrompt()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var request = await AddRequestAsync(dbContext, availableMinutes: 480, mandatoryPoiIdsJson: $"[{museum.Id}]");
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));
        _ = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        request.CloseFillPrompt();

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        request.FillPromptClosed.Should().BeFalse();
    }

    // UC-10 draft overflow (D8, acceptance 7): a draft that still returns late can be accepted.
    [Fact]
    public async Task Accept_ADraftThatReturnsLate_Succeeds()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var request = await AddRequestAsync(dbContext, availableMinutes: 120);
        var lateDraft = Itinerary.CreateCspGenerated(request, "Late", request.StartAtUtc, request.StartAtUtc.AddMinutes(330), 1);
        lateDraft.AddItem(ItineraryItem.CreateVisit(
            1, museum.Id, request.StartAtUtc.AddMinutes(15), request.StartAtUtc.AddMinutes(315), false, 60_000m, "Chosen"));
        dbContext.Itineraries.Add(lateDraft);
        await dbContext.SaveChangesAsync();

        var result = await new TripMate.Application.Features.Itineraries.Accept.AcceptItineraryCommandHandler(
                dbContext,
                new ItineraryAccessService(dbContext),
                new NoOpMutationLock(),
                new FakeDateTimeProvider { UtcNow = Now })
            .Handle(
                new TripMate.Application.Features.Itineraries.Accept.AcceptItineraryCommand(lateDraft.Id, request.TravelerUserId),
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(Itinerary.ActiveStatus);
        result.Value.Overflow!.LateMinutes.Should().Be(210);
    }

    [Fact]
    public void Overflow_ReportsLateMinutesAndChosenPlacesLeftOut()
    {
        var request = SchedulingRequest.Create(
            42, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), Now.AddHours(1),
            "Asia/Ho_Chi_Minh", StartLatitude, StartLongitude, StartLatitude, StartLongitude, null, true, 120,
            TransportMode.Motorbike, 10m, null, "[7,8]", RestPreference.None, Now);
        var onTime = Itinerary.CreateCspGenerated(request, "Trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(100), 1);
        onTime.AddItem(ItineraryItem.CreateVisit(
            1, 7, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(70), true, null, "Chosen"));
        var late = Itinerary.CreateCspGenerated(request, "Trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(150), 1);

        var onTimeOverflow = ItineraryOverflowDto.From(onTime, request);
        var lateOverflow = ItineraryOverflowDto.From(late, request);

        onTimeOverflow.LateMinutes.Should().Be(0);
        onTimeOverflow.WindowEndUtc.Should().Be(request.StartAtUtc.AddMinutes(120));
        onTimeOverflow.UnplacedPoiIds.Should().Equal(8);
        lateOverflow.LateMinutes.Should().Be(30);
        lateOverflow.UnplacedPoiIds.Should().Equal(7, 8);
    }

    [Theory]
    [InlineData(6, 0, 1080)]
    [InlineData(23, 30, 30)]
    public void MinutesUntilMidnight_CountsToTheEndOfTheLocalStartingDay(int hour, int minute, int expected)
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        var start = new DateTimeOffset(2026, 12, 12, hour, minute, 0, TimeSpan.FromHours(7));

        SpareTimeFill.MinutesUntilMidnight(start, timeZone).Should().Be(expected);
    }

    [Fact]
    public void CorridorTier_IsTheFirstLegThePlaceLiesAlong()
    {
        // A route going north (about 11 km per leg) and a place 1 km east of the second leg.
        RoutePoint[] route = [new(16.00m, 108.20m), new(16.10m, 108.20m), new(16.20m, 108.20m)];
        var besideSecondLeg = new RoutePoint(16.15m, 108.2094m);
        var farEast = new RoutePoint(16.15m, 108.30m);

        SpareTimeFill.CorridorTier(route, besideSecondLeg, 2d).Should().Be(1);
        SpareTimeFill.CorridorTier(route, farEast, 2d).Should().BeNull();
        SpareTimeFill.DistanceToSegmentKm(besideSecondLeg, route[1], route[2]).Should().BeApproximately(1d, 0.05d);
    }

    [Fact]
    public void CorridorDetourKm_IsTheSmallestExtraDistanceOverAnyLeg()
    {
        RoutePoint[] route = [new(16.00m, 108.20m), new(16.10m, 108.20m), new(16.20m, 108.20m)];

        SpareTimeFill.CorridorDetourKm(route, new RoutePoint(16.15m, 108.20m), 2d).Should().BeApproximately(0d, 0.01d);
        SpareTimeFill.CorridorDetourKm(route, new RoutePoint(16.05m, 108.214m), 2d).Should().BeGreaterThan(0.2d);
        SpareTimeFill.CorridorDetourKm(route, new RoutePoint(16.15m, 108.30m), 2d).Should().BeNull();
    }

    /// <summary>
    /// Only a few places are tried per suggestion; they are the ones that add the least distance anywhere on the route,
    /// not the ones beside the first legs (a long first leg used to fill every slot with places near the start).
    /// </summary>
    [Fact]
    public async Task LoadRankedCorridorPlaces_PrefersTheSmallestDetourOverAnEarlierLeg()
    {
        await using var dbContext = TestDbContext.Create();
        var besideFirstLeg = await AddPoiAsync(dbContext, "Culture", "Off the first leg", 16.05m, 108.214m);
        var onSecondLeg = await AddPoiAsync(dbContext, "Culture", "On the second leg", 16.15m, 108.2001m);
        RoutePoint[] route = [new(16.00m, 108.20m), new(16.10m, 108.20m), new(16.20m, 108.20m)];

        var places = await SpareTimeFill.LoadRankedCorridorPlacesAsync(
            dbContext,
            rankingOrchestrator: null,
            travelerUserId: 42,
            preferenceTokens: ["culture"],
            route,
            new HashSet<long>(),
            corridorKm: 2d,
            limit: 1,
            CancellationToken.None);

        places.Select(poi => poi.Id).Should().Equal(onSecondLeg.Id);
        places.Select(poi => poi.Id).Should().NotContain(besideFirstLeg.Id);
    }

    // ---- routes are asked only for places a re-plan can use ----

    [Fact]
    public async Task CreateAdjustedVersion_AsksRoutesOnlyForTheStops()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var lunch = await AddPoiAsync(dbContext, "Food & Drink", "Noodle House");
        await AddPoiAsync(dbContext, "Nature", "Riverside Park");
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (lunch.Id, 60, false));
        var routes = new RecordingRouteDurationProvider();

        var result = await new ItineraryVersionService(dbContext, routes, NoBufferOptions).CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id), new ItineraryStop(lunch.Id)],
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var asked = routes.Requests.Should().ContainSingle().Subject;
        asked.Should().HaveCount(4); // start, two stops, end
        PoiIds(asked).Should().BeEquivalentTo([museum.Id, lunch.Id]);
    }

    [Theory]
    [InlineData("Rest area")]
    [InlineData("Rest stop")]
    [InlineData("Coffee shop")]
    public async Task CreateAdjustedVersion_KeepsRestPlacesAndStillInsertsARest(string restCategory)
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 180);
        var bridge = await AddPoiAsync(dbContext, "Culture", "Dragon Bridge");
        var restPlace = await AddPoiAsync(dbContext, restCategory, "Break Spot", visitMinutes: 30);
        await AddPoiAsync(dbContext, "Nature", "Riverside Park");
        var request = await AddRequestAsync(dbContext, availableMinutes: 480, restPreference: RestPreference.Auto);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 180, false), (bridge.Id, 60, false));
        var routes = new RecordingRouteDurationProvider();

        var result = await new ItineraryVersionService(dbContext, routes, NoBufferOptions).CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)],
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Should().ContainSingle(item => item.Kind == ItineraryItemKind.Rest)
            .Which.PointOfInterestId.Should().Be(restPlace.Id);
        PoiIds(routes.Requests.Should().ContainSingle().Subject)
            .Should().BeEquivalentTo([museum.Id, bridge.Id, restPlace.Id]);
    }

    [Fact]
    public async Task SuggestSpareTimeFill_AsksOnceForTheStopsAndThePlacesAlongTheRoute()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 240);
        var park = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var garden = await AddPoiAsync(dbContext, "Adventure", "Asia Park", 16.0485m, 108.2072m);
        // Inside the 10 km search radius, outside the 2 km corridor.
        await AddPoiAsync(dbContext, "Nature", "North Hill", 16.1000m, StartLongitude);
        var request = await AddRequestAsync(dbContext, availableMinutes: 300);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240, false));
        var routes = new RecordingRouteDurationProvider();
        var service = new ItineraryVersionService(dbContext, routes, NoBufferOptions);

        var adjusted = await service.CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 45)],
            CancellationToken.None);
        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);
        await dbContext.SaveChangesAsync();

        var suggestions = await service.SuggestSpareTimeFillAsync(
            adjusted.Value,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 45)],
            CancellationToken.None);

        suggestions.Candidates.Select(candidate => candidate.Poi.Id)
            .Should().BeEquivalentTo([park.Id, garden.Id]);
        routes.Requests.Should().HaveCount(2);
        PoiIds(routes.Requests[0]).Should().BeEquivalentTo([museum.Id]);
        PoiIds(routes.Requests[1]).Should().BeEquivalentTo([museum.Id, park.Id, garden.Id]);
    }

    [Fact]
    public async Task EvaluateStopVariants_AsksOnceForTheStopsOfEveryVariant()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = await AddPoiAsync(dbContext, "Culture", "Dragon Bridge");
        var pagoda = await AddPoiAsync(dbContext, "Culture", "Linh Ung Pagoda");
        await AddPoiAsync(dbContext, "Nature", "Riverside Park");
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var routes = new RecordingRouteDurationProvider();

        var result = await new ItineraryVersionService(dbContext, routes, NoBufferOptions).EvaluateStopVariantsAsync(
            request,
            [
                [new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)],
                [new ItineraryStop(museum.Id), new ItineraryStop(pagoda.Id)],
            ],
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Should().OnlyContain(evaluation => evaluation.Plan != null);
        PoiIds(routes.Requests.Should().ContainSingle().Subject)
            .Should().BeEquivalentTo([museum.Id, bridge.Id, pagoda.Id]);
    }

    [Fact]
    public async Task CreateAdjustedVersion_WithAnEndPlaceThatIsNotAStop_StillEndsThere()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var station = await AddPoiAsync(dbContext, "Culture", "End Station", 16.0490m, 108.2080m);
        await AddPoiAsync(dbContext, "Nature", "Riverside Park");
        var request = await AddRequestAsync(dbContext, availableMinutes: 480, endPoiId: station.Id);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));
        var routes = new RecordingRouteDurationProvider();

        var result = await new ItineraryVersionService(dbContext, routes, NoBufferOptions)
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var asked = routes.Requests.Should().ContainSingle().Subject;
        asked.Should().HaveCount(3);
        asked[^1].PoiId.Should().Be(station.Id);
    }

    private static long[] PoiIds(IEnumerable<RoutePoint> asked) =>
        asked.Where(point => point.PoiId.HasValue).Select(point => point.PoiId!.Value).Distinct().ToArray();

    /// <summary>Same matrix as <see cref="FixedRouteDurationProvider"/>, remembering which points were asked for.</summary>
    private sealed class RecordingRouteDurationProvider : IRouteDurationProvider
    {
        private readonly FixedRouteDurationProvider _fixed = new();

        public List<RoutePoint[]> Requests { get; } = [];

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            Requests.Add(points.ToArray());
            return _fixed.GetMatrixAsync(points, transportMode, cancellationToken);
        }
    }

    private sealed class NoOpMutationLock : IItineraryMutationLock
    {
        public Task AcquireAsync(long mutationResourceId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task AcquireTripAsync(long tripId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static ItineraryItem Visit(Itinerary itinerary, long poiId) =>
        itinerary.Items.Single(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId == poiId);

    private static async Task<SchedulingRequest> AddRequestAsync(
        TestDbContext dbContext,
        int availableMinutes,
        string mandatoryPoiIdsJson = "[]",
        DateTimeOffset? startAtUtc = null,
        RestPreference restPreference = RestPreference.None,
        long? endPoiId = null)
    {
        var request = SchedulingRequest.Create(
            42,
            Guid.NewGuid(),
            new string('a', SchedulingRequest.RequestHashLength),
            startAtUtc ?? Now.AddHours(1),
            "Asia/Ho_Chi_Minh",
            StartLatitude,
            StartLongitude,
            StartLatitude,
            StartLongitude,
            endPoiId,
            endPoiId is null,
            availableMinutes,
            TransportMode.Motorbike,
            10m,
            800_000m,
            mandatoryPoiIdsJson,
            restPreference,
            Now.AddHours(-12));
        var generationOwnerId = Guid.NewGuid();
        request.ClaimGeneration(generationOwnerId, Now.AddHours(-11), Now.AddHours(-12));
        request.CompleteGeneration(generationOwnerId, Now.AddHours(-12));
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();
        return request;
    }

    private static async Task<Itinerary> AddItineraryAsync(
        TestDbContext dbContext,
        SchedulingRequest request,
        params (long PoiId, int StayMinutes, bool AddedByFill)[] visits)
    {
        var itinerary = Itinerary.CreateCspGenerated(
            request,
            "Generated trip",
            request.StartAtUtc,
            request.StartAtUtc.AddMinutes(request.AvailableMinutes),
            1);
        var arrival = request.StartAtUtc.AddMinutes(10);
        for (var index = 0; index < visits.Length; index++)
        {
            var item = ItineraryItem.CreateVisit(
                index + 1,
                visits[index].PoiId,
                arrival,
                arrival.AddMinutes(visits[index].StayMinutes),
                false,
                60_000m,
                "Suggested nearby location");
            item.MarkOrigin(isStayCustom: false, visits[index].AddedByFill);
            itinerary.AddItem(item);
            arrival = arrival.AddMinutes(visits[index].StayMinutes + 10);
        }

        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();
        return itinerary;
    }

    private static async Task<PointOfInterest> AddPoiAsync(
        TestDbContext dbContext,
        string categoryName,
        string poiName,
        decimal latitude = StartLatitude,
        decimal longitude = StartLongitude,
        int visitMinutes = 60,
        TimeOnly? openUntil = null,
        TimeOnly? openFrom = null)
    {
        var poi = PointOfInterest.Create(
            PoiCategory.Create(categoryName, null),
            poiName,
            latitude,
            longitude,
            1,
            Now,
            averageVisitDurationMinutes: visitMinutes);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/poi", Now);
        // Both trip days: Monday (a 06:00 start in UTC) and Tuesday.
        foreach (byte day in new byte[] { 1, 2 })
        {
            poi.AddOpeningHour(PoiOpeningHour.Create(day, openFrom ?? new TimeOnly(5, 0), openUntil ?? new TimeOnly(20, 0), false));
        }

        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        return poi;
    }

    private sealed class FixedRouteDurationProvider : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            var durations = new int[points.Count, points.Count];
            var meters = new int[points.Count, points.Count];
            for (var row = 0; row < points.Count; row++)
            {
                for (var column = 0; column < points.Count; column++)
                {
                    durations[row, column] = row == column ? 0 : 10;
                    meters[row, column] = row == column ? 0 : 4000;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations, unreachable: null, meters: meters));
        }
    }
}