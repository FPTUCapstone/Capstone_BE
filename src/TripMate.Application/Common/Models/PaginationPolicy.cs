namespace TripMate.Application.Common.Models;

/// <summary>
/// Shared pagination guardrails and helpers across TripMate read queries.
/// Centralizes default/maximum bounds and overflow-safe offset/page-count math so handlers
/// cannot hit Int32 overflow on large page numbers or produce inconsistent page-count formulas.
/// </summary>
public static class PaginationPolicy
{
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    /// <summary>Clamps <paramref name="page"/> to at least <see cref="DefaultPage"/>.</summary>
    public static int NormalizePage(int page) => page < DefaultPage ? DefaultPage : page;

    /// <summary>Clamps <paramref name="pageSize"/> to <c>[1, maxPageSize]</c>.</summary>
    public static int ClampPageSize(int pageSize, int maxPageSize = MaxPageSize) =>
        Math.Clamp(pageSize, 1, maxPageSize);

    /// <summary>
    /// Computes a non-negative Int32 SQL <c>OFFSET</c> using Int64 arithmetic.
    /// Returns <see langword="false"/> when <paramref name="page"/> or <paramref name="pageSize"/>
    /// is non-positive or when the resulting offset exceeds <see cref="int.MaxValue"/>.
    /// </summary>
    public static bool TryComputeOffset(int page, int pageSize, out int offset)
    {
        if (page < 1 || pageSize < 1)
        {
            offset = 0;
            return false;
        }

        long raw = ((long)page - 1) * pageSize;
        if (raw > int.MaxValue)
        {
            offset = 0;
            return false;
        }

        offset = (int)raw;
        return true;
    }

    /// <summary>Computes total pages safely without Int32 addition overflow.</summary>
    public static int ComputeTotalPages(long totalCount, int pageSize)
    {
        if (totalCount <= 0 || pageSize <= 0)
        {
            return 0;
        }

        long pages = (totalCount / pageSize) + (totalCount % pageSize == 0 ? 0 : 1);
        return pages > int.MaxValue ? int.MaxValue : (int)pages;
    }
}

/// <summary>
/// Canonical cursor/keyset pagination envelope for monotonic ID feeds (notifications, chat, requests).
/// </summary>
public sealed record CursorPage<T>(
    IReadOnlyList<T> Items,
    long? NextBeforeId,
    bool HasMore);
