using Microsoft.Extensions.Options;

using TripMate.Application.Features.Tours.SemanticSearch;

namespace TripMate.Infrastructure.Services.TourSemanticSearch;

public sealed class TourSemanticSearchOptionsValidator : IValidateOptions<TourSemanticSearchOptions>
{
    public ValidateOptionsResult Validate(string? name, TourSemanticSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        if (!IsValidHttpUrl(options.EmbeddingUrl))
        {
            failures.Add("TourSemanticSearch:EmbeddingUrl must be an absolute HTTP or HTTPS URL without user info, query, or fragment.");
        }

        if (!IsValidHttpUrl(options.QdrantUrl))
        {
            failures.Add("TourSemanticSearch:QdrantUrl must be an absolute HTTP or HTTPS URL without user info, query, or fragment.");
        }

        if (string.IsNullOrWhiteSpace(options.CollectionName)
            || options.CollectionName.Length > 128
            || options.CollectionName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
        {
            failures.Add("TourSemanticSearch:CollectionName must contain 1..128 ASCII letters, digits, underscores, or hyphens.");
        }

        if (options.QueryTimeoutSeconds is < 1 or > 30)
        {
            failures.Add("TourSemanticSearch:QueryTimeoutSeconds must be between 1 and 30.");
        }

        if (options.SyncTimeoutSeconds is < 5 or > 120)
        {
            failures.Add("TourSemanticSearch:SyncTimeoutSeconds must be between 5 and 120.");
        }

        if (options.TopK is < 20 or > 1000)
        {
            failures.Add("TourSemanticSearch:TopK must be between 20 and 1000.");
        }

        if (!double.IsFinite(options.MinCosineScore) || options.MinCosineScore is < 0 or > 1)
        {
            failures.Add("TourSemanticSearch:MinCosineScore must be between 0 and 1.");
        }

        if (!double.IsFinite(options.RelativeScoreMargin) || options.RelativeScoreMargin is < 0 or > 0.5)
        {
            failures.Add("TourSemanticSearch:RelativeScoreMargin must be between 0 and 0.5.");
        }

        if (!double.IsFinite(options.StrongSemanticMinScore)
            || options.StrongSemanticMinScore < options.MinCosineScore
            || options.StrongSemanticMinScore > 1)
        {
            failures.Add("TourSemanticSearch:StrongSemanticMinScore must be between MinCosineScore and 1.");
        }

        if (options.RrfK is < 1 or > 1000)
        {
            failures.Add("TourSemanticSearch:RrfK must be between 1 and 1000.");
        }

        if (!double.IsFinite(options.LexicalWeight) || options.LexicalWeight is < 0.1 or > 5.0)
        {
            failures.Add("TourSemanticSearch:LexicalWeight must be between 0.1 and 5.0.");
        }

        if (!double.IsFinite(options.SemanticWeight) || options.SemanticWeight is < 0.1 or > 5.0)
        {
            failures.Add("TourSemanticSearch:SemanticWeight must be between 0.1 and 5.0.");
        }

        if (options.PollInterval <= TimeSpan.Zero)
        {
            failures.Add("TourSemanticSearch:PollInterval must be positive.");
        }

        if (options.LeaseDuration <= TimeSpan.Zero)
        {
            failures.Add("TourSemanticSearch:LeaseDuration must be positive.");
        }

        if (options.BatchSize is < 1 or > 64)
        {
            failures.Add("TourSemanticSearch:BatchSize must be between 1 and 64.");
        }

        if (options.ReconciliationInterval < TimeSpan.FromSeconds(10))
        {
            failures.Add("TourSemanticSearch:ReconciliationInterval must be at least 10 seconds.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    internal static bool IsValidHttpUrl(string? raw) =>
        Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && string.IsNullOrEmpty(uri.UserInfo)
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0;
}