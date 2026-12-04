using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.AccountProvisioning;

namespace TripMate.Infrastructure.Email;

public sealed class AccountProvisioningEmailSender(IUserAdministrationNotificationEmailSender sender) : IAccountProvisioningEmailSender
{
    public Task<EmailDeliveryResult> SendTemporaryPasswordAsync(string email, string temporaryPassword,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryPassword);
        return sender.SendAsync(email,
            "Your TripMate account",
            $"Your TripMate account has been created.\n\nYour temporary password is {temporaryPassword}\n\nChange this password at your first sign-in.",
            cancellationToken);
    }
}