# 03 — Data Structures & Algorithms (DSA) Implementation Report

All DSA components are implemented in `src/GlassDesk.Web/Services/Dsa/` and verified by `tests/GlassDesk.Tests/Phase3Module2DsaTests.cs`.

## 1. Custom Binary Min-Heap & Complaint Priority Queue
- **Files:** `CustomBinaryHeap.cs` (`CustomBinaryHeap<TElement, TPriority>`), `ComplaintPriorityQueue.cs` (`ComplaintPriorityKey`).
- **Design:** Zero-dependency array-backed `List<HeapNode>` min-heap (does **not** wrap `.NET PriorityQueue`).
- **Operations & Complexity:**
  - `Peek()`: $O(1)$
  - `Insert()`: $O(\log n)$ via sift-up
  - `ExtractMin()`: $O(\log n)$ via sift-down
  - `BuildHeap()`: $O(n)$ using Floyd's bottom-up heapification
  - Space: $O(n)$
- **Deterministic `ComplaintPriorityKey.CompareTo` Ordering:**
  1. `OfficialPriority` **Descending** (Critical `4` → Low `1`)
  2. Effective Active SLA Deadline **Ascending** (`AckDeadlineUtc` for `VerifiedAssigned`/`Transferred`/`Reopened`; `ResolutionSlaDeadlineUtc` for `InProgress`)
  3. `CreatedAtUtc` **Ascending** (oldest first)
  4. `PublicComplaintId` **Ascending** (ordinal tie-breaker)

## 2. Dictionary / TTL Cache (`PublicComplaintDictionaryCache`)
- **File:** `PublicComplaintDictionaryCache.cs`
- **Structure:** `ConcurrentDictionary<string, CacheEntry>` keyed by `PublicComplaintId` (case-insensitive) storing strictly `PublicComplaintLookupDto` (no PII, ObjectIds, or internal notes).
- **TTL Policy:** `DefaultTtl = TimeSpan.FromMinutes(10)` using injected `TimeProvider` with lazy expiration on `TryGet`.
- **Complexity:** $O(1)$ average lookup/insert/invalidate; $O(n)$ worst-case.

## 3. Custom Merge Sort & Binary Search
- **File:** `CustomSortAndSearch.cs`
- **Merge Sort (`CustomMergeSort.Sort<T>`):** Top-down divide-and-conquer with auxiliary `T[]` buffer and `comparison(list[i], list[j]) <= 0` for **stability**. Time: $O(n \log n)$ worst/avg/best; Space: $O(n)$.
- **Binary Search (`CustomBinarySearch.FindIndex<T, TKey>`):** Iterative $O(\log n)$ time, $O(1)$ space search on pre-sorted `IList<T>`.
- **Multi-Attribute Search (`ComplaintSearchEngine`):** Filters authorized complaint sets by status, department, priority, date range, and keyword.

## 4. Advisory Complaint Similarity Engine
- **File:** `ComplaintSimilarityEngine.cs`
- **Weighted Formula:**
  $$\text{Score} = 0.30(\text{Category}) + 0.25(\text{Area}) + 0.25(\text{Title Jaccard}) + 0.20(\text{Temporal Proximity})$$
- **Thresholds:**
  - $\ge 70\%$: High Similarity (Candidate Duplicate)
  - $50\% \text{–} 69\%$: Moderate Similarity (Potential Recurring)
  - $< 50\%$: Suppressed
- **Safety Guarantee:** Strictly advisory for Verification Officers; **never** auto-rejects, merges, or closes complaints.

## 5. Summary Table

| DSA Concept | Class / Method | File | Time | Space |
|---|---|---|---|---|
| Binary Min-Heap | `CustomBinaryHeap<TElement, TPriority>` | `CustomBinaryHeap.cs` | $O(\log n)$ insert/extract, $O(n)$ build | $O(n)$ |
| Priority Key | `ComplaintPriorityKey.CompareTo` | `ComplaintPriorityQueue.cs` | $O(1)$ | $O(1)$ |
| TTL Cache | `PublicComplaintDictionaryCache` | `PublicComplaintDictionaryCache.cs` | $O(1)$ avg | $O(n)$ |
| Merge Sort | `CustomMergeSort.Sort<T>` | `CustomSortAndSearch.cs` | $O(n \log n)$ | $O(n)$ |
| Binary Search | `CustomBinarySearch.FindIndex` | `CustomSortAndSearch.cs` | $O(\log n)$ | $O(1)$ |
| Similarity | `ComplaintSimilarityEngine.FindSimilarComplaintsAsync` | `ComplaintSimilarityEngine.cs` | $O(m \cdot t)$ over $\le 150$ candidates | $O(m)$ |
