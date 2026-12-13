# 03 — Data Structures and Algorithms (DSA)

All custom DSA implementations reside in `src/GlassDesk.Web/Services/Dsa/` and are tested in `tests/GlassDesk.Tests/Phase3Module2DsaTests.cs`.

## 1. Custom Binary Min-Heap (`CustomBinaryHeap<TElement, TPriority>`)
- **File:** `src/GlassDesk.Web/Services/Dsa/CustomBinaryHeap.cs`
- **Implementation:** Array-backed `List<HeapNode>` min-heap (does **not** wrap `.NET PriorityQueue`).
- **Complexities:** `Peek()` $O(1)$, `Insert()` $O(\log n)$, `ExtractMin()` $O(\log n)$, `BuildHeap()` $O(n)$ (Floyd's bottom-up), Space $O(n)$.

## 2. Deterministic Priority Key (`ComplaintPriorityKey`)
- **File:** `src/GlassDesk.Web/Services/Dsa/ComplaintPriorityQueue.cs`
- **4-Tier Ordering (`CompareTo`):**
  1. `OfficialPriority` **Descending** (Critical `4` → Low `1`)
  2. Effective Active SLA Deadline **Ascending** (`AckDeadlineUtc` for `VerifiedAssigned`/`Transferred`/`Reopened`; `ResolutionSlaDeadlineUtc` for `InProgress`)
  3. `CreatedAtUtc` **Ascending**
  4. `PublicComplaintId` **Ascending**

## 3. TTL Dictionary Cache (`PublicComplaintDictionaryCache`)
- **File:** `src/GlassDesk.Web/Services/Dsa/PublicComplaintDictionaryCache.cs`
- **Implementation:** `ConcurrentDictionary<string, CacheEntry>` with `DefaultTtl = TimeSpan.FromMinutes(10)` via `TimeProvider` and lazy expiration. Caches strictly `PublicComplaintLookupDto` (no PII or internal notes).
- **Complexity:** $O(1)$ average lookup/insert/invalidate.

## 4. Merge Sort, Binary Search & Multi-Attribute Search
- **File:** `src/GlassDesk.Web/Services/Dsa/CustomSortAndSearch.cs`
- **`CustomMergeSort.Sort<T>`:** Stable ($O(n \log n)$ time, $O(n)$ space) divide-and-conquer sort (`comparison(list[i], list[j]) <= 0`).
- **`CustomBinarySearch.FindIndex<T, TKey>`:** Iterative $O(\log n)$ time, $O(1)$ space search on sorted `IList<T>`.
- **`ComplaintSearchEngine`:** Multi-attribute filtering over authorized complaint lists.

## 5. Advisory Complaint Similarity Engine (`ComplaintSimilarityEngine`)
- **File:** `src/GlassDesk.Web/Services/Dsa/ComplaintSimilarityEngine.cs`
- **Formula:**
  $$\text{Score} = 0.30(\text{Category}) + 0.25(\text{Area}) + 0.25(\text{Title Jaccard}) + 0.20(\text{Temporal Proximity})$$
- **Thresholds:** $\ge 70\%$ High Similarity (Candidate Duplicate); $50\%\text{–}69\%$ Moderate Similarity (Potential Recurring); $< 50\%$ Suppressed. Advisory only.
