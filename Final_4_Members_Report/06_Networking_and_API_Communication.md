# 06 — Networking and API Communication

> **Complete reference:** See the root [`NETWORKING_DOCUMENTATION.md`](../NETWORKING_DOCUMENTATION.md) for full protocol explanations, endpoint maps, sequence diagrams, sample requests/responses, LAN steps, failure behavior, and viva questions. This page is a concise summary.

## 1. Network Topology & Ports
| Path | Protocol / Transport | Default address | Authentication |
|---|---|---|---|
| Browser ↔ `GlassDesk.Web` (Kestrel / ASP.NET Core MVC) | HTTP (dev) or HTTPS/TLS over TCP | `http://localhost:5278` / `https://localhost:7045` (`launchSettings.json`) | Cookie `GlassDesk.SessionAuth` (`HttpOnly`, `SameSite=Lax`, 8 h sliding) + anti-forgery token on POST |
| `GlassDesk.Web` ↔ MongoDB Community | MongoDB Wire Protocol (BSON commands) over TCP | `localhost:27017`, database `glassdeskdb` | None in default local connection string |
| `GlassDesk.Web` → `GlassDesk.IDS` | REST/JSON over HTTP over TCP | `http://127.0.0.1:8001` (Uvicorn) | `X-Ids-Api-Key` |
| `GlassDesk.IDS` → `GlassDesk.Web` extraction API | REST/JSON over HTTPS over TCP (default) | `https://localhost:7045/api/internal/v1/analytics-extract` | `X-Ids-Service-Key` |

The project uses standard framework networking (Kestrel, MongoDB.Driver, `HttpClient`, Uvicorn, `httpx`); there is no custom raw-socket code, WebSocket/SignalR push, load balancer, or CORS middleware.

## 2. Case Chat Networking (Implemented)
- **Participants:** Citizen, Verification Officer, Department Officer. One conversation per complaint (`unique` index `ux_chat_conversations_complaint`).
- **Access policy (`ChatAccessPolicy`):** Citizen → own complaint only; Verification Officer → `Submitted`, `UnderVerification`, `AwaitingCitizenInformation`; Department Officer → complaints assigned to their `DepartmentId`. Search results are filtered by the same scope, so out-of-scope cases cannot be discovered by credential search.
- **Officer credential search:** `GET /Chat?q=` matches citizen email, full name, public complaint ID, or citizen account ID (exact), 2–120 chars, max 30 results.
- **Start / send:** `POST /Chat/Start` (PRG) and `POST /Chat/Send` (`multipart/form-data`, anti-forgery, 55 MB request limit; returns JSON for AJAX via `X-Requested-With: XMLHttpRequest`/`Accept: application/json`, redirects for plain form posts). Text limit 2,000 chars; up to 5 files × 10 MB (`.jpg`, `.jpeg`, `.png`, `.webp`, `.pdf`), extension + size + magic-byte validation, stored outside `wwwroot` via `IProtectedEvidenceStorage`.
- **Polling:** `GET /Chat/Messages?conversationId=...&after=<messageObjectId>` returns JSON; `chat.js` polls every ~3 s (backoff 3 s × failures capped at 15 s), pauses when the tab is hidden, polls immediately on online/visible/manual refresh, and deduplicates rendered message IDs. This is **HTTP short polling**, not WebSocket/SignalR/SSE.
- **Downloads:** `GET /Chat/Attachment/{id}` re-checks authorization, streams the file with validated MIME type, `Content-Disposition: attachment`, and `X-Content-Type-Options: nosniff`.

## 3. Cross-Service Sequence Diagram (Analytics / Predictions)

```mermaid
sequenceDiagram
    participant Browser
    participant MVC as GlassDesk.Web (:5278/:7045)
    participant DB as MongoDB (:27017)
    participant IDS as GlassDesk.IDS (:8001)

    Browser->>MVC: GET /Analytics/Index or /Predictions/Index (Cookie Auth)
    MVC->>DB: Query active queue & reference data as needed
    MVC->>IDS: GET /api/v1/analytics/report or POST /api/v1/predictions/* (X-Ids-Api-Key)
    alt IDS healthy & authorized
        IDS-->>MVC: 200 JSON (X-Content-Type-Options: nosniff, Cache-Control: no-store)
        MVC-->>Browser: Render Razor View + local Chart.js
    else IDS offline / 401 / 503 / timeout
        IDS--xMVC: error or connection refused
        MVC-->>Browser: Graceful degraded/offline message (no crash)
    end
```

## 4. Authentication, Timeouts & Resilience
- **C# → Python (`IdsAnalyticsClient.cs`, `IdsPredictionClient.cs`):** typed `HttpClient`s (`AddHttpClient`), `X-Ids-Api-Key`, `Accept: application/json`; fail closed if `BaseUrl`/`ApiKey` are blank. Both handle `401`, `429`, `503`, `400`/`422`, `HttpRequestException`, and timeouts as returned failure results.
  - `IdsPredictionClient` enforces `TimeoutSeconds` (default 15, clamped 1–300) with a linked `CancellationTokenSource` for send + body read, and catches malformed JSON (`JsonException`).
  - `IdsAnalyticsClient` currently relies on the default `HttpClient` timeout (100 s) plus caller cancellation; the configured `TimeoutSeconds` is **not** applied in that client. It catches `TaskCanceledException` as timeout and `HttpRequestException` as a network error.
  - No automatic retry, circuit breaker, or cache is implemented for IDS calls.
- **IDS service (`app/core/security.py`):** protected endpoints require `X-Ids-Api-Key`; unconfigured `IDS_API_KEY` → `503`; missing/duplicate/blank/invalid header → `401`; constant-time SHA-256 digest compare (`hmac.compare_digest`). Health endpoints (`/api/v1/health`, `/health`, `/`) are public and never expose secrets. Middleware adds `X-Content-Type-Options: nosniff` to all responses and `Cache-Control: no-store` to `/api/` paths.
- **Python → C# (`InternalAnalyticsController.cs`, `extractor_client.py`):** `GET /api/internal/v1/analytics-extract` is `[AllowAnonymous]` at the MVC layer but enforces a custom `X-Ids-Service-Key` header: `503` if server key unconfigured; `401` for missing/duplicate/blank/invalid key; constant-time SHA-256 compare; **10 failed auth attempts per IP in 5 minutes → `429` with `Retry-After: 300`**; `400` for invalid pagination; success returns anonymized JSON with `nosniff`. `ExtractorClient` uses `httpx.Client` with `CSHARP_REQUEST_TIMEOUT_SECONDS` default 30 s, `CSHARP_VERIFY_SSL=true`, and Pydantic schema validation; supports keyset pagination (`extract_page`, `extract_full_snapshot`, `extract_incremental`) with duplicate/cursor-loop/max-page guards that raise rather than return partial data. It is fail-closed if URL/key are missing and maps `401/429/503/400/timeout/network/schema` to typed exceptions.
- **Offline LAN Support:** Chart.js (`wwwroot/lib/chartjs/chart.umd.min.js`), Bootstrap, jQuery, validation libraries, and custom CSS/JS are bundled locally; Razor views contain no external CDN URLs. Protected evidence is outside `wwwroot`; only authorized controller actions serve it.

## 5. Academic Scope Boundaries (Not Implemented)
- Custom raw socket programming, WebSocket/SignalR/SSE chat push, CORS policy, reverse proxy/forwarded-header configuration, load balancers, message queues, or Packet Tracer simulations are **not** part of the codebase and should not be claimed in the viva.
- Browser sessions use cookie auth; service calls use static shared API keys (supplied via User Secrets/environment variables, never printed in documentation). Loopback service traffic is unencrypted by default except the HTTPS extraction callback.
