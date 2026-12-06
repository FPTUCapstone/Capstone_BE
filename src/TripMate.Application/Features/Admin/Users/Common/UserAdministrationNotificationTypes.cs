namespace TripMate.Application.Features.Admin.Users.Common;

public static class UserAdministrationNotificationTypes
{
    public const string AccountLocked = "AccountLocked";
    public const string AccountLockedTitle = "Tài khoản TripMate của bạn đã bị khóa";
    public const string AccountLockedBody = "Các phiên đăng nhập của bạn đã kết thúc. Vui lòng liên hệ bộ phận hỗ trợ TripMate để được trợ giúp.";
    public const string AccountUnlocked = "AccountUnlocked";
    public const string AccountUnlockedTitle = "Tài khoản TripMate của bạn đã được mở khóa";
    public const string AccountUnlockedBody =
        "Quyền truy cập tài khoản của bạn đã được khôi phục. Vui lòng đăng nhập lại để tiếp tục.";
}