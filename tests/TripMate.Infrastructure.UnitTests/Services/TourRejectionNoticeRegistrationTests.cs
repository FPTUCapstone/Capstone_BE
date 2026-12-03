using FluentAssertions;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using TripMate.Infrastructure.Services;

namespace TripMate.Infrastructure.UnitTests.Services;

public sealed class TourRejectionNoticeRegistrationTests
{
    [Fact]
    public void AddInfrastructure_RegistersTheRejectionNoticeProcessorAndItsWorker()
    {
        var services = new ServiceCollection();
        services.AddInfrastructure(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "Server=unused;Database=unused;",
            })
            .Build());

        // Without the worker the notices are only ever queued, and no other test would notice.
        services.Should().Contain(descriptor =>
            descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType == typeof(TourRejectionNoticeDeliveryBackgroundService));
        services.Should().Contain(descriptor =>
            descriptor.ServiceType == typeof(TourRejectionNoticeDeliveryProcessor)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
    }
}