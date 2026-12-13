# 06 — Networking and API Communication

## 1. Network Topology & Ports
- **ASP.NET Core MVC (`GlassDesk.Web`):** Kestrel HTTP `:5278` / HTTPS `:7045` (`launchSettings.json`).
- **Python FastAPI (`GlassDesk.IDS`):** Uvicorn HTTP `127.0.0.1:8001`.
- **MongoDB Community Server:** TCP `localhost:27017` (`glassdeskdb`).

## 2. Cross-Service Sequence Diagram

```mermaid
sequenceDiagram
    participant Browser
    participant MVC as GlassDesk.Web (:5278)
    participant DB as MongoDB (:27017)
    participant IDS as GlassDesk.IDS (:8001)

    Browser->>MVC: GET /Predictions/Index (Cookie Auth)
    MVC->>DB: Query active queue & reference data
    MVC->>IDS: POST /api/v1/predictions/demand (X-Ids-Api-Key)
    IDS-->>MVC: 200 OK JSON (Forecast + Provenance)
    MVC-->>Browser: Render Razor View + Local Chart.js
```

## 3. Authentication, Timeouts & Resilience
- **C# → Python (`IdsAnalyticsClient.cs`, `IdsPredictionClient.cs`):** Typed `HttpClient` with `X-Ids-Api-Key`, `TimeoutSeconds` (`15s` default), and graceful handling of `401`, `429`, `503`, and `HttpRequestException` / `OperationCanceledException`.
- **Python → C# (`InternalAnalyticsController.cs`):** `GET /api/internal/v1/analytics-extract` authenticated via `X-Ids-Service-Key` with constant-time comparison and `X-Content-Type-Options: nosniff`.
- **Offline LAN Support:** Chart.js (`chart.umd.min.js`) is bundled locally under `wwwroot/lib/chartjs/`, requiring zero external internet/CDN access.
