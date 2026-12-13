# Glass Desk — Phase 3 Module 5 Completion & Demo Readiness Guide

**Branch:** `feature/phase3-module5-predictive-analytics`  
**Base Commit:** `40c0e24`  
**Status:** Module 5 Tasks 1–6 implemented and verified (Razor UI fixes, dual-process HTTP integration, full C# and Python regression suites).

---

## 1. Required Software & Prerequisites

- **.NET SDK:** `.NET 10.0` (verified `10.0.402`)
- **Database:** MongoDB Community Server (running locally on `mongodb://localhost:27017`, database `glassdeskdb`)
- **Python Runtime:** Python `3.13+` (verified `3.13.15`) with virtual environment in `GlassDesk.IDS/.venv`
- **Core Packages:**
  - C#: `MongoDB.Driver`, ASP.NET Core MVC (`GlassDesk.slnx`)
  - Python: FastAPI, Uvicorn, Pydantic v2, Pandas, NumPy, scikit-learn, joblib (`GlassDesk.IDS/requirements.txt`)

---

## 2. Database Prerequisite (MongoDB)

Ensure the Windows `MongoDB` service is running before starting `GlassDesk.Web`:

```powershell
Get-Service -Name MongoDB
# If stopped:
Start-Service -Name MongoDB
```

`GlassDesk.Web` remains the sole system of record and database authority. `GlassDesk.IDS` has zero MongoDB drivers, connection strings, or database access.

---

## 3. Environment & Secret Configuration (Placeholders Only)

Never store real API keys in tracked `appsettings.json` or `.env.example` files.

### C# (`src/GlassDesk.Web` User Secrets)
```powershell
dotnet user-secrets set "IdsExtractionSettings:ServiceApiKey" "<SHARED_CSHARP_EXTRACT_KEY>" --project src\GlassDesk.Web
dotnet user-secrets set "IdsAnalyticsClientSettings:ApiKey" "<SHARED_IDS_API_KEY>" --project src\GlassDesk.Web
```

Default base URL in `src/GlassDesk.Web/appsettings.json`:
```json
"IdsAnalyticsClientSettings": {
  "BaseUrl": "http://127.0.0.1:8001",
  "ApiKey": "",
  "TimeoutSeconds": 15
}
```

### Python (`GlassDesk.IDS/.env`)
```ini
IDS_HOST=127.0.0.1
IDS_PORT=8001
IDS_API_KEY=<SHARED_IDS_API_KEY>
CSHARP_API_BASE_URL=https://localhost:7045
CSHARP_EXTRACT_ENDPOINT=/api/internal/v1/analytics-extract
CSHARP_IDS_SERVICE_KEY=<SHARED_CSHARP_EXTRACT_KEY>
```

Both processes fail closed (`HTTP 503` / `Service Unavailable`) if required keys or URLs are omitted or whitespace-only.

---

## 4. Startup Commands & Local URLs

Start both services in separate terminals from `C:\Users\Hp\Desktop\GlassDesk`:

### Terminal 1 — Python FastAPI IDS Microservice (`127.0.0.1:8001`)
```powershell
cd C:\Users\Hp\Desktop\GlassDesk\GlassDesk.IDS
.\.venv\Scripts\python.exe -m uvicorn app.main:app --host 127.0.0.1 --port 8001
```
- Liveness check: `http://127.0.0.1:8001/health`
- Authenticated health check (`X-Ids-Api-Key`): `http://127.0.0.1:8001/api/v1/health`

### Terminal 2 — ASP.NET Core MVC Web Application
```powershell
cd C:\Users\Hp\Desktop\GlassDesk
dotnet run --project src\GlassDesk.Web --launch-profile http
# Or HTTPS profile:
dotnet run --project src\GlassDesk.Web --launch-profile https
```
- HTTP URL: `http://localhost:5278`
- HTTPS URL (`https` profile): `https://localhost:7045` (and `http://localhost:5278`)

---

## 5. Role-Based Access to Predictive Dashboards

| Role | Demo Account Email (Development Seed) | Permitted Routes & Scope | Restricted / Denied Behavior |
|---|---|---|---|
| **Administrator** | `admin@glassdesk.local` | `/Predictions` (`real` & `synthetic`), `/Predictions/Department?departmentId=...`, `/Department/Details` (read-only), `/Supervisor/Details/{id}` | None for oversight; predictions remain advisory only. |
| **Supervisor** | `supervisor@glassdesk.local` | `/Predictions` (cross-department `real` provenance only), `/Supervisor/Details/{id}` (complaint delay-risk card) | Requests with `?dataset=synthetic` are coerced server-side to `real`. |
| **Department Officer** | `dept.water@glassdesk.local`, `dept.roads@glassdesk.local` | `/Predictions/Department` (own department `DepartmentId` claim, `real` provenance only), `/Department/Details/{id}` | `/Predictions` redirects to `/Predictions/Department`; cross-department `?departmentId=...` returns HTTP 403 (`AccessDenied`); no hotspot dashboard access. |
| **Verification Officer** | `verifier@glassdesk.local` | Not authorized | `/Predictions*` denied (`AccessDenied` / HTTP 403). |
| **Citizen / Anonymous** | `citizen@glassdesk.local` / unauthenticated | Not authorized | `/Predictions*` denied (`AccessDenied` / `/Account/Login`). |

*Note: Development seed credentials are managed strictly inside `DatabaseSeeder.cs` only when `ASPNETCORE_ENVIRONMENT=Development`.*

---

## 6. Testing the Four Predictive Capabilities

1. **Future Demand Forecasting (`POST /api/v1/predictions/demand`)**
   - Rendered in `/Predictions` (Admin/Supervisor) and `/Predictions/Department` (Department Officer).
   - Displays recursive daily arrival curves, baseline moving average, and 80% uncertainty interval (`P10` / `P90`) using local offline `Chart.js` (`~/lib/chartjs/chart.umd.min.js`).
2. **Complaint SLA Delay-Risk Scoring (`POST /api/v1/predictions/delay-risk`)**
   - Rendered via `_DelayRiskAdvisoryPartial.cshtml` inside `/Department/Details/{id}` and `/Supervisor/Details/{id}` strictly for active pre-resolution statuses (`VerifiedAssigned`, `Transferred`, `InProgress`, `Reopened`).
   - Transmits non-PII pre-prediction features only (`AssignedDepartmentId`, `CategoryId`, `ApproximateArea`, priorities, transfer/evidence counts, pre-outcome timestamps). Closed/disputed/submitted complaints display an eligibility notice without calling inference.
3. **Department Performance Forecasting (`POST /api/v1/predictions/department-performance`)**
   - Rendered in `/Predictions` and `/Predictions/Department`.
   - Explicitly labeled as statistical trend baseline (`IsMlTrained = false`) with last observed vs. projected values and trend badges (`improving`, `stable`, `declining`).
4. **Locality Hotspot Forecasting (`POST /api/v1/predictions/hotspots`)**
   - Rendered on `/Predictions` (Administrator & Supervisor only).
   - Enforces approximate-area `k >= 5` privacy suppression and reports `SuppressedLocalitiesCount`.

**Governance Guarantee:** None of the prediction services or UI actions ever write to `Complaints` or modify `OfficialPriority`, `AssignedDepartmentId`, `Status`, `TransferCount`, closure, or reopening.

---

## 7. Real vs. Synthetic Provenance Distinction

- **Real Operational Baseline (`provenance=real`):** Uses `real` baseline/curated operational data. When trained ML artifacts are absent on real data or sample volume is below readiness gates, the UI explicitly renders readiness status **`Baseline Mode (Artifact Unavailable)`** rather than fabricating ML accuracy.
- **Synthetic Benchmark Mode (`provenance=synthetic`, Administrator only):** Displays a high-visibility amber banner (`SYNTHETIC BENCHMARK MODE (provenance=synthetic)`), badge styling (`synthetic`), dataset/model version tags, holdout metrics (WAPE / PR-AUC / Top-K Precision), and uncertainty notes.

---

## 8. Model Limitations, Readiness Gates & Uncertainty

- All forecasts carry **`is_advisory = true`** and explicit advisory-only warnings.
- Synthetic metrics reflect trained synthetic v2 benchmark distributions and must never be cited as empirical Lahore municipal ground truth.
- Real-data ML predictions require `DataReadinessChecker` thresholds to be met before full ML training; otherwise, deterministic heuristic/statistical baselines run automatically with readiness disclosures.
- Offline resilience: if `GlassDesk.IDS` is stopped, unreachable, or returns HTTP `401`/`422`/`429`/`500`/`503`, ASP.NET Core MVC displays a non-blocking warning card (`Python Predictive Service Offline` / `Delay-Risk Service Unavailable`) while keeping all complaint queues, workflows, and Module 4 analytics operational.

---

## 9. Verified Baseline & Known Warnings / Notes

- **C# Regression Suite (`dotnet test GlassDesk.slnx -c Release --verbosity normal`):** `151 passed, 0 failed, 0 skipped` (`0 warnings, 0 errors`), including all `20` test cases in `Phase3Module5PredictiveTests.cs` (`Debug` output copy remained locked by active dev host PID `19744` on `:7045`).
- **Python Test Suite (`pytest -v` in `GlassDesk.IDS/`):** `88 passed, 0 failed, 0 skipped`.
- **Observed Python Deprecation Warnings:** `2,679` upstream `joblib/numpy_pickle.py` `DeprecationWarning` messages occur when deserializing existing `.joblib` model pickles under NumPy `2.5+` (existing approved artifacts were intentionally preserved).
- **Check Scope:** Dual-process live HTTP integration was verified programmatically across Python `:8001` and ASP.NET Core MVC `:5278`; interactive Chrome visual verification remains recommended when Chrome DevTools is available.

<!-- Contribution update: Yahya networking trace 1 -->
<!-- Contribution update: Yahya networking trace 2 -->
<!-- Contribution update: Yahya networking trace 3 -->
<!-- Contribution update: Yahya networking trace 4 -->
