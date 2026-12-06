using TripMate.Domain.Constants;

namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// Selects up to <paramref name="capacity"/> items from a canonically ordered sequence while reserving
/// half of the pool round-robin across <see cref="PoiCategoryNames.GetDiversityGroup"/> buckets so a
/// high-volume category cannot crowd out all other diversity groups before CSP C7 caps run.
/// Selected items are returned in their original canonical order.
/// </summary>
internal static class DiversityStratifiedSelector
{
    public static T[] Select<T>(
        IReadOnlyList<T> canonicallyOrdered,
        int capacity,
        Func<T, string?> getCategoryName)
    {
        ArgumentNullException.ThrowIfNull(canonicallyOrdered);
        ArgumentNullException.ThrowIfNull(getCategoryName);
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);

        if (capacity == 0 || canonicallyOrdered.Count == 0)
        {
            return [];
        }

        if (canonicallyOrdered.Count <= capacity)
        {
            return canonicallyOrdered is T[] array ? array : [.. canonicallyOrdered];
        }

        var groupIndicesByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<List<int>>();
        for (int i = 0; i < canonicallyOrdered.Count; i++)
        {
            string groupKey = PoiCategoryNames.GetDiversityGroup(getCategoryName(canonicallyOrdered[i]));
            if (!groupIndicesByKey.TryGetValue(groupKey, out int groupIndex))
            {
                groupIndex = groups.Count;
                groupIndicesByKey[groupKey] = groupIndex;
                groups.Add([]);
            }

            groups[groupIndex].Add(i);
        }

        if (groups.Count <= 1)
        {
            var top = new T[capacity];
            for (int i = 0; i < capacity; i++)
            {
                top[i] = canonicallyOrdered[i];
            }

            return top;
        }

        bool[] selected = new bool[canonicallyOrdered.Count];
        int selectedCount = 0;
        int reserveBudget = capacity / 2;
        int[] cursors = new int[groups.Count];

        while (selectedCount < reserveBudget)
        {
            bool progressed = false;
            for (int g = 0; g < groups.Count && selectedCount < reserveBudget; g++)
            {
                List<int> bucket = groups[g];
                if (cursors[g] >= bucket.Count)
                {
                    continue;
                }

                selected[bucket[cursors[g]++]] = true;
                selectedCount++;
                progressed = true;
            }

            if (!progressed)
            {
                break;
            }
        }

        for (int i = 0; i < canonicallyOrdered.Count && selectedCount < capacity; i++)
        {
            if (selected[i])
            {
                continue;
            }

            selected[i] = true;
            selectedCount++;
        }

        var result = new T[selectedCount];
        int writeIndex = 0;
        for (int i = 0; i < canonicallyOrdered.Count; i++)
        {
            if (selected[i])
            {
                result[writeIndex++] = canonicallyOrdered[i];
            }
        }

        return result;
    }
}