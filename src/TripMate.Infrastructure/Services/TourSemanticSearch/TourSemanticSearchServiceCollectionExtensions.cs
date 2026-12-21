using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using TripMate.Application.Features.Tours.SemanticSearch;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Infrastructure.Services.TourSemanticSearch;

public static class TourSemanticSearchServiceCollectionExtensions
{
    public static IServiceCollection AddProductionTourSemanticSearch(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<TourSemanticSearchOptions>()
            .Bind(configuration.GetSection(TourSemanticSearchOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TourSemanticSearchOptions>, TourSemanticSearchOptionsValidator>();

        services.AddHttpClient<ITourEmbeddingClient, HttpTourEmbeddingClient>((serviceProvider, client) =>
        {
            TourSemanticSearchOptions options = serviceProvider
                .GetRequiredService<IOptions<TourSemanticSearchOptions>>().Value;
            if (TourSemanticSearchOptionsValidator.IsValidHttpUrl(options.EmbeddingUrl))
            {
                client.BaseAddress = new Uri(options.EmbeddingUrl.TrimEnd('/') + "/", UriKind.Absolute);
            }

            client.Timeout = TimeSpan.FromSeconds(Math.Max(options.QueryTimeoutSeconds, options.SyncTimeoutSeconds));
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

        services.AddHttpClient("tour-semantic-qdrant", (serviceProvider, client) =>
        {
            TourSemanticSearchOptions options = serviceProvider
                .GetRequiredService<IOptions<TourSemanticSearchOptions>>().Value;
            if (TourSemanticSearchOptionsValidator.IsValidHttpUrl(options.QdrantUrl))
            {
                client.BaseAddress = new Uri(options.QdrantUrl.TrimEnd('/') + "/", UriKind.Absolute);
            }

            if (!string.IsNullOrWhiteSpace(options.QdrantApiKey))
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("api-key", options.QdrantApiKey);
            }

            client.Timeout = TimeSpan.FromSeconds(Math.Max(options.QueryTimeoutSeconds, options.SyncTimeoutSeconds));
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

        // Singleton so Qdrant collection readiness validation is cached across requests.
        services.AddSingleton<ITourVectorStore>(serviceProvider =>
            new QdrantTourVectorStore(
                serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("tour-semantic-qdrant"),
                serviceProvider.GetRequiredService<IOptions<TourSemanticSearchOptions>>()));

        services.AddScoped<ITourSemanticSearchProvider, ProductionTourSemanticSearchProvider>();
        services.AddScoped<ITourSearchIndexOutboxStore, SqlServerTourSearchIndexOutboxStore>();
        services.AddScoped<TourSearchIndexSyncProcessor>();
        services.AddHostedService<TourSearchIndexSyncBackgroundService>();

        return services;
    }
}