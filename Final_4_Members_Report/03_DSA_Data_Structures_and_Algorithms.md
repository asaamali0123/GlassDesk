# 03 — Data Structures and Algorithms (DSA) — Deep Source-Code Audit

All custom DSA implementations on `final-4-members-report` (`64eb475`) reside in `src/GlassDesk.Web/Services/Dsa/` and are verified by `tests/GlassDesk.Tests/Phase3Module2DsaTests.cs` (13 test methods).

> **Branch Divergence Note:** On `main` (`d1d5e0a`), an additional file `src/GlassDesk.Web/Services/Dsa/DepartmentTransferGraph.cs` has been merged. It is **not** present on `final-4-members-report` (`64eb475`), which is based on `6a2929e`.

---

## 1. Custom vs. Built-In Inventory

| Component | Source File | Custom or Built-In? | Purpose in Glass Desk |
|---|---|---|---|
| `CustomBinaryHeap<TElement, TPriority>` | `src/GlassDesk.Web/Services/Dsa/CustomBinaryHeap.cs` | **Custom** (does **not** wrap `System.Collections.Generic.PriorityQueue`) | Generic binary min-heap backing the complaint queue |
| `ComplaintPriorityKey` & `ComplaintPriorityQueue` | `src/GlassDesk.Web/Services/Dsa/ComplaintPriorityQueue.cs` | **Custom** wrapper over `CustomBinaryHeap` | Deterministic 4-tier complaint urgency ordering |
| `PublicComplaintDictionaryCache` | `src/GlassDesk.Web/Services/Dsa/PublicComplaintDictionaryCache.cs` | Uses **.NET built-in `ConcurrentDictionary<string, CacheEntry>`** with custom 10-min TTL wrapper | Thread-safe public lookup cache (no PII/internal notes) |
| `CustomMergeSort` | `src/GlassDesk.Web/Services/Dsa/CustomSortAndSearch.cs` | **Custom** recursive top-down merge sort | Stable $O(n \log n)$ sorting for search & similarity results |
| `CustomBinarySearch` | `src/GlassDesk.Web/Services/Dsa/CustomSortAndSearch.cs` | **Custom** iterative binary search | $O(\log n)$ exact ID lookup on sorted complaint lists |
| `ComplaintSearchEngine` | `src/GlassDesk.Web/Services/Dsa/CustomSortAndSearch.cs` | **Custom** orchestrator (Regex + LINQ + `CustomMergeSort` + `CustomBinarySearch`) | Multi-attribute filtering and exact `GD-YYYYMMDD-XXXX` lookup |
| `ComplaintSimilarityEngine` | `src/GlassDesk.Web/Services/Dsa/ComplaintSimilarityEngine.cs` | **Custom** (uses built-in `HashSet<string>` + `CustomMergeSort`) | Advisory duplicate/recurring complaint detection |

---

## 2. `CustomBinaryHeap<TElement, TPriority>` (Lines 15–186)

- **Simple English:** A complete binary tree stored inside a zero-based `List<HeapNode>` (line 29). The smallest priority key always sits at index `0` (**min-heap**).
- **Simple Roman Urdu:** Ye ek complete binary tree hai jo array/list (`_nodes`) ke andar store hota hai. Sab se chhoti priority key (matlab sab se urgent complaint) hamesha index `0` par hoti hai.
- **Exact Zero-Based Index Formulas (verified from source):**
  - `Parent(i) = (i - 1) / 2` (line 144)
  - `Left(i) = (2 * i) + 1` (line 163)
  - `Right(i) = leftChildIndex + 1` = `2 * i + 2` (line 164)
- **Why `Insert` and `ExtractMin` are $O(\log n)$:** Because a complete binary tree with $n$ nodes has height $\lfloor \log_2 n \rfloor$. `SiftUp` (lines 140–155) and `SiftDown` (lines 157–185) move at most one element up or down the height of the tree.
- **Why `BuildHeap` is $O(n)$ (lines 53–67):** Uses Floyd's bottom-up heapification starting from the last non-leaf node `i = (count / 2) - 1` down to `0`. Most nodes are near the bottom and sift down very few levels.
- **Empty Heap Handling:** `Peek()` (lines 77–85) and `ExtractMin()` (lines 99–120) throw `InvalidOperationException("The priority queue is empty.")`.

### Illustrative Example (Min-Heap Insert)
Suppose priorities inserted are `[30, 10, 20]`:
1. Insert `30`: `[30]`
2. Insert `10`: append → `[30, 10]`, parent of index `1` is `(1-1)/2 = 0` (`30`). `10 < 30` → swap → `[10, 30]`.
3. Insert `20`: append → `[10, 30, 20]`, parent of index `2` is `0` (`10`). `20 < 10` is false → stop.

