using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

using Serilog;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Api.DevSearch;
using TripMate.Api.Diagnostics;
using TripMate.Api.Middleware;
using TripMate.Api.OpenApi;
using TripMate.Api.Realtime;
using TripMate.Application;
using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Enums;
using TripMate.Infrastructure;
using TripMate.Infrastructure.Authentication;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .WriteTo.Console());
    builder.Services.AddSingleton<Serilog.Core.ILogEventFilter, HubQueryTokenLogFilter>();
    builder.Services.AddSingleton<Serilog.Core.ILogEventFilter, TripMate.Api.Logging.NearbyCoordinatesLogFilter>();

    builder.Services.AddApplication();
    builder.Services.AddInfrastructure(builder.Configuration);
    builder.Services.AddDevTourSearch(builder.Configuration, builder.Environment);
    builder.Services.AddSignalR();
    builder.Services.AddScoped<SignalRChatActionNotifier>();
    builder.Services.AddSingleton<FileChatMessageActions>();
    builder.Services.AddSingleton<IChatMessageActions>(sp => sp.GetRequiredService<FileChatMessageActions>());
    builder.Services.AddScoped<TripMate.Application.Features.DirectChat.IDirectChatNotifier, SignalRDirectChatNotifier>();
    builder.Services.AddScoped<TripMate.Application.Features.ChatGroups.IChatGroupNotifier, SignalRChatGroupNotifier>();
    builder.Services.AddSingleton<IWeatherSafetyReviewNotifier, SignalRWeatherSafetyReviewNotifier>();
    builder.Services.AddSingleton<IInAppNotificationNotifier, SignalRInAppNotificationNotifier>();

    // UC-10 Phase 3: one log line per scheduling solver outcome, the signal for CSP monitoring.
    builder.Services.AddHostedService<SchedulingSolverOutcomeLogger>();

    // AGENTS.md §5.4: credentials must come from environment variables or User Secrets,
    // never from committed configuration files.
    if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("Default")))
    {
        throw new InvalidOperationException(
            "ConnectionStrings:Default is not configured. Set it via environment variable (ConnectionStrings__Default) or User Secrets.");
    }

    if (!builder.Environment.IsDevelopment()
        && !builder.Environment.IsEnvironment("Testing")
        && !Uri.TryCreate(
            builder.Configuration["EmailVerification:ContinueUrl"],
            UriKind.Absolute,
            out _))
    {
        throw new InvalidOperationException(
            "EmailVerification:ContinueUrl must be configured as an absolute public FE callback URL.");
    }

    var jsonNamingPolicy = JsonNamingPolicy.CamelCase;
    builder.Services
        .AddControllers()
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.PropertyNamingPolicy = jsonNamingPolicy;
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

    builder.Services.Configure<ApiBehaviorOptions>(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var services = context.HttpContext.RequestServices;
            var problemDetailsFactory = services.GetRequiredService<ProblemDetailsFactory>();
            var serializerOptions = services
                .GetRequiredService<IOptions<JsonOptions>>()
                .Value
                .JsonSerializerOptions;
            var problem = problemDetailsFactory.CreateValidationProblemDetails(
                context.HttpContext,
                context.ModelState);

            ValidationErrorKeyNormalizer.NormalizeInPlace(
                problem.Errors,
                serializerOptions.PropertyNamingPolicy);

            if (context.HttpContext.Request.Path.StartsWithSegments("/api/v1/auth/web"))
                problem.Extensions["errorCode"] = TripMate.Application.Features.Authentication.Common.AuthErrorCodes.RequestInvalid;

            ExceptionHandlingMiddleware.AddActiveTripsErrorCode(context.HttpContext, problem);

            var requestPath = context.HttpContext.Request.Path.Value;
            if (requestPath?.StartsWith("/api/v1/admin/users/", StringComparison.OrdinalIgnoreCase) == true
                && requestPath.EndsWith("/unlock", StringComparison.OrdinalIgnoreCase))
                problem.Extensions["errorCode"] = TripMate.Application.Features.Admin.Users.Common.UserAdministrationErrorCodes.RequestInvalid;

            var result = new BadRequestObjectResult(problem);
            result.ContentTypes.Add("application/problem+json");
            return result;
        };
    });

    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(options =>
    {
        options.SwaggerDoc("v1", new OpenApiInfo { Title = "TripMate API", Version = "v1" });
        options.SchemaFilter<PoiEnumSchemaFilter>();
        options.SchemaFilter<PoiContractSchemaFilter>();
        options.SchemaFilter<RouteContractSchemaFilter>();
        options.SchemaFilter<ProblemDetailsContractSchemaFilter>();
        options.SchemaFilter<TripReviewRequestSchemaFilter>();
        options.OperationFilter<AllowAnonymousOperationFilter>();
        options.OperationFilter<TourSearchOperationFilter>();
        options.OperationFilter<QueryParameterCamelCaseOperationFilter>();
        options.OperationFilter<FormPropertyCamelCaseOperationFilter>();
        options.OperationFilter<ExplicitSecurityOperationFilter>();
        options.OperationFilter<TripReviewOperationFilter>();

        options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.Http,
            Scheme = "Bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description = "Enter a valid JWT access token.",
        });

        options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            { new OpenApiSecuritySchemeReference("Bearer", document), new List<string>() },
        });
    });

    var jwtSection = builder.Configuration.GetSection(JwtOptions.SectionName);
    var jwtOptions = jwtSection.Get<JwtOptions>() ?? new JwtOptions();
    var signingKey = !string.IsNullOrWhiteSpace(jwtOptions.SigningKey)
        ? jwtOptions.SigningKey
        : jwtSection["SigningKey"];
    if (string.IsNullOrWhiteSpace(signingKey))
    {
        throw new InvalidOperationException(
            "Jwt:SigningKey is not configured. Set it via environment variable or User Secrets.");
    }
    var issuer = !string.IsNullOrWhiteSpace(jwtOptions.Issuer) ? jwtOptions.Issuer : "TripMate";
    var audience = !string.IsNullOrWhiteSpace(jwtOptions.Audience) ? jwtOptions.Audience : "TripMateClients";

    builder.Services
        .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = issuer,
                ValidAudience = audience,
                IssuerSigningKey = new SymmetricSecurityKey(
                    Convert.FromBase64String(signingKey)),
                ClockSkew = TimeSpan.FromMinutes(1),
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = UserSessionValidation.ValidateAsync,
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    if (!string.IsNullOrWhiteSpace(accessToken)
                        && (context.HttpContext.Request.Path.StartsWithSegments(WeatherSafetyReviewHub.Route)
                            || context.HttpContext.Request.Path.StartsWithSegments(GroupChatHub.Route)
                            || context.HttpContext.Request.Path.StartsWithSegments(DirectChatHub.Route)
                            || context.HttpContext.Request.Path.StartsWithSegments(NotificationsHub.Route)))
                    {
                        context.Token = accessToken;
                    }

                    return Task.CompletedTask;
                },
            };
        });

    builder.Services.AddAuthorization(options =>
    {
        options.AddPolicy(OperatorContractWorkspacePolicies.Workspace, policy =>
        {
            policy.RequireAuthenticatedUser();
            policy.AddRequirements(new OperatorContractWorkspaceRequirement());
        });
        options.AddPolicy(TripReviewAuthorizationPolicies.ActiveTraveler, policy =>
        {
            policy.RequireAuthenticatedUser();
            policy.RequireRole(nameof(TripMate.Domain.Enums.UserRole.Traveler));
            policy.AddRequirements(new ActiveTravelerRequirement());
        });
        options.AddPolicy(UserRoleExtensions.AdministratorOnly, policy =>
            policy.RequireRole(nameof(UserRole.Administrator)));
        options.AddPolicy(UserRoleExtensions.StaffOnly, policy =>
            policy.RequireRole(nameof(UserRole.Staff)));
        options.AddPolicy(UserRoleExtensions.StaffOrAdministrator, policy =>
            policy.RequireRole(nameof(UserRole.Staff), nameof(UserRole.Administrator)));
    });
    builder.Services.AddScoped<IAuthorizationHandler, ActiveTravelerAuthorizationHandler>();
    builder.Services.AddScoped<IAuthorizationHandler, OperatorContractWorkspaceAuthorizationHandler>();
    builder.Services.AddSingleton<
        IAuthorizationMiddlewareResultHandler,
        ProblemDetailsAuthorizationMiddlewareResultHandler>();

    const string corsPolicyName = "TripMateClients";
    builder.Services.AddCors(options =>
    {
        options.AddPolicy(corsPolicyName, policy =>
        {
            var allowedOrigins = builder.Configuration
                .GetSection("Cors:AllowedOrigins")
                .Get<string[]>() ?? [];

            policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
        });
    });

    // UC-06 password reset: account-independent per-IP abuse limiting. The account-level
    // 60-second resend cooldown stays inside the request flow (generic 200) and never
    // becomes an HTTP 429.
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy(OperatorContractSigningRateLimiter.PolicyName, context =>
            RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ =>
                new FixedWindowRateLimiterOptions
                {
                    PermitLimit = TripMate.Application.Features.Operator.Contracts.Common.OperatorContractSigningPolicy.MaximumChallengesPerFifteenMinutes,
                    Window = TimeSpan.FromMinutes(15),
                    QueueLimit = 0,
                }));
        options.AddPolicy(SupportChatRateLimiter.PolicyName, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = SupportChatRateLimiter.PermitLimit,
                    Window = SupportChatRateLimiter.Window,
                    QueueLimit = 0,
                }));
        options.AddPolicy(PublicWeatherRateLimiter.PolicyName, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = PublicWeatherRateLimiter.PermitLimit,
                    Window = PublicWeatherRateLimiter.Window,
                    QueueLimit = 0,
                }));
        // A signed-in user gets their own window, so people behind one shared address (NAT, the web
        // proxy) are not throttled together; guests share the per-address window.
        options.AddPolicy(PublicExternalReviewsRateLimiter.PolicyName, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } userId
                    ? $"user:{userId}"
                    : $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = PublicExternalReviewsRateLimiter.PermitLimit,
                    Window = PublicExternalReviewsRateLimiter.Window,
                    QueueLimit = 0,
                }));
        options.OnRejected = static async (context, cancellationToken) =>
        {
            // The 429 payload matches the documented ProblemDetails contract and carries no
            // account information — only the fact that this transport/IP is throttled.
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await context.HttpContext.Response.WriteAsJsonAsync(
                new ProblemDetails
                {
                    Title = "Too many requests.",
                    Status = StatusCodes.Status429TooManyRequests,
                },
                cancellationToken);
        };
        options.AddPolicy(PasswordResetRateLimiter.PolicyName, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = PasswordResetRateLimiter.PermitLimit,
                    Window = PasswordResetRateLimiter.Window,
                    QueueLimit = 0,
                }));
        options.AddPolicy(EmailVerificationResendRateLimiter.PolicyName, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = EmailVerificationResendRateLimiter.PermitLimit,
                    Window = EmailVerificationResendRateLimiter.Window,
                    QueueLimit = 0,
                }));
        options.AddPolicy(EmergencyStopRateLimiter.PolicyName, context =>
        {
            var limit = context.RequestServices.GetRequiredService<IOptions<EmergencyStopRateLimitOptions>>().Value;
            return RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limit.PermitLimit,
                    Window = limit.Window,
                    QueueLimit = 0,
                });
        });
        options.AddPolicy(OperatorRegistrationRateLimiter.PolicyName, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = OperatorRegistrationRateLimiter.PermitLimit,
                    Window = OperatorRegistrationRateLimiter.Window,
                    QueueLimit = 0,
                }));
        options.AddPolicy(TourItineraryWarningsRateLimiter.PolicyName, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = TourItineraryWarningsRateLimiter.PermitLimit,
                    Window = TourItineraryWarningsRateLimiter.Window,
                    QueueLimit = 0,
                }));
        options.AddPolicy(SchedulingPreviewRateLimiter.PolicyName, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = SchedulingPreviewRateLimiter.PermitLimit,
                    Window = SchedulingPreviewRateLimiter.Window,
                    QueueLimit = 0,
                }));
    });

    var app = builder.Build();

    // Outer middleware observes the status after validation exceptions are mapped to 400.
    app.UseMiddleware<RequestRejectionLoggingMiddleware>();
    app.UseMiddleware<ExceptionHandlingMiddleware>();

    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    app.UseCors(corsPolicyName);

    app.UseHttpsRedirection();

    app.UseAuthentication();
    app.UseMiddleware<AdministrationFailureAuditMiddleware>();
    app.UseMiddleware<RequirePasswordChangeMiddleware>();
    app.UseAuthorization();

    app.UseRateLimiter();

    app.MapControllers();
    // Keep idle polls below the Web proxy's 30-second request timeout.
    app.MapHub<WeatherSafetyReviewHub>(WeatherSafetyReviewHub.Route, options =>
        options.LongPolling.PollTimeout = TimeSpan.FromSeconds(20));
    app.MapHub<GroupChatHub>(GroupChatHub.Route, options =>
        options.LongPolling.PollTimeout = TimeSpan.FromSeconds(20));
    app.MapHub<DirectChatHub>(DirectChatHub.Route, options =>
        options.LongPolling.PollTimeout = TimeSpan.FromSeconds(20));
    app.MapHub<NotificationsHub>(NotificationsHub.Route, options =>
        options.LongPolling.PollTimeout = TimeSpan.FromSeconds(20));

    app.MapGet("/health", () => Results.Ok(new { status = "healthy" })).AllowAnonymous();

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    // HostAbortedException is thrown intentionally by `dotnet ef` design-time tooling
    // (e.g. `dotnet ef migrations add`) while probing the app's DI container; it is not a
    // real startup failure and should not be logged as one.
    Log.Fatal(ex, "TripMate API terminated unexpectedly.");
}
finally
{
    Log.CloseAndFlush();
}