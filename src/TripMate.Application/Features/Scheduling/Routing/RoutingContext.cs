using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Domain.Constants;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Routing;

/// <summary>Một POI trong bài toán lộ trình, kèm các giá trị đã tính sẵn.</summary>
public sealed record RoutingNode(
    GenerationCandidate Candidate,
    int MatrixIndex,
    int VisitMinutes,
    decimal Cost,
    bool IsMandatory,
    int SkipPenalty);

/// <summary>
/// Khung giờ của một POI trong một ngày địa phương, đã đổi ra phút tính từ
/// <see cref="GenerationInput.StartAtUtc"/>.
/// </summary>
internal readonly record struct DayWindow(int DayStart, int DayEnd, bool HasOpening, int Open, int Close);

/// <summary>
/// Dữ liệu bất biến của một lần giải: các nút, khung giờ, thời gian di chuyển và mức phạt.
/// Mọi phép tính thời gian trong bộ giải dùng số nguyên phút để kiểm tra nhanh;
/// <see cref="ItineraryScheduleEvaluator"/> vẫn là bước kiểm tra cuối cùng có thẩm quyền.
/// </summary>
public sealed class RoutingContext
{
    /// <summary>Giá trị trả về của <see cref="StartAt"/> khi không thể bắt đầu tham quan.</summary>
    public const int Infeasible = -1;

    /// <summary>Giá trị trả về của <see cref="LatestStart"/> khi không có giờ bắt đầu hợp lệ.</summary>
    public const int NoLatestStart = int.MinValue;

    private const int RestDurationMinutes = 30;

    private readonly RouteDurationMatrix _matrix;
    private readonly DayWindow[][] _windows;
    private readonly int _transitionBuffer;
    private readonly int _finalReturnBuffer;
    private readonly RestShortcuts? _shortcuts;
    private readonly int[] _mandatoryCountByDiversityGroup;

    private RoutingContext(
        GenerationInput input,
        RouteDurationMatrix matrix,
        IReadOnlyDictionary<long, int> candidateMatrixIndices,
        RoutingNode[] nodes,
        DayWindow[][] windows,
        int horizon,
        int transitionBuffer,
        int finalReturnBuffer,
        RestShortcuts? shortcuts)
    {
        Input = input;
        CandidateMatrixIndices = candidateMatrixIndices;
        _shortcuts = shortcuts;
        _matrix = matrix;
        Nodes = nodes;
        _windows = windows;
        Horizon = horizon;
        _transitionBuffer = transitionBuffer;
        _finalReturnBuffer = finalReturnBuffer;
        EndMatrixIndex = matrix.PointCount - 1;

        MandatoryNodes = Enumerable.Range(0, nodes.Length).Where(i => nodes[i].IsMandatory).ToArray();
        OptionalNodes = Enumerable.Range(0, nodes.Length)
            .Where(i => !nodes[i].IsMandatory)
            .OrderByDescending(i => nodes[i].SkipPenalty)
            .ThenBy(i => nodes[i].Candidate.Id)
            .ToArray();
        TotalOptionalPenalty = OptionalNodes.Sum(i => nodes[i].SkipPenalty);

        var groupMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var groupNames = new List<string>();
        var mandatoryCountByGroup = new List<int>();
        var diversityGroupIndex = new int[nodes.Length];
        var isDiversityCappedNode = new bool[nodes.Length];
        var hasAnyCapped = false;

        for (var i = 0; i < nodes.Length; i++)
        {
            var candidate = nodes[i].Candidate;
            var groupName = PoiCategoryNames.GetDiversityGroup(candidate.CategoryName);
            if (!groupMap.TryGetValue(groupName, out var groupIndex))
            {
                groupIndex = groupMap.Count;
                groupMap[groupName] = groupIndex;
                groupNames.Add(groupName);
                mandatoryCountByGroup.Add(0);
            }

            diversityGroupIndex[i] = groupIndex;

            var canonical = PoiCategoryNames.NormalizeToCanonical(candidate.CategoryName);
            var isEligibleCategory = !PoiCategoryNames.IsFoodAndDrink(candidate.CategoryName)
                && !ItineraryScheduleEvaluator.IsRestOnlyCandidate(candidate)
                && !string.Equals(canonical, PoiCategoryNames.General, StringComparison.OrdinalIgnoreCase);
            var capped = !nodes[i].IsMandatory && isEligibleCategory;
            isDiversityCappedNode[i] = capped;
            if (capped)
            {
                hasAnyCapped = true;
            }
            else if (nodes[i].IsMandatory && isEligibleCategory)
            {
                mandatoryCountByGroup[groupIndex]++;
            }
        }

        if (groupNames.Count == 0)
        {
            groupNames.Add(PoiCategoryNames.General);
            mandatoryCountByGroup.Add(0);
        }

        DiversityGroupIndex = diversityGroupIndex;
        DiversityGroupCount = groupNames.Count;
        DiversityGroupNames = groupNames.ToArray();
        IsDiversityCappedNode = isDiversityCappedNode;
        HasAnyDiversityCappedNode = hasAnyCapped;
        _mandatoryCountByDiversityGroup = mandatoryCountByGroup.ToArray();
    }

