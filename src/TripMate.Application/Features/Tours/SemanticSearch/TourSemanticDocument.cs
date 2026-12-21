using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using TripMate.Application.Features.Tours.SemanticPoc;

namespace TripMate.Application.Features.Tours.SemanticSearch;

public static class TourSemanticModel
{
    public const string EmbeddingModelVersion = SemanticModel.Version;
    public const string DocumentSchemaVersion = "tour-doc-v2";
    public const string IndexContractVersion = EmbeddingModelVersion + "+" + DocumentSchemaVersion;
    public const int Dimensions = SemanticModel.Dimensions;
    public const int MaxHighlightsLength = 400;
    public const int MaxDescriptionLength = 700;
    public const int MaxEmbeddingTextLength = 1800;

    public static bool IsValidVector(float[]? vector) => SemanticModel.IsValidVector(vector);
}

public sealed record TourSemanticDocumentInput(
    long TourId,
    string Title,
    string? CategoryName,
    IReadOnlyList<string> Destinations,
    string? DestinationSummary,
    IReadOnlyList<string> PoiNames,
    string? Highlights,
    string? Description,
    string OperatorName);

/// <summary>
/// Production v2 semantic tour representation. Separates clean natural-language embedding text
/// (for multilingual-e5-small) from the deterministic byte-framed canonical fingerprint text.
/// </summary>
public sealed record TourSemanticDocument(long TourId, string EmbeddingText, string Fingerprint)
{
    public static TourSemanticDocument Build(TourSemanticDocumentInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.TourId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(input), "A positive tour id is required.");
        }

        string title = CleanText(input.Title);
        string category = CleanText(input.CategoryName);
        string destinationSummary = CleanText(input.DestinationSummary);
        string[] orderedDestinations = CleanDistinctPreservingOrder(input.Destinations);
        string[] effectiveDestinations = orderedDestinations.Length > 0
            ? orderedDestinations
            : (string.IsNullOrEmpty(destinationSummary) ? [] : [destinationSummary]);
        string[] orderedPois = CleanDistinctPreservingOrder(input.PoiNames);
        string highlights = CleanText(input.Highlights, TourSemanticModel.MaxHighlightsLength);
        string description = CleanText(input.Description, TourSemanticModel.MaxDescriptionLength);
        string operatorName = CleanText(input.OperatorName);

        var lines = new List<string>(7)
        {
            $"Tour: {title}",
        };
        if (category.Length > 0)
        {
            lines.Add($"Loại hình: {category}");
        }
        if (effectiveDestinations.Length > 0)
        {
            lines.Add($"Điểm đến: {string.Join(", ", effectiveDestinations)}");
        }
        if (orderedPois.Length > 0)
        {
            lines.Add($"Điểm tham quan: {string.Join(", ", orderedPois)}");
        }
        if (highlights.Length > 0)
        {
            lines.Add($"Điểm nổi bật: {highlights}");
        }
        if (description.Length > 0)
        {
            lines.Add($"Mô tả: {description}");
        }
        if (operatorName.Length > 0)
        {
            lines.Add($"Nhà điều hành: {operatorName}");
        }

        string embeddingText = TruncateSafe(string.Join("\n", lines), TourSemanticModel.MaxEmbeddingTextLength);

        // Deterministic canonical string used strictly for SHA-256 freshness fingerprinting
        // (never passed to the embedding model).
        string[] canonicalDestinations = effectiveDestinations
            .OrderBy(value => Convert.ToHexString(Encoding.UTF8.GetBytes(value)), StringComparer.Ordinal)
            .ToArray();
        string[] canonicalPois = orderedPois
            .OrderBy(value => Convert.ToHexString(Encoding.UTF8.GetBytes(value)), StringComparer.Ordinal)
            .ToArray();

        string canonical = string.Concat(
            "Version:", Frame(TourSemanticModel.IndexContractVersion),
            "\nTitle:", Frame(title),
            "\nCategory:", Frame(category),
            "\nDestinations:", string.Concat(canonicalDestinations.Select(Frame)),
            "\nPois:", string.Concat(canonicalPois.Select(Frame)),
            "\nHighlights:", Frame(highlights),
            "\nDescription:", Frame(description),
            "\nOperator:", Frame(operatorName));

        string fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return new TourSemanticDocument(input.TourId, embeddingText, fingerprint);
    }

    internal static string CleanText(string? value, int? maxLength = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string normalized = value.Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(normalized.Length);
        bool previousWhitespace = true;
        foreach (char character in normalized)
        {
            if (char.IsWhiteSpace(character))
            {
                if (!previousWhitespace)
                {
                    builder.Append(' ');
                    previousWhitespace = true;
                }
            }
            else
            {
                builder.Append(character);
                previousWhitespace = false;
            }
        }

        if (builder.Length > 0 && builder[^1] == ' ')
        {
            builder.Length--;
        }

        string cleaned = builder.ToString();
        return maxLength.HasValue ? TruncateSafe(cleaned, maxLength.Value) : cleaned;
    }

    private static string[] CleanDistinctPreservingOrder(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(values.Count);
        foreach (string value in values)
        {
            string cleaned = CleanText(value);
            if (cleaned.Length > 0 && seen.Add(cleaned))
            {
                result.Add(cleaned);
            }
        }

        return result.ToArray();
    }

    private static string TruncateSafe(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        int cut = maxLength;
        if (cut > 0 && char.IsHighSurrogate(value[cut - 1]))
        {
            cut--;
        }

        return value[..cut].TrimEnd();
    }

    private static string Frame(string value) =>
        Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture) + ":" + value;
}