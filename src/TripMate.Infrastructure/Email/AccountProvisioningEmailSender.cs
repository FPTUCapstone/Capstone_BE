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
            "Tài khoản TripMate của bạn",
            $"Tài khoản TripMate của bạn đã được tạo.\n\nMật khẩu tạm thời của bạn là {temporaryPassword}\n\nVui lòng đổi mật khẩu này ngay lần đăng nhập đầu tiên.",
            cancellationToken);
    }
}