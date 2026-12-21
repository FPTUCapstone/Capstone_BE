using System.Globalization;
using System.Threading.Channels;

using FirebaseAdmin;
using FirebaseAdmin.Messaging;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Enums;

namespace TripMate.Infrastructure.Services;

internal sealed class ServiceBookingPushQueue
{
    internal const int Capacity = 1024;

    private readonly Channel<long> _channel =
        Channel.CreateBounded<long>(new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

    public void Enqueue(long notificationId)
    {
        if (notificationId > 0)
        {
            _channel.Writer.TryWrite(notificationId);
        }
    }

    internal IAsyncEnumerable<long> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}

internal interface IServiceBookingPushTransport
{
    Task<IReadOnlyCollection<string>> SendAsync(
        IReadOnlyList<(string ProtectedToken, string PlainToken)> devices,
        MulticastMessage message,
        CancellationToken cancellationToken);
}

internal sealed class FirebaseServiceBookingPushTransport(
    IFirebaseAuthService firebaseAuthService) : IServiceBookingPushTransport
{
    public async Task<IReadOnlyCollection<string>> SendAsync(
        IReadOnlyList<(string ProtectedToken, string PlainToken)> devices,
        MulticastMessage message,
        CancellationToken cancellationToken)
    {
        _ = firebaseAuthService;
        if (devices.Count == 0 || FirebaseApp.DefaultInstance is null)
        {
            return [];
        }

        var response = await FirebaseMessaging.DefaultInstance
            .SendEachForMulticastAsync(message, cancellationToken);

        return response.Responses
            .Select((result, index) => new
            {
                devices[index].ProtectedToken,
                result.IsSuccess,
                ErrorCode = (result.Exception as FirebaseMessagingException)?.MessagingErrorCode,
            })
            .Where(item => !item.IsSuccess
                && item.ErrorCode is MessagingErrorCode.Unregistered or MessagingErrorCode.SenderIdMismatch)
            .Select(item => item.ProtectedToken)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}

internal sealed class ServiceBookingPushDispatcher(
    IApplicationDbContext dbContext,
    IPushTokenProtector protector,
    IServiceBookingPushTransport transport,
    IDateTimeProvider clock,
    ILogger<ServiceBookingPushDispatcher> logger)
{
    public const string PushKind = ProviderRequestEvents.EntityType;
    public const string GenericTitle = "TripMate";
    public const string GenericBody = "Bạn có cập nhật mới về yêu cầu dịch vụ. Mở ứng dụng để xem chi tiết.";

    public async Task DeliverAsync(long notificationId, CancellationToken cancellationToken)
    {
        try
        {
            var notice = await dbContext.Notifications.AsNoTracking()
                .Where(item => item.Id == notificationId
                    && item.Channel == NotificationChannel.InApp
                    && item.RelatedEntityType == ProviderRequestEvents.EntityType
                    && item.RelatedEntityId != null
                    && item.RelatedEntityId > 0)
                .Select(item => new { item.Id, item.UserId, BookingId = item.RelatedEntityId!.Value })
                .SingleOrDefaultAsync(cancellationToken);
            if (notice is null)
            {
                return;
            }

            // Only active travelers who own the referenced service booking receive mobile push.
            var isEligibleTraveler = await dbContext.Users.AsNoTracking()
                .AnyAsync(user => user.Id == notice.UserId
                    && user.Role == UserRole.Traveler
                    && user.Status == AccountStatus.Active
                    && !user.MustChangePassword, cancellationToken)
                && await dbContext.ServiceBookings.AsNoTracking()
                    .AnyAsync(booking => booking.Id == notice.BookingId
                        && booking.TravelerUserId == notice.UserId, cancellationToken);
            if (!isEligibleTraveler)
            {
                return;
            }

            var protectedTokens = await dbContext.PushDeviceTokens.AsNoTracking()
                .Where(token => token.UserId == notice.UserId && token.DeactivatedAtUtc == null)
                .Select(token => token.ProtectedToken)
                .Distinct()
                .ToArrayAsync(cancellationToken);
            if (protectedTokens.Length == 0)
            {
                return;
            }

            var corruptedProtectedTokens = new List<string>();
            var decryptedDevices = new List<(string ProtectedToken, string PlainToken)>();
            foreach (var protectedToken in protectedTokens)
            {
                try
                {
                    var plainToken = protector.Unprotect(protectedToken);
                    if (!string.IsNullOrWhiteSpace(plainToken))
                    {
                        decryptedDevices.Add((protectedToken, plainToken));
                    }
                    else
                    {
                        corruptedProtectedTokens.Add(protectedToken);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    corruptedProtectedTokens.Add(protectedToken);
                }
            }

            if (corruptedProtectedTokens.Count > 0)
            {
                logger.LogWarning(
                    "Deactivating {Count} undecryptable push device token(s) for service notification {NotificationId}.",
                    corruptedProtectedTokens.Count,
                    notificationId);
                await DeactivateTokensAsync(corruptedProtectedTokens, cancellationToken);
            }

            var devices = decryptedDevices
                .DistinctBy(device => device.PlainToken, StringComparer.Ordinal)
                .ToArray();
            if (devices.Length == 0)
            {
                return;
            }

            var message = BuildMessage(devices.Select(device => device.PlainToken).ToArray(), notice.BookingId, notice.Id);
            var invalidTokens = await transport.SendAsync(devices, message, cancellationToken);
            if (invalidTokens.Count > 0)
            {
                await DeactivateTokensAsync(invalidTokens, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                "Service booking push delivery failed for notification {NotificationId} with {ExceptionType}.",
                notificationId,
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// Lock-screen safe payload: generic copy only, never exposing contact, trip, or financial details.
    /// </summary>
    internal static MulticastMessage BuildMessage(
        IReadOnlyList<string> tokens,
        long bookingId,
        long notificationId) => new()
        {
            Tokens = tokens,
            Notification = new FirebaseAdmin.Messaging.Notification
            {
                Title = GenericTitle,
                Body = GenericBody,
            },
            Data = new Dictionary<string, string>
            {
                ["kind"] = PushKind,
                ["bookingId"] = bookingId.ToString(CultureInfo.InvariantCulture),
                ["notificationId"] = notificationId.ToString(CultureInfo.InvariantCulture),
            },
            Android = new AndroidConfig
            {
                Priority = Priority.High,
                Notification = new AndroidNotification
                {
                    Tag = $"service-booking-{bookingId.ToString(CultureInfo.InvariantCulture)}",
                    Visibility = NotificationVisibility.PRIVATE,
                    EventTimestamp = DateTime.UtcNow,
                },
            },
            Apns = new ApnsConfig
            {
                Aps = new Aps
                {
                    Sound = "default",
                },
            },
        };

    private async Task DeactivateTokensAsync(
        IReadOnlyCollection<string> protectedTokens,
        CancellationToken cancellationToken)
    {
        var distinctTokens = protectedTokens
            .Where(token => !string.IsNullOrWhiteSpace(token))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (distinctTokens.Length == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        var rows = await dbContext.PushDeviceTokens
            .Where(token => token.DeactivatedAtUtc == null
                && distinctTokens.Contains(token.ProtectedToken))
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return;
        }

        foreach (var row in rows)
        {
            row.Deactivate(now);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

internal sealed class ServiceBookingPushDeliveryService(
    ServiceBookingPushQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<ServiceBookingPushDeliveryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var notificationId in queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var dispatcher = scope.ServiceProvider.GetRequiredService<ServiceBookingPushDispatcher>();
                    await dispatcher.DeliverAsync(notificationId, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    logger.LogWarning(
                        "Service booking push worker failed for notification {NotificationId} ({ExceptionType}).",
                        notificationId,
                        exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown.
        }
    }
}