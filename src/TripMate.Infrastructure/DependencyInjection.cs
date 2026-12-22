using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using StackExchange.Redis;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Media;
using TripMate.Application.Features.AccountProvisioning;
using TripMate.Application.Features.Admin.ContractTemplates;
using TripMate.Application.Features.Admin.ContractTemplates.Common;
using TripMate.Application.Features.Admin.StatisticalReports.Exports;
using TripMate.Application.Features.Authentication.PasswordReset;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.Features.Bookings.DirectRefunds.Common;
using TripMate.Application.Features.Bookings.DirectRefunds.Deadline;
using TripMate.Application.Features.Bookings.DirectRefunds.Overdue;
using TripMate.Application.Features.Bookings.Refunds;
using TripMate.Application.Features.Complaints.PartialRefundProposals;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.GetDetail;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.Operator.CheckIn.Common;
using TripMate.Application.Features.Operator.Payouts.Common;
using TripMate.Application.Features.Operator.PostTripComplaints.Deadlines;
using TripMate.Application.Features.Operator.Revenue.Exports.Common;
using TripMate.Application.Features.Payouts.DailySettlement;
using TripMate.Application.Features.PointsOfInterest.ExternalReviews;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Explanation;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Shadow;
using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.Features.Tickets.Common;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.Features.Traveler.PostTripComplaints.Common;
using TripMate.Application.Features.TravelGroups.ManageInvitation;
using TripMate.Application.Features.TripAlerts.Common;
using TripMate.Application.Features.TripAlerts.Weather;
using TripMate.Application.Features.TripReviews.Common;
using TripMate.Application.Features.TripReviews.Media;
using TripMate.Application.Features.Weather.Processing;
using TripMate.Application.Features.Weather.PublicForecast;
using TripMate.Infrastructure.Ai;
using TripMate.Infrastructure.AiExplanation;
using TripMate.Infrastructure.AiRanking;
using TripMate.Infrastructure.Authentication;
using TripMate.Infrastructure.Complaints;
using TripMate.Infrastructure.Contracts.Templates;
using TripMate.Infrastructure.DirectRefunds;
using TripMate.Infrastructure.Email;
using TripMate.Infrastructure.ExternalReviews;
using TripMate.Infrastructure.Media;
using TripMate.Infrastructure.Media.Cloudinary;
using TripMate.Infrastructure.Persistence;
using TripMate.Infrastructure.Reporting;
using TripMate.Infrastructure.Reviews.Media;
using TripMate.Infrastructure.Reviews.Moderation;
using TripMate.Infrastructure.Routing;
using TripMate.Infrastructure.Security;
using TripMate.Infrastructure.Services;
using TripMate.Infrastructure.Services.Audit;
using TripMate.Infrastructure.Services.Payment;
using TripMate.Infrastructure.Services.Redis;
using TripMate.Infrastructure.Services.TourSemanticSearch;
using TripMate.Infrastructure.SupportChat;
using TripMate.Infrastructure.TripAlerts;
using TripMate.Infrastructure.Weather;

