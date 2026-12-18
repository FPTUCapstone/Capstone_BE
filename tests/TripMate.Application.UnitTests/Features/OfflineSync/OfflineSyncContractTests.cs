using System.Reflection;
using System.Text.Json;

using FluentAssertions;

using TripMate.Application.Features.OfflineSync.Common;

namespace TripMate.Application.UnitTests.Features.OfflineSync;

public sealed class OfflineSyncContractTests
{
    [Fact]
    public void RecordTypes_SupportedSetIsExactlyTheSevenApprovedKinds()
    {
        OfflineSyncRecordTypes.Supported.Should().BeEquivalentTo(
            "GpsPoint", "ItemReached", "ItemSkipped", "Departed", "Finished", "Note", "Photo");
        OfflineSyncRecordTypes.Supported.Should().Contain(new[]
        {
            OfflineSyncRecordTypes.GpsPoint,
            OfflineSyncRecordTypes.ItemReached,
            OfflineSyncRecordTypes.ItemSkipped,
            OfflineSyncRecordTypes.Departed,
            OfflineSyncRecordTypes.Finished,
            OfflineSyncRecordTypes.Note,
            OfflineSyncRecordTypes.Photo,
        });
    }

    [Theory]
    [InlineData("CheckIn")]
    [InlineData("ActivityCompleted")]
    public void RecordTypes_DeferredKindsAreNotSupported(string type)
    {
        OfflineSyncRecordTypes.Supported.Should().NotContain(type);
    }

    [Fact]
    public void Outcomes_AreTheFourApprovedValues()
    {
        ConstantsOf(typeof(OfflineSyncOutcomes)).Should().BeEquivalentTo(
            "Applied", "Replayed", "Conflict", "Rejected");
    }

    [Fact]
    public void ReasonCodes_AreTheTenApprovedUniqueValues()
    {
        var codes = ConstantsOf(typeof(OfflineSyncReasonCodes));

        codes.Should().BeEquivalentTo(
            "unsupported_record_type",
            "incomplete_record",
            "invalid_coordinates",
            "captured_in_future",
            "captured_before_session_start",
            "captured_after_session_end",
            "session_interrupted",
            "session_completed",
            "item_not_in_snapshot",
            "client_record_id_reused");
        codes.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void ErrorCodes_UseTheOfflineSyncPrefix()
    {
        ConstantsOf(typeof(OfflineSyncErrorCodes)).Should().BeEquivalentTo(
            "offline_sync.batch_too_large",
            "offline_sync.batch_id_conflict",
            "offline_sync.conflict_not_found");
    }

    [Fact]
    public void ConflictField_IsItemStatus()
    {
        OfflineSyncConflictFields.ItemStatus.Should().Be("ItemStatus");
    }

    [Fact]
    public void RecordResult_SerializesCamelCaseWithIndexOutcomeAndConflictBlock()
    {
        var result = new OfflineSyncRecordResult(
            Index: 2,
            ClientRecordId: "r-0003",
            Type: OfflineSyncRecordTypes.ItemSkipped,
            Outcome: OfflineSyncOutcomes.Conflict,
            ReasonCode: null,
            Conflict: new OfflineSyncConflictResponse(991, OfflineSyncConflictFields.ItemStatus, "Skipped", "Reached", "Reached"));

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var root = json.RootElement;

        root.GetProperty("index").GetInt32().Should().Be(2);
        root.GetProperty("clientRecordId").GetString().Should().Be("r-0003");
        root.GetProperty("outcome").GetString().Should().Be("Conflict");
        var conflict = root.GetProperty("conflict");
        conflict.GetProperty("conflictId").GetInt64().Should().Be(991);
        conflict.GetProperty("field").GetString().Should().Be("ItemStatus");
        conflict.GetProperty("localValue").GetString().Should().Be("Skipped");
        conflict.GetProperty("serverValue").GetString().Should().Be("Reached");
        conflict.GetProperty("appliedValue").GetString().Should().Be("Reached");
    }

    [Fact]
    public void Summary_SerializesTheFiveCounters()
    {
        var summary = new OfflineSyncSummary(Total: 5, Applied: 3, Replayed: 0, Conflicts: 1, Rejected: 1);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(summary, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        json.RootElement.EnumerateObject().Select(property => property.Name).Should().Equal(
            "total", "applied", "replayed", "conflicts", "rejected");
    }

    private static string[] ConstantsOf(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();
}