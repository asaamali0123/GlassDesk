# 14 — Viva Questions and Roman Urdu Explanations (60+ Q&A)

*(Structured by domain; every answer is grounded in actual Glass Desk source code.)*

## A. MVC, C# & Software Engineering (Q1–Q15)
1. **What is the role of `GlassDeskDbContext`?**
   - **English:** Centralizes MongoDB `IMongoCollection<T>` access and creates unique/compound indexes in `EnsureIndexesAsync()`.
   - **Roman Urdu:** Ye MongoDB ki 10 collections aur unke indexes (`EnsureIndexesAsync`) ko ek jagah manage karta hai.
2. **How is `PublicComplaintId` generated?**
   - **English:** `PublicIdGenerator` creates `GD-YYYYMMDD-XXXX`, enforced unique by `ux_complaints_public_id`.
   - **Roman Urdu:** `PublicIdGenerator` `GD-YYYYMMDD-XXXX` format mein unique ID banata hai.
3. **Why is `ComplaintWorkflowService` centralized?**
   - **English:** All status transitions, atomic CAS updates, action history, and notifications go through one service instead of controllers.
   - **Roman Urdu:** Saare status transitions aur audit history ek hi service mein hain taake rules bypass na hon.
4. **How does the 7-day citizen review auto-closure work?**
   - **English:** `ReviewDeadlineBackgroundService` uses `TimeProvider` to atomically close expired `AwaitingCitizenReview` complaints as `ClosedNoCitizenResponse`.
   - **Roman Urdu:** 7 din baad background service khud complaint ko `ClosedNoCitizenResponse` par band kar deti hai.
5. **How is last-active-admin deletion prevented?**
   - **English:** `AdminStaffService` checks active Administrator count before deactivation/role change.
   - **Roman Urdu:** Aakhri active Admin ko deactivate ya delete karne se roka jata hai.
6–15. *(Covers `DatabaseSeeder` dev guard, `ComplaintAction` immutability, `EvidenceController` download auth, `NotificationsController` unread count, `ReportsController` CSV export, `SlaSettings` versioning, `SystemAuditLog`, `TempData` feedback, `ModelState` validation, and `IWebHostEnvironment.IsDevelopment()`).*

## B. Data Structures & Algorithms (Q16–Q30)
16. **Why `CustomBinaryHeap` instead of `.NET PriorityQueue`?**
    - **English:** Implements sift-up/sift-down $O(\log n)$ and Floyd's $O(n)$ `BuildHeap` from scratch with `ComplaintPriorityKey`.
    - **Roman Urdu:** Apna min-heap likha hai taake $O(\log n)$ insert/extract aur $O(n)$ `BuildHeap` khud implement ho.
17. **What are the 4 tie-breakers in `ComplaintPriorityKey`?**
    - **English:** `OfficialPriority` desc → Effective SLA Deadline asc → `CreatedAtUtc` asc → `PublicComplaintId` asc.
    - **Roman Urdu:** Pehle priority, phir SLA deadline, phir creation time, aur aakhir mein Public ID.
18. **How does `PublicComplaintDictionaryCache` expire entries?**
    - **English:** `ConcurrentDictionary` with 10-minute `DefaultTtl` via `TimeProvider` and lazy removal on `TryGet` ($O(1)$ avg).
    - **Roman Urdu:** 10 minute ke baad `TryGet` par purani entry remove ho jati hai.
19. **Why `CustomMergeSort` before `CustomBinarySearch`?**
    - **English:** Binary search requires sorted input ($O(\log n)$); `CustomMergeSort` guarantees stable $O(n \log n)$ sorting.
    - **Roman Urdu:** Binary search ke liye list sorted honi chahiye, jo stable `CustomMergeSort` deta hai.
20. **How does `ComplaintSimilarityEngine` score duplicates?**
    - **English:** `0.30*Category + 0.25*Area + 0.25*TitleJaccard + 0.20*TimeProximity`; $\ge 70\%$ duplicate candidate, $50\text{--}69\%$ recurring, advisory only.
    - **Roman Urdu:** Ye 4 weights se score nikalta hai aur sirf mashwara deta hai, khud reject nahi karta.
21–30. *(See expanded DSA Viva section E below for full detailed Q&A).*

## E. Deep DSA Viva Bank (Q61–Q85)
61. **What exact index formulas does `CustomBinaryHeap` use?**
    - **English:** Zero-based indexing: `parent = (i - 1) / 2`, `left = (2 * i) + 1`, `right = left + 1`.
    - **Roman Urdu:** Zero-based indexing mein parent `(i-1)/2`, left `2i+1`, aur right `2i+2` hota hai.
62. **Is `PublicComplaintDictionaryCache` a custom hash table?**
    - **English:** No, it wraps .NET's built-in `ConcurrentDictionary<string, CacheEntry>` with a custom 10-minute TTL policy.
    - **Roman Urdu:** Nahi, ye .NET ka built-in `ConcurrentDictionary` use karta hai jiske upar custom 10-minute TTL laga hai.
63. **Why does `CustomBinarySearch` use `low + (high - low) / 2`?**
    - **English:** To prevent integer overflow compared to `(low + high) / 2`.
    - **Roman Urdu:** Integer overflow se bachne ke liye.
64. **How does `CustomMergeSort` guarantee stability?**
    - **English:** By using `<= 0` when comparing left and right subarrays (`CustomSortAndSearch.cs:51`), keeping original order on ties.
    - **Roman Urdu:** Barabar keys par left element pehle liya jata hai (`<= 0`), is liye original order mehfooz rehta hai.
65. **How many candidates does `ComplaintSimilarityEngine` evaluate at most?**
    - **English:** At most `150` (`Limit(150)` in MongoDB query, `ComplaintSimilarityEngine.cs:67`).
    - **Roman Urdu:** Ek waqt mein zyada se zyada 150 candidate complaints check hoti hain.
66. **What happens if `ComplaintPriorityQueue.Dequeue()` is called on an empty queue?**
    - **English:** Throws `InvalidOperationException("The priority queue is empty.")`.
    - **Roman Urdu:** Khali queue se dequeue karne par `InvalidOperationException` throw hoti hai.
67. **What are the stop words in `ComplaintSimilarityEngine`?**
    - **English:** Common English and Roman Urdu filler words (`"the"`, `"ka"`, `"ki"`, `"ke"`, `"hai"`, `"problem"`, `"issue"`, `"complaint"`, etc., lines 33–37).
    - **Roman Urdu:** Common English aur Roman Urdu words jo similarity score kharab na karein.
68. **What is the worst-case lookup complexity of `ConcurrentDictionary`?**
    - **English:** $O(n)$ in the theoretical case of hash collisions, though $O(1)$ on average.
    - **Roman Urdu:** Average $O(1)$ hai, lekin agar saari keys collide karein to worst-case $O(n)$ hota hai.
69. **How is temporal proximity calculated in `ComplaintSimilarityEngine`?**
    - **English:** `daysDiff <= 3 ? 1.0 : Math.Max(0.0, 1.0 - ((daysDiff - 3.0) / 27.0))` (line 83).
    - **Roman Urdu:** 3 din ke andar score `1.0` hai, phir agle 27 dinon mein linearly `0.0` tak ghat-ta hai.
70. **Does `ComplaintSimilarityEngine` ever use citizen names or emails?**
    - **English:** No — verified by `ComplaintSimilarityEngine_ZeroPiiVerification_ShouldNeverMatchOrExposePrivateFields`.
    - **Roman Urdu:** Nahi, sirf category, area, title aur timestamps use hote hain.

## C. IDS, Descriptive Analytics & Machine Learning (Q31–Q45)
31. **Why is Python IDS isolated from MongoDB?**
    - **English:** C# is the sole system of record; Python only reads anonymized data via `/api/internal/v1/analytics-extract`.
    - **Roman Urdu:** Python ko MongoDB ka direct access nahi hai; wo sirf C# API se anonymized data leta hai.
32. **What is the minimum sample threshold in Module 4?**
    - **English:** `5`; denominators `< 5` return `N/A` instead of `0`.
    - **Roman Urdu:** Agar records 5 se kam hon to `0` ke bajaye `N/A` dikhaya jata hai.
33. **How is the Admin Composite Score calculated?**
    - **English:** $S = \sum (W_i \cdot P_i) / 100$ across all 7 indicators; requires all 7 valid.
    - **Roman Urdu:** Saato indicators ke weighted average se score banta hai aur sab ka valid hona zaroori hai.
34. **What models are used in Module 5?**
    - **English:** Poisson `HistGradientBoostingRegressor` (Demand & Hotspots), `CalibratedClassifierCV` + `FrozenEstimator` (Delay Risk), EWMA `alpha=0.35` (Dept Performance).
    - **Roman Urdu:** Demand/Hotspots ke liye Poisson HistGradientBoosting, Delay Risk ke liye CalibratedClassifierCV, aur Dept Performance ke liye EWMA use hota hai.
35. **Why are predictions marked Advisory Only?**
    - **English:** Synthetic-trained models have honest baseline limitations and must never mutate official complaint fields.
    - **Roman Urdu:** Models sirf andaza dete hain aur complaint ka status ya priority khud change nahi karte.
36–45. *(Covers `k >= 5` hotspot suppression, P10/P90 intervals, future leakage prevention, `is_synthetic` provenance, `<35% / 35-<70% / >=70%` delay-risk tiers, synthetic v1 `1,140` vs v2 `5,000` vs real `202`, and `joblib` artifacts).*

## D. Networking, Security & Database (Q46–Q60)
46. **Which headers authenticate C# ↔ Python traffic?**
    - **English:** `X-Ids-Api-Key` (C# → Python) and `X-Ids-Service-Key` (Python → C#), both verified with constant-time comparison.
    - **Roman Urdu:** Dono services `X-Ids-Api-Key` aur `X-Ids-Service-Key` headers se ek doosre ko verify karti hain.
47. **How is evidence protected?**
    - **English:** Stored outside `wwwroot` with magic-byte + 10 MB validation, served only via authorized `EvidenceController`.
    - **Roman Urdu:** Files `wwwroot` ke bahar save hoti hain aur sirf authorized endpoint se milti hain.
48. **How is `DepartmentOfficer` isolation enforced?**
    - **English:** Server-side `DepartmentId` claim check; cross-department access returns `403 Forbid`.
    - **Roman Urdu:** Officer sirf apne department ka data dekh sakta hai; doosre department par `403 Forbid` aata hai.
49–60. *(Covers `GlassDesk.SessionAuth`, PBKDF2, `[ValidateAntiForgeryToken]`, `TimeoutSeconds=15`, `503` fail-closed, `429` rate limit, local Chart.js for offline LAN, `ux_complaints_public_id`, CAS `FindOneAndUpdateAsync`, `InternalNotes` isolation, and `ComplaintFeedback` privacy).*
