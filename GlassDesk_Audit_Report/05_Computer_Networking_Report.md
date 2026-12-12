# 05 — Computer Networking Report

## 1. Implemented Networking Architecture
- **Client-Server Model:** Browser clients connect to `GlassDesk.Web` (ASP.NET Core Kestrel, HTTP `:5278` / HTTPS `:7045`) using stateful cookie sessions (`GlassDesk.SessionAuth`).
- **Service-to-Service REST APIs:**
  - `GlassDesk.Web` → `GlassDesk.IDS` (`http://127.0.0.1:8001`) via typed `HttpClient` (`IdsAnalyticsClient`, `IdsPredictionClient`) with `X-Ids-Api-Key` header and configurable `TimeoutSeconds` (default `15s`).
  - `GlassDesk.IDS` → `GlassDesk.Web` (`/api/internal/v1/analytics-extract`) via `httpx` with `X-Ids-Service-Key` header.
- **Database Protocol:** `GlassDesk.Web` → MongoDB Community (`localhost:27017`) over MongoDB Wire Protocol (TCP).

## 2. Resilience, Status Codes & Security Headers
- **Fail-Closed Auth:** Missing/invalid `X-Ids-Api-Key` returns `401 Unauthorized` or `503 Service Unavailable`.
- **Rate Limiting & Offline Handling:** `IdsPredictionClient` and `IdsAnalyticsClient` handle `429 Too Many Requests`, `503 Service Unavailable`, `HttpRequestException`, and `OperationCanceledException` (timeout) gracefully, rendering degraded offline UI states without crashing.
- **Offline LAN Readiness:** Chart.js (`chart.umd.min.js`) is bundled locally in `wwwroot/lib/chartjs/`, avoiding external CDN dependencies on isolated LANs.

## 3. Academic Scope Boundaries (Not Implemented)
- Custom raw socket programming, custom load balancers, or Packet Tracer simulations are **not** part of the codebase and should not be claimed in viva.