---

## 3. `ComplaintPriorityQueue` & `ComplaintPriorityKey` (Lines 16–136)

- **Wrapper Design:** `ComplaintPriorityQueue` wraps `CustomBinaryHeap<Complaint, ComplaintPriorityKey>` (line 94).
- **4-Tier Deterministic Ordering (`CompareTo`, lines 54–79):**
  1. `OfficialPriority` **Descending** (`((int)other.Priority).CompareTo((int)Priority)` — Critical `4` before Low `1`; null defaults to `Low`, line 37).
  2. `EffectiveSlaDeadlineUtc` **Ascending** (`AckDeadlineUtc` for `VerifiedAssigned`/`Transferred`/`Reopened`; `ResolutionSlaDeadlineUtc` for `InProgress`; `DateTime.MaxValue` otherwise, lines 39–49).
  3. `CreatedAtUtc` **Ascending** (oldest submission first, line 71).
  4. `PublicComplaintId` **Ascending** (ordinal tie-breaker, line 78).
- **Limitation:** Does not implement in-place `DecreaseKey`; priority is computed at `Enqueue` / `FromComplaints` time, so queue instances should be built from fresh snapshots.

### Worked Example (3 Fictional Complaints)
| Complaint | OfficialPriority | Effective SLA Deadline | CreatedAtUtc | Rank |
|---|---|---|---|---:|
| `GD-20261201-AAAA` | Normal (`2`) | 10:00 UTC | 08:00 UTC | **3rd** |
| `GD-20261201-BBBB` | Critical (`4`) | 14:00 UTC | 09:00 UTC | **2nd** |
| `GD-20261201-CCCC` | Critical (`4`) | 12:00 UTC | 09:30 UTC | **1st** (earlier deadline wins tie) |

---

## 4. `PublicComplaintDictionaryCache` (Lines 20–97)

- **Backing Structure:** .NET built-in `ConcurrentDictionary<string, CacheEntry>` with `StringComparer.OrdinalIgnoreCase` (line 42) — **not** a custom hash table.
- **TTL Policy:** `DefaultTtl = TimeSpan.FromMinutes(10)` (line 36) using injected `TimeProvider` (line 35, 40–44).
- **Lazy Expiration:** `TryGet` (lines 46–68) checks `if (entry.ExpiresAtUtc > now)`; if expired, calls `_cache.TryRemove(publicComplaintId, out _)` and returns `false`.
- **Safety:** Caches strictly `PublicComplaintLookupDto` — never raw `Complaint` entities, ObjectIds, or private notes.
- **Simple Roman Urdu:** Ye public complaint tracking ko fast banata hai. `ConcurrentDictionary` ki average lookup speed $O(1)$ hoti hai, aur 10 minute ke baad entry expire ho kar remove ho jati hai.

---

## 5. `CustomMergeSort`, `CustomBinarySearch` & `ComplaintSearchEngine` (Lines 12–181)

- **`CustomMergeSort.Sort<T>` (lines 14–75):** Recursive top-down divide-and-conquer using a single auxiliary `T[list.Count]` buffer (line 25). Base case `list.Count <= 1` (line 20). Stability is guaranteed by `if (comparison(list[i], list[j]) <= 0)` (line 51), taking the left element first on ties.
- **`CustomBinarySearch.FindIndex<T, TKey>` (lines 80–110):** Iterative binary search requiring a **pre-sorted** `IList<T>`. Uses overflow-safe `mid = low + (high - low) / 2` (line 91). Returns `-1` when not found (line 109).
- **`ComplaintSearchEngine.SearchComplaints` (lines 118–180):** When `query` matches `^GD-\d{8}-[2-9A-HJ-NP-Z]{4}$` (line 116), it sorts via `CustomMergeSort` ($O(n \log n)$) and locates the exact complaint via `CustomBinarySearch` ($O(\log n)$). Otherwise, it performs multi-token substring matching across `PublicComplaintId`, `Title`, `ApproximateArea`, and `CategoryName`.

---

## 6. `ComplaintSimilarityEngine` (Lines 28–165)

