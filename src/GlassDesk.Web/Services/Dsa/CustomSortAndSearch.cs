using System.Text.RegularExpressions;
using GlassDesk.Web.Domain.Entities;

namespace GlassDesk.Web.Services.Dsa;

/// <summary>
/// Custom C# implementation of classic algorithms:
/// 1. CustomMergeSort: Stable O(n log n) divide-and-conquer sorting.
/// 2. CustomBinarySearch: O(log n) search on sorted arrays.
/// 3. ComplaintSearchEngine: In-memory multi-attribute filtering (uses CustomMergeSort + CustomBinarySearch for exact ID lookup).
/// </summary>
public static class CustomMergeSort
{
    public static List<T> Sort<T>(IEnumerable<T> source, Comparison<T> comparison)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(comparison);

        var list = source.ToList();
        if (list.Count <= 1)
        {
            return list;
        }

        var temp = new T[list.Count];
        MergeSortInternal(list, temp, 0, list.Count - 1, comparison);
        return list;
    }

    private static void MergeSortInternal<T>(List<T> list, T[] temp, int left, int right, Comparison<T> comparison)
    {
        if (left >= right)
        {
            return;
        }

        int mid = left + (right - left) / 2;
        MergeSortInternal(list, temp, left, mid, comparison);
        MergeSortInternal(list, temp, mid + 1, right, comparison);
        Merge(list, temp, left, mid, right, comparison);
    }

    private static void Merge<T>(List<T> list, T[] temp, int left, int mid, int right, Comparison<T> comparison)
    {
        int i = left;
        int j = mid + 1;
        int k = left;

        while (i <= mid && j <= right)
        {
            if (comparison(list[i], list[j]) <= 0)
            {
                temp[k++] = list[i++];
            }
            else
            {
                temp[k++] = list[j++];
            }
        }

        while (i <= mid)
        {
            temp[k++] = list[i++];
        }

        while (j <= right)
        {
            temp[k++] = list[j++];
        }

        for (int idx = left; idx <= right; idx++)
        {
            list[idx] = temp[idx];
        }
    }
}

public static class CustomBinarySearch
{
    public static int FindIndex<T, TKey>(IList<T> sortedList, TKey targetKey, Func<T, TKey> keySelector)
        where TKey : IComparable<TKey>
    {
        ArgumentNullException.ThrowIfNull(sortedList);
        ArgumentNullException.ThrowIfNull(keySelector);

        int low = 0;
        int high = sortedList.Count - 1;

        while (low <= high)
        {
            int mid = low + (high - low) / 2;
            var midKey = keySelector(sortedList[mid]);
            int cmp = midKey.CompareTo(targetKey);

            if (cmp == 0)
            {
                return mid;
            }
            if (cmp < 0)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return -1;
    }
}

public static class ComplaintSearchEngine
{
    private static readonly Regex ExactPublicIdRegex =
        new(@"^GD-\d{8}-[2-9A-HJ-NP-Z]{4}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<Complaint> SearchComplaints(
        IEnumerable<Complaint> complaints,
        string? query,
        string? statusFilter,
        string? priorityFilter)
    {
        var result = complaints;

        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            var normalizedStatus = statusFilter.Trim().ToLowerInvariant() switch
            {
                "verified" => "VerifiedAssigned",
                "progress" => "InProgress",
                "inprogress" => "InProgress",
                "in_progress" => "InProgress",
                "transferred" => "Transferred",
                "reopened" => "Reopened",
                _ => statusFilter.Trim()
            };

            result = result.Where(c =>
                string.Equals(c.Status.ToString(), normalizedStatus, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(priorityFilter))
        {
            result = result.Where(c =>
                string.Equals(c.OfficialPriority?.ToString(), priorityFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var trimmedQuery = query.Trim();

            // Exact Public ID query: sort via CustomMergeSort O(n log n) and locate via CustomBinarySearch O(log n)
            if (ExactPublicIdRegex.IsMatch(trimmedQuery))
            {
                var sortedById = CustomMergeSort.Sort(
                    result,
                    (a, b) => string.Compare(a.PublicComplaintId, b.PublicComplaintId, StringComparison.OrdinalIgnoreCase));

                int foundIdx = CustomBinarySearch.FindIndex(
                    sortedById,
                    trimmedQuery.ToUpperInvariant(),
                    c => (c.PublicComplaintId ?? string.Empty).ToUpperInvariant());

                return foundIdx >= 0
                    ? new List<Complaint> { sortedById[foundIdx] }
                    : new List<Complaint>();
            }

            var tokens = trimmedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            result = result.Where(c =>
                tokens.All(t =>
                    c.PublicComplaintId.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                    c.Title.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                    c.ApproximateArea.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                    c.CategoryName.Contains(t, StringComparison.OrdinalIgnoreCase)));
        }

        return result.ToList();
    }
}