namespace TripMate.Infrastructure.Email;

internal static class EmailVerificationEmailComposer
{
    public static PasswordResetEmailContent Compose(string verificationLink) => new(
        "Xác minh email TripMate của bạn",
        $"""
        Chào mừng bạn đến với TripMate.

        Mở liên kết sau để xác minh địa chỉ email của bạn:
        {verificationLink}

        Nếu bạn không tạo tài khoản này, bạn có thể bỏ qua email này.
        """);
}