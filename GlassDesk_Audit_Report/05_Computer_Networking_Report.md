# 05 — Computer Networking Report

> **Comprehensive reference:** See the root [`NETWORKING_DOCUMENTATION.md`](../NETWORKING_DOCUMENTATION.md) for full protocol analysis, flows, LAN deployment, and viva preparation. This audit page summarizes the verified networking implementation.

## 1. Implemented Networking Architecture
- **Client–Server Web Tier:** Browser clients connect to `GlassDesk.Web` (ASP.NET Core Kestrel) at HTTP `:5278` / HTTPS `:7045` using cookie sessions (`GlassDesk.SessionAuth`; `HttpOnly`, `SameSite=Lax`, 8 h sliding expiration) and anti-forgery tokens on POST actions.
- **Case Chat (new):** Same-origin AJAX via `fetch`:
  - `POST /Chat/Send` — `multipart/form-data` (text + up to 5 protected evidence files, 10 MB each, validated by extension/size/magic bytes), JSON response for AJAX or PRG redirect for plain forms.
  - `GET /Chat/Messages?conversationId=&after=` — HTTP polling every ~3 s with exponential-ish backoff up to 15 s, pause on hidden tab, resume on visible/online; deduplicated message rendering via `textContent`.
  - `GET /Chat/Attachment/{id}` — authorized download from protected storage outside `wwwroot`, `X-Content-Type-Options: nosniff`, `Content-Disposition: attachment`.
  - Access enforced by `ChatAccessPolicy`: Citizen (own complaint), Verification Officer (Submitted/UnderVerification/AwaitingCitizenInformation), Department Officer (assigned to their department). Officer credential search (email, name, public reference ID, citizen ID) is scoped by the same filter.
- **Service-to-Service REST APIs:**
  - `GlassDesk.Web` → `GlassDesk.IDS` (`http://127.0.0.1:8001`) via typed `HttpClient`s (`IdsAnalyticsClient`, `IdsPredictionClient`) with `X-Ids-Api-Key` header. `IdsPredictionClient` enforces configurable `TimeoutSeconds` (default `15s`, clamped 1–300 s) via a linked CTS; `IdsAnalyticsClient` currently relies on the default `HttpClient` timeout (100 s) and caller cancellation — the configured `TimeoutSeconds` is not wired into that client.
  - `GlassDesk.IDS` → `GlassDesk.Web` (`GET https://localhost:7045/api/internal/v1/analytics-extract` by default) via `httpx` with `X-Ids-Service-Key` header, 30 s default timeout, SSL verification enabled, and Pydantic schema validation/keyset pagination.
- **Database Protocol:** `GlassDesk.Web` → MongoDB Community (`localhost:27017`, `glassdeskdb`) over MongoDB Wire Protocol (TCP); no direct MongoDB access from Python/browser.

## 2. Resilience, Status Codes & Security Headers
- **Fail-Closed Auth:** Missing/invalid `X-Ids-Api-Key` returns `401 Unauthorized`; unconfigured server key returns `503 Service Unavailable`; duplicate/blank headers also rejected. C# extraction API rejects missing/duplicate/blank/invalid `X-Ids-Service-Key` with `401`, returns `503` if unconfigured, and rate-limits repeated failed auth per IP (`10` failures / `5` minutes → `429` with `Retry-After: 300`). Both sides use constant-time SHA-256 comparison.
- **Rate Limiting & Offline Handling:** C# clients handle `429`, `503`, `401`, `400`/`422`, `HttpRequestException`, and timeout/cancellation gracefully as degraded UI states (no unattended crash); no automatic retry or circuit breaker is implemented. Public complaint lookup is limited to 30 requests/minute per IP; login lockout is 5 failures per IP+email → 15-minute lockout (both in `IMemoryCache`).
- **Headers:** IDS adds `X-Content-Type-Options: nosniff` to all responses and `Cache-Control: no-store` on `/api/` paths. Chat controller disables response caching, attachment downloads add `nosniff` + attachment disposition, and extraction success adds `nosniff`. HSTS is enabled outside Development. No CSP/X-Frame-Options/reverse-proxy forwarded headers are configured.
- **Offline LAN Readiness:** Chart.js (`chart.umd.min.js`), Bootstrap, jQuery/validation, and custom CSS/JS are bundled locally under `wwwroot/lib` / `wwwroot/css` / `wwwroot/js`; no external CDN links exist in Razor views.

## 3. Academic Scope Boundaries (Not Implemented)
- Custom raw socket programming, WebSocket/SignalR/SSE (chat uses HTTP polling), CORS policies, custom load balancers, reverse proxies, message queues, or Packet Tracer simulations are **not** part of the codebase and should not be claimed in the viva.
- Default local deployment is loopback-only; LAN exposure requires explicit URL binding (`--urls`) and Windows Firewall rules, documented in `NETWORKING_DOCUMENTATION.md` Section 10.
