namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// The sentences a traveler can read when planning fails (UC-10, QA 2026-12-18 BUG-10). Error codes and HTTP statuses
/// stay as they are: clients map on the code, the text only has to be Vietnamese.
/// </summary>
internal static class SchedulingMessages
{
    public const string InvalidRequest = "Yêu cầu lịch trình không hợp lệ.";

    public const string ChosenPlacesDoNotFit =
        "Các địa điểm đã chọn không vừa với thời gian, giờ mở cửa, ngân sách và điểm kết thúc.";

    public const string ChosenPlaceUnavailable = "Có địa điểm đã chọn hiện không dùng được.";

    public const string ChosenPlaceWithoutCost =
        "Có địa điểm đã chọn chưa có giá vé dự kiến nên chưa tính được ngân sách.";

    public const string NoDistinctVisit = "Cần ít nhất một địa điểm tham quan khác nhau.";

    public const string ChosenPlaceCannotBeRemoved = "Không thể bỏ địa điểm bạn đã chọn khỏi lịch trình.";

    public const string VisitOrderDoesNotFit = "Thứ tự tham quan đã chọn không vừa với các ràng buộc hiện có.";

    public const string TripBudgetExceeded = "Các địa điểm đã chọn vượt quá ngân sách của chuyến đi.";

    public const string NoSelectableLocation = "Không tìm thấy địa điểm phù hợp trong khu vực đã chọn.";

    public const string NoPlacesForDay = "Không có địa điểm nào dùng được cho ngày này.";

    public const string NoVisitableDay = "Không có địa điểm nào ghé được trong ngày này.";

    public const string GenerationRateLimited = "Bạn tạo lịch trình quá nhanh. Vui lòng chờ vài giây rồi thử lại.";

    public const string RoutingUnavailable = "Dịch vụ chỉ đường đang tạm thời không khả dụng. Vui lòng thử lại sau.";

    public const string ConstraintsCannotProduceItinerary = "Với các ràng buộc đã chọn, chưa thể tạo lịch trình.";

    public const string NoAlternativePlaces =
        "Không còn địa điểm nào khác phù hợp với thời gian, khu vực và ngân sách của chuyến đi. "
        + "Lịch trình hiện tại đã là phương án tốt nhất.";

    public const string GenerationTimedOut = "Tạo lịch trình mất quá nhiều thời gian. Vui lòng thử lại.";
}