namespace TripMate.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSupportChat(configuration);
        services.AddProductionTourSemanticSearch(configuration);
        services.Configure<TripMate.Application.Features.Operator.Contracts.Common.OperatorContractOptions>(
            configuration.GetSection(TripMate.Application.Features.Operator.Contracts.Common.OperatorContractOptions.SectionName));
        services.AddScoped<TripMate.Application.Features.Operator.Contracts.OperatorContractIssuer>();
        services.AddScoped<TripMate.Application.Features.Operator.Contracts.OperatorContractWorkflow>();
        services.AddScoped<TripMate.Application.Features.Operator.Contracts.Common.IContractSignatureImageInspector, TripMate.Infrastructure.Contracts.ContractSignatureImageInspector>();
        services.AddScoped<TripMate.Application.Features.Operator.Contracts.Common.IContractPdfSignatureStamper, TripMate.Infrastructure.Contracts.ContractPdfSignatureStamper>();
        services.AddScoped<TripMate.Application.Features.Operator.Contracts.Common.IOperatorContractDocumentComposer, TripMate.Infrastructure.Contracts.PdfAcroFormContractDocumentComposer>();
        services.AddScoped<TripMate.Application.Features.Operator.Contracts.Common.IOperatorContractOtpProtector>(provider =>
            new TripMate.Infrastructure.Contracts.OperatorContractOtpProtector(() => provider.GetRequiredService<IOtpProtectionService>()));
        services.AddScoped<TripMate.Application.Features.Operator.Contracts.Common.IOperatorContractOtpEmailSender>(provider =>
            new TripMate.Infrastructure.Contracts.OperatorContractOtpEmailSender(() => provider.GetRequiredService<IUserAdministrationNotificationEmailSender>()));
        if (configuration.GetValue<bool>("OperatorContracts:Enabled"))
            services.AddHostedService<OperatorContractPreparationBackgroundService>();
        services.Configure<ContractTemplateArtifactOptions>(configuration.GetSection("ContractTemplates:Artifacts"));
        services.Configure<ContractTemplateRendererOptions>(configuration.GetSection("ContractTemplates:Renderer"));
        services.AddScoped<IContractTemplateDocumentProcessor, PdfAcroFormContractTemplateProcessor>();
        services.AddScoped<IContractTemplateArtifactStorage, PrivateContractTemplateArtifactStorage>();
        services.AddScoped<IContractTemplatePdfRenderer, PdfAcroFormContractTemplateRenderer>();
        services.AddScoped<ContractTemplateWorkflow>();
        if (configuration.GetValue<bool>("ContractTemplates:PreviewWorkerEnabled"))
            services.AddHostedService<ContractTemplatePreviewBackgroundService>();
        // Database-first: the schema is owned by database/tripmate_schema_v7.sql, applied via
        // database/apply-schema.sh. This context only maps to it — no EF Core migrations here.
        services.AddSingleton<ServiceBookingPushQueue>();
        services.AddScoped<IServiceBookingPushTransport, FirebaseServiceBookingPushTransport>();
        services.AddScoped<ServiceBookingPushDispatcher>();
        services.AddHostedService<ServiceBookingPushDeliveryService>();
        services.AddSingleton(sp =>
            new InAppNotificationChangeInterceptor(
                sp.GetService<IInAppNotificationNotifier>(),
                sp.GetRequiredService<ServiceBookingPushQueue>().Enqueue));
        services.AddDbContext<ApplicationDbContext>((sp, options) =>
            options
                .UseSqlServer(configuration.GetConnectionString("Default"))
                .AddInterceptors(sp.GetRequiredService<InAppNotificationChangeInterceptor>()));

        services.AddScoped<IApplicationDbContext>(sp =>
            sp.GetRequiredService<ApplicationDbContext>());

        services.AddScoped<IAccountProvisioningEmailSender, AccountProvisioningEmailSender>();
        services.AddScoped<IAccountProvisioningLock, SqlServerAccountProvisioningLock>();
        services.AddScoped<TripMate.Application.Features.PointsOfInterest.Deactivate.IPoiDeactivationLock, SqlServerPoiDeactivationLock>();
        services.AddScoped<IAccountProvisioningPersistenceErrors, SqlServerAccountProvisioningPersistenceErrors>();
        services.AddScoped<IServiceProviderRequestLock, SqlServerServiceProviderRequestLock>();
        services.AddScoped<ProviderRequestMutationService>();
        services.AddScoped<ServiceRequestLifecycleProcessor>();
        services.AddScoped<TripMate.Application.Features.CommercialServices.Payments.ServicePaymentCompletion>();
        services.AddScoped<IItineraryServiceBookingReader, ItineraryServiceBookingReader>();
        services.AddHostedService<ServiceRequestLifecycleHostedService>();

        // TM-226: Commission Statements & Reconciliation (UC-81-83)
        services.AddScoped<TripMate.Application.Features.Providers.CommissionStatements.ICommissionStatementService, TripMate.Application.Features.Providers.CommissionStatements.CommissionStatementService>();
        services.AddScoped<TripMate.Application.Features.Providers.CommissionStatements.ProviderCommissionQueryHandler>();
        services.AddScoped<TripMate.Application.Features.Providers.CommissionStatements.ReportCommissionPaymentCommandHandler>();
        services.AddScoped<TripMate.Application.Features.Providers.CommissionStatements.AdminReconciliationQueryHandler>();
        services.AddScoped<TripMate.Application.Features.Providers.CommissionStatements.AdminReconciliationCommandHandler>();
        services.AddHostedService<CommissionStatementLifecycleHostedService>();

        // Direct Commission automation for the OperatorDirect (Tour Operator) payment model — separate
        // from the Service Provider commission system above.
        services.AddScoped<TripMate.Application.Features.Operator.CommissionStatements.IDirectCommissionStatementAutomationService,
            TripMate.Application.Features.Operator.CommissionStatements.DirectCommissionStatementAutomationService>();
        services.AddHostedService<DirectCommissionStatementLifecycleHostedService>();
        services.AddOptions<TripAlertOptions>()
            .Bind(configuration.GetSection(TripAlertOptions.SectionName))
            .Validate(options => options.ScanInterval > TimeSpan.Zero, "Trip alert scan interval must be positive.")
            .Validate(options => options.ScheduleDelayThreshold > TimeSpan.Zero, "Delay threshold must be positive.")
            .Validate(options => options.DeviationCooldown > TimeSpan.Zero, "Deviation cooldown must be positive.")
            .Validate(options => options.DeliveryLease > TimeSpan.Zero, "Delivery lease must be positive.")
            .Validate(options => options.AdvisoryRainMmPerHour >= 0
                && options.SevereRainMmPerHour > options.AdvisoryRainMmPerHour
                && options.ExtremeRainMmPerHour > options.SevereRainMmPerHour,
                "Weather thresholds are invalid.")
            .ValidateOnStart();
        services.AddOptions<TripMate.Application.Features.Rerouting.Common.ReroutingOptions>()
            .Bind(configuration.GetSection(TripMate.Application.Features.Rerouting.Common.ReroutingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<TripMate.Application.Features.Rerouting.Common.ReroutingOptions>,
            TripMate.Application.Features.Rerouting.Common.ReroutingOptionsValidator>();
        services.AddMemoryCache();
        services.AddOptions<TomorrowWeatherOptions>()
            .Bind(configuration.GetSection(TomorrowWeatherOptions.SectionName))
            .Validate(options => !options.Enabled || !string.IsNullOrWhiteSpace(options.ApiKey),
                "Tomorrow API key is required when weather integration is enabled.")
            .Validate(options => options.CacheDuration > TimeSpan.Zero
                && options.CacheDuration <= TimeSpan.FromMinutes(10),
                "Tomorrow cache duration must be at most ten minutes.")
            .ValidateOnStart();
        services.AddHttpClient<ITripWeatherProvider, TomorrowTripWeatherProvider>((provider, client) =>
        {
            var weather = provider.GetRequiredService<IOptions<TomorrowWeatherOptions>>().Value;
            client.BaseAddress = new Uri(weather.BaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddOptions<WeatherTipsOptions>()
            .Bind(configuration.GetSection(WeatherTipsOptions.SectionName))
            .Validate(options => options.TimeoutSeconds is >= WeatherTipsOptions.MinTimeoutSeconds
                and <= WeatherTipsOptions.MaxTimeoutSeconds,
                "WeatherTips timeout must be between 1 and 10 seconds.")
            .ValidateOnStart();
        services.AddOptions<TripMate.Application.Features.Itineraries.PreTripCheck.PreTripCheckOptions>()
            .Bind(configuration.GetSection(TripMate.Application.Features.Itineraries.PreTripCheck.PreTripCheckOptions.SectionName))
            .Validate(options => options.ForecastTimeoutSeconds is
                    >= TripMate.Application.Features.Itineraries.PreTripCheck.PreTripCheckOptions.MinForecastTimeoutSeconds
                    and <= TripMate.Application.Features.Itineraries.PreTripCheck.PreTripCheckOptions.MaxForecastTimeoutSeconds,
                "PreTripCheck forecast timeout must be between 1 and 30 seconds.")
            .Validate(options => options.ScanInterval
                    >= TripMate.Application.Features.Itineraries.PreTripCheck.PreTripCheckOptions.MinScanInterval
                    && options.ScanInterval
                    <= TripMate.Application.Features.Itineraries.PreTripCheck.PreTripCheckOptions.MaxScanInterval,
                "PreTripCheck scan interval must be between 1 minute and 1 hour.")
            .ValidateOnStart();
        services.AddScoped<
            TripMate.Application.Features.Itineraries.PreTripCheck.IPreTripCheckEvaluator,
            TripMate.Application.Features.Itineraries.PreTripCheck.PreTripCheckEvaluator>();
        services.AddScoped<TripMate.Application.Features.Itineraries.PreTripCheck.PreTripCheckScanner>();
        services.AddHostedService<PreTripCheckBackgroundService>();
        services.AddHttpClient<IDayForecastProvider, TomorrowDayForecastProvider>((provider, client) =>
        {
            var weather = provider.GetRequiredService<IOptions<TomorrowWeatherOptions>>().Value;
            client.BaseAddress = new Uri(weather.BaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddOptions<TripMate.Application.Features.Scheduling.Weather.SchedulingWeatherOptions>()
            .Bind(configuration.GetSection(TripMate.Application.Features.Scheduling.Weather.SchedulingWeatherOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<TripMate.Application.Features.Scheduling.Weather.SchedulingWeatherOptions>,
            TripMate.Application.Features.Scheduling.Weather.SchedulingWeatherOptionsValidator>();
        services.AddTransient<TripMate.Application.Features.Scheduling.Weather.SchedulingWeatherForecaster>();
        services.AddOptions<PublicWeatherOptions>()
            .Bind(configuration.GetSection(PublicWeatherOptions.SectionName))
            .Validate(options => !options.Enabled || !string.IsNullOrWhiteSpace(options.ApiKey),
                "PublicWeather API key is required when the public weather forecast is enabled.")
            .Validate(options => options.CacheDuration > TimeSpan.Zero, "PublicWeather cache duration must be positive.")
            .ValidateOnStart();
        services.AddHttpClient<IPublicWeatherForecastProvider, TomorrowPublicForecastProvider>((provider, client) =>
        {
            var weather = provider.GetRequiredService<IOptions<PublicWeatherOptions>>().Value;
            client.BaseAddress = new Uri(weather.BaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddScoped<AlertDeliveryQueue>();
        services.AddScoped<FirebaseTripAlertPushSender>();
        services.AddScoped<IChatPushNotifier, FirebaseChatPushNotifier>();
        services.AddHostedService<TripAlertScanBackgroundService>();
        services.AddHostedService<TripAlertDeliveryBackgroundService>();
        services.AddSingleton<IOperatorRegistrationConstraintClassifier,
            OperatorRegistrationConstraintClassifier>();
        services.AddScoped<ITravelGroupCreationLock, SqlServerTravelGroupCreationLock>();
        services.AddScoped<IItineraryMutationLock, SqlServerItineraryMutationLock>();
        services.AddScoped<IItineraryAccessService, ItineraryAccessService>();
        services.AddScoped<IItineraryVersionService, ItineraryVersionService>();
        services.AddScoped<IGroupInvitationLock, SqlServerGroupInvitationLock>();
        services.AddScoped<IGroupJoinLock, SqlServerGroupJoinLock>();
        services.AddScoped<IUserUnlockLock, SqlServerUserUnlockLock>();
        services.AddScoped<IGroupLeaveLock, SqlServerGroupLeaveLock>();
        services.AddSingleton<IGroupInvitationCodeGenerator, RandomGroupInvitationCodeGenerator>();
        services.AddScoped<ISchedulingRequestLock, SqlServerSchedulingRequestLock>();
        services.AddScoped<TripMate.Application.Features.Trips.Planning.TripPlanner>();
        services.AddOptions<TripMate.Application.Features.Trips.Common.TripOptions>()
            .Bind(configuration.GetSection(TripMate.Application.Features.Trips.Common.TripOptions.SectionName));
        services.AddScoped<ITripReviewContextReader, SqlServerTripReviewContextReader>();
        services.AddScoped<ITripReviewWriteLock, SqlServerTripReviewWriteLock>();
        services.AddSingleton<ITripReviewPersistenceErrorClassifier, SqlServerTripReviewPersistenceErrorClassifier>();
        services.AddSingleton<IBookingCancellationPersistenceErrorClassifier,
            SqlServerBookingCancellationPersistenceErrorClassifier>();
        services.AddSingleton<ICheckInPersistenceErrorClassifier,
            SqlServerCheckInPersistenceErrorClassifier>();
        services.AddSingleton<IPayoutPersistenceErrorClassifier, SqlServerPayoutPersistenceErrorClassifier>();
        services.AddScoped<IRefundManualCompletionLock, SqlServerRefundManualCompletionLock>();
        services.AddSingleton<IReviewContentModerator, LocalReviewContentModerator>();
        services.AddSingleton<IReviewImageInspector, ReviewImageInspector>();
        services.AddScoped<SqlServerReviewMediaJournal>();
        services.AddScoped<IReviewMediaJournal>(sp => sp.GetRequiredService<SqlServerReviewMediaJournal>());
        services.AddScoped<IReviewMediaRecoveryJournal>(sp => sp.GetRequiredService<SqlServerReviewMediaJournal>());
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<ReviewCloudinaryOptions>()
            .Bind(configuration.GetSection("Cloudinary"))
            .Validate(
                options => options.ReviewMediaFolderRoot == ReviewCloudinaryOptions.StableReviewMediaFolderRoot,
                "Cloudinary review media root is immutable for this schema version.")
            .ValidateOnStart();
        services.AddSingleton<IReviewCloudinaryClient, ReviewCloudinarySdkClient>();
        services.AddSingleton<IReviewMediaStorage, CloudinaryReviewMediaStorage>();
        services.AddScoped<ReviewMediaCoordinator>();
        services.AddScoped<IReviewMediaCoordinator>(sp => sp.GetRequiredService<ReviewMediaCoordinator>());
        services.AddScoped<ReviewMediaRecoveryRunner>();
        services.AddHostedService<ReviewMediaRecoveryService>();

        services.AddScoped<ITourMediaUploadLock, SqlServerTourMediaUploadLock>();
        services.AddScoped<ITourMediaCleanupOutboxStore, SqlServerTourMediaCleanupOutboxStore>();
        services.AddScoped<TourMediaCleanupProcessor>();
        services.AddSingleton<SqlOperatorDocumentCleanupJournal>();
        services.AddSingleton<IOperatorDocumentCleanupJournal>(sp =>
            sp.GetRequiredService<SqlOperatorDocumentCleanupJournal>());
        services.AddHostedService<OperatorDocumentCleanupBackgroundService>();
        services.AddScoped<IUserAdministrationNotificationOutboxStore, SqlServerUserAdministrationNotificationOutboxStore>();
        services.AddScoped<UserAdministrationNotificationDeliveryProcessor>();

        services.AddOptions<TourMediaCleanupOptions>()
            .Bind(configuration.GetSection(TourMediaCleanupOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddHostedService<TourMediaCleanupBackgroundService>();
        services.AddOptions<UserAdministrationNotificationDeliveryOptions>()
            .Bind(configuration.GetSection(UserAdministrationNotificationDeliveryOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddHostedService<UserAdministrationNotificationDeliveryBackgroundService>();
        services.AddScoped<TourApprovalNoticeDeliveryProcessor>();
        services.AddHostedService<TourApprovalNoticeDeliveryBackgroundService>();
        services.AddScoped<TourRejectionNoticeDeliveryProcessor>();
        services.AddHostedService<TourRejectionNoticeDeliveryBackgroundService>();

        services.AddOptions<CloudinaryOptions>()
            .Bind(configuration.GetSection(CloudinaryOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<CloudinaryOptions>, CloudinaryOptionsValidator>();
        services.AddSingleton<ICloudinaryClient, CloudinarySdkClient>();
        services.AddSingleton<IComplaintEvidenceStorage>(serviceProvider =>
        {
            IHostEnvironment environment = serviceProvider.GetRequiredService<IHostEnvironment>();
            return environment.IsDevelopment()
                ? new LocalDevelopmentComplaintEvidenceStorage()
                : new CloudinaryComplaintEvidenceStorage(
                    serviceProvider.GetRequiredService<ICloudinaryClient>(),
                    serviceProvider.GetRequiredService<ILogger<CloudinaryComplaintEvidenceStorage>>());
        });

        // Direct Operator Refund evidence storage (Phase 3 Task 13)
        services.AddSingleton<IDirectRefundEvidenceStorage>(serviceProvider =>
        {
            IHostEnvironment environment = serviceProvider.GetRequiredService<IHostEnvironment>();
            // Production: replace with Cloudinary or S3 implementation
            return new LocalDevelopmentDirectRefundEvidenceStorage();
        });

        services.AddSingleton<ITourMediaImageInspector, SkiaSharpTourMediaImageInspector>();
        services.AddSingleton<ITourMediaStorage, CloudinaryTourMediaStorage>();
        services.AddSingleton<TripMate.Application.Features.PointsOfInterest.Create.IPoiPhotoStorage, CloudinaryPoiPhotoStorage>();
        services.AddSingleton<ILandingContentMediaStorage, CloudinaryLandingContentMediaStorage>();
        services.AddSingleton<ITravelerAvatarStorage, CloudinaryTravelerAvatarStorage>();
        services.AddSingleton<SqlTravelerAvatarCleanupJournal>();
        services.AddSingleton<ITravelerAvatarCleanupJournal>(sp =>
            sp.GetRequiredService<SqlTravelerAvatarCleanupJournal>());
        services.AddHostedService<TravelerAvatarCleanupBackgroundService>();
        services.AddSingleton<IOperatorDocumentStorage, CloudinaryOperatorDocumentStorage>();
        services.AddSingleton<IOperatorLogoStorage, CloudinaryOperatorLogoStorage>();
        services.AddSingleton<IRevenueExportStorage, CloudinaryRevenueExportStorage>();
        services.AddSingleton<IRevenueExportRenderer, XlsxRevenueExportRenderer>();
        services.AddSingleton<IStatisticalReportExportRenderer, StatisticalReportExportRenderer>();

        services.AddOptions<RevenueExportOptions>()
            .Bind(configuration.GetSection(RevenueExportOptions.SectionName));
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<RevenueExportOptions>>().Value);
        services.AddScoped<TripMate.Application.Features.Operator.Revenue.Exports.Worker.RevenueExportWorkerProcessor>();
        services.AddScoped<TripMate.Application.Features.Operator.Revenue.Exports.Worker.RevenueExportExpiryProcessor>();
        services.AddHostedService<RevenueExportWorkerBackgroundService>();
        services.AddHostedService<RevenueExportExpiryBackgroundService>();
        services.AddHostedService<StatisticalPeriodCloseBackgroundService>();

        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.AddOptions<MapboxRoutingOptions>()
            .Bind(configuration.GetSection(MapboxRoutingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MapboxRoutingOptions>, MapboxRoutingOptionsValidator>();
        services.AddOptions<SchedulingGenerationOptions>()
            .Bind(configuration.GetSection(SchedulingGenerationOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<SchedulingGenerationOptions>,
            SchedulingGenerationOptionsValidator>();
        services.AddSingleton(serviceProvider => serviceProvider
            .GetRequiredService<IOptions<SchedulingGenerationOptions>>()
            .Value);
        services.AddOptions<PersonalizationOptions>()
            .Bind(configuration.GetSection(PersonalizationOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<PersonalizationOptions>,
            PersonalizationOptionsValidator>();
        services.AddSingleton<PersonalParamsFactory>();
        services.AddSingleton<WeightedRequestInputsFactory>();
        services.AddOptions<TimeFitOptions>()
            .Bind(configuration.GetSection(TimeFitOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<TimeFitOptions>,
            TimeFitOptionsValidator>();
        services.AddSingleton(serviceProvider => serviceProvider
            .GetRequiredService<IOptions<TimeFitOptions>>()
            .Value);
        services.AddOptions<ShadowOptions>()
            .Bind(configuration.GetSection(ShadowOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<ShadowOptions>,
            ShadowOptionsValidator>();
        services.AddSingleton(serviceProvider => serviceProvider
            .GetRequiredService<IOptions<ShadowOptions>>()
            .Value);
        services.AddSingleton<ShadowSchedulingRunner>();
        services.AddSingleton<IShadowSchedulingRunner>(sp => sp.GetRequiredService<ShadowSchedulingRunner>());
        services.AddHostedService(sp => sp.GetRequiredService<ShadowSchedulingRunner>());
        services.AddOptions<TimeOfDayOptions>()
            .Bind(configuration.GetSection(TimeOfDayOptions.SectionName))
            .Validate(options => options.MaxExtraMinutes is >= 0 and <= 120, "TimeOfDay:MaxExtraMinutes must be between 0 and 120.")
            .Validate(options => options.NormalExtraMinutes is >= 0 and <= 120, "TimeOfDay:NormalExtraMinutes must be between 0 and 120.")
            .Validate(options => options.SunriseExtraMinutes is >= 0 and <= 120, "TimeOfDay:SunriseExtraMinutes must be between 0 and 120.")
            .Validate(options => options.EarlyTripCutoffMinutes is >= 0 and < 24 * 60, "TimeOfDay:EarlyTripCutoffMinutes must be between 0 and 1439.")
            .ValidateOnStart();
        services.AddSingleton(serviceProvider => serviceProvider
            .GetRequiredService<IOptions<TimeOfDayOptions>>()
            .Value);
        services.AddOptions<SchedulingReservationOptions>()
            .Bind(configuration.GetSection(SchedulingReservationOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<SchedulingReservationOptions>,
            SchedulingReservationOptionsValidator>();
        services.AddSingleton(serviceProvider => serviceProvider
            .GetRequiredService<IOptions<SchedulingReservationOptions>>()
            .Value);
        services.AddOptions<TourBookingOptions>()
            .Bind(configuration.GetSection(TourBookingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TourBookingOptions>, TourBookingOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<TourBookingOptions>>().Value);
        services.AddHostedService<PendingBookingExpiryBackgroundService>();
        services.AddHostedService<BalancePaymentLifecycleBackgroundService>();
        services.AddOptions<TripMate.Application.Features.Traveler.Bookings.Reminders.TripReminderOptions>()
            .Bind(configuration.GetSection(TripMate.Application.Features.Traveler.Bookings.Reminders.TripReminderOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TripMate.Application.Features.Traveler.Bookings.Reminders.TripReminderOptions>,
            TripMate.Application.Features.Traveler.Bookings.Reminders.TripReminderOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<TripMate.Application.Features.Traveler.Bookings.Reminders.TripReminderOptions>>().Value);
        services.AddHostedService<TripReminderBackgroundService>();
        services.AddOptions<TripMate.Application.Features.Traveler.Bookings.Completion.TourCompletionOptions>()
            .Bind(configuration.GetSection(TripMate.Application.Features.Traveler.Bookings.Completion.TourCompletionOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TripMate.Application.Features.Traveler.Bookings.Completion.TourCompletionOptions>,
            TripMate.Application.Features.Traveler.Bookings.Completion.TourCompletionOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<TripMate.Application.Features.Traveler.Bookings.Completion.TourCompletionOptions>>().Value);
        services.AddHostedService<TourCompletionBackgroundService>();
        services.AddScoped<TripMate.Application.Features.Coupons.Lifecycle.VoucherExpirationTrackerProcessor>();
        services.AddHostedService<VoucherExpirationTrackerBackgroundService>();

        services.AddOptions<RefundProcessingOptions>()
            .Bind(configuration.GetSection(RefundProcessingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<RefundProcessingOptions>, RefundProcessingOptionsValidator>();
        services.AddSingleton(serviceProvider => serviceProvider.GetRequiredService<IOptions<RefundProcessingOptions>>().Value);
        services.AddScoped<RefundProcessor>();
        services.AddHostedService<RefundProcessingBackgroundService>();

        services.AddOptions<OperatorConfirmationDeadlineOptions>()
            .Bind(configuration.GetSection(OperatorConfirmationDeadlineOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OperatorConfirmationDeadlineOptions>, OperatorConfirmationDeadlineOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<OperatorConfirmationDeadlineOptions>>().Value);
        services.AddScoped<OperatorConfirmationDeadlineProcessor>();
        services.AddHostedService<OperatorConfirmationDeadlineBackgroundService>();

        services.AddOptions<ReturnDeadlineOptions>()
            .Bind(configuration.GetSection(ReturnDeadlineOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ReturnDeadlineOptions>, ReturnDeadlineOptionsValidator>();
        services.AddSingleton(serviceProvider => serviceProvider.GetRequiredService<IOptions<ReturnDeadlineOptions>>().Value);
        services.AddScoped<ReturnDeadlineProcessor>();
        services.AddHostedService<ReturnDeadlineBackgroundService>();

        services.AddOptions<OperatorComplaintDeadlineOptions>()
            .Bind(configuration.GetSection(OperatorComplaintDeadlineOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OperatorComplaintDeadlineOptions>, OperatorComplaintDeadlineOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<OperatorComplaintDeadlineOptions>>().Value);
        services.AddScoped<OperatorComplaintDeadlineProcessor>();
        services.AddScoped<TripMate.Application.Features.Complaints.StaffReview.StaffComplaintEvidenceDeadlineProcessor>();
        services.AddHostedService<OperatorComplaintDeadlineBackgroundService>();

        // UC-75: backed by PostTripComplaint and Refund aggregates (UC-68, UC-69).
        services.AddScoped<IPartialRefundProposalStore, PostTripComplaintProposalStore>();
        services.AddScoped<IComplaintRefundRequestCreator, PostTripComplaintRefundRequestCreator>();
        services.AddOptions<PartialRefundProposalDeadlineOptions>()
            .Bind(configuration.GetSection(PartialRefundProposalDeadlineOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PartialRefundProposalDeadlineOptions>,
            PartialRefundProposalDeadlineOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<PartialRefundProposalDeadlineOptions>>().Value);
        services.AddScoped<PartialRefundProposalDeadlineProcessor>();
        services.AddHostedService<PartialRefundProposalDeadlineBackgroundService>();

        // Direct Operator Refund deadline sweep (Phase 3 Task 15)
        services.AddOptions<DirectRefundDeadlineOptions>()
            .Bind(configuration.GetSection(DirectRefundDeadlineOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DirectRefundDeadlineOptions>,
            DirectRefundDeadlineOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<DirectRefundDeadlineOptions>>().Value);
        services.AddScoped<DirectRefundDeadlineProcessor>();
        services.AddOptions<OverdueTransferLockOptions>()
            .Bind(configuration.GetSection(OverdueTransferLockOptions.SectionName));
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<OverdueTransferLockOptions>>().Value);
        services.AddScoped<OverdueRefundTransferLockProcessor>();
        services.AddHostedService<DirectRefundDeadlineBackgroundService>();

        // DAILY-PAYOUT-TRANSFER (SRS v11 UC-71 to UC-74): the simulated transfer gateway is the
        // production binding until a real one (VNPay/PayOS/banking) is implemented — see spec
        // "Chế độ giả lập". Swapping it out later does not change anything registered below.
        services.AddSingleton<IPayoutTransferScenario, AlwaysSucceedPayoutTransferScenario>();
        services.AddSingleton<IPayoutTransferGateway, SimulatedPayoutTransferGateway>();
        services.AddScoped<DailyPayoutEligibilityReader>();
        services.AddScoped<DailyPayoutRunProcessor>();
        services.AddScoped<DailyPayoutRetrySweepProcessor>();
        services.AddSingleton(new DailyPayoutOptions());

        services.AddOptions<PaymentOptions>()
            .Bind(configuration.GetSection(PaymentOptions.SectionName));
        var legacyPayOs = configuration.GetSection(PaymentOptionsConfiguration.LegacyPayOsSectionName)
            .Get<PayOsOptions>();
        services.PostConfigure<PaymentOptions>(options =>
            PaymentOptionsConfiguration.ApplyLegacyPayOs(options, legacyPayOs));
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<PaymentOptions>>().Value);
        services.AddScoped<IPaymentCompletionProcessor, PaymentCompletionProcessor>();

        var paymentConfig = PaymentOptionsConfiguration.Read(configuration);
        // Checkout uses the configured provider. Refunds use the provider persisted on the
        // original transaction, so keep both supported adapters resolvable independently.
        services.AddHttpClient<PayOsPaymentGateway>();
        services.AddHttpClient("payos-operator");
        services.AddScoped<IOperatorPaymentGatewayFactory, OperatorPaymentGatewayFactory>();
        services.AddScoped<MockPaymentGateway>();
        services.AddScoped<IRefundPaymentGatewayResolver, RefundPaymentGatewayResolver>();
        services.AddScoped<IPaymentGateway>(serviceProvider =>
            string.Equals(paymentConfig.Provider, "PayOS", StringComparison.OrdinalIgnoreCase)
                ? serviceProvider.GetRequiredService<PayOsPaymentGateway>()
                : serviceProvider.GetRequiredService<MockPaymentGateway>());
        var dpKeysPath = configuration["DataProtection:KeysPath"];
        var dpBuilder = services.AddDataProtection().SetApplicationName("TripMate");
        if (!string.IsNullOrWhiteSpace(dpKeysPath))
            dpBuilder.PersistKeysToFileSystem(new DirectoryInfo(dpKeysPath));
        services.AddSingleton<IPiiProtector, DataProtectionPiiProtector>();
        services.AddSingleton<IPaymentCredentialProtector, DataProtectionPaymentCredentialProtector>();
        services.AddHttpClient<IPaymentChannelVerifier, PayOsChannelVerifier>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.MaxResponseContentBufferSize = 64 * 1024;
        })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton<IPushTokenProtector, DataProtectionPushTokenProtector>();
        services.AddOptions<NavigationSessionOptions>()
            .Bind(configuration.GetSection(NavigationSessionOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<NavigationSessionOptions>, NavigationSessionOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<NavigationSessionOptions>>().Value);
        services.AddOptions<OfflineSyncOptions>()
            .Bind(configuration.GetSection(OfflineSyncOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OfflineSyncOptions>, OfflineSyncOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<OfflineSyncOptions>>().Value);
        services.AddOptions<SchedulingRateLimitOptions>()
            .Bind(configuration.GetSection(SchedulingRateLimitOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SchedulingRateLimitOptions>, SchedulingRateLimitOptionsValidator>();
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IOptions<SchedulingRateLimitOptions>>().Value);
        services.AddSingleton<GenerateRateLimiterMetrics>();

        services.AddOptions<CheckInAuditJournalOptions>()
            .Bind(configuration.GetSection(CheckInAuditJournalOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<CheckInAuditJournalOptions>, CheckInAuditJournalOptionsValidator>();
        services.AddSingleton(serviceProvider => serviceProvider
            .GetRequiredService<IOptions<CheckInAuditJournalOptions>>().Value);

        var checkInAuditOptions = configuration.GetSection(CheckInAuditJournalOptions.SectionName)
            .Get<CheckInAuditJournalOptions>() ?? new CheckInAuditJournalOptions();
        if (checkInAuditOptions.Enabled)
        {
            services.AddSingleton(serviceProvider =>
            {
                var options = serviceProvider.GetRequiredService<CheckInAuditJournalOptions>();
                string? connectionString = configuration.GetConnectionString(options.RedisConnectionStringName);
                if (string.IsNullOrWhiteSpace(connectionString))
                    throw new InvalidOperationException(
                        $"Check-in audit journal requires ConnectionStrings:{options.RedisConnectionStringName}.");
                return CheckInAuditRedisConnection.ConnectAsync(connectionString, options.CommandTimeout)
                    .GetAwaiter().GetResult();
            });
            services.AddSingleton<ICheckInAuditJournal, RedisCheckInAuditJournal>();
            services.AddSingleton<CheckInAuditJournalMetrics>();
            services.AddScoped<CheckInAuditProjector>();
            services.AddHostedService<CheckInAuditProjectionBackgroundService>();
        }
        else
        {
            // Disabled is deliberately fail-closed for check-in. Production rollout must enable
            // the journal only after AOF durability is proven; there is no silent legacy bypass.
            services.AddSingleton<ICheckInAuditJournal, UnavailableCheckInAuditJournal>();
        }

        var rateLimitOptions = configuration.GetSection(SchedulingRateLimitOptions.SectionName)
            .Get<SchedulingRateLimitOptions>() ?? new SchedulingRateLimitOptions();
        if (rateLimitOptions.Provider == SchedulingRateLimitProvider.Redis)
        {
            services.AddSingleton<IConnectionMultiplexer>(serviceProvider =>
            {
                var options = serviceProvider.GetRequiredService<SchedulingRateLimitOptions>();
                var connectionString = configuration.GetConnectionString(
                    options.RedisConnectionStringName);
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new InvalidOperationException(
                        $"Redis rate limit provider requires a valid connection string named '{options.RedisConnectionStringName}'.");
                }

                var redisOptions = ConfigurationOptions.Parse(connectionString);
                redisOptions.AbortOnConnectFail = false;
                int timeoutMilliseconds = (int)Math.Max(
                    1000,
                    options.CommandTimeout.TotalMilliseconds);
                redisOptions.ConnectTimeout = timeoutMilliseconds;
                redisOptions.SyncTimeout = timeoutMilliseconds;
                redisOptions.AsyncTimeout = timeoutMilliseconds;
                return ConnectionMultiplexer.Connect(redisOptions);
            });
            services.AddSingleton<IGenerateRateLimiter, RedisGenerateRateLimiter>();
        }
        else
        {
            services.AddSingleton<IGenerateRateLimiter, InMemoryGenerateRateLimiter>();
        }
        services.AddOptions<PersonalizationRankingOptions>()
            .Bind(configuration.GetSection(PersonalizationRankingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<PersonalizationRankingOptions>,
            PersonalizationRankingOptionsValidator>();
        services.AddOptions<PoiRankingProviderOptions>()
            .Bind(configuration.GetSection(PoiRankingProviderOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<PoiRankingProviderOptions>,
            PoiRankingProviderOptionsValidator>();
        services.AddSingleton(serviceProvider => new InMemoryAiProviderBudget(
            serviceProvider.GetRequiredService<IDateTimeProvider>(),
            new AiProviderBudgetSettings(
                serviceProvider.GetRequiredService<IOptions<PoiRankingProviderOptions>>().Value.RateLimitPerMinute,
                serviceProvider.GetRequiredService<IOptions<PoiRankingProviderOptions>>().Value.MaxConcurrency),
            new AiProviderBudgetSettings(
                serviceProvider.GetRequiredService<IOptions<ExplanationProviderOptions>>().Value.RateLimitPerMinute,
                serviceProvider.GetRequiredService<IOptions<ExplanationProviderOptions>>().Value.MaxConcurrency)));
        services.AddSingleton<IAiProviderBudget>(sp => sp.GetRequiredService<InMemoryAiProviderBudget>());
        services.AddPoiRankingHttpProvider(configuration);
        services.AddOptions<ExplanationProviderOptions>()
            .Bind(configuration.GetSection(ExplanationProviderOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<ExplanationProviderOptions>,
            ExplanationProviderOptionsValidator>();
        services.AddItineraryExplanationHttpProvider(configuration);
        services.AddOptions<ItineraryExplanationExecutionOptions>()
            .Configure<IOptions<ExplanationProviderOptions>>((executionOptions, providerOptions) =>
            {
                ExplanationProviderOptions options = providerOptions.Value;
                executionOptions.Enabled = options.Enabled;
                executionOptions.ProviderTimeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
                executionOptions.OverallTimeout = TimeSpan.FromSeconds(options.OverallTimeoutSeconds);
                executionOptions.MaxAttempts = options.MaxAttempts;
                executionOptions.RetryBaseDelayMilliseconds = options.RetryBaseDelayMilliseconds;
                executionOptions.BackgroundEnabled = options.BackgroundEnabled;
                executionOptions.BackgroundTimeout = TimeSpan.FromSeconds(options.BackgroundTimeoutSeconds);
            })
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<ItineraryExplanationExecutionOptions>,
            ItineraryExplanationExecutionOptionsValidator>();
        services.AddSingleton(serviceProvider => serviceProvider
            .GetRequiredService<IOptions<ItineraryExplanationExecutionOptions>>()
            .Value);

        // Background explanations (specs/UC-10-background-explanation-spec.md): the create request queues the
        // itinerary, the hosted worker asks the AI afterwards. One in-memory list for the whole process; the
        // worker is idle unless AiExplanation:Enabled and AiExplanation:BackgroundEnabled put something on it.
        services.AddSingleton<InMemoryItineraryExplanationQueue>();
        services.AddSingleton<IItineraryExplanationQueue>(serviceProvider =>
            serviceProvider.GetRequiredService<InMemoryItineraryExplanationQueue>());
        services.AddScoped<IBackgroundItineraryExplanationProcessor>(serviceProvider =>
            new BackgroundItineraryExplanationProcessor(
                serviceProvider.GetRequiredService<IApplicationDbContext>(),
                serviceProvider.GetRequiredService<IItineraryExplanationProvider>(),
                serviceProvider.GetRequiredService<ItineraryExplanationExecutionOptions>(),
                serviceProvider.GetService<ILogger<BackgroundItineraryExplanationProcessor>>()));
        services.AddHostedService<ItineraryExplanationBackgroundService>();
        services.AddScoped<PersonalBehaviorFeatureAggregator>();
        services.AddScoped(serviceProvider => new BehaviorProfileBuilder(
            serviceProvider.GetRequiredService<IApplicationDbContext>(),
            serviceProvider.GetRequiredService<IDateTimeProvider>(),
            serviceProvider.GetRequiredService<IOptions<PersonalizationRankingOptions>>().Value,
            serviceProvider.GetRequiredService<ILogger<BehaviorProfileBuilder>>()));
        services.AddScoped(serviceProvider => new PoiRankingOrchestrator(
            serviceProvider.GetRequiredService<PersonalBehaviorFeatureAggregator>(),
            serviceProvider.GetRequiredService<IPoiRankingProvider>(),
            serviceProvider.GetRequiredService<IOptions<PersonalizationRankingOptions>>().Value,
            serviceProvider.GetRequiredService<IOptions<PoiRankingProviderOptions>>().Value.Enabled,
            serviceProvider.GetRequiredService<ILogger<PoiRankingOrchestrator>>(),
            serviceProvider.GetRequiredService<BehaviorProfileBuilder>()));
        services.AddHttpClient<MapboxRouteDurationProvider>(
            (serviceProvider, client) =>
            {
                var routingOptions = serviceProvider
                    .GetRequiredService<Microsoft.Extensions.Options.IOptions<MapboxRoutingOptions>>()
                    .Value;
                client.BaseAddress = new Uri(routingOptions.BaseUrl, UriKind.Absolute);
                client.Timeout = SchedulingReservationOptions.RouteProviderTimeout;
            });
        services.AddScoped<IRouteDurationProvider>(serviceProvider =>
            new CatalogRouteDurationProvider(
                serviceProvider.GetRequiredService<IApplicationDbContext>(),
                serviceProvider.GetRequiredService<MapboxRouteDurationProvider>()));
        services.AddSingleton<
            TripMate.Application.Features.Operator.Tours.Common.ITourRouteDurationCache,
            TripMate.Infrastructure.Routing.MemoryTourRouteDurationCache>();

        // REVIEW2: Tripadvisor (Terra) ratings/reviews and on-demand review translation (Gemini).
        services.Configure<TripadvisorOptions>(configuration.GetSection(TripadvisorOptions.SectionName));
        services.AddSingleton<TripadvisorCallBudget>();
        services.AddHttpClient<ITripadvisorClient, TerraTripadvisorClient>((serviceProvider, client) =>
        {
            var tripadvisorOptions = serviceProvider
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<TripadvisorOptions>>()
                .Value;
            client.BaseAddress = new Uri(tripadvisorOptions.BaseUrl, UriKind.Absolute);
        });
        services.Configure<ReviewTranslationOptions>(configuration.GetSection(ReviewTranslationOptions.SectionName));
        services.AddHttpClient<IReviewTranslator, GeminiReviewTranslator>();
        services.Configure<EmailOptions>(configuration.GetSection(EmailOptions.SectionName));
        services.Configure<GmailApiOptions>(configuration.GetSection(GmailApiOptions.SectionName));
        services.Configure<PasswordResetSecurityOptions>(configuration.GetSection(PasswordResetSecurityOptions.SectionName));
        services.AddTicketQr(configuration);
        services.AddSingleton<ITicketQrPersistenceErrorClassifier, SqlServerTicketQrPersistenceErrorClassifier>();

        // Weather alerts create Operator reviews; they never invoke UC-70 cancellation commands.
        services.AddOptions<TomorrowIoOptions>()
            .Bind(configuration.GetSection(TomorrowIoOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.ApiKey))
                    options.ApiKey = configuration["Tomorrow:ApiKey"] ?? string.Empty;
            })
            .ValidateOnStart();
        services.Configure<WeatherAlertProcessingOptions>(configuration.GetSection(TomorrowIoOptions.SectionName));
        services.AddSingleton<IValidateOptions<TomorrowIoOptions>, TomorrowIoOptionsValidator>();
        services.AddSingleton<ITomorrowWebhookAuthenticator, TomorrowWebhookAuthenticator>();
        services.AddSingleton<IWeatherAlertNormalizer, TomorrowAlertNormalizer>();
        services.AddScoped<IWeatherAlertInboxStore, SqlWeatherAlertInboxStore>();
        services.AddScoped<IWeatherAlertInboxProcessor, WeatherAlertInboxProcessor>();
        services.AddHttpClient<ITomorrowAlertsClient, TomorrowAlertsClient>();
        services.AddHostedService<WeatherAlertInboxBackgroundService>();
        services.AddHostedService<WeatherSafetyReviewEscalationBackgroundService>();
        services.AddHostedService<TomorrowNotificationReconciliationBackgroundService>();
        services.AddHostedService<WeatherLocationSyncBackgroundService>();
        services.AddHostedService<WeatherForecastCheckpointBackgroundService>();

        // UC-06 password reset: zero DB schema; reset state lives in process-local memory only.
        services.AddSingleton<IPasswordResetStateStore, InMemoryPasswordResetStateStore>();
        services.AddSingleton<IPasswordResetAccountLock, InMemoryPasswordResetAccountLock>();

        // UC-07 change password: sp_getapplock (scoped, like ApplicationDbContext) serializes
        // concurrent attempts for one account across every process/container — not only within
        // one in-memory singleton — so a second request cannot revoke a session the first just
        // issued.
        services.AddScoped<IAccountCredentialLock, SqlServerAccountCredentialLock>();
        services.AddSingleton<IOtpCodeGenerator, CryptographicOtpCodeGenerator>();
        services.AddSingleton<IOtpProtectionService, HmacOtpProtectionService>();
        services.AddSingleton<IRequestTimingNormalizer, ResponseTimingNormalizer>();
        services.AddSingleton<PasswordResetEmailQueue>();
        services.AddSingleton<IPasswordResetEmailQueue>(sp =>
            sp.GetRequiredService<PasswordResetEmailQueue>());
        services.AddHostedService<PasswordResetEmailDeliveryService>();
        services.AddScoped<IPasswordResetEligibilityResolver, PasswordResetEligibilityResolver>();
        services.AddSingleton<ISmtpTransportFactory, MailKitSmtpClientFactory>();
        services.AddScoped<SmtpEmailSender>();
        services.AddHttpClient<GmailRestEmailSender>();
        services.AddScoped<IEmailSender>(sp =>
        {
            var gmailOptions = sp.GetRequiredService<IOptions<GmailApiOptions>>().Value;
            return gmailOptions.IsConfigured
                ? sp.GetRequiredService<GmailRestEmailSender>()
                : sp.GetRequiredService<SmtpEmailSender>();
        });
        services.AddScoped<IEmailVerificationSender>(sp =>
        {
            var gmailOptions = sp.GetRequiredService<IOptions<GmailApiOptions>>().Value;
            return gmailOptions.IsConfigured
                ? sp.GetRequiredService<GmailRestEmailSender>()
                : sp.GetRequiredService<SmtpEmailSender>();
        });
        services.AddScoped<IUserAdministrationNotificationEmailSender>(sp =>
        {
            var gmailOptions = sp.GetRequiredService<IOptions<GmailApiOptions>>().Value;
            return gmailOptions.IsConfigured
                ? sp.GetRequiredService<GmailRestEmailSender>()
                : sp.GetRequiredService<SmtpEmailSender>();
        });
        services.AddSingleton<TripMate.Application.Features.Traveler.Invoices.Common.IBookingInvoicePdfRenderer,
            TripMate.Infrastructure.Invoices.BookingInvoicePdfRenderer>();
        services.AddSingleton<TripMate.Application.Features.Traveler.Invoices.Common.IBookingInvoiceEmailCooldown,
            TripMate.Infrastructure.Services.BookingInvoiceEmailCooldown>();
        services.AddScoped<TripMate.Application.Features.Traveler.Invoices.Common.IBookingInvoiceEmailSender,
            ResilientBookingInvoiceEmailSender>();
        services.AddSingleton<BookingInvoiceEmailQueue>();
        services.AddSingleton<TripMate.Application.Features.Traveler.Invoices.Common.IBookingInvoiceEmailQueue>(sp =>
            sp.GetRequiredService<BookingInvoiceEmailQueue>());
        services.AddHostedService<BookingInvoiceEmailDeliveryService>();
        services.AddSingleton<IEmailVerificationResendCooldown, EmailVerificationResendCooldown>();
        services.AddSingleton<FirebaseEmailVerificationLinkService>();
        services.AddSingleton<IEmailVerificationLinkService>(sp =>
            sp.GetRequiredService<FirebaseEmailVerificationLinkService>());
        services.AddSingleton<IEmailVerificationStatusService>(sp =>
            sp.GetRequiredService<FirebaseEmailVerificationLinkService>());

        services.AddDistributedMemoryCache();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.AddScoped<IAuditFailureRecorder, AuditFailureRecorder>();
        services.AddScoped<IPasswordHasherService, PasswordHasherService>();
        services.AddScoped<IPasswordHasher>(sp => sp.GetRequiredService<IPasswordHasherService>());
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddMemoryCache();
        services.AddScoped<IMessageService, MessageService>();
        services.AddSingleton<IFirebaseAuthService, FirebaseAuthService>();

        // UC-05 Sign Out: Audit service
        services.AddScoped<IAuditService, AuditService>();

        // UC-05 Sign Out: Audit retention cleanup job
        services.AddHostedService<AuditRetentionCleanupService>();

        return services;
    }
}