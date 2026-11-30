using FluentAssertions;

using TripMate.Application.Features.OfflineSync.Common;

namespace TripMate.Application.UnitTests.Features.OfflineSync;

public sealed class OfflineSyncOptionsValidatorTests
{
    private readonly OfflineSyncOptionsValidator _validator = new();

    [Fact]
    public void Defaults_AreValidAndAllowFiveHundredRecordsPerBatch()
    {
        var options = new OfflineSyncOptions();

        options.MaxRecordsPerBatch.Should().Be(500);
        OfflineSyncOptions.SectionName.Should().Be("OfflineSync");
        _validator.Validate(null, options).Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(500)]
    [InlineData(2000)]
    public void MaxRecordsPerBatch_InsideTheBounds_IsValid(int value)
    {
        var result = _validator.Validate(null, new OfflineSyncOptions { MaxRecordsPerBatch = value });

        result.Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2001)]
    public void MaxRecordsPerBatch_OutsideTheBounds_FailsStartUpValidation(int value)
    {
        var result = _validator.Validate(null, new OfflineSyncOptions { MaxRecordsPerBatch = value });

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle().Which.Should().Contain(nameof(OfflineSyncOptions.MaxRecordsPerBatch));
    }
}