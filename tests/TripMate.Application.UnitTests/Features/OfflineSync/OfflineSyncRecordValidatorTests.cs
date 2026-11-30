using FluentAssertions;

using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.OfflineSync.Submit;

namespace TripMate.Application.UnitTests.Features.OfflineSync;

/// <summary>Spec 3.2 checks 1-4, applied to one record without any I/O.</summary>
public sealed class OfflineSyncRecordValidatorTests
{
    private static readonly DateTimeOffset StartedAtUtc = new(2026, 10, 20, 1, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NowUtc = StartedAtUtc.AddHours(8);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    [Theory]
    [InlineData(OfflineSyncRecordTypes.GpsPoint)]
    [InlineData(OfflineSyncRecordTypes.ItemReached)]
    [InlineData(OfflineSyncRecordTypes.ItemSkipped)]
    [InlineData(OfflineSyncRecordTypes.Departed)]
    [InlineData(OfflineSyncRecordTypes.Finished)]
    public void ACompleteRecordOfEverySupportedKind_IsValid(string type)
    {
        Validate(Record(type)).Should().BeNull();
    }

    [Theory]
    [InlineData("CheckIn")]
    [InlineData("Note")]
    [InlineData("Photo")]
    [InlineData("ActivityCompleted")]
    [InlineData("gpspoint")]
    [InlineData("")]
    [InlineData(null)]
    public void AnUnsupportedType_IsRejected(string? type)
    {
        Validate(Record(OfflineSyncRecordTypes.GpsPoint) with { Type = type })
            .Should().Be(OfflineSyncReasonCodes.UnsupportedRecordType);
    }

    [Fact]
    public void TheTypeCheckComesBeforeEverythingElse()
    {
        var record = Record(OfflineSyncRecordTypes.GpsPoint) with
        {
            Type = "Note",
            CapturedAtUtc = null,
            ClientRecordId = null,
        };

        Validate(record).Should().Be(OfflineSyncReasonCodes.UnsupportedRecordType);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankClientRecordId_IsIncompleteAndNotKeyed(string? clientRecordId)
    {
        var record = Record(OfflineSyncRecordTypes.ItemReached) with { ClientRecordId = clientRecordId };

        Validate(record).Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
        OfflineSyncRecordValidator.IsKeyed(record).Should().BeFalse();
    }

    [Fact]
    public void AClientRecordIdOfOneHundredCharactersIsKeyedAndOneHundredAndOneIsNot()
    {
        var accepted = Record(OfflineSyncRecordTypes.ItemReached) with { ClientRecordId = new string('x', 100) };
        var tooLong = Record(OfflineSyncRecordTypes.ItemReached) with { ClientRecordId = new string('x', 101) };

        Validate(accepted).Should().BeNull();
        OfflineSyncRecordValidator.IsKeyed(accepted).Should().BeTrue();
        Validate(tooLong).Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
        OfflineSyncRecordValidator.IsKeyed(tooLong).Should().BeFalse();
    }

    [Fact]
    public void AMissingCapturedTime_IsIncomplete()
    {
        Validate(Record(OfflineSyncRecordTypes.Departed) with { CapturedAtUtc = null })
            .Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
    }

    [Fact]
    public void ANonUtcCapturedTime_IsIncomplete()
    {
        var local = (NowUtc - TimeSpan.FromHours(1)).ToOffset(TimeSpan.FromHours(7));

        Validate(Record(OfflineSyncRecordTypes.Departed) with { CapturedAtUtc = local })
            .Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
    }

    [Theory]
    [InlineData(OfflineSyncRecordTypes.ItemReached)]
    [InlineData(OfflineSyncRecordTypes.ItemSkipped)]
    public void AReachOrSkipWithoutAPositiveItemId_IsIncomplete(string type)
    {
        Validate(Record(type) with { ItemId = null }).Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
        Validate(Record(type) with { ItemId = 0 }).Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
        Validate(Record(type) with { ItemId = -4 }).Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
    }

    [Theory]
    [InlineData(OfflineSyncRecordTypes.Departed)]
    [InlineData(OfflineSyncRecordTypes.Finished)]
    public void ADepartOrFinishNeedsNoItemId(string type)
    {
        Validate(Record(type) with { ItemId = null }).Should().BeNull();
    }

    [Fact]
    public void AGpsPointWithoutBothCoordinates_IsIncomplete()
    {
        var gps = Record(OfflineSyncRecordTypes.GpsPoint);

        Validate(gps with { Latitude = null }).Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
        Validate(gps with { Longitude = null }).Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
    }

    [Theory]
    [InlineData(-90.0, -180.0)]
    [InlineData(90.0, 180.0)]
    [InlineData(0.0, 0.0)]
    public void GpsCoordinatesOnTheBoundaries_AreValid(double latitude, double longitude)
    {
        Validate(Record(OfflineSyncRecordTypes.GpsPoint) with { Latitude = (decimal)latitude, Longitude = (decimal)longitude })
            .Should().BeNull();
    }

    [Theory]
    [InlineData(90.000001, 0.0)]
    [InlineData(-90.000001, 0.0)]
    [InlineData(0.0, 180.000001)]
    [InlineData(0.0, -180.000001)]
    public void GpsCoordinatesOutOfRange_AreInvalidCoordinates(double latitude, double longitude)
    {
        Validate(Record(OfflineSyncRecordTypes.GpsPoint) with { Latitude = (decimal)latitude, Longitude = (decimal)longitude })
            .Should().Be(OfflineSyncReasonCodes.InvalidCoordinates);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ALocalVersionBelowOne_IsAnIncompleteRecordNotARequestError(int localVersion)
    {
        Validate(Record(OfflineSyncRecordTypes.ItemReached) with { LocalVersion = localVersion })
            .Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public void ALocalVersionOfOneOrMore_IsValid(int localVersion)
    {
        Validate(Record(OfflineSyncRecordTypes.ItemReached) with { LocalVersion = localVersion })
            .Should().BeNull();
    }

    [Fact]
    public void ACapturedTimeExactlyAtTheToleranceIsAcceptedAndOneTickBeyondIsInTheFuture()
    {
        var atLimit = Record(OfflineSyncRecordTypes.Departed) with { CapturedAtUtc = NowUtc + Tolerance };
        var beyond = Record(OfflineSyncRecordTypes.Departed) with { CapturedAtUtc = NowUtc + Tolerance + TimeSpan.FromTicks(1) };

        Validate(atLimit).Should().BeNull();
        Validate(beyond).Should().Be(OfflineSyncReasonCodes.CapturedInFuture);
    }

    [Fact]
    public void ACapturedTimeExactlyAtStartMinusToleranceIsAcceptedAndOneTickBeforeIsRejected()
    {
        var atLimit = Record(OfflineSyncRecordTypes.GpsPoint) with { CapturedAtUtc = StartedAtUtc - Tolerance };
        var before = Record(OfflineSyncRecordTypes.GpsPoint) with { CapturedAtUtc = StartedAtUtc - Tolerance - TimeSpan.FromTicks(1) };

        Validate(atLimit).Should().BeNull();
        Validate(before).Should().Be(OfflineSyncReasonCodes.CapturedBeforeSessionStart);
    }

    [Theory]
    [InlineData(OfflineSyncRecordTypes.GpsPoint)]
    [InlineData(OfflineSyncRecordTypes.ItemReached)]
    [InlineData(OfflineSyncRecordTypes.Departed)]
    public void TheStartCheckAppliesToEveryKind(string type)
    {
        Validate(Record(type) with { CapturedAtUtc = StartedAtUtc.AddHours(-1) })
            .Should().Be(OfflineSyncReasonCodes.CapturedBeforeSessionStart);
    }

    [Fact]
    public void IncompleteComesBeforeInvalidCoordinatesAndBeforeTheTimeChecks()
    {
        var incompleteAndFuture = Record(OfflineSyncRecordTypes.GpsPoint) with
        {
            Latitude = null,
            CapturedAtUtc = NowUtc.AddDays(1),
        };
        var badCoordinatesAndFuture = Record(OfflineSyncRecordTypes.GpsPoint) with
        {
            Latitude = 95m,
            CapturedAtUtc = NowUtc.AddDays(1),
        };

        Validate(incompleteAndFuture).Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
        Validate(badCoordinatesAndFuture).Should().Be(OfflineSyncReasonCodes.InvalidCoordinates);
    }

    [Fact]
    public void TheFutureCheckComesBeforeTheStartCheck()
    {
        // A session cannot start in the future, so this only proves the documented order is deterministic.
        var record = Record(OfflineSyncRecordTypes.Departed) with { CapturedAtUtc = NowUtc.AddDays(1) };

        Validate(record).Should().Be(OfflineSyncReasonCodes.CapturedInFuture);
    }

    private static string? Validate(OfflineSyncRecordInput record) =>
        OfflineSyncRecordValidator.Validate(record, StartedAtUtc, NowUtc, Tolerance);

    private static OfflineSyncRecordInput Record(string type) =>
        new(
            ClientRecordId: "r-0001",
            Type: type,
            CapturedAtUtc: NowUtc.AddHours(-2),
            LocalVersion: 1,
            ItemId: type is OfflineSyncRecordTypes.ItemReached or OfflineSyncRecordTypes.ItemSkipped ? 8812 : null,
            Latitude: type == OfflineSyncRecordTypes.GpsPoint ? 16.0544m : null,
            Longitude: type == OfflineSyncRecordTypes.GpsPoint ? 108.2022m : null);
}