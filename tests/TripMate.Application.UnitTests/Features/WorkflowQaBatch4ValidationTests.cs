using FluentAssertions;

using TripMate.Application.Features.AccountProvisioning;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.Routes;
using TripMate.Application.Features.Tours.Search;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features;

public sealed class WorkflowQaBatch4ValidationTests
{
    [Fact]
    public void CreatePoiValidator_RejectsVisitDurationAbove24HoursAndMoreThan20Tags()
    {
        var validator = new CreatePoiCommandValidator();
        var baseCmd = new CreatePoiCommand(
            Name: "Dragon Bridge",
            CategoryId: 1,
            Latitude: 16.061m,
            Longitude: 108.227m,
            Address: "Da Nang",
            Description: "Iconic bridge",
            IndoorOutdoor: IndoorOutdoorType.Outdoor,
            AverageVisitDurationMinutes: 60,
            TagIds: [1, 2],
            OpeningHours: null);

        validator.Validate(baseCmd).IsValid.Should().BeTrue();
        validator.Validate(baseCmd with { AverageVisitDurationMinutes = 1_441 }).IsValid.Should().BeFalse();
        validator.Validate(baseCmd with { TagIds = Enumerable.Range(1, 21).ToList() }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void CreateRouteValidator_RejectsEstimatedDurationAbove14400Minutes()
    {
        var validator = new CreateRouteCommandValidator();
        var command = new CreateRouteCommand
        {
            FromPoiId = 1,
            ToPoiId = 2,
            DistanceKm = 12.5m,
            EstimatedDurationMinutes = 14_401,
            TransportMode = nameof(TransportMode.Car),
            RouteNote = null,
            IdempotencyKey = Guid.NewGuid(),
        };

        validator.Validate(command).IsValid.Should().BeFalse();
        validator.Validate(command with { EstimatedDurationMinutes = 14_400 }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void AccountProvisioningValidators_RejectInvalidPhoneAndDuplicateLinkedPois()
    {
        var staffValidator = new CreateStaffAccountValidator();
        staffValidator.Validate(new CreateStaffAccountCommand("Staff A", "staff@tripmate.vn", "not-a-phone")).IsValid.Should().BeFalse();
        staffValidator.Validate(new CreateStaffAccountCommand("Staff A", "staff@tripmate.vn", "0901234567")).IsValid.Should().BeTrue();
        staffValidator.Validate(new CreateStaffAccountCommand("Staff A", "staff@tripmate.vn", "+84901234567")).IsValid.Should().BeTrue();

        var providerValidator = new CreateServiceProviderAccountValidator();
        providerValidator.Validate(new CreateServiceProviderAccountCommand(
            "Owner A", "owner@tripmate.vn", "abc123", "Hotel A", "Hotel", [1])).IsValid.Should().BeFalse();
        providerValidator.Validate(new CreateServiceProviderAccountCommand(
            "Owner A", "owner@tripmate.vn", "0901234567", "Hotel A", "Hotel", Enumerable.Range(1, 51).Select(i => (long)i).ToList())).IsValid.Should().BeFalse();
        providerValidator.Validate(new CreateServiceProviderAccountCommand(
            "Owner A", "owner@tripmate.vn", "0901234567", "Hotel A", "Hotel", [1, 2])).IsValid.Should().BeTrue();
    }

    [Fact]
    public void SearchToursValidator_RejectsDurationDaysAbove365()
    {
        var validator = new SearchToursQueryValidator();

        validator.Validate(new SearchToursQuery(DurationDays: 366)).IsValid.Should().BeFalse();
        validator.Validate(new SearchToursQuery(DurationDays: 365)).IsValid.Should().BeTrue();
    }
}
