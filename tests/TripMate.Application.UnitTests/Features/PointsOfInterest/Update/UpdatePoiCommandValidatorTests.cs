using FluentAssertions;

using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.PointsOfInterest.Update;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Update;

public class UpdatePoiCommandValidatorTests
{
    private readonly UpdatePoiCommandValidator _validator = new();

    [Fact]
    public void Validate_WithValidFullCommand_HasNoErrors()
    {
        _validator.Validate(ValidCommand()).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_WithEmptyOpeningHoursAndTagIds_HasNoErrors()
    {
        var command = ValidCommand() with { OpeningHours = [], TagIds = [] };

        _validator.Validate(command).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_WithMissingName_HasNameError(string name)
    {
        ErrorsFor(ValidCommand() with { Name = name }).Should().Contain(nameof(UpdatePoiCommand.Name));
    }

    [Fact]
    public void Validate_WithNameLongerThanLimitAfterTrim_HasNameError()
    {
        var command = ValidCommand() with { Name = new string('n', PointOfInterest.NameMaxLength + 1) };

        ErrorsFor(command).Should().Contain(nameof(UpdatePoiCommand.Name));
    }

    [Fact]
    public void Validate_WithPaddedFieldsAtLimitsAfterTrimming_HasNoErrors()
    {
        var command = ValidCommand() with
        {
            Name = $"  {new string('n', PointOfInterest.NameMaxLength)}  ",
            Address = $"  {new string('a', PointOfInterest.AddressMaxLength)}  ",
            Description = $"  {new string('d', PointOfInterest.DescriptionMaxLength)}  ",
        };

        _validator.Validate(command).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_WithLongWhitespaceOnlyOptionalFields_HasNoErrors()
    {
        var command = ValidCommand() with
        {
            Address = new string(' ', PointOfInterest.AddressMaxLength + 1),
            Description = new string(' ', PointOfInterest.DescriptionMaxLength + 1),
        };

        _validator.Validate(command).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_WithAddressLongerThanLimit_HasAddressError()
    {
        var command = ValidCommand() with { Address = new string('a', PointOfInterest.AddressMaxLength + 1) };

        ErrorsFor(command).Should().Contain(nameof(UpdatePoiCommand.Address));
    }

    [Fact]
    public void Validate_WithDescriptionLongerThanLimit_HasDescriptionError()
    {
        var command = ValidCommand() with
        {
            Description = new string('d', PointOfInterest.DescriptionMaxLength + 1),
        };

        ErrorsFor(command).Should().Contain(nameof(UpdatePoiCommand.Description));
    }

    [Fact]
    public void Validate_WithZeroCategoryId_HasCategoryError()
    {
        ErrorsFor(ValidCommand() with { CategoryId = 0 })
            .Should().Contain(nameof(UpdatePoiCommand.CategoryId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(91)]
    [InlineData(-91)]
    public void Validate_WithInvalidLatitude_HasLatitudeError(int? latitude)
    {
        ErrorsFor(ValidCommand() with { Latitude = latitude })
            .Should().Contain(nameof(UpdatePoiCommand.Latitude));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(181)]
    [InlineData(-181)]
    public void Validate_WithInvalidLongitude_HasLongitudeError(int? longitude)
    {
        ErrorsFor(ValidCommand() with { Longitude = longitude })
            .Should().Contain(nameof(UpdatePoiCommand.Longitude));
    }

    [Fact]
    public void Validate_WithNullIndoorOutdoor_HasIndoorOutdoorError()
    {
        ErrorsFor(ValidCommand() with { IndoorOutdoor = null })
            .Should().Contain(nameof(UpdatePoiCommand.IndoorOutdoor));
    }

    [Fact]
    public void Validate_WithUndefinedIndoorOutdoor_HasIndoorOutdoorError()
    {
        ErrorsFor(ValidCommand() with { IndoorOutdoor = (IndoorOutdoorType)99 })
            .Should().Contain(nameof(UpdatePoiCommand.IndoorOutdoor));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(null)]
    public void Validate_WithMissingOrNonPositiveDuration_HasDurationError(int? duration)
    {
        ErrorsFor(ValidCommand() with { AverageVisitDurationMinutes = duration })
            .Should().Contain(nameof(UpdatePoiCommand.AverageVisitDurationMinutes));
    }

    [Fact]
    public void Validate_WithNullHasShelter_HasHasShelterError()
    {
        ErrorsFor(ValidCommand() with { HasShelter = null })
            .Should().Contain(nameof(UpdatePoiCommand.HasShelter));
    }

    [Fact]
    public void Validate_WithNullTagIds_HasTagIdsError()
    {
        ErrorsFor(ValidCommand() with { TagIds = null })
            .Should().Contain(nameof(UpdatePoiCommand.TagIds));
    }

    [Theory]
    [InlineData(new[] { 0 })]
    [InlineData(new[] { -1 })]
    [InlineData(new[] { 1, 1 })]
    public void Validate_WithInvalidTagIds_HasTagIdsError(int[] tagIds)
    {
        ErrorsFor(ValidCommand() with { TagIds = tagIds })
            .Should().Contain(error => error.StartsWith(nameof(UpdatePoiCommand.TagIds)));
    }

    [Fact]
    public void Validate_WithNullOpeningHours_HasOpeningHoursError()
    {
        ErrorsFor(ValidCommand() with { OpeningHours = null })
            .Should().Contain(nameof(UpdatePoiCommand.OpeningHours));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(7)]
    public void Validate_WithDayOfWeekOutsideSundayZeroRange_HasDayOfWeekError(int dayOfWeek)
    {
        var command = ValidCommand() with
        {
            OpeningHours = [OpenDay(dayOfWeek, new TimeOnly(8, 0), new TimeOnly(17, 0))],
        };

        ErrorsFor(command).Should().Contain("OpeningHours[0].DayOfWeek");
    }

    [Theory]
    [MemberData(nameof(OpenDaysWithMissingTime))]
    public void Validate_WithOpenDayMissingOpenOrCloseTime_HasOpeningHourError(
        CreatePoiOpeningHourInput openingHour)
    {
        var command = ValidCommand() with { OpeningHours = [openingHour] };

        ErrorsFor(command).Should().Contain("OpeningHours[0]");
    }

    public static TheoryData<CreatePoiOpeningHourInput> OpenDaysWithMissingTime =>
        new()
        {
            OpenDay(1, null, new TimeOnly(17, 0)),
            OpenDay(1, new TimeOnly(8, 0), null),
        };

    [Fact]
    public void Validate_WithNullDayOfWeek_HasOpeningHoursError()
    {
        var command = ValidCommand() with
        {
            OpeningHours = [new CreatePoiOpeningHourInput(null, new TimeOnly(8, 0), new TimeOnly(17, 0), false)],
        };

        ErrorsFor(command).Should().Contain(error => error.StartsWith(nameof(UpdatePoiCommand.OpeningHours)));
    }

    [Fact]
    public void Validate_WithTwoEntriesForTheSameDay_HasOpeningHoursError()
    {
        var command = ValidCommand() with
        {
            OpeningHours =
            [
                OpenDay(1, new TimeOnly(8, 0), new TimeOnly(17, 0)),
                OpenDay(1, new TimeOnly(9, 0), new TimeOnly(18, 0)),
            ],
        };

        ErrorsFor(command).Should().Contain(nameof(UpdatePoiCommand.OpeningHours));
    }

    [Theory]
    [InlineData(17, 8)]
    [InlineData(8, 8)]
    public void Validate_WithOpenTimeNotBeforeCloseTime_HasOpeningHoursError(int openHour, int closeHour)
    {
        var command = ValidCommand() with
        {
            OpeningHours = [OpenDay(1, new TimeOnly(openHour, 0), new TimeOnly(closeHour, 0))],
        };

        ErrorsFor(command).Should().Contain(error => error.StartsWith(nameof(UpdatePoiCommand.OpeningHours)));
    }

    [Fact]
    public void Validate_WithTimesOnClosedDay_HasOpeningHoursError()
    {
        var command = ValidCommand() with
        {
            OpeningHours = [new CreatePoiOpeningHourInput(0, new TimeOnly(8, 0), new TimeOnly(17, 0), true)],
        };

        ErrorsFor(command).Should().Contain(error => error.StartsWith(nameof(UpdatePoiCommand.OpeningHours)));
    }

    [Fact]
    public void Validate_WithNullExpectedUpdatedAtUtc_HasExpectedUpdatedAtUtcError()
    {
        ErrorsFor(ValidCommand() with { ExpectedUpdatedAtUtc = null })
            .Should().Contain(nameof(UpdatePoiCommand.ExpectedUpdatedAtUtc));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_WithNonPositivePoiId_HasPoiIdError(long poiId)
    {
        ErrorsFor(ValidCommand() with { PoiId = poiId })
            .Should().Contain(nameof(UpdatePoiCommand.PoiId));
    }

    [Fact]
    public void Validate_WithTokenLongerThan64Characters_HasTokenError()
    {
        ErrorsFor(ValidCommand() with { ReferenceSnapshotToken = new string('a', 65) })
            .Should().Contain(nameof(UpdatePoiCommand.ReferenceSnapshotToken));
    }

    [Fact]
    public void Validate_WithTokenOf64Characters_HasNoErrors()
    {
        var command = ValidCommand() with { ReferenceSnapshotToken = new string('a', 64) };

        _validator.Validate(command).IsValid.Should().BeTrue();
    }

    private IReadOnlyList<string> ErrorsFor(UpdatePoiCommand command) =>
        _validator.Validate(command).Errors.Select(error => error.PropertyName).ToList();

    private static CreatePoiOpeningHourInput OpenDay(int day, TimeOnly? open, TimeOnly? close) =>
        new(day, open, close, IsClosed: false);

    private static UpdatePoiCommand ValidCommand() =>
        new(
            Name: "My Khe Beach",
            CategoryId: 3,
            Latitude: 16.061234m,
            Longitude: 108.247654m,
            Address: "Vo Nguyen Giap, Da Nang",
            Description: "Long sandy beach.",
            IndoorOutdoor: IndoorOutdoorType.Outdoor,
            AverageVisitDurationMinutes: 90,
            HasShelter: false,
            OpeningHours: [OpenDay(1, new TimeOnly(8, 0), new TimeOnly(18, 0))],
            TagIds: [1, 4],
            ExpectedUpdatedAtUtc: new DateTimeOffset(2026, 11, 20, 9, 15, 30, TimeSpan.Zero))
        {
            PoiId = 7,
        };
}