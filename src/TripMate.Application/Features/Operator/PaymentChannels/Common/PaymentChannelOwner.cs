using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.PaymentChannels.Common;

/// <summary>
/// TM-231 plan C2 (spec P2): a payment channel is owned by a Tour Operator or by a Service Provider, who is paid
/// directly for its services. The Tour Operator gate is the one the handlers always used (role only); a Service
/// Provider must also be an active provider login (<see cref="ProviderRequestAccess.ActorAsync"/>).
/// </summary>
internal static class PaymentChannelOwner
{
    public const string ForbiddenMessage = "An active Tour Operator or Service Provider account is required.";

    public static async Task<long?> ResolveAsync(IApplicationDbContext db, ICurrentUserService currentUser,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long userId) return null;
        if (currentUser.Role == nameof(UserRole.TourOperator)) return userId;
        if (IsServiceProvider(currentUser)) return await ProviderRequestAccess.ActorAsync(db, currentUser, cancellationToken);
        return null;
    }

    public static bool IsServiceProvider(ICurrentUserService currentUser) =>
        currentUser.Role == nameof(UserRole.ServiceProvider);
}