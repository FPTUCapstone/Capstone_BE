using TripMate.Application.Common.Models;

namespace TripMate.Infrastructure.Email;

/// <summary>
/// Builds the password-reset email content. The validity period is derived from the
/// authoritative <see cref="PasswordResetPolicy.OtpTimeToLive"/> — never hard-coded here.
/// The raw OTP exists only transiently in the returned content; nothing is logged.
/// </summary>
internal static class PasswordResetEmailComposer
{
    public static PasswordResetEmailContent Compose(string otp)
    {
        var validityMinutes = (int)PasswordResetPolicy.OtpTimeToLive.TotalMinutes;

        return new PasswordResetEmailContent(
            Subject: "Mã đặt lại mật khẩu TripMate của bạn",
            TextBody: $"""
                Bạn (hoặc ai đó) đã yêu cầu đặt lại mật khẩu cho tài khoản TripMate của bạn.

                Mã xác minh của bạn là: {otp}

                Mã có hiệu lực trong {validityMinutes} phút. Nếu bạn không yêu cầu đặt lại mật khẩu, bạn có thể bỏ qua email này.
                """);
    }
}

internal sealed record PasswordResetEmailContent(string Subject, string TextBody);