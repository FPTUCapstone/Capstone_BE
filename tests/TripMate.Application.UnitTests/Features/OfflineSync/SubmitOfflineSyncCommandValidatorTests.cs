using FluentAssertions;

using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.OfflineSync.Submit;

namespace TripMate.Application.UnitTests.Features.OfflineSync;

public sealed class SubmitOfflineSyncCommandValidatorTests
{
    private static readonly OfflineSyncRecordInput OneRecord = new(
        "r-0001", OfflineSyncRecordTypes.Departed, new DateTimeOffset(2026, 10, 20, 3, 0, 0, TimeSpan.Zero), 1, null, null, null);

    private readonly SubmitOfflineSyncCommandValidator _validator = new();

    [Fact]
    public void AWellFormedCommand_IsValid()
    {
        _validator.Validate(Command()).IsValid.Should().BeTrue();
    }

    [Fact]
    public void NonPositiveIdentifiers_AreInvalid()
    {
        _validator.Validate(Command() with { SessionId = 0 }).IsValid.Should().BeFalse();
        _validator.Validate(Command() with { TravelerUserId = 0 }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void AnEmptyBatchId_IsInvalid()
    {
        _validator.Validate(Command() with { BatchId = Guid.Empty }).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankDeviceId_IsInvalid(string? deviceId)
    {
        _validator.Validate(Command() with { DeviceId = deviceId }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ADeviceIdOverOneHundredFiftyCharacters_IsInvalid()
    {
        _validator.Validate(Command() with { DeviceId = new string('d', 150) }).IsValid.Should().BeTrue();
        _validator.Validate(Command() with { DeviceId = new string('d', 151) }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void AnEmptyOrMissingRecordList_IsInvalid()
    {
        _validator.Validate(Command() with { Records = [] }).IsValid.Should().BeFalse();
        _validator.Validate(Command() with { Records = null }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TheBatchSizeLimitIsNotAValidationRuleSoTheDocumentedErrorCodeIsReturned()
    {
        // offline_sync.batch_too_large comes from the handler (it needs OfflineSyncOptions); the validator
        // must not turn an oversized batch into a generic 400.
        var oversized = Enumerable.Repeat(OneRecord, 5000).ToArray();

        _validator.Validate(Command() with { Records = oversized }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ARecordWithABadLocalVersionDoesNotInvalidateTheCommand()
    {
        var bad = OneRecord with { LocalVersion = 0 };

        _validator.Validate(Command() with { Records = [OneRecord, bad] }).IsValid.Should().BeTrue();
    }

    private static SubmitOfflineSyncCommand Command() =>
        new(
            SessionId: 5,
            TravelerUserId: 7,
            BatchId: Guid.Parse("6f1c2a38-0d5e-4a39-9b44-1b2f6a9e0c11"),
            DeviceId: "android-3f9c",
            Records: [OneRecord]);
}