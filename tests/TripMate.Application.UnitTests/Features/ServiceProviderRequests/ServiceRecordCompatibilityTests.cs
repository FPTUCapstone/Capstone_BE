using System.Text.Json;

using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

/// <summary>
/// The service record has no schema change: everything new lives in <c>fulfilment_json</c>. These tests pin both
/// directions of compatibility so the release needs no coordinated migration and an application rollback loses nothing.
/// </summary>
public class ServiceRecordCompatibilityTests
{
    /// <summary>The record shape on develop before this change (BE#354).</summary>
    private sealed record ServiceUseBeforeThisRelease(bool Vehicle, decimal Security, decimal Balance, string Stage,
        List<ServiceEntry> Entries, decimal Deduction = 0, string? Issue = null, string? Delivery = null);

    private const string RecordFromProduction =
        """{"Vehicle":true,"Security":500000,"Balance":200000,"Stage":"Active","Entries":[{"Action":"start","Role":"provider","At":"2026-12-18T05:00:00+00:00","Note":"Biên bản 01","Amount":700000}],"Deduction":0,"Issue":null,"Delivery":null}""";

    [Fact]
    public void A_record_written_before_this_release_reads_with_defaults_for_every_new_field()
    {
        var use = JsonSerializer.Deserialize<ServiceUse>(RecordFromProduction)!;
        use.Stage.Should().Be("Active");
        use.Entries.Should().ContainSingle();
        use.Restaurant.Should().BeFalse();
        use.Lines.Should().BeNull();
        use.Due.Should().Be(0);
        use.Changes.Should().BeNull();
        use.Suggested.Should().BeNull();
        use.HoldMinutes.Should().Be(15);
    }

    [Fact]
    public void After_an_application_rollback_the_previous_version_still_reads_new_records()
    {
        var provider = ServiceProvider.Create("Quán", CommercialService.CategoryRestaurant, ServiceProvider.StatusActive, "q@uat.test", "0905111222");
        var service = CommercialService.Create(provider, CommercialService.CategoryRestaurant, "Bàn", 200_000,
            CommercialService.PriceUnitPerPerson, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, DateTimeOffset.UtcNow);
        var start = DateTimeOffset.UtcNow.AddDays(3);
        var booking = ServiceBooking.CreatePendingRequest(1, 2, start, start.AddHours(2), 4, 800_000, DateTimeOffset.UtcNow);
        booking.PlanUse(service);
        booking.TryAccept(3, DateTimeOffset.UtcNow).Should().BeTrue();
        booking.ProposeChange("traveler", DateTimeOffset.UtcNow, start, start.AddHours(3), 4, 2, "Bàn", 800_000, "Ngồi lâu hơn")
            .Should().BeNull();

        var old = JsonSerializer.Deserialize<ServiceUseBeforeThisRelease>(booking.FulfilmentJson!)!;
        old.Stage.Should().Be("Ready");
        old.Security.Should().Be(0);
        old.Balance.Should().Be(800_000);
        booking.ReadUse()!.Changes.Should().ContainSingle("the new data stays in the column for the next deployment");
    }
}