- **Candidate Filter (lines 55–68):** Queries MongoDB for up to **`150`** candidate complaints (`Limit(150)`) excluding self, matching `CategoryId` OR `AssignedDepartmentId`, and created within 60 days OR not yet `ResolvedCitizenConfirmed`.
- **Exact Weights (line 85):**
  $$\text{compositeScore} = 0.30 \cdot \text{catScore} + 0.25 \cdot \text{areaScore} + 0.25 \cdot \text{textScore} + 0.20 \cdot \text{timeScore}$$
- **Thresholds (lines 88–90):**
  - `percentage >= 70`: `"High Similarity (Candidate Duplicate)"`
  - `percentage >= 50` (50–69): `"Moderate Similarity (Potential Recurring)"`
  - `< 50`: Suppressed
- **Zero Auto-Action:** Strictly advisory for Verification Officers; never auto-rejects, merges, or deletes complaints.
- **Worked Example:** Same category (`1.0 × 0.30 = 0.30`), exact same area (`1.0 × 0.25 = 0.25`), title Jaccard `2/4 = 0.50` (`0.50 × 0.25 = 0.125`), filed 3 days apart (`1.0 × 0.20 = 0.20`) → `0.30 + 0.25 + 0.125 + 0.20 = 0.875` → **`88%`** (`High Similarity (Candidate Duplicate)`).

---

## 7. Master Complexity Table

| Data Structure / Algorithm | Operation | Best | Average | Worst | Space |
|---|---|---|---|---|---|
| `CustomBinaryHeap` | `Peek()` | $O(1)$ | $O(1)$ | $O(1)$ | $O(1)$ |
| `CustomBinaryHeap` | `Insert()` | $O(1)$ | $O(\log n)$ | $O(\log n)$ | $O(1)$ amortized |
| `CustomBinaryHeap` | `ExtractMin()` | $O(1)$ | $O(\log n)$ | $O(\log n)$ | $O(1)$ |
| `CustomBinaryHeap` | `BuildHeap(n)` | $O(n)$ | $O(n)$ | $O(n)$ | $O(n)$ |
| `CustomBinaryHeap` | `ExtractAllInOrder()` | $O(n \log n)$ | $O(n \log n)$ | $O(n \log n)$ | $O(n)$ |
| `ComplaintPriorityQueue` | `ToOrderedList()` | $O(n \log n)$ | $O(n \log n)$ | $O(n \log n)$ | $O(n)$ |
| `PublicComplaintDictionaryCache` | `TryGet` / `Set` / `Invalidate` | $O(1)$ | $O(1)$ | $O(n)$ (hash collision) | $O(k)$ cached entries |
| `CustomMergeSort` | `Sort(n)` | $O(n \log n)$ | $O(n \log n)$ | $O(n \log n)$ | $O(n)$ |
| `CustomBinarySearch` | `FindIndex(n)` | $O(1)$ | $O(\log n)$ | $O(\log n)$ | $O(1)$ |
| `ComplaintSimilarityEngine` | `FindSimilarComplaintsAsync` | $O(m \cdot t)$ | $O(m \cdot t + m \log m)$ | $O(m \cdot t + m \log m)$ | $O(m + t)$ (`m ≤ 150`) |

*Variables:* $n$ = number of items in heap/list; $k$ = cached DTO entries; $m$ = candidate complaints ($\le 150$); $t$ = average token count per title/area.

---

## 8. Verified Test Evidence (`tests/GlassDesk.Tests/Phase3Module2DsaTests.cs`)
- `CustomBinaryHeap_BasicOperations_MinHeapPropertyAndDeterministicTieBreaks`
- `CustomBinaryHeap_And_PriorityQueue_EmptyOperations_ShouldThrowInvalidOperationException`
- `ComplaintPriorityQueue_StressTest1000Items_ShouldExtractInStrictDeterministicOrder`
- `ComplaintPriorityQueue_DeterministicOrdering_ShouldEnforceFourTierRules`
- `PublicComplaintDictionaryCache_HitMissAndInvalidation_ShouldBeThreadSafe`
- `PublicComplaintDictionaryCache_10MinuteTtlExpiration_ShouldEvictExpiredEntriesDeterministically`
- `PublicComplaintDictionaryCache_ConcurrentReadsWritesAndInvalidations_ShouldCompleteWithoutExceptions`
- `CustomMergeSort_And_BinarySearch_ShouldSortStableAndSearchEfficiently`
- `CustomMergeSort_StabilityTest_ShouldPreserveOriginalOrderForEqualSortKeys`
- `ComplaintSimilarityEngine_ShouldIdentifyCandidatesAboveThreshold_WithoutAutoModifying`
- `ComplaintSimilarityEngine_ZeroPiiVerification_ShouldNeverMatchOrExposePrivateFields`