    public GenerationInput Input { get; }

    public IReadOnlyDictionary<long, int> CandidateMatrixIndices { get; }

    public IReadOnlyList<RoutingNode> Nodes { get; }

    public IReadOnlyList<int> MandatoryNodes { get; }

    /// <summary>Các nút tùy chọn, sắp theo mức phạt giảm dần (tức thứ hạng AI ranking).</summary>
    public IReadOnlyList<int> OptionalNodes { get; }

    public int TotalOptionalPenalty { get; }

    /// <summary>Chỉ số nhóm đa dạng dày đặc (0..DiversityGroupCount-1) theo từng node, dùng chung cho C7 và γ.</summary>
    public int[] DiversityGroupIndex { get; }

    /// <summary>Tổng số nhóm đa dạng khác nhau trong context (tối thiểu 1).</summary>
    public int DiversityGroupCount { get; }

    /// <summary>Tên nhóm đa dạng theo chỉ số nhóm.</summary>
    public string[] DiversityGroupNames { get; }

    /// <summary>True với các node tùy chọn, không phải ăn uống/nghỉ ngơi và có danh mục chuẩn (áp dụng C7).</summary>
    public bool[] IsDiversityCappedNode { get; }

    /// <summary>True khi có ít nhất một node trong context chịu ràng buộc C7.</summary>
    public bool HasAnyDiversityCappedNode { get; }

    /// <summary>
    /// Tính mảng hạn mức điểm tự chọn C7 theo từng nhóm đa dạng cho mức <paramref name="level"/>.
    /// Điểm bắt buộc được giữ nguyên nhưng tính vào hạn mức nhóm nên không tự thêm điểm cùng loại khi nhóm đã đầy.
    /// Trả về null khi C7 tắt hoặc không có node nào thuộc phạm vi C7.
    /// </summary>
    public int[]? BuildDiversityGroupCaps(
        IReadOnlySet<string>? lovedCategories,
        DiversityCapLevel level,
        DiversityCapOptions? capOptions = null)
    {
        if (level == DiversityCapLevel.Off || !HasAnyDiversityCappedNode)
        {
            return null;
        }

        var effectiveOptions = capOptions ?? DiversityCapOptions.Default;
        var bonus = level == DiversityCapLevel.Relaxed ? 1 : 0;
        var caps = new int[DiversityGroupCount];
        for (var g = 0; g < DiversityGroupCount; g++)
        {
            var isLoved = PoiCategoryNames.IsDiversityGroupLoved(DiversityGroupNames[g], lovedCategories);
            var baseCap = effectiveOptions.GetBaseCap(DiversityGroupNames[g], isLoved);
            caps[g] = Math.Max(0, baseCap + bonus - _mandatoryCountByDiversityGroup[g]);
        }

        return caps;
    }

