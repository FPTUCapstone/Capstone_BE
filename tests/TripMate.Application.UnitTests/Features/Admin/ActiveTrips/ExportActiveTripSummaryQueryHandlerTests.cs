using System.Text;

using FluentAssertions;

using MediatR;

using Moq;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.ActiveTrips.Export;
using TripMate.Application.Features.Admin.ActiveTrips.GetDetails;

using Xunit;

namespace TripMate.Application.UnitTests.Features.Admin.ActiveTrips;

public sealed class ExportActiveTripSummaryQueryHandlerTests
{
    [Fact]
    public async Task Handle_WhenTripExists_ReturnsCsvWithHeaderItineraryAndIncidents()
    {
        var detail = new ActiveTripDetailDto(
            TripId: "42",
            TripCode: "TRIP-42",
            TripType: "Tour",
            CurrentState: "Interrupted",
            GroupOrTraveler: "Da Nang Group",
            Destination: "Hoi An",
            StartedAtUtc: DateTimeOffset.Parse("2026-09-25T17:00:00Z"),
            LastSyncedAtUtc: DateTimeOffset.Parse("2026-09-26T03:12:44Z"),
            CurrentDay: 2,
            Members: 4,
            OpenAlerts: 1,
            GroupPanel: null,
            CurrentLocation: null,
            ItineraryProgress:
            [
                new ItineraryProgressItemDto("901", 1, "17", "My Khe Beach", "Visit", "Visited",
                    DateTimeOffset.Parse("2026-09-26T02:00:00Z"), DateTimeOffset.Parse("2026-09-26T04:00:00Z"), 120),
            ],
            StateHistory: [],
            Incidents:
            [
                new TripIncidentDto("77", "SevereWeather", "Heavy rain", DateTimeOffset.Parse("2026-09-26T02:55:10Z"), null,
                    new WeatherEventDto("HeavyRain", "Severe", "Da Nang", DateTimeOffset.Parse("2026-09-26T02:00:00Z"), null)),
            ],
            ReroutingEvents:
            [
                new TripReroutingEventDto("31", "77", "Proposed", DateTimeOffset.Parse("2026-09-26T02:56:00Z"), null, true),
            ],
            LocationTrail: [])
        {
            Booking = new ActiveTripBookingDto("BK-58", "Confirmed", "Paid"),
        };

        var sender = new Mock<ISender>(MockBehavior.Strict);
        sender.Setup(s => s.Send(new GetActiveTripDetailsQuery(42), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(detail));

        var handler = new ExportActiveTripSummaryQueryHandler(sender.Object);
        var result = await handler.Handle(new ExportActiveTripSummaryQuery(42), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.FileName.Should().Be("trip-summary-TRIP-42.csv");
        result.Value.ContentType.Should().Be("text/csv; charset=utf-8");

        var csv = Encoding.UTF8.GetString(result.Value.Content);
        csv.Should().Contain("[Trip Header]").And.Contain("TRIP-42").And.Contain("BK-58");
        csv.Should().Contain("[Itinerary Progress]").And.Contain("My Khe Beach");
        csv.Should().Contain("[Alert & Incident History]").And.Contain("SevereWeather").And.Contain("Proposed");
    }

    [Fact]
    public async Task Handle_WhenDetailQueryFails_PropagatesFailure()
    {
        var sender = new Mock<ISender>(MockBehavior.Strict);
        sender.Setup(s => s.Send(new GetActiveTripDetailsQuery(99), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<ActiveTripDetailDto>("active_trip.not_found", "Not found"));

        var handler = new ExportActiveTripSummaryQueryHandler(sender.Object);
        var result = await handler.Handle(new ExportActiveTripSummaryQuery(99), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("active_trip.not_found");
    }
}
