using TripMate.Application.Common.Models;

namespace TripMate.Application.Common.Interfaces;

/// <summary>
/// Delivers administrative account email after its originating transaction has committed.
/// Implementations return a classified outcome without exposing provider details or logging
/// message content. Callers keep temporary credentials out of durable notification storage.
/// </summary>
public interface IUserAdministrationNotificationEmailSender
{
    Task<EmailDeliveryResult> SendAsync(
        string destinationEmail,
        string subject,
        string body,
        CancellationToken cancellationToken);
}