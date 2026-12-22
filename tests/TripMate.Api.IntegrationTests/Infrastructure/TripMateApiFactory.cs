using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Serilog;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.AccountProvisioning;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Explanation;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;
using TripMate.Infrastructure.Services;

namespace TripMate.Api.IntegrationTests.Infrastructure;

public enum ApiTestAuthenticationMode
{
    HeaderStub,
    JwtBearer,
}

public sealed class TripMateApiFactory(
    ApiTestAuthenticationMode authenticationMode = ApiTestAuthenticationMode.HeaderStub,
    string? sqlServerConnectionString = null,
    IReadOnlyList<string>? corsAllowedOrigins = null,
    string environmentName = "Testing",
    Func<IServiceProvider, IFirebaseAuthService>? firebaseServiceFactory = null,
    Func<IServiceProvider, IEmailSender>? emailSenderFactory = null,
    SaveChangesInterceptor? saveChangesInterceptor = null,
    Func<IServiceProvider, IDateTimeProvider>? dateTimeProviderFactory = null,
    Action<IServiceCollection>? configureTestServices = null,
    IInterceptor? dbInterceptor = null,
    Func<IServiceProvider, IItineraryExplanationProvider>? explanationProviderFactory = null,
    bool? explanationProviderEnabled = null,
    IReadOnlyDictionary<string, string?>? configurationOverrides = null) : WebApplicationFactory<Program>
{
    internal const string JwtIssuer = "TripMate.Tests";
    internal const string JwtAudience = "TripMate.Tests";
    internal const string JwtSigningKey =
        "dGVzdC1vbmx5LXNpZ25pbmcta2V5LXRoYXQtaXMtbG9uZy1lbm91Z2g=";

    // Test-only UC-29 QR keys: bytes 1..32 and 33..64. Never used outside the test host.
    internal const string TicketQrEncryptionKey = "AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA=";
    internal const string TicketQrSigningKey = "ISIjJCUmJygpKissLS4vMDEyMzQ1Njc4OTo7PD0+P0A=";

    private readonly string _databaseName = $"tripmate-api-tests-{Guid.NewGuid():N}";
    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), "TripMate.Api.IntegrationTests", Guid.NewGuid().ToString("N"));
    private const string LogPathConfigurationKey = "Serilog:WriteTo:0:Args:path";
    private const int LogCleanupMaxAttempts = 5;

    public string LogFilePath => Services.GetRequiredService<IConfiguration>()[LogPathConfigurationKey]
        ?? throw new InvalidOperationException("This factory has no configured test file sink.");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environmentName);
        if (configurationOverrides is not null)
        {
            foreach ((string key, string? value) in configurationOverrides)
            {
                builder.UseSetting(key, value);
            }
        }
        // Derived WithWebHostBuilder hosts need distinct files while their parent
        // host is alive. This factory owns all files through its disposal lifetime.
        string logPath = Path.Combine(_logDirectory, Guid.NewGuid().ToString("N"), "requests.log");
        builder.ConfigureAppConfiguration((context, configuration) =>
        {
            if (context.HostingEnvironment.IsEnvironment("Testing"))
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [LogPathConfigurationKey] = logPath,
                });
            }
        });
        builder.UseSetting("Jwt:Issuer", JwtIssuer);
        builder.UseSetting("Jwt:Audience", JwtAudience);
        builder.UseSetting("Jwt:SigningKey", JwtSigningKey);
        builder.UseSetting("PasswordResetSecurity:OtpPepper", "test-only-pepper-0123456789abcdef");
        builder.UseSetting("TicketQr:EncryptionKey", TicketQrEncryptionKey);
        builder.UseSetting("TicketQr:SigningKey", TicketQrSigningKey);
        builder.UseSetting("EmailVerification:ContinueUrl", "https://tripmate.test/verify-email");
        builder.UseSetting("Cloudinary:CloudName", "test-cloud");
        builder.UseSetting("Cloudinary:ApiKey", "test-api-key");
        builder.UseSetting("Cloudinary:ApiSecret", "test-api-secret");
        builder.UseSetting("Cloudinary:TourMediaFolderRoot", "tripmate/tests/tours");
        builder.UseSetting("Cloudinary:OperatorDocumentsFolderRoot", "tripmate/tests/operator-documents");
        builder.UseSetting("Cloudinary:RevenueExportsFolderRoot", "tripmate/tests/revenue-exports");
        // Integration tests must not inherit Development's external-provider enablement
        // or depend on developer User Secrets being present on the test host.
        builder.UseSetting("AiRanking:Enabled", "false");
        builder.UseSetting("AiExplanation:Enabled", "false");
        builder.UseSetting("TourSemanticSearch:Enabled", "false");
        builder.UseSetting("SchedulingRateLimit:Provider", "SingleInstance");
        builder.UseSetting("SchedulingGeneration:TimeFit:Version", "2026.1");
        builder.UseSetting("SchedulingGeneration:Shadow:Enabled", "false");
        // UC-10 D2/D3: the shipped buffers by mode and rush hours move planned times; the endpoint tests pin the plain
        // buffers and free-flow roads. Unit tests cover the realistic values.
        builder.UseSetting("SchedulingGeneration:WalkingBufferMinutes", string.Empty);
        builder.UseSetting("SchedulingGeneration:CarParkingExtraMinutes", "0");
        builder.UseSetting("SchedulingGeneration:Traffic:Enabled", "false");

        if (corsAllowedOrigins is not null)
        {
            for (var index = 0; index < corsAllowedOrigins.Count; index++)
            {
                builder.UseSetting($"Cors:AllowedOrigins:{index}", corsAllowedOrigins[index]);
            }
        }

        if (explanationProviderEnabled.HasValue)
        {
            builder.UseSetting(
                "AiExplanation:Enabled",
                explanationProviderEnabled.Value ? "true" : "false");
            if (explanationProviderEnabled.Value)
            {
                builder.UseSetting("AiExplanation:ApiKey", "test-explanation-api-key");
            }
        }

        if (sqlServerConnectionString is not null)
        {
            builder.UseSetting("ConnectionStrings:Default", sqlServerConnectionString);
        }
        else
        {
            // InMemory mode never opens a SQL connection, but Program.cs fails fast when
            // no connection string is configured (AGENTS.md §5.4 credential guard).
            builder.UseSetting("ConnectionStrings:Default", "Server=unused;Database=unused;");
        }

        builder.ConfigureTestServices(services =>
        {
            // Own the logger through this host's DI lifetime. Disposing via the
            // static Log.Logger could instead close another live test host's sink.
            services.AddSerilog((provider, configuration) => configuration
                .ReadFrom.Configuration(provider.GetRequiredService<IConfiguration>())
                .ReadFrom.Services(provider)
                .WriteTo.Console(), preserveStaticLogger: true);

            // Ordinary API tests drive media recovery/cleanup explicitly when required.
            // Never let production timers race SQL fixtures or make ambient provider calls.
            for (var index = services.Count - 1; index >= 0; index--)
            {
                if (services[index].ServiceType == typeof(IHostedService)
                    && (services[index].ImplementationType == typeof(TripMate.Infrastructure.Reviews.Media.ReviewMediaRecoveryService)
                        || services[index].ImplementationType?.FullName
                            is "TripMate.Infrastructure.Services.TourMediaCleanupBackgroundService"
                            or "TripMate.Infrastructure.Services.TravelerAvatarCleanupBackgroundService"
                            or "TripMate.Infrastructure.Services.PendingBookingExpiryBackgroundService"
                            or "TripMate.Infrastructure.Services.VoucherExpirationTrackerBackgroundService"
                            or "TripMate.Infrastructure.Services.UserAdministrationNotificationDeliveryBackgroundService"
                            or "TripMate.Infrastructure.Services.TourApprovalNoticeDeliveryBackgroundService"
                            or "TripMate.Infrastructure.Services.TourRejectionNoticeDeliveryBackgroundService"
                            or "TripMate.Infrastructure.Services.RefundProcessingBackgroundService"
                            or "TripMate.Infrastructure.Services.RevenueExportWorkerBackgroundService"
                            or "TripMate.Infrastructure.Services.RevenueExportExpiryBackgroundService"
                            or "TripMate.Infrastructure.TripAlerts.TripAlertScanBackgroundService"
                            or "TripMate.Infrastructure.TripAlerts.TripAlertDeliveryBackgroundService"
                            or "TripMate.Infrastructure.TripAlerts.PreTripCheckBackgroundService"
                            or "TripMate.Infrastructure.Services.WeatherAlertInboxBackgroundService"
                            or "TripMate.Infrastructure.Services.WeatherSafetyReviewEscalationBackgroundService"
                            or "TripMate.Infrastructure.Services.TomorrowNotificationReconciliationBackgroundService"
                            or "TripMate.Infrastructure.Services.WeatherLocationSyncBackgroundService"
                            or "TripMate.Infrastructure.Services.DailyPayoutRunBackgroundService"
                            or "TripMate.Infrastructure.Services.DailyPayoutRetrySweepBackgroundService"
                            or "TripMate.Infrastructure.Services.ServiceRequestLifecycleHostedService"
                            or "TripMate.Infrastructure.Services.CommissionStatementLifecycleHostedService"
                            or "TripMate.Infrastructure.Services.DirectCommissionStatementLifecycleHostedService"
                            or "TripMate.Infrastructure.DirectRefunds.DirectRefundDeadlineBackgroundService"
                            or "TripMate.Infrastructure.Services.TourSemanticSearch.TourSearchIndexSyncBackgroundService"))
                {
                    services.RemoveAt(index);
                }
            }

            if (sqlServerConnectionString is null)
            {
                services.RemoveAll<ApplicationDbContext>();
                services.RemoveAll<TripMate.Infrastructure.Services.TourApprovalNoticeDeliveryProcessor>();
                services.RemoveAll<TripMate.Infrastructure.Services.TourRejectionNoticeDeliveryProcessor>();
                services.RemoveAll<TripMate.Application.Features.TripReviews.Common.ITripReviewContextReader>();
                services.AddScoped<TripMate.Application.Features.TripReviews.Common.ITripReviewContextReader, UnsupportedInMemoryTripReviewContextReader>();
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.RemoveAll<IApplicationDbContext>();
                services.RemoveAll<ITravelGroupCreationLock>();
                services.RemoveAll<IItineraryMutationLock>();
                services.RemoveAll<IGroupInvitationLock>();
                services.RemoveAll<IGroupJoinLock>();
                services.RemoveAll<IUserUnlockLock>();
                services.RemoveAll<IUserAdministrationNotificationOutboxStore>();
                services.RemoveAll<IGroupLeaveLock>();
                services.RemoveAll<ISchedulingRequestLock>();
                services.RemoveAll<ITourMediaUploadLock>();
                services.RemoveAll<ITourMediaCleanupOutboxStore>();
                services.RemoveAll<TripMate.Infrastructure.Persistence.ITourSearchIndexOutboxStore>();
                services.RemoveAll<IAccountCredentialLock>();
                services.RemoveAll<IRefundManualCompletionLock>();
                services.RemoveAll<IAccountProvisioningLock>();
                services.RemoveAll<IServiceProviderRequestLock>();
                services.RemoveAll<IRouteDurationProvider>();

                services.AddDbContext<TestApiDbContext>(options =>
                {
                    options.UseInMemoryDatabase(_databaseName);

                    if (saveChangesInterceptor is not null)
                    {
                        options.AddInterceptors(saveChangesInterceptor);
                    }

                    if (dbInterceptor is not null)
                    {
                        options.AddInterceptors(dbInterceptor);
                    }
                });
                services.AddScoped<IApplicationDbContext>(provider =>
                    provider.GetRequiredService<TestApiDbContext>());
                // The media journal requires real SQL transactions/locks. InMemory
                // factories must not resolve it or pretend to prove SQL durability.
                services.RemoveAll<TripMate.Application.Features.TripReviews.Media.IReviewMediaJournal>();
                services.AddScoped<TripMate.Application.Features.TripReviews.Media.IReviewMediaJournal, UnsupportedInMemoryReviewMediaJournal>();
                services.RemoveAll<TripMate.Application.Features.TripReviews.Media.IReviewMediaRecoveryJournal>();
                services.RemoveAll<TripMate.Infrastructure.Reviews.Media.SqlServerReviewMediaJournal>();
                services.RemoveAll<TripMate.Application.Features.TripReviews.Media.ReviewMediaCoordinator>();
                services.RemoveAll<TripMate.Application.Features.TripReviews.Media.IReviewMediaCoordinator>();
                services.AddScoped<TripMate.Application.Features.TripReviews.Media.IReviewMediaCoordinator, UnsupportedInMemoryReviewMediaCoordinator>();
                services.RemoveAll<TripMate.Application.Features.TripReviews.Media.ReviewMediaRecoveryRunner>();
                services.RemoveAll<TripMate.Application.Features.TripReviews.Common.ITripReviewWriteLock>();
                services.AddScoped<TripMate.Application.Features.TripReviews.Common.ITripReviewWriteLock, NoOpTripReviewWriteLock>();

                services.AddScoped<ITravelGroupCreationLock, NoOpTravelGroupCreationLock>();
                services.AddScoped<IItineraryMutationLock, NoOpItineraryMutationLock>();
                services.AddScoped<IGroupInvitationLock, NoOpGroupInvitationLock>();
                services.AddScoped<IGroupJoinLock, NoOpGroupJoinLock>();
                services.AddScoped<IUserUnlockLock, NoOpUserUnlockLock>();
                services.AddScoped<IUserAdministrationNotificationOutboxStore, NoOpUserAdministrationNotificationOutboxStore>();
                services.AddScoped<IGroupLeaveLock, NoOpGroupLeaveLock>();
                services.AddScoped<ISchedulingRequestLock, NoOpSchedulingRequestLock>();
                services.AddScoped<ITourMediaUploadLock, NoOpTourMediaUploadLock>();
                services.AddScoped<ITourMediaCleanupOutboxStore, NoOpTourMediaCleanupOutboxStore>();
                services.AddScoped<TripMate.Infrastructure.Persistence.ITourSearchIndexOutboxStore, NoOpTourSearchIndexOutboxStore>();
                services.AddScoped<IAccountCredentialLock, NoOpAccountCredentialLock>();
                services.AddScoped<IRefundManualCompletionLock, NoOpRefundManualCompletionLock>();
                services.AddScoped<IAccountProvisioningLock, UnsupportedInMemoryProvisioningLock>();
                services.AddScoped<IServiceProviderRequestLock, UnsupportedInMemoryProviderRequestLock>();
                services.AddScoped<IRouteDurationProvider, TestRouteDurationProvider>();
            }
            else if (saveChangesInterceptor is not null || dbInterceptor is not null)
            {
                services.RemoveAll<ApplicationDbContext>();
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.RemoveAll<IApplicationDbContext>();

                services.AddDbContext<ApplicationDbContext>(options =>
                {
                    options.UseSqlServer(sqlServerConnectionString);

                    if (saveChangesInterceptor is not null)
                    {
                        options.AddInterceptors(saveChangesInterceptor);
                    }

                    if (dbInterceptor is not null)
                    {
                        options.AddInterceptors(dbInterceptor);
                    }
                });
                services.AddScoped<IApplicationDbContext>(provider =>
                    provider.GetRequiredService<ApplicationDbContext>());
            }

            if (firebaseServiceFactory is not null)
            {
                services.RemoveAll<IFirebaseAuthService>();
                services.AddSingleton<IFirebaseAuthService>(sp => firebaseServiceFactory(sp));
            }

            if (emailSenderFactory is not null)
            {
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender>(sp => emailSenderFactory(sp));
            }

            if (dateTimeProviderFactory is not null)
            {
                services.RemoveAll<IDateTimeProvider>();
                services.AddSingleton<IDateTimeProvider>(sp => dateTimeProviderFactory(sp));
            }

            services.AddScoped(provider => new PoiRankingOrchestrator(
                new PersonalBehaviorFeatureAggregator(
                    provider.GetRequiredService<IApplicationDbContext>()),
                ProviderDisabledPoiRankingProvider.Instance,
                new PersonalizationRankingOptions(),
                providerEnabled: false,
                provider.GetRequiredService<ILogger<PoiRankingOrchestrator>>()));

            if (explanationProviderFactory is not null)
            {
                services.RemoveAll<IItineraryExplanationProvider>();
                services.AddScoped<IItineraryExplanationProvider>(sp => explanationProviderFactory(sp));
            }

            if (authenticationMode == ApiTestAuthenticationMode.HeaderStub)
            {
                services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestAuthenticationHandler.SchemeName;
                        options.DefaultChallengeScheme = TestAuthenticationHandler.SchemeName;
                        options.DefaultForbidScheme = TestAuthenticationHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                        TestAuthenticationHandler.SchemeName,
                        _ => { });
            }

            configureTestServices?.Invoke(services);
        });
    }

    public HttpClient CreateAuthenticatedClient(long userId, UserRole role)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });

        client.DefaultRequestHeaders.Add(
            TestAuthenticationHandler.UserIdHeader,
            userId.ToString());

        client.DefaultRequestHeaders.Add(
            TestAuthenticationHandler.RoleHeader,
            role.ToString());

        return client;
    }

    public async Task<string> IssueTokenForPersistedUserAsync(User user)
    {
        await WithDbContextAsync(async db =>
        {
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return true;
        });
        return Services.GetRequiredService<IJwtTokenService>().GenerateAccessToken(user).Token;
    }

    public HttpClient CreateJwtClient(string token)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    public async Task<T> WithDbContextAsync<T>(
        Func<TestApiDbContext, Task<T>> operation)
    {
        using var scope = Services.CreateScope();

        var context = scope.ServiceProvider
            .GetRequiredService<TestApiDbContext>();

        return await operation(context);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            DeleteTestLogs();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        DeleteTestLogs();
    }

    private void DeleteTestLogs()
    {
        for (var attempt = 1; attempt <= LogCleanupMaxAttempts; attempt++)
        {
            if (!Directory.Exists(_logDirectory))
            {
                return;
            }

            try
            {
                Directory.Delete(_logDirectory, recursive: true);
                return;
            }
            catch (IOException) when (attempt < LogCleanupMaxAttempts)
            {
                // Windows can retain the Serilog file handle briefly after host disposal.
                Thread.Sleep(TimeSpan.FromMilliseconds(25 * attempt));
            }
        }
    }

}

internal sealed class UnsupportedInMemoryTripReviewContextReader
    : TripMate.Application.Features.TripReviews.Common.ITripReviewContextReader
{
    public Task<TripMate.Application.Features.TripReviews.Common.TripReviewContextData?> ReadOwnedAsync(
        long bookingId, long travelerUserId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Booking evidence requires the isolated SQL Server test fixture.");

    public Task<TripMate.Application.Features.TripReviews.Common.TripReviewContextData?> ReadOwnedForUpdateAsync(
        long bookingId, long travelerUserId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Locked booking evidence requires the isolated SQL Server test fixture.");
}

internal sealed class UnsupportedInMemoryReviewMediaJournal
    : TripMate.Application.Features.TripReviews.Media.IReviewMediaJournal
{
    public Task<TripMate.Application.Common.Models.Result<IReadOnlyList<TripMate.Application.Features.TripReviews.Media.ReviewMediaVersion>>> ReserveAsync(
        long bookingId, long travelerId, IReadOnlyList<TripMate.Domain.Entities.TripReviewMediaOperation> operations, CancellationToken ct) =>
        throw new NotSupportedException("Media journal requires the isolated SQL Server test fixture.");

    public Task<TripMate.Application.Common.Models.Result> AdoptAsync(
        Guid batchId, long travelerId, IReadOnlyList<TripMate.Application.Features.TripReviews.Media.ReviewMediaVersion> expected,
        TripMate.Domain.Entities.TripReview parent, DateTimeOffset now, CancellationToken ct) =>
        throw new NotSupportedException("Media journal requires the isolated SQL Server test fixture.");

    public Task<TripMate.Application.Common.Models.Result> MarkCleanupPendingAsync(
        Guid batchId, long bookingId, long travelerId, IReadOnlyList<TripMate.Application.Features.TripReviews.Media.ReviewMediaVersion> expected,
        DateTimeOffset now, CancellationToken ct) =>
        throw new NotSupportedException("Media journal requires the isolated SQL Server test fixture.");
}

internal sealed class UnsupportedInMemoryReviewMediaCoordinator
    : TripMate.Application.Features.TripReviews.Media.IReviewMediaCoordinator
{
    public Task<TripMate.Application.Common.Models.Result<TripMate.Application.Features.TripReviews.Media.PreparedReviewMedia>> PrepareAsync(
        long bookingId, long travelerId, IReadOnlyList<TripMate.Application.Features.TripReviews.Media.ReviewImageSource> images, CancellationToken ct) =>
        throw new NotSupportedException("Media coordinator requires the isolated SQL Server test fixture.");
}

public sealed class TestApiDbContext(DbContextOptions<TestApiDbContext> options)
    : DbContext(options), IApplicationDbContext
{
    private int _resultTransactionDepth;
    private long _persistedRowCount;
    public bool HasActiveTransaction => _resultTransactionDepth > 0;
    public DbSet<ChatGroupLeaveOperation> ChatGroupLeaveOperations => Set<ChatGroupLeaveOperation>();

    // InMemory can exercise authorization/handler flow, not SQL locking or rollback.
    // Fail explicitly if a failed operation already saved data; atomicity belongs to SQL tests.
    public Task AcquireChatGroupLockAsync(long groupId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasActiveTransaction) throw new InvalidOperationException("A test result transaction is required.");
        return Task.CompletedTask;
    }

    // The in-memory context can exercise the payment flow but cannot acquire SQL Server locks.
    public Task AcquireBookingLockAsync(long bookingId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task ReloadBookingAsync(Booking booking, CancellationToken cancellationToken) =>
        Entry(booking).ReloadAsync(cancellationToken);

    public Task<TripMate.Application.Common.Models.Result<T>> ExecuteInSerializableResultTransactionAsync<T>(
        Func<CancellationToken, Task<TripMate.Application.Common.Models.Result<T>>> operation,
        CancellationToken cancellationToken) => ExecuteInSerializableTransactionAsync(async token =>
        {
            var before = _persistedRowCount;
            _resultTransactionDepth++;
            try
            {
                var result = await operation(token);
                if (result.IsFailure)
                {
                    ChangeTracker.Clear();
                    if (_persistedRowCount != before)
                        throw new NotSupportedException("Rollback after persistence requires a SQL Server test.");
                }
                return result;
            }
            finally { _resultTransactionDepth--; }
        }, cancellationToken);

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // InMemory does not generate SQL Server rowversion values.
        foreach (var entry in ChangeTracker.Entries<PoiGuideRevision>()
                     .Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            entry.Property(r => r.RowVersion).CurrentValue = System.Security.Cryptography.RandomNumberGenerator.GetBytes(8);
        }
        var rows = await base.SaveChangesAsync(cancellationToken);
        _persistedRowCount += rows;
        return rows;
    }

    public DbSet<ItineraryShare> ItineraryShares => Set<ItineraryShare>();
    public DbSet<ChatGroup> ChatGroups => Set<ChatGroup>();
    public DbSet<ChatGroupMember> ChatGroupMembers => Set<ChatGroupMember>();
    public DbSet<ChatGroupMessage> ChatGroupMessages => Set<ChatGroupMessage>();

    public DbSet<Friendship> Friendships => Set<Friendship>();

    public DbSet<DirectConversation> DirectConversations => Set<DirectConversation>();

    public DbSet<DirectMessage> DirectMessages => Set<DirectMessage>();

    public DbSet<User> Users => Set<User>();
    public DbSet<OperatorContract> OperatorContracts => Set<OperatorContract>();
    public DbSet<OperatorContractSigningChallenge> OperatorContractSigningChallenges => Set<OperatorContractSigningChallenge>();
    public DbSet<OperatorContractLegacyExemption> OperatorContractLegacyExemptions => Set<OperatorContractLegacyExemption>();
    public DbSet<OperatorContractTemplate> OperatorContractTemplates => Set<OperatorContractTemplate>();
    public DbSet<ContractTemplatePublicationHead> ContractTemplatePublicationHeads => Set<ContractTemplatePublicationHead>();
    public DbSet<ContractTemplateRenderJob> ContractTemplateRenderJobs => Set<ContractTemplateRenderJob>();
    public DbSet<PushDeviceToken> PushDeviceTokens => Set<PushDeviceToken>();
    public DbSet<TravelerProfile> TravelerProfiles => Set<TravelerProfile>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<UserUnlockOperation> UserUnlockOperations => Set<UserUnlockOperation>();
    public DbSet<PoiCategory> PoiCategories => Set<PoiCategory>();
    public DbSet<StayListing> StayListings => Set<StayListing>();
    public DbSet<PoiGuideRevision> PoiGuideRevisions => Set<PoiGuideRevision>();
    public DbSet<PoiGuideEvidence> PoiGuideEvidence => Set<PoiGuideEvidence>();
    public DbSet<PointOfInterest> PointsOfInterest => Set<PointOfInterest>();

    public DbSet<RouteSegment> RouteSegments => Set<RouteSegment>();
    public DbSet<PoiOpeningHour> PoiOpeningHours => Set<PoiOpeningHour>();
    public DbSet<PoiOpeningBreak> PoiOpeningBreaks => Set<PoiOpeningBreak>();
    public DbSet<PoiOpeningException> PoiOpeningExceptions => Set<PoiOpeningException>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<PoiTag> PoiTags => Set<PoiTag>();
    public DbSet<OperatorProfile> OperatorProfiles => Set<OperatorProfile>();
    public DbSet<OperatorDocument> OperatorDocuments => Set<OperatorDocument>();
    public DbSet<Tour> Tours => Set<Tour>();
    public DbSet<TourContractVersion> TourContractVersions => Set<TourContractVersion>();
    public DbSet<BookingContractAcceptance> BookingContractAcceptances => Set<BookingContractAcceptance>();
    public DbSet<TourCategory> TourCategories => Set<TourCategory>();
    public DbSet<TourSchedule> TourSchedules => Set<TourSchedule>();
    public DbSet<TourItineraryItem> TourItineraryItems => Set<TourItineraryItem>();
    public DbSet<TourPackageCreateOperation> TourPackageCreateOperations =>
        Set<TourPackageCreateOperation>();

    public DbSet<TourDepartureCreateOperation> TourDepartureCreateOperations =>
        Set<TourDepartureCreateOperation>();
    public DbSet<CancellationPolicyTemplate> CancellationPolicyTemplates =>
        Set<CancellationPolicyTemplate>();
    public DbSet<TourCancellationPolicyRule> TourCancellationPolicyRules =>
        Set<TourCancellationPolicyRule>();
    public DbSet<Destination> Destinations => Set<Destination>();
    public DbSet<TourDestination> TourDestinations => Set<TourDestination>();
    public DbSet<TourMedia> TourMedia => Set<TourMedia>();
    public DbSet<TourMediaUploadOperation> TourMediaUploadOperations =>
        Set<TourMediaUploadOperation>();
    public DbSet<TourMediaCleanupOutboxItem> TourMediaCleanupOutbox =>
        Set<TourMediaCleanupOutboxItem>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<TourApprovalNotice> TourApprovalNotices => Set<TourApprovalNotice>();
    public DbSet<TourRejectionNotice> TourRejectionNotices => Set<TourRejectionNotice>();
    public DbSet<PoiPhoto> PoiPhotos => Set<PoiPhoto>();
    public DbSet<Review> Reviews => Set<Review>();

    public DbSet<TripReview> TripReviews => Set<TripReview>();
    public DbSet<TripReviewMedia> TripReviewMedia => Set<TripReviewMedia>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<TripMate.Domain.Entities.ServiceProvider> ServiceProviders =>
        Set<TripMate.Domain.Entities.ServiceProvider>();
    public DbSet<ProviderPoiLink> ProviderPoiLinks => Set<ProviderPoiLink>();
    public DbSet<ServiceProviderRequestOperation> ServiceProviderRequestOperations => Set<ServiceProviderRequestOperation>();
    public DbSet<ServicePaymentAttempt> ServicePaymentAttempts => Set<ServicePaymentAttempt>();
    public DbSet<ServiceOffer> ServiceOffers => Set<ServiceOffer>();
    public DbSet<CommercialService> CommercialServices => Set<CommercialService>();
    public DbSet<ServiceAvailability> ServiceAvailability => Set<ServiceAvailability>();
    public DbSet<Voucher> Vouchers => Set<Voucher>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<BookingParticipant> BookingParticipants => Set<BookingParticipant>();
    public DbSet<VoucherRedemption> VoucherRedemptions => Set<VoucherRedemption>();
    public DbSet<TourBookingCreateOperation> TourBookingCreateOperations =>
        Set<TourBookingCreateOperation>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<PostTripComplaint> PostTripComplaints => Set<PostTripComplaint>();
    public DbSet<ComplaintEvidence> ComplaintEvidence => Set<ComplaintEvidence>();
    public DbSet<PostTripComplaintSubmissionOperation> PostTripComplaintSubmissionOperations =>
        Set<PostTripComplaintSubmissionOperation>();
    public DbSet<PostTripComplaintEvidenceAmendmentOperation> PostTripComplaintEvidenceAmendmentOperations =>
        Set<PostTripComplaintEvidenceAmendmentOperation>();
    public DbSet<PostTripComplaintResponseOperation> PostTripComplaintResponseOperations =>
        Set<PostTripComplaintResponseOperation>();
    public DbSet<PostTripComplaintNegotiationEvent> PostTripComplaintNegotiationEvents =>
        Set<PostTripComplaintNegotiationEvent>();
    public DbSet<EmergencyTourCancellationOperation> EmergencyTourCancellationOperations =>
        Set<EmergencyTourCancellationOperation>();
    public DbSet<RefundManualCompletionOperation> RefundManualCompletionOperations =>
        Set<RefundManualCompletionOperation>();
    public DbSet<RevenueExport> RevenueExports => Set<RevenueExport>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<TicketQrCode> TicketQrCodes => Set<TicketQrCode>();
    public DbSet<BookingCancellationOperation> BookingCancellationOperations =>
        Set<BookingCancellationOperation>();
    public DbSet<TravelGroup> TravelGroups => Set<TravelGroup>();
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();
    public DbSet<GroupLocation> GroupLocations => Set<GroupLocation>();
    public DbSet<GroupMessage> GroupMessages => Set<GroupMessage>();

    public DbSet<GroupMessageEditOperation> GroupMessageEditOperations => Set<GroupMessageEditOperation>();
    public DbSet<GroupMessageReadReceipt> GroupMessageReadReceipts => Set<GroupMessageReadReceipt>();
    public DbSet<GroupRollCallCheckin> GroupRollCallCheckins => Set<GroupRollCallCheckin>();
    public DbSet<GroupSplitBillPayment> GroupSplitBillPayments => Set<GroupSplitBillPayment>();
    public DbSet<GroupPollVote> GroupPollVotes => Set<GroupPollVote>();
    public DbSet<Itinerary> Itineraries => Set<Itinerary>();
    public DbSet<ItineraryItem> ItineraryItems => Set<ItineraryItem>();
    public DbSet<SchedulingRequest> SchedulingRequests => Set<SchedulingRequest>();
    public DbSet<Trip> Trips => Set<Trip>();
    public DbSet<RecommendationBehaviorEvent> RecommendationBehaviorEvents =>
        Set<RecommendationBehaviorEvent>();
    public DbSet<PoiFavorite> PoiFavorites => Set<PoiFavorite>();
    public DbSet<PoiVisitedMark> PoiVisitedMarks => Set<PoiVisitedMark>();
    public DbSet<TravelGroupCreationRequest> TravelGroupCreationRequests =>
        Set<TravelGroupCreationRequest>();
    public DbSet<GroupInvitation> GroupInvitations => Set<GroupInvitation>();
    public DbSet<GroupInvitationOperation> GroupInvitationOperations =>
        Set<GroupInvitationOperation>();
    public DbSet<GroupJoinOperation> GroupJoinOperations =>
        Set<GroupJoinOperation>();
    public DbSet<GroupLeaveOperation> GroupLeaveOperations =>
        Set<GroupLeaveOperation>();

    public DbSet<GroupMemberRemovalOperation> GroupMemberRemovalOperations =>
        Set<GroupMemberRemovalOperation>();
    public DbSet<ItineraryVersionOperation> ItineraryVersionOperations =>
        Set<ItineraryVersionOperation>();

    public DbSet<TripSession> TripSessions => Set<TripSession>();

    public DbSet<TripSessionItem> TripSessionItems => Set<TripSessionItem>();

    public DbSet<Incident> Incidents => Set<Incident>();

    public DbSet<AlertDeliveryWork> AlertDeliveryWork => Set<AlertDeliveryWork>();

    public DbSet<TripStateHistory> TripStateHistories => Set<TripStateHistory>();

    public DbSet<TripLocationLog> TripLocationLogs => Set<TripLocationLog>();
    public DbSet<OfflineSyncBatch> OfflineSyncBatches => Set<OfflineSyncBatch>();
    public DbSet<OfflineSyncItem> OfflineSyncItems => Set<OfflineSyncItem>();

    public DbSet<WeatherEvent> WeatherEvents => Set<WeatherEvent>();
    public DbSet<WeatherAlertInboxItem> WeatherAlertInboxItems => Set<WeatherAlertInboxItem>();
    public DbSet<WeatherSafetyReview> WeatherSafetyReviews => Set<WeatherSafetyReview>();
    public DbSet<WeatherLocationMapping> WeatherLocationMappings => Set<WeatherLocationMapping>();

    public DbSet<ReroutingEvent> ReroutingEvents => Set<ReroutingEvent>();

    public DbSet<PayoutAdjustment> PayoutAdjustments => Set<PayoutAdjustment>();

    public DbSet<PayoutRun> PayoutRuns => Set<PayoutRun>();

    public DbSet<PayoutBatch> PayoutBatches => Set<PayoutBatch>();

    public DbSet<PayoutSettlement> PayoutSettlements => Set<PayoutSettlement>();

    public DbSet<PayoutSettlementAttempt> PayoutSettlementAttempts => Set<PayoutSettlementAttempt>();

    public DbSet<TourOperatorDebt> TourOperatorDebts => Set<TourOperatorDebt>();


    public DbSet<PayoutReconciliationItem> PayoutReconciliationItems => Set<PayoutReconciliationItem>();

    public DbSet<OperatorPaymentChannel> OperatorPaymentChannels => Set<OperatorPaymentChannel>();
    public DbSet<OperatorPaymentMerchantClaim> OperatorPaymentMerchantClaims => Set<OperatorPaymentMerchantClaim>();
    public DbSet<TravelerRefundAccount> TravelerRefundAccounts => Set<TravelerRefundAccount>();

    public DbSet<ComplaintStaffReviewEvent> ComplaintStaffReviewEvents => Set<ComplaintStaffReviewEvent>();
    public DbSet<DirectRefundCase> DirectRefundCases => Set<DirectRefundCase>();
    public DbSet<DirectRefundTransfer> DirectRefundTransfers => Set<DirectRefundTransfer>();
    public DbSet<DirectRefundEvidence> DirectRefundEvidences => Set<DirectRefundEvidence>();
    public DbSet<DirectCommissionStatement> DirectCommissionStatements => Set<DirectCommissionStatement>();
    public DbSet<DirectCommissionCalculation> DirectCommissionCalculations => Set<DirectCommissionCalculation>();
    public DbSet<DirectCommissionLedgerEntry> DirectCommissionLedgerEntries => Set<DirectCommissionLedgerEntry>();
    public DbSet<CommissionPaymentAttempt> CommissionPaymentAttempts => Set<CommissionPaymentAttempt>();

    public DbSet<ServiceBooking> ServiceBookings => Set<ServiceBooking>();

    public DbSet<ServiceCommissionStatement> ServiceCommissionStatements =>
        Set<ServiceCommissionStatement>();

    public DbSet<ClosedStatisticalPeriod> ClosedStatisticalPeriods => Set<ClosedStatisticalPeriod>();

    public DbSet<StatisticalReportSnapshot> StatisticalReportSnapshots => Set<StatisticalReportSnapshot>();

    public DbSet<StatisticalReportExportOperation> StatisticalReportExportOperations =>
        Set<StatisticalReportExportOperation>();

    public async Task<int> RevokeRefreshTokenAsync(
        string tokenHash,
        DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken)
    {
        var token = await RefreshTokens.SingleOrDefaultAsync(
            candidate => candidate.TokenHash == tokenHash && candidate.RevokedAtUtc == null,
            cancellationToken);
        if (token is null)
        {
            return 0;
        }

        token.RevokedAtUtc = revokedAtUtc;
        return 1;
    }

    public async Task<int> RevokeAllRefreshTokensForUserAsync(
        long userId,
        DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken)
    {
        var tokens = await RefreshTokens
            .Where(candidate => candidate.UserId == userId && candidate.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var token in tokens)
        {
            token.RevokedAtUtc = revokedAtUtc;
        }

        return tokens.Count;
    }

    public async Task<DateTimeOffset?> RecordFailedLoginAsync(
        long userId,
        int maxAttempts,
        DateTimeOffset lockoutEndUtc,
        CancellationToken cancellationToken)
    {
        var user = await Users.SingleAsync(candidate => candidate.Id == userId, cancellationToken);
        var reachesLimit = user.FailedLoginAttempts + 1 >= maxAttempts;
        user.FailedLoginAttempts = reachesLimit ? 0 : user.FailedLoginAttempts + 1;
        if (reachesLimit)
            user.LockoutEndUtc = lockoutEndUtc;

        await base.SaveChangesAsync(cancellationToken);
        return user.LockoutEndUtc;
    }

    public async Task<int> DeleteSignOutAuditEventsBeforeAsync(
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken)
    {
        var audits = await AuditLogs
            .Where(audit =>
                audit.ActionType == TripMate.Domain.Common.AuditActionTypes.AuthSignOut &&
                audit.CreatedAtUtc < cutoffUtc)
            .ToListAsync(cancellationToken);
        AuditLogs.RemoveRange(audits);
        await SaveChangesAsync(cancellationToken);
        return audits.Count;
    }

    public DbSet<SystemConfig> SystemConfigs => Set<SystemConfig>();

    public DbSet<LandingContentVersion> LandingContentVersions => Set<LandingContentVersion>();

    public DbSet<TourSearchRequest> TourSearchRequests => Set<TourSearchRequest>();

    public DbSet<TourMarketPriceReference> TourMarketPriceReferences => Set<TourMarketPriceReference>();

    public DbSet<TourRecommendationLog> TourRecommendationLogs => Set<TourRecommendationLog>();

    public Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken) =>
        operation(cancellationToken);

    public Task<T> ExecuteInSerializableTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken) =>
        operation(cancellationToken);

    public Task<int> RevokeActiveTicketQrCodesAsync(long bookingId, DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken) => Task.FromResult(0);

    public List<string> FinalizedAvatarReservations { get; } = [];
    public List<string> QueuedAvatarCleanups { get; } = [];

    public Task FinalizeTravelerAvatarReservationAsync(string publicId, CancellationToken cancellationToken)
    {
        FinalizedAvatarReservations.Add(publicId);
        return Task.CompletedTask;
    }

    public Task EnqueueTravelerAvatarCleanupAsync(string publicId, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        QueuedAvatarCleanups.Add(publicId);
        return Task.CompletedTask;
    }

    public void ClearTrackedEntities() => ChangeTracker.Clear();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(ApplicationDbContext).Assembly);

        modelBuilder.Entity<PoiGuideRevision>().Property(r => r.RowVersion).ValueGeneratedNever();
        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class ProviderDisabledPoiRankingProvider : IPoiRankingProvider
{
    public static readonly ProviderDisabledPoiRankingProvider Instance = new();

    public Task<Result<PoiRankingResult>> RankAsync(
        PoiRankingRequest request,
        CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The provider-disabled test path cannot call a provider.");
}

internal sealed class NoOpTravelGroupCreationLock : ITravelGroupCreationLock
{
    public Task AcquireAsync(
        long travelerUserId,
        Guid idempotencyKey,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireTripAsync(long tripId, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class NoOpGroupInvitationLock : IGroupInvitationLock
{
    public Task AcquireAsync(
        long groupId,
        long travelerUserId,
        Guid idempotencyKey,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireCodeAsync(
        string inviteCode,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

internal sealed class NoOpGroupJoinLock : IGroupJoinLock
{
    public Task AcquireOperationLockAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireCodeLockAsync(string normalizedInviteCode, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireGroupLockAsync(long groupId, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

internal sealed class NoOpGroupLeaveLock : IGroupLeaveLock
{
    public Task AcquireOperationLockAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireGroupLockAsync(long groupId, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

internal sealed class NoOpSchedulingRequestLock : ISchedulingRequestLock
{
    public Task AcquireAsync(
        long travelerUserId,
        Guid idempotencyKey,
        CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class NoOpTripReviewWriteLock : TripMate.Application.Features.TripReviews.Common.ITripReviewWriteLock
{
    public Task AcquireAsync(long bookingId, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class NoOpTourMediaUploadLock : ITourMediaUploadLock
{
    public Task AcquireOperationAsync(long tourId, long actorUserId, Guid idempotencyKey,
        CancellationToken cancellationToken) => Task.CompletedTask;

    public Task AcquireTourAsync(long tourId, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class NoOpTourSearchIndexOutboxStore : TripMate.Infrastructure.Persistence.ITourSearchIndexOutboxStore
{
    public Task<IReadOnlyList<TripMate.Infrastructure.Persistence.TourSearchIndexClaim>> ClaimDueAsync(
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        int batchSize,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TripMate.Infrastructure.Persistence.TourSearchIndexClaim>>([]);

    public Task CompleteBatchAsync(
        IReadOnlyList<TripMate.Infrastructure.Persistence.TourSearchIndexClaim> claims,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken) => Task.CompletedTask;

    public Task FailBatchAsync(
        IReadOnlyList<TripMate.Infrastructure.Persistence.TourSearchIndexClaim> claims,
        string safeErrorCode,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class NoOpTourMediaCleanupOutboxStore : ITourMediaCleanupOutboxStore
{
    public Task<IReadOnlyList<TourMediaCleanupClaim>> ClaimDueAsync(
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        int batchSize,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TourMediaCleanupClaim>>([]);

    public Task CompleteAsync(long id, Guid leaseToken, DateTimeOffset completedAtUtc, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task RetryAsync(
        long id,
        Guid leaseToken,
        string safeErrorCode,
        DateTimeOffset notBeforeUtc,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken) => Task.CompletedTask;

    public Task ExhaustAsync(
        long id,
        Guid leaseToken,
        string safeErrorCode,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class NoOpItineraryMutationLock : IItineraryMutationLock
{
    public Task AcquireAsync(long itineraryId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireTripAsync(long tripId, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

internal sealed class NoOpAccountCredentialLock : IAccountCredentialLock
{
    public Task AcquireAsync(long userId, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

internal sealed class NoOpRefundManualCompletionLock : IRefundManualCompletionLock
{
    public Task AcquireAsync(long refundId, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class TestRouteDurationProvider : IRouteDurationProvider
{
    public Task<RouteDurationMatrix> GetMatrixAsync(
        IReadOnlyList<RoutePoint> points,
        TransportMode transportMode,
        CancellationToken cancellationToken)
    {
        var durations = new int[points.Count, points.Count];
        for (var row = 0; row < points.Count; row++)
        {
            for (var column = 0; column < points.Count; column++)
            {
                durations[row, column] = row == column ? 0 : 15;
            }
        }

        return Task.FromResult(RouteDurationMatrix.Create(durations));
    }
}

internal sealed class TestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string UserIdHeader = "X-Test-User-Id";
    public const string RoleHeader = "X-Test-Role";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(UserIdHeader, out var userId)
            || !Request.Headers.TryGetValue(RoleHeader, out var role))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Role, role.ToString()),
        ],
        SchemeName);

        var ticket = new AuthenticationTicket(
            new ClaimsPrincipal(identity),
            SchemeName);

        return Task.FromResult(
            AuthenticateResult.Success(ticket));
    }
}
internal sealed class NoOpUserUnlockLock : IUserUnlockLock
{
    public Task AcquireAsync(long administratorUserId, string idempotencyKey, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task AcquireTargetUserAsync(long targetUserId, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

internal sealed class NoOpUserAdministrationNotificationOutboxStore : IUserAdministrationNotificationOutboxStore
{
    public Task<IReadOnlyList<UserAdministrationNotificationClaim>> ClaimDueAsync(
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        int batchSize,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<UserAdministrationNotificationClaim>>([]);

    public Task CompleteAsync(long notificationId, Guid leaseToken, DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<bool> RenewLeaseAsync(long notificationId, Guid leaseToken, DateTimeOffset renewedAtUtc,
        DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task RetryAsync(long notificationId, Guid leaseToken, DateTimeOffset notBeforeAtUtc,
        DateTimeOffset updatedAtUtc, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task FailAsync(long notificationId, Guid leaseToken, DateTimeOffset failedAtUtc,
        CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class UnsupportedInMemoryProvisioningLock : IAccountProvisioningLock
{
    public Task AcquireAsync(string normalizedEmail, string normalizedPhone, IReadOnlyCollection<long> poiIds,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("Account provisioning locking requires the isolated SQL Server fixture.");
}

internal sealed class UnsupportedInMemoryProviderRequestLock : IServiceProviderRequestLock
{
    public Task AcquireAvailabilityAsync(long serviceId, DateTimeOffset startsAt, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Availability locking requires the isolated SQL Server fixture.");
    public Task AcquireOperationAsync(long actorUserId, Guid key, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Service request locking requires the isolated SQL Server fixture.");

    public Task AcquireBookingAsync(long bookingId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Service request locking requires the isolated SQL Server fixture.");
}