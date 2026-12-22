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

    // UC-10 D6 (2026-12-22): why a plan without chosen places does not fit.
    public const string NoPlaceOpenThatDay = "Các địa điểm gần đó đều đóng cửa vào ngày đã chọn. Hãy chọn ngày khác.";

    /// <summary>{0} and {1}: the earliest opening and the latest closing of the nearby places that day.</summary>
    public const string NoPlaceOpenInWindowFormat =
        "Trong khung giờ đã chọn, các địa điểm gần đó đều đã đóng cửa hoặc không đủ thời gian tham quan. "
        + "Hôm đó các địa điểm mở cửa trong khoảng {0:HH:mm}–{1:HH:mm}.";

    /// <summary>{0}: the cheapest known ticket, already formatted.</summary>
    public const string BudgetBelowCheapestFormat =
        "Ngân sách thấp hơn giá vé rẻ nhất trong khu vực ({0} đ). Hãy tăng ngân sách hoặc bỏ giới hạn ngân sách.";

    public const string BudgetWithoutKnownPrices =
        "Các địa điểm gần đó chưa có giá vé nên chưa lập được lịch theo ngân sách. "
        + "Hãy bỏ giới hạn ngân sách hoặc tự chọn địa điểm.";

    /// <summary>{0}: the minutes the nearest place needs, road included.</summary>
    public const string WindowTooShortFormat =
        "Khung giờ quá ngắn: cần ít nhất {0} phút cho địa điểm gần nhất, tính cả đường đi.";

    public const string NoFittingPlan =
        "Chưa tìm được lịch trình phù hợp với khung giờ, khu vực và ngân sách đã chọn. "
        + "Hãy thử nới khung giờ, bán kính hoặc ngân sách.";
}