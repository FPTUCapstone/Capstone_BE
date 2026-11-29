using Microsoft.Extensions.Options;

namespace TripMate.Application.Features.OfflineSync.Common;

public sealed class OfflineSyncOptions
{
    public const string SectionName = "OfflineSync";

    public const int MinRecordsPerBatch = 1;
    public const int MaxRecordsPerBatchLimit = 2000;

    /// <summary>The most records one offline sync request may carry (spec D2); more is rejected as a whole.</summary>
    public int MaxRecordsPerBatch { get; init; } = 500;
}

public sealed class OfflineSyncOptionsValidator : IValidateOptions<OfflineSyncOptions>
{
    public ValidateOptionsResult Validate(string? name, OfflineSyncOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.MaxRecordsPerBatch is < OfflineSyncOptions.MinRecordsPerBatch or > OfflineSyncOptions.MaxRecordsPerBatchLimit
            ? ValidateOptionsResult.Fail(
                $"{nameof(options.MaxRecordsPerBatch)} must be between {OfflineSyncOptions.MinRecordsPerBatch} and {OfflineSyncOptions.MaxRecordsPerBatchLimit}.")
            : ValidateOptionsResult.Success;
    }
}