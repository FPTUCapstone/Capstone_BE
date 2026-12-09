using FluentAssertions;

using TripMate.Application.Features.Scheduling.Create;
using TripMate.Application.Features.Scheduling.Preview;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Preview;

public sealed class PreviewSchedulingRequestQueryValidatorTests
{
    private readonly FakeDateTimeProvider _clock = new() { UtcNow = new DateTimeOffset(2026, 10, 19, 0, 0, 0, TimeSpan.Zero) };

    [Fact]
    public void ValidRequest_Passes()
    {
        Validate(Command()).IsValid.Should().BeTrue();
    }

    /// <summary>The analyzer does not cap the places (it tries subsets), so the cap is the validator's.</summary>
    [Fact]
    public void MoreThanSixChosenPlaces_AreRefused()
    {
        var result = Validate(Command() with { MandatoryPoiIds = [1, 2, 3, 4, 5, 6, 7] });

        result.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(nameof(CreateSchedulingRequestCommand.MandatoryPoiIds));
        Validate(Command() with { MandatoryPoiIds = [1, 2, 3, 4, 5, 6] }).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData(SchedulingRequest.MinAvailableMinutes - 1, false)]
    [InlineData(SchedulingRequest.MinAvailableMinutes, true)]
    [InlineData(SchedulingRequest.MaxNewTripMinutes, true)]
    [InlineData(SchedulingRequest.MaxNewTripMinutes + 1, false)]
    public void WindowOutsideSixtyToNineHundredSixtyMinutes_IsRefused(int minutes, bool valid)
    {
        var result = Validate(Command() with { AvailableMinutes = minutes });

        result.IsValid.Should().Be(valid);
        if (!valid)
        {
            result.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(nameof(CreateSchedulingRequestCommand.AvailableMinutes));
        }
    }

    [Fact]
    public void ErrorsAreTheOnesCreationGives()
    {
        var command = Command() with
        {
            StartAt = new DateTimeOffset(2026, 10, 18, 8, 0, 0, TimeSpan.FromHours(7)),
            TimeZoneId = "Asia/Ho_Chi_Minh",
            MandatoryPoiIds = [1, 1],
            StartLatitude = 91m,
        };

        var preview = Validate(command).Errors.Select(error => (error.PropertyName, error.ErrorMessage)).Order().ToArray();
        var creation = new CreateSchedulingRequestCommandValidator(_clock).Validate(command)
            .Errors.Select(error => (error.PropertyName, error.ErrorMessage)).Order().ToArray();

        preview.Should().NotBeEmpty().And.Equal(creation);
    }

    private FluentValidation.Results.ValidationResult Validate(CreateSchedulingRequestCommand command) =>
        new PreviewSchedulingRequestQueryValidator(_clock).Validate(new PreviewSchedulingRequestQuery(command));

    private static CreateSchedulingRequestCommand Command() =>
        new(
            TravelerUserId: 42,
            IdempotencyKey: Guid.NewGuid(),
            StartAt: new DateTimeOffset(2026, 10, 20, 8, 0, 0, TimeSpan.FromHours(7)),
            TimeZoneId: "Asia/Ho_Chi_Minh",
            StartLatitude: 16.0544m,
            StartLongitude: 108.2022m,
            ExplorationLatitude: 16.0471m,
            ExplorationLongitude: 108.2068m,
            EndPoiId: null,
            ReturnToStart: true,
            AvailableMinutes: 480,
            TransportMode: TransportMode.Motorbike,
            SearchRadiusKm: 10m,
            BudgetVnd: null,
            MandatoryPoiIds: [1, 2],
            RestPreference: RestPreference.Auto);
}