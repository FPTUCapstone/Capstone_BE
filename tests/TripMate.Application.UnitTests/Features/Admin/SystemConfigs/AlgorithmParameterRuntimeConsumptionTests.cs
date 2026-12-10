using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;

using Xunit;

namespace TripMate.Application.UnitTests.Features.Admin.SystemConfigs;

public sealed class AlgorithmParameterRuntimeConsumptionTests
{
    [Fact]
    public void RouteDurationMatrix_ScaleDurations_ScalesNonZeroTravelMinutesProportionally()
    {
        var matrix = RouteDurationMatrix.Create(new[,]
        {
            { 0, 20, 10 },
            { 20, 0, 30 },
            { 10, 30, 0 },
        });

        // Doubling motorbike speed from 30 km/h to 60 km/h -> factor = 0.5
        var faster = CreateSchedulingRequestCommandHandler.ScaleDurations(matrix, 30d / 60d);

        faster.GetMinutes(0, 0).Should().Be(0);
        faster.GetMinutes(0, 1).Should().Be(10);
        faster.GetMinutes(0, 2).Should().Be(5);
        faster.GetMinutes(1, 2).Should().Be(15);
    }
}
