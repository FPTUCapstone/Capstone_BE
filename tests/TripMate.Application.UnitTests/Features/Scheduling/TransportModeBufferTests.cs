using FluentAssertions;

using Microsoft.Extensions.Configuration;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// UC-10 D2 (2026-12-22): the spare minutes of a leg follow the transport mode. Walking needs no parking, a car needs
/// more than a motorbike. The base stays the admin buffer.
/// </summary>
public sealed class TransportModeBufferTests
{
    private static readonly SchedulingGenerationOptions Configured = new()
    {
        TransitionBufferMinutes = 10,
        FinalReturnBufferMinutes = 15,
        WalkingBufferMinutes = 5,
        CarParkingExtraMinutes = 5,
    };

    [Theory]
    [InlineData(TransportMode.Walking, 5, 5)]
    [InlineData(TransportMode.Motorbike, 10, 15)]
    [InlineData(TransportMode.Car, 15, 20)]
    public void ForTransportMode_AdjustsBothBuffers(TransportMode mode, int transition, int finalReturn)
    {
        var options = Configured.ForTransportMode(mode);

        options.TransitionBufferMinutes.Should().Be(transition);
        options.FinalReturnBufferMinutes.Should().Be(finalReturn);
    }

    [Theory]
    [InlineData(TransportMode.Walking)]
    [InlineData(TransportMode.Motorbike)]
    [InlineData(TransportMode.Car)]
    public void ForTransportMode_WithDefaults_KeepsTodaysBuffers(TransportMode mode)
    {
        var options = new SchedulingGenerationOptions().ForTransportMode(mode);

        options.TransitionBufferMinutes.Should().Be(10);
        options.FinalReturnBufferMinutes.Should().Be(15);
    }

    [Fact]
    public void ForTransportMode_WalkingNeverRaisesASmallerBuffer()
    {
        var options = new SchedulingGenerationOptions { TransitionBufferMinutes = 3, WalkingBufferMinutes = 5 }
            .ForTransportMode(TransportMode.Walking);

        options.TransitionBufferMinutes.Should().Be(3);
    }

    [Fact]
    public void ForTransportMode_AppliedTwice_AddsTheCarExtraOnce()
    {
        var options = Configured.ForTransportMode(TransportMode.Car).ForTransportMode(TransportMode.Car);

        options.TransitionBufferMinutes.Should().Be(15);
        options.FinalReturnBufferMinutes.Should().Be(20);
    }

    [Fact]
    public void Copies_KeepEveryOtherOption()
    {
        var source = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            MaxMatrixCandidates = 12,
            FillCorridorKm = 3.5,
            WalkingBufferMinutes = 4,
            CarParkingExtraMinutes = 6,
            Traffic = new TrafficOptions
            {
                Enabled = true,
                Periods = [new TrafficPeriod { Days = [1], From = new TimeOnly(7, 0), To = new TimeOnly(8, 0), Factor = 1.2m }],
            },
        };

        var byMode = source.ForTransportMode(TransportMode.Motorbike);
        var trial = source.ForTrialRuns();

        byMode.SolverMode.Should().Be(SchedulingSolverMode.Csp);
        byMode.MaxMatrixCandidates.Should().Be(12);
        byMode.FillCorridorKm.Should().Be(3.5);
        byMode.Traffic.Should().BeSameAs(source.Traffic);
        trial.SolverMode.Should().Be(SchedulingSolverMode.Heuristic);
        trial.WalkingBufferMinutes.Should().Be(4);
        trial.CarParkingExtraMinutes.Should().Be(6);
        trial.Traffic.Should().BeSameAs(source.Traffic);
    }

    [Fact]
    public void Bind_ReadsTheModeBuffers()
    {
        var options = Bind(new Dictionary<string, string?>
        {
            ["WalkingBufferMinutes"] = "5",
            ["CarParkingExtraMinutes"] = "5",
        });

        options.WalkingBufferMinutes.Should().Be(5);
        options.CarParkingExtraMinutes.Should().Be(5);
    }

    [Fact]
    public void Bind_EmptyWalkingBuffer_TurnsItOff()
    {
        var options = Bind(new Dictionary<string, string?> { ["WalkingBufferMinutes"] = string.Empty });

        options.WalkingBufferMinutes.Should().BeNull();
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(null, -1)]
    public void Validator_RejectsNegativeModeBuffers(int? walking, int carExtra)
    {
        var options = new SchedulingGenerationOptions { WalkingBufferMinutes = walking, CarParkingExtraMinutes = carExtra };

        new SchedulingGenerationOptionsValidator().Validate(null, options).Failed.Should().BeTrue();
    }

    private static SchedulingGenerationOptions Bind(Dictionary<string, string?> values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(
                pair => $"{SchedulingGenerationOptions.SectionName}:{pair.Key}",
                pair => pair.Value))
            .Build()
            .GetSection(SchedulingGenerationOptions.SectionName)
            .Get<SchedulingGenerationOptions>()!;
}