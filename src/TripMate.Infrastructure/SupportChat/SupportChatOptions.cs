using System.Text.RegularExpressions;

namespace TripMate.Infrastructure.SupportChat;

public sealed class SupportChatOptions
{
    public const string SectionName = "SupportChat";
    public bool Enabled { get; set; }
    public string ApiKey { get; set; } = "";
    public string ServiceAccountJson { get; set; } = "";
    public string Model { get; set; } = "";
    public string EmbeddingModel { get; set; } = "gemini-embedding-001";
    public string Endpoint { get; set; } = "https://generativelanguage.googleapis.com/v1beta/";
    public int TimeoutSeconds { get; set; } = 20;
    public int MaxConcurrency { get; set; } = 4;
    public double SimilarityThreshold { get; set; } = 0.55;

    internal bool IsValid()
    {
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps
            || !endpoint.IsDefaultPort
            || endpoint.UserInfo.Length != 0
            || endpoint.Query.Length != 0
            || endpoint.Fragment.Length != 0)
            return false;

        var isAiStudio = endpoint.Host == "generativelanguage.googleapis.com"
            && (endpoint.AbsolutePath == "/v1beta/" || endpoint.AbsolutePath == "/v1/");
        var isVertexAi = (endpoint.Host == "aiplatform.googleapis.com"
            || endpoint.Host.EndsWith(".aiplatform.googleapis.com", StringComparison.OrdinalIgnoreCase)
            || endpoint.Host.EndsWith("-aiplatform.googleapis.com", StringComparison.OrdinalIgnoreCase))
            && endpoint.AbsolutePath.StartsWith("/v1/projects/", StringComparison.OrdinalIgnoreCase)
            && endpoint.AbsolutePath.EndsWith("/publishers/google/", StringComparison.OrdinalIgnoreCase);

        return (isAiStudio || isVertexAi)
            && TimeoutSeconds is >= 1 and <= 60
            && MaxConcurrency is >= 1 and <= 16
            && double.IsFinite(SimilarityThreshold)
            && SimilarityThreshold is >= 0 and <= 1
            && (!Enabled || (IsModelName(Model) && IsModelName(EmbeddingModel)
                && (!string.IsNullOrWhiteSpace(ServiceAccountJson)
                    || (!string.IsNullOrWhiteSpace(ApiKey) && !ApiKey.Any(char.IsControl)))));
    }

    private static bool IsModelName(string? model) => model is not null
        && Regex.IsMatch(model, "\\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}\\z", RegexOptions.CultureInvariant);
}