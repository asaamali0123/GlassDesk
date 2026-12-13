# 09 — Academic Viva Preparation (English + Roman Urdu)

## A. Data Structures & Algorithms (DSA) Viva
1. **Why did you implement `CustomBinaryHeap` instead of using `.NET PriorityQueue`?**
   - **English:** To demonstrate full algorithmic ownership of sift-up ($O(\log n)$), sift-down ($O(\log n)$), and Floyd's $O(n)$ bottom-up `BuildHeap` with a deterministic 4-tier `ComplaintPriorityKey`.
   - **Roman Urdu:** Hum ne apna `CustomBinaryHeap` is liye likha taake sift-up, sift-down aur Floyd's $O(n)$ `BuildHeap` khud implement karke dikha sakein, aur 4-level deterministic `ComplaintPriorityKey` use kar sakein.
   - **Code:** `src/GlassDesk.Web/Services/Dsa/CustomBinaryHeap.cs`, `ComplaintPriorityQueue.cs`.
2. **How does `PublicComplaintDictionaryCache` work?**
   - **English:** Uses `ConcurrentDictionary<string, CacheEntry>` for $O(1)$ average lookup by `PublicComplaintId` with a 10-minute TTL via `TimeProvider` and lazy expiration.
   - **Roman Urdu:** Ye `ConcurrentDictionary` use karta hai jo `PublicComplaintId` par $O(1)$ lookup deta hai aur 10-minute TTL ke baad expire ho jata hai.
3. **Why use `CustomMergeSort` and `CustomBinarySearch`?**
   - **English:** `CustomMergeSort` guarantees stable $O(n \log n)$ sorting (`comparison <= 0`), which is required before `CustomBinarySearch` can find items in $O(\log n)$.
   - **Roman Urdu:** `CustomMergeSort` stable $O(n \log n)$ sorting deta hai, jiske baad `CustomBinarySearch` $O(\log n)$ mein record dhoondh leta hai.
4. **How does `ComplaintSimilarityEngine` detect duplicates without auto-rejecting?**
   - **English:** Computes `0.30*Category + 0.25*Area + 0.25*TitleJaccard + 0.20*TimeProximity`, surfacing $\ge 70\%$ as duplicate candidates and $50\text{--}69\%$ as recurring suggestions for human Verification Officers only.
   - **Roman Urdu:** Ye 30% category, 25% area, 25% title Jaccard aur 20% time proximity se score nikalta hai, lekin khud reject nahi karta — sirf Verification Officer ko mashwara deta hai.

## B. Intelligent Data Systems (IDS) Viva
1. **Why is Python IDS separated from MongoDB?**
   - **English:** C# is the sole system of record. Python FastAPI only receives anonymized, PII-free data from C# `/api/internal/v1/analytics-extract` using `X-Ids-Service-Key`.
   - **Roman Urdu:** C# akela database ka malik hai. Python ko MongoDB ka direct access nahi hai; wo sirf C# API se anonymized data leta hai.
2. **How are real and synthetic datasets kept separate?**
   - **English:** Every record and response carries `is_synthetic` / `provenance`, and only Administrators can view synthetic predictions.
   - **Roman Urdu:** Har dataset aur response par `is_synthetic` label hota hai aur sirf Admin synthetic mode dekh sakta hai.
3. **Why are predictions marked "Advisory Only"?**
   - **English:** Synthetic-trained models have honest limitations (e.g., EWMA `alpha=0.35` on 13-month history) and must never mutate official complaint priority or status.
   - **Roman Urdu:** Models sirf andaza (advisory) dete hain; ye khud se kisi complaint ki priority ya status change nahi kar sakte.

## C. Computer Networking & Software Engineering Viva
1. **How do C# and Python communicate over the network?**
   - **English:** Over HTTP/REST (`127.0.0.1:8001` and `:5278`/`:7045`) using typed `HttpClient` / `httpx` with `X-Ids-Api-Key` and `X-Ids-Service-Key` headers, timeouts, and graceful `503`/`429` handling.
   - **Roman Urdu:** Dono services HTTP REST APIs ke zariye `HttpClient` aur `httpx` se baat karti hain aur API keys + timeouts use karti hain.
2. **How is evidence protected?**
   - **English:** Files are stored outside `wwwroot` with magic-byte validation, and served only through authorized `EvidenceController` endpoints.
   - **Roman Urdu:** Files `wwwroot` ke bahar save hoti hain aur sirf authorized `EvidenceController` ke zariye download ho sakti hain.