    /// <summary>
    /// True khi có ít nhất một điểm tùy chọn còn hạn mức C7 dương (không bị các điểm bắt buộc lấp đầy hoàn toàn).
    /// </summary>
    public bool HasOptionalNodeWithPositiveCap(int[]? groupCaps)
    {
        if (groupCaps is null)
        {
            return OptionalNodes.Count > 0;
        }

        for (var i = 0; i < OptionalNodes.Count; i++)
        {
            var node = OptionalNodes[i];
            if (!IsDiversityCappedNode[node] || groupCaps[DiversityGroupIndex[node]] > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Kiểm tra một dãy chỉ số node có thỏa ràng buộc C7 với <paramref name="groupCaps"/> hay không.</summary>
    public bool SatisfiesDiversityCaps(int[]? groupCaps, IReadOnlyList<int> nodeSequence)
    {
        if (groupCaps is null)
        {
            return true;
        }

        Span<int> counts = DiversityGroupCount <= 64
            ? stackalloc int[DiversityGroupCount]
            : new int[DiversityGroupCount];
        for (var i = 0; i < nodeSequence.Count; i++)
        {
            var node = nodeSequence[i];
            if ((uint)node >= (uint)IsDiversityCappedNode.Length || !IsDiversityCappedNode[node])
            {
                continue;
            }

            var group = DiversityGroupIndex[node];
            if (++counts[group] > groupCaps[group])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Kiểm tra một dãy POI ID (ví dụ incumbent ban đầu) có thỏa ràng buộc C7 hay không.</summary>
    public bool SatisfiesDiversityCaps(int[]? groupCaps, IReadOnlyList<long> visitPoiIds)
    {
        if (groupCaps is null)
        {
            return true;
        }

        Span<int> counts = DiversityGroupCount <= 64
            ? stackalloc int[DiversityGroupCount]
            : new int[DiversityGroupCount];
        for (var i = 0; i < visitPoiIds.Count; i++)
        {
            var poiId = visitPoiIds[i];
            var nodeIndex = -1;
            for (var n = 0; n < Nodes.Count; n++)
            {
                if (Nodes[n].Candidate.Id == poiId)
                {
                    nodeIndex = n;
                    break;
                }
            }

            if (nodeIndex < 0 || !IsDiversityCappedNode[nodeIndex])
            {
                continue;
            }

            var group = DiversityGroupIndex[nodeIndex];
            if (++counts[group] > groupCaps[group])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Mốc phút phải về tới điểm kết thúc, đã trừ thời gian dự phòng cho điểm nghỉ.</summary>
    public int Horizon { get; }

    /// <summary>
    /// Quy đổi thời điểm DateTimeOffset sang số phút theo gốc mô hình (Input.StartAtUtc).
    /// </summary>
    public int ToModelMinute(DateTimeOffset t) =>
        (int)Math.Ceiling((t - Input.StartAtUtc).TotalMinutes - 1e-9);

    public decimal? Budget => Input.BudgetVnd;

    public int StartMatrixIndex => 0;

    public int EndMatrixIndex { get; }

    public static RoutingContext Create(
        GenerationInput input,
        RouteDurationMatrix matrix,
        IReadOnlyList<GenerationCandidate> matrixCandidates,
        IReadOnlyDictionary<long, int> candidateMatrixIndices,
        SchedulingGenerationOptions options,
        MiniRoutingOptions routingOptions,
        bool reserveRestTime = true,
        bool restShortcuts = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(matrix);
        ArgumentNullException.ThrowIfNull(matrixCandidates);
        ArgumentNullException.ThrowIfNull(candidateMatrixIndices);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(routingOptions);

        var mandatory = input.MandatoryPoiIds.ToHashSet();
        var eligible = matrixCandidates
            .Where(candidate => mandatory.Contains(candidate.Id)
                || (!ItineraryScheduleEvaluator.IsRestOnlyCandidate(candidate)
                    && (!input.BudgetVnd.HasValue || candidate.EstimatedVisitCost.HasValue)))
            .ToArray();

        var maxScore = eligible
            .Where(candidate => !mandatory.Contains(candidate.Id))
            .Select(candidate => candidate.EffectiveDesirabilityScore ?? 0m)
            .DefaultIfEmpty(0m)
            .Max();

        var nodes = eligible
            .Select(candidate => new RoutingNode(
                candidate,
                candidateMatrixIndices[candidate.Id],
                candidate.VisitDurationMinutes,
                candidate.EstimatedVisitCost ?? 0m,
                mandatory.Contains(candidate.Id),
                mandatory.Contains(candidate.Id)
                    ? 0
                    : SkipPenalty(candidate.EffectiveDesirabilityScore ?? 0m, maxScore, routingOptions.MaxSkipPenaltyMinutes)))
            .ToArray();

        // reserveRestTime = false cho mô hình nới lỏng: dùng khi cần chứng minh vô nghiệm (xem CspItinerarySolver).
        var horizon = input.AvailableMinutes
            - (reserveRestTime ? RestReserveMinutes(input, options.TransitionBufferMinutes) : 0);
        var windows = nodes.Select(node => BuildWindows(input, node.Candidate)).ToArray();

        var shortcuts = restShortcuts
            ? RestShortcuts.Create(input, matrix, matrixCandidates, candidateMatrixIndices, options.TransitionBufferMinutes)
            : null;

        return new RoutingContext(
            input,
            matrix,
            candidateMatrixIndices,
            nodes,
            windows,
            horizon,
            options.TransitionBufferMinutes,
            options.FinalReturnBufferMinutes,
            shortcuts);
    }

    /// <summary>Phút di chuyển thô theo ma trận, dùng để tính hàm mục tiêu.</summary>
    public int RawTravel(int fromMatrixIndex, int toMatrixIndex) =>
        _shortcuts?.Raw[fromMatrixIndex, toMatrixIndex] ?? _matrix.GetMinutes(fromMatrixIndex, toMatrixIndex);

    /// <summary>Phút từ lúc rời một điểm tới lúc đến điểm tham quan kế tiếp (có buffer).</summary>
    public int Travel(int fromMatrixIndex, int toMatrixIndex) =>
        _shortcuts?.Time[fromMatrixIndex, toMatrixIndex]
            ?? _matrix.GetMinutes(fromMatrixIndex, toMatrixIndex) + Buffer(fromMatrixIndex, toMatrixIndex);

    /// <summary>Phút dự phòng của một chặng: theo quãng đường, xem <see cref="RouteDurationMatrix.BufferMinutes"/>.</summary>
    public int Buffer(int fromMatrixIndex, int toMatrixIndex) =>
        _matrix.BufferMinutes(fromMatrixIndex, toMatrixIndex, _transitionBuffer);

    /// <summary>Phút từ lúc rời một điểm tới lúc về điểm kết thúc (có buffer về đích).</summary>
    public int ReturnTravel(int fromMatrixIndex) =>
        _matrix.GetMinutes(fromMatrixIndex, EndMatrixIndex)
        + _matrix.BufferMinutes(fromMatrixIndex, EndMatrixIndex, _finalReturnBuffer);

    /// <summary>
    /// Giờ bắt đầu tham quan sớm nhất khi đến <paramref name="node"/> lúc <paramref name="arrival"/>,
    /// theo đúng quy tắc của <see cref="ItineraryScheduleEvaluator"/>: đến sớm thì chờ tới giờ mở cửa,
    /// phải rời đi trước giờ đóng cửa của cùng ngày; nếu ngày đó không còn kịp (đã đóng cửa hoặc không đủ thời gian
    /// tham quan) thì chờ tới giờ mở cửa của ngày kế tiếp còn kịp trong khung chuyến đi.
    /// </summary>
    public int StartAt(int node, int arrival)
    {
        foreach (var window in _windows[node])
        {
            if (arrival >= window.DayEnd || !window.HasOpening)
            {
                continue;
            }

            var start = Math.Max(arrival, window.Open);
            if (start + Nodes[node].VisitMinutes <= window.Close)
            {
                return start;
            }
        }

        return Infeasible;
    }

    /// <summary>
    /// Giờ bắt đầu tham quan muộn nhất, không quá <paramref name="bound"/>, mà vẫn nằm trong
    /// khung giờ mở cửa của <paramref name="node"/>.
    /// </summary>
    public int LatestStart(int node, int bound)
    {
        var windows = _windows[node];
        for (var i = windows.Length - 1; i >= 0; i--)
        {
            var window = windows[i];
            if (!window.HasOpening || window.Open > bound)
            {
                continue;
            }

            var latest = Math.Min(bound, window.Close - Nodes[node].VisitMinutes);
            if (latest >= window.Open)
            {
                return latest;
            }
        }

        return NoLatestStart;
    }

    /// <summary>
    /// Trả về các khung giờ mở cửa [Open, Close] có mở cửa của node (dùng cho tests/chẩn đoán).
    /// </summary>
    public IEnumerable<(int Open, int Close)> OpenWindows(int node)
    {
        foreach (var window in _windows[node])
        {
            if (window.HasOpening)
            {
                yield return (window.Open, window.Close);
            }
        }
    }

    private static int SkipPenalty(decimal score, decimal maxScore, int maxPenalty)
    {
        if (maxScore <= 0m)
        {
            return Math.Max(1, maxPenalty / 2);
        }

        var ratio = Math.Max(0m, score) / maxScore;
        return Math.Max(1, (int)Math.Round(ratio * maxPenalty, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Dành sẵn thời gian cho điểm nghỉ mà <see cref="ItineraryScheduleEvaluator"/> sẽ chèn sau,
    /// để kiểm tra nhanh không quá lạc quan. Đây là ước lượng chặt hơn thực tế (điểm nghỉ có thể không cần, hoặc
    /// ngắn hơn), nên không được dùng để kết luận vô nghiệm; bước kiểm tra cuối vẫn quyết định.
    /// </summary>
    private static int RestReserveMinutes(GenerationInput input, int transitionBuffer) =>
        input.RestPreference switch
        {
            RestPreference.Auto when input.AvailableMinutes >= 300 => RestDurationMinutes + transitionBuffer,
            RestPreference.Frequent => (input.AvailableMinutes / 150) * (RestDurationMinutes + transitionBuffer),
            _ => 0,
        };

    private static DayWindow[] BuildWindows(GenerationInput input, GenerationCandidate candidate)
    {
        var localStart = TimeZoneInfo.ConvertTime(input.StartAtUtc, input.TimeZone);
        // A day plan keeps every stop on its start date, as the evaluator does (UC-10 D1).
        var dayCount = ItineraryScheduleEvaluator.IsDayPlan(input)
            ? 1
            : (int)((localStart.TimeOfDay.TotalMinutes + input.AvailableMinutes) / 1440) + 1;
        var windows = new List<DayWindow>(dayCount);

        for (var day = 0; day < dayCount; day++)
        {
            var date = localStart.Date.AddDays(day);
            var dayStart = day == 0 ? int.MinValue : ToMinutes(input, date, ceiling: false);
            var dayEnd = day == dayCount - 1 ? int.MaxValue : ToMinutes(input, date.AddDays(1), ceiling: false);
            // One window per open interval, in order: a break gives two (UC-52 batch D), as the evaluator reads it.
            var intervals = GenerationOpeningSchedule.IntervalsOn(candidate, date);
            if (intervals.Count == 0)
            {
                windows.Add(new DayWindow(dayStart, dayEnd, false, 0, 0));
                continue;
            }

            for (var index = 0; index < intervals.Count; index++)
            {
                var opening = intervals[index];
                windows.Add(new DayWindow(
                    dayStart,
                    dayEnd,
                    true,
                    ToMinutes(input, date.Add(opening.Open.ToTimeSpan()), ceiling: true),
                    ToMinutes(input, date.Add(opening.Close.ToTimeSpan()), ceiling: false)));
            }
        }

        return windows.ToArray();
    }

    internal static int ToMinutes(GenerationInput input, DateTime localTime, bool ceiling)
    {
        var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localTime, DateTimeKind.Unspecified), input.TimeZone);
        var minutes = (new DateTimeOffset(utc, TimeSpan.Zero) - input.StartAtUtc).TotalMinutes;
        return (int)(ceiling ? Math.Ceiling(minutes) : Math.Floor(minutes));
    }

    /// <summary>
    /// Chặng nới lỏng cho điểm nghỉ là địa điểm thật (R9). <see cref="ItineraryScheduleEvaluator"/> chèn điểm nghỉ R vào
    /// giữa hai điểm tham quan a → b, nên lịch thật đi a → R → b: phút di chuyển a → R + R → b, và thời gian
    /// a → R + buffer + 30 phút nghỉ + R → b + buffer. Chặng về đích không bao giờ có điểm nghỉ nên giữ nguyên. Trên ma trận không metric, đường vòng đó có thể ngắn hơn đi thẳng, tức lịch
    /// thật tới nơi sớm hơn và đi ít hơn mô hình. Lấy chặng ngắn hơn trong hai cách (bỏ qua giờ mở cửa của điểm nghỉ và
    /// số lần nghỉ cho phép) cho đúng một mô hình nới lỏng: mọi lịch evaluator chấp nhận đều khả thi trên mô hình này, và
    /// phút di chuyển của mô hình không vượt phút của lịch thật. Không có đường vòng nào ngắn hơn thì chặng giữ nguyên.
    /// </summary>
    private sealed class RestShortcuts(int[,] raw, int[,] time)
    {
        /// <summary>Phút di chuyển thô ngắn nhất (đi thẳng hoặc vòng qua một điểm nghỉ).</summary>
        public int[,] Raw { get; } = raw;

        /// <summary>Thời gian chặng ngắn nhất giữa hai điểm tham quan, đã gồm buffer (đi vòng thì gồm cả thời gian nghỉ).</summary>
        public int[,] Time { get; } = time;

        public static RestShortcuts Create(
            GenerationInput input,
            RouteDurationMatrix matrix,
            IReadOnlyList<GenerationCandidate> matrixCandidates,
            IReadOnlyDictionary<long, int> candidateMatrixIndices,
            int transitionBuffer)
        {
            var points = matrix.PointCount;
            var rests = matrixCandidates
                .Where(candidate => !input.MandatoryPoiIds.Contains(candidate.Id)
                    && ItineraryScheduleEvaluator.IsQualifiedRestCandidate(candidate))
                .Select(candidate => candidateMatrixIndices[candidate.Id])
                .ToArray();
            var raw = new int[points, points];
            var time = new int[points, points];
            for (var from = 0; from < points; from++)
            {
                for (var to = 0; to < points; to++)
                {
                    var direct = matrix.GetMinutes(from, to);
                    raw[from, to] = direct;
                    time[from, to] = direct + matrix.BufferMinutes(from, to, transitionBuffer);

                    // Evaluator chỉ nghỉ giữa hai điểm tham quan, không bao giờ trên chặng đầu hay chặng về đích.
                    if (from == 0 || from == to || to == points - 1)
                    {
                        continue;
                    }

                    foreach (var rest in rests)
                    {
                        if (rest == from || rest == to)
                        {
                            continue;
                        }

                        var first = matrix.GetMinutes(from, rest);
                        var second = matrix.GetMinutes(rest, to);
                        raw[from, to] = Math.Min(raw[from, to], first + second);
                        time[from, to] = Math.Min(
                            time[from, to],
                            first + matrix.BufferMinutes(from, rest, transitionBuffer) + RestDurationMinutes
                                + second + matrix.BufferMinutes(rest, to, transitionBuffer));
                    }
                }
            }

            return new RestShortcuts(raw, time);
        }
    }
}