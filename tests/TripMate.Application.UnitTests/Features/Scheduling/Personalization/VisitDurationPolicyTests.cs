using FluentAssertions;

using Microsoft.Extensions.Options;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using Xunit;

namespace TripMate.Application.UnitTests.Features.Scheduling.Personalization;

public class VisitDurationPolicyTests
{
    private static GenerationCandidate Candidate(long id, int minutes) => new(
        Id: id,
        Name: $"POI {id}",
        Location: new RoutePoint(16.0544m, 108.2022m),
        VisitDurationMinutes: minutes,
        EstimatedVisitCost: null,
        OpeningHours: []);

    private static PersonalizationOptions Options(double relaxed = 1.0, double moderate = 1.0, double fast = 1.0) => new()
    {
        VisitDurationFactor = new Dictionary<TravelerPace, double>
        {
            [TravelerPace.Relaxed] = relaxed,
            [TravelerPace.Moderate] = moderate,
            [TravelerPace.Fast] = fast,
        },
    };

    private static TravelerProfile ProfileWithPace(TravelerPace? pace)
    {
        var profile = TravelerProfile.CreateEmpty(5, DateTimeOffset.UtcNow);
        profile.ReplacePreferences(null, null, pace, null, null, DateTimeOffset.UtcNow);
        return profile;
    }

    [Theory]
    [InlineData(60, 1.2, 70)]   // 72 rounds to 70
    [InlineData(65, 1.2, 80)]   // 78 rounds to 80
    [InlineData(10, 1.2, 15)]   // clamped from below
    [InlineData(560, 1.2, 600)] // clamped from above (672)
    [InlineData(25, 1.5, 40)]   // 37.5 rounds away from zero to 40
    [InlineData(60, 1.0, 60)]
    public void Scale_RoundsToFiveMinutesAwayFromZero(int original, double factor, int expected) =>
        VisitDurationPolicy.Scale(original, factor).Should().Be(expected);

    [Fact]
    public void Apply_WithFactorOne_ReturnsTheSameListUntouched()
    {
        IReadOnlyList<GenerationCandidate> candidates = [Candidate(1, 62), Candidate(2, 60)];

        var result = VisitDurationPolicy.Apply(candidates, [], 1.0);

        result.Should().BeSameAs(candidates);
        result[0].VisitDurationMinutes.Should().Be(62);
    }

    [Fact]
    public void Apply_LeavesMandatoryPoisAtTheirOriginalDuration()
    {
        IReadOnlyList<GenerationCandidate> candidates = [Candidate(1, 60), Candidate(2, 60)];

        var result = VisitDurationPolicy.Apply(candidates, [1L], 1.2);

        result.Single(c => c.Id == 1).VisitDurationMinutes.Should().Be(60);
    }

    [Fact]
    public void Apply_ScalesEveryOtherCandidate()
    {
        IReadOnlyList<GenerationCandidate> candidates = [Candidate(1, 60), Candidate(2, 60), Candidate(3, 90)];

        var result = VisitDurationPolicy.Apply(candidates, [1L], 1.2);

        result.Single(c => c.Id == 2).VisitDurationMinutes.Should().Be(70);
        result.Single(c => c.Id == 3).VisitDurationMinutes.Should().Be(110); // 108 -> 110
        result.Should().HaveCount(3);
    }

    [Fact]
    public void Apply_DoesNotMutateTheInputCandidates()
    {
        IReadOnlyList<GenerationCandidate> candidates = [Candidate(2, 60)];

        _ = VisitDurationPolicy.Apply(candidates, [], 1.2);

        candidates[0].VisitDurationMinutes.Should().Be(60);
    }

    [Theory]
    [InlineData(0.49, false)]
    [InlineData(1.51, false)]
    [InlineData(0.5, true)]
    [InlineData(1.5, true)]
    [InlineData(1.2, true)]
    public void Validator_AcceptsOnlyFactorsFromHalfToOneAndAHalf(double factor, bool valid)
    {
        var options = Options(relaxed: factor);
        options = CopyWithStandardPace(options);

        var result = new PersonalizationOptionsValidator().Validate(null, options);

        if (valid)
        {
            result.Failed.Should().BeFalse(result.FailureMessage);
        }
        else
        {
            result.Failed.Should().BeTrue();
            result.FailureMessage.Should().Contain("VisitDurationFactor");
        }
    }

    [Fact]
    public void Validator_RejectsAMissingPaceKey()
    {
        var options = CopyWithStandardPace(Options());
        options.VisitDurationFactor.Remove(TravelerPace.Fast);

        var result = new PersonalizationOptionsValidator().Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("VisitDurationFactor").And.Contain("Fast");
    }

    [Fact]
    public void Options_DefaultFactorsAreOneForAllThreePaces()
    {
        var options = new PersonalizationOptions();

        options.VisitDurationFactor.Should().BeEquivalentTo(new Dictionary<TravelerPace, double>
        {
            [TravelerPace.Relaxed] = 1.0,
            [TravelerPace.Moderate] = 1.0,
            [TravelerPace.Fast] = 1.0,
        });
    }

    [Fact]
    public void VisitDurationFactor_UsesModerateWhenNoPaceIsSaved()
    {
        var factory = new PersonalParamsFactory(Microsoft.Extensions.Options.Options.Create(Options(relaxed: 1.2, moderate: 1.1)));

        factory.VisitDurationFactor(null).Should().Be(1.1);
        factory.VisitDurationFactor(ProfileWithPace(null)).Should().Be(1.1);
        factory.VisitDurationFactor(ProfileWithPace(TravelerPace.Relaxed)).Should().Be(1.2);
        factory.VisitDurationFactor(ProfileWithPace(TravelerPace.Fast)).Should().Be(1.0);
    }

    [Fact]
    public void VisitDurationFactor_FallsBackToOneWhenTheKeyIsMissing()
    {
        var options = Options(relaxed: 1.2);
        options.VisitDurationFactor.Remove(TravelerPace.Relaxed);
        var factory = new PersonalParamsFactory(Microsoft.Extensions.Options.Options.Create(options));

        factory.VisitDurationFactor(ProfileWithPace(TravelerPace.Relaxed)).Should().Be(1.0);
    }

    [Fact]
    public void ApplyVisitDurations_UsesTheTravelersPaceFactor()
    {
        var paramsFactory = new PersonalParamsFactory(Microsoft.Extensions.Options.Options.Create(Options(relaxed: 1.2)));
        var inputs = new WeightedRequestInputsFactory(paramsFactory);
        IReadOnlyList<GenerationCandidate> candidates = [Candidate(1, 60), Candidate(2, 60)];

        var relaxed = inputs.ApplyVisitDurations(candidates, [1L], ProfileWithPace(TravelerPace.Relaxed));
        var moderate = inputs.ApplyVisitDurations(candidates, [1L], ProfileWithPace(TravelerPace.Moderate));

        relaxed.Select(c => c.VisitDurationMinutes).Should().Equal(60, 70);
        moderate.Should().BeSameAs(candidates);
    }

    private static PersonalizationOptions CopyWithStandardPace(PersonalizationOptions options) => new()
    {
        Pace = new Dictionary<TravelerPace, PaceParams>
        {
            [TravelerPace.Relaxed] = new(0.018, 3, 200, 90),
            [TravelerPace.Moderate] = new(0.012, 5, 300, 120),
            [TravelerPace.Fast] = new(0.008, 8, 450, 180),
        },
        VisitDurationFactor = options.VisitDurationFactor,
    };
}