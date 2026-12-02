using FluentAssertions;

using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.Operator.Tours.Create;
using TripMate.Application.Features.Operator.Tours.Departures.Add;
using TripMate.Application.Features.Operator.Tours.Update;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.Operator.Tours.Common;

public sealed class TourPackageValidatorTests
{
    private static readonly FakeDateTimeProvider Clock = new();
    private static readonly CreateTourPackageCommandValidator CreateValidator = new(Clock);
    private static readonly UpdateTourDraftCommandValidator UpdateValidator = new(Clock);

    [Fact]
    public void Create_AcceptsAWellFormedCommand()
    {
        CreateValidator.Validate(Create()).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("1000000.5", false)]
    [InlineData("1000000.01", false)]
    [InlineData("1000000.00", true)]
    [InlineData("1000000", true)]
    public void Create_RequiresAWholeVndBasePrice(string price, bool expectedValid)
    {
        var command = Create() with
        {
            BasePrice = decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture),
        };

        CreateValidator.Validate(command).IsValid.Should().Be(expectedValid);
        UpdateValidator.Validate(Update(command)).IsValid.Should().Be(expectedValid);
    }

    [Fact]
    public void Create_RequiresWholeVndDeparturePrices()
    {
        var schedule = Create().Schedules[0] with { AdultPrice = 1000000.5m };
        var command = Create() with { Schedules = [schedule] };

        CreateValidator.Validate(command).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(command)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void CreateAndUpdate_RejectPartialOrOutOfRangeMeetingCoordinates()
    {
        var original = Create();
        var partial = original with { Schedules = [original.Schedules[0] with { MeetingLatitude = 16m }] };
        var invalid = original with
        {
            Schedules = [original.Schedules[0] with
            { MeetingLatitude = 91m, MeetingLongitude = 108m }]
        };
        var valid = original with
        {
            Schedules = [original.Schedules[0] with
            { MeetingLatitude = 16m, MeetingLongitude = 108m }]
        };

        CreateValidator.Validate(partial).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(partial)).IsValid.Should().BeFalse();
        CreateValidator.Validate(invalid).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(invalid)).IsValid.Should().BeFalse();
        CreateValidator.Validate(valid).IsValid.Should().BeTrue();
        UpdateValidator.Validate(Update(valid)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Create_RequiresBetweenOneAndTenUniqueDestinations()
    {
        Action<long[], bool> check = (ids, valid) =>
        {
            var command = Create() with { DestinationIds = ids };
            CreateValidator.Validate(command).IsValid.Should().Be(valid, string.Join(",", ids));
            UpdateValidator.Validate(Update(command)).IsValid.Should().Be(valid, string.Join(",", ids));
        };

        check([], false);
        check([5, 5], false);
        check([0], false);
        check([-1], false);
        check(Enumerable.Range(1, Tour.MaxDestinations + 1).Select(value => (long)value).ToArray(), false);
        check(Enumerable.Range(1, Tour.MaxDestinations).Select(value => (long)value).ToArray(), true);
        check([2, 1], true);
    }

    [Fact]
    public void Create_RequiresAPolicyTemplate()
    {
        var command = Create() with { CancellationPolicyTemplateId = 0 };

        CreateValidator.Validate(command).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(command)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Create_LimitsTheTrimmedLengthOfTerms()
    {
        var atLimit = " " + new string('x', Tour.TermsMaxLength) + " ";
        var overLimit = new string('x', Tour.TermsMaxLength + 1);

        CreateValidator.Validate(Create() with { Inclusions = atLimit, Exclusions = atLimit }).IsValid
            .Should().BeTrue();
        CreateValidator.Validate(Create() with { Inclusions = overLimit }).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(Create() with { Exclusions = overLimit })).IsValid.Should().BeFalse();
    }

    [Fact]
    public void CreateAndUpdate_RejectDuplicateScheduleStartsAndPastRegistrationDeadlines()
    {
        var baseCmd = Create();
        var s1 = baseCmd.Schedules[0];
        var duplicateCmd = baseCmd with { Schedules = [s1, s1 with { TotalCapacity = 15 }] };
        var pastDeadlineCmd = baseCmd with
        {
            Schedules = [s1 with { RegistrationDeadlineAtUtc = Clock.UtcNow.AddMinutes(-5) }],
        };
        var overflowPriceCmd = baseCmd with
        {
            Schedules = [s1 with { ChildPrice = 10_000_000_000m }],
        };

        CreateValidator.Validate(duplicateCmd).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(duplicateCmd)).IsValid.Should().BeFalse();
        CreateValidator.Validate(pastDeadlineCmd).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(pastDeadlineCmd)).IsValid.Should().BeFalse();
        CreateValidator.Validate(overflowPriceCmd).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(overflowPriceCmd)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void CreateAndUpdate_RejectOutOfRangeBoundsAndScheduleShorterThanDurationDays()
    {
        var baseCmd = Create();
        var s1 = baseCmd.Schedules[0];

        var shortMultiDayCmd = baseCmd with
        {
            DurationDays = 3,
            Schedules = [s1 with { EndAtUtc = s1.StartAtUtc.AddHours(4) }],
        };
        var hugeDurationCmd = baseCmd with { DurationDays = 366 };
        var hugeCapacityCmd = baseCmd with { Schedules = [s1 with { TotalCapacity = 10_001 }] };
        var hugeStayCmd = baseCmd with
        {
            ItineraryItems = [baseCmd.ItineraryItems[0] with { StayDurationMinutes = 1_441 }],
        };

        CreateValidator.Validate(shortMultiDayCmd).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(shortMultiDayCmd)).IsValid.Should().BeFalse();
        CreateValidator.Validate(hugeDurationCmd).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(hugeDurationCmd)).IsValid.Should().BeFalse();
        CreateValidator.Validate(hugeCapacityCmd).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(hugeCapacityCmd)).IsValid.Should().BeFalse();
        CreateValidator.Validate(hugeStayCmd).IsValid.Should().BeFalse();
        UpdateValidator.Validate(Update(hugeStayCmd)).IsValid.Should().BeFalse();
    }

    private static CreateTourPackageCommand Create()
    {
        var now = Clock.UtcNow;
        return new CreateTourPackageCommand(
            "Da Nang day tour", "A full day visiting Da Nang landmarks.", null, 1_250_000m, 1,
            [1], 1, "Meals", "Tips",
            [new CreateTourItineraryItemRequest(1, 1, 88, new TimeOnly(8, 0), 90, null)],
            [new CreateTourScheduleRequest(now.AddDays(2), now.AddDays(2).AddHours(8), "City center", 20)],
            Guid.NewGuid());
    }

    private static UpdateTourDraftCommand Update(CreateTourPackageCommand source) => new(
        1, source.Title, source.Description, source.CategoryId, source.BasePrice, source.DurationDays,
        source.DestinationIds, source.CancellationPolicyTemplateId, source.Inclusions, source.Exclusions,
        source.ItineraryItems, source.Schedules);

    // [DH-09] Trim parity — padded strings at and over MeetingPointMaxLength

    [Fact]
    public void CreateAndUpdate_AcceptPaddedMeetingPointAtExactLimit()
    {
        var atLimit = " " + new string('x', TourSchedule.MeetingPointMaxLength) + " ";
        var schedule = Create().Schedules[0] with { MeetingPoint = atLimit };

        CreateValidator.Validate(Create() with { Schedules = [schedule] }).IsValid.Should().BeTrue();
        UpdateValidator.Validate(Update(Create() with { Schedules = [schedule] })).IsValid.Should().BeTrue();
    }

    [Fact]
    public void CreateAndUpdate_RejectMeetingPointExceedingLimitAfterTrim()
    {
        var overLimit = new string('x', TourSchedule.MeetingPointMaxLength + 1);
        var schedule = Create().Schedules[0] with { MeetingPoint = overLimit };

        var createResult = CreateValidator.Validate(Create() with { Schedules = [schedule] });
        createResult.IsValid.Should().BeFalse();
        createResult.Errors.Should().Contain(e => e.ErrorMessage.Contains($"{TourSchedule.MeetingPointMaxLength} characters"));

        var updateResult = UpdateValidator.Validate(Update(Create() with { Schedules = [schedule] }));
        updateResult.IsValid.Should().BeFalse();
        updateResult.Errors.Should().Contain(e => e.ErrorMessage.Contains($"{TourSchedule.MeetingPointMaxLength} characters"));
    }

    [Fact]
    public void AddDeparture_AcceptsPaddedMeetingPointAtExactLimit()
    {
        var validator = new AddTourDepartureCommandValidator(Clock);
        var now = Clock.UtcNow;
        var atLimit = " " + new string('x', TourSchedule.MeetingPointMaxLength) + " ";
        var command = new AddTourDepartureCommand(
            1, Guid.NewGuid(), now.AddDays(2), now.AddDays(2).AddHours(8),
            MeetingPoint: atLimit, TotalCapacity: 10);

        validator.Validate(command).IsValid.Should().BeTrue();
    }

    [Fact]
    public void AddDeparture_RejectsMeetingPointExceedingLimitAfterTrim()
    {
        var validator = new AddTourDepartureCommandValidator(Clock);
        var now = Clock.UtcNow;
        var overLimit = new string('x', TourSchedule.MeetingPointMaxLength + 1);
        var command = new AddTourDepartureCommand(
            1, Guid.NewGuid(), now.AddDays(2), now.AddDays(2).AddHours(8),
            MeetingPoint: overLimit, TotalCapacity: 10);

        var result = validator.Validate(command);
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.ErrorMessage.Contains($"{TourSchedule.MeetingPointMaxLength} characters"));
    }

    [Fact]
    public void BuildDestinationSummary_JoinsNamesInTheOrderChosen()
    {
        OperatorTourValidation.BuildDestinationSummary([" Hoi An ", "Da Nang", ""]).Should().Be("Hoi An, Da Nang");
    }

    [Fact]
    public void BuildDestinationSummary_TruncatesToTheColumnLimit()
    {
        var names = Enumerable.Range(0, 60).Select(index => $"Destination {index}");

        var summary = OperatorTourValidation.BuildDestinationSummary(names);

        summary.Length.Should().Be(Tour.DestinationSummaryMaxLength);
        summary.Should().EndWith("\u2026");
    }
}