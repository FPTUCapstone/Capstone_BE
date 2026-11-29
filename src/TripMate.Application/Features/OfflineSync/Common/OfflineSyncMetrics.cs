using System.Diagnostics.Metrics;

namespace TripMate.Application.Features.OfflineSync.Common;

/// <summary>Counters per record outcome. Tags carry the outcome only: never coordinates, ids or record lists.</summary>
internal static class OfflineSyncMetrics
{
    public const string MeterName = "TripMate.OfflineSync";
    public const string RecordsName = "tripmate.offline_sync.records";
    public const string BatchesName = "tripmate.offline_sync.batches";

    private static readonly Meter Meter = new(MeterName, "1.0.0");
    private static readonly Counter<long> Records = Meter.CreateCounter<long>(RecordsName);
    private static readonly Counter<long> Batches = Meter.CreateCounter<long>(BatchesName);

    public static void RecordRecord(string outcome, long count = 1) => Record(Records, outcome, count);

    public static void RecordBatch(string outcome) => Record(Batches, outcome, 1);

    private static void Record(Counter<long> counter, string outcome, long count)
    {
        if (count <= 0)
        {
            return;
        }

        try
        {
            counter.Add(count, new KeyValuePair<string, object?>("outcome", outcome));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException
            and not StackOverflowException
            and not AccessViolationException)
        {
            // Observability is best-effort and must never alter the synchronization.
        }
    }
}