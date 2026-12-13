# 01 — Complete Project Architecture

**Project:** Glass Desk — Civic Grievance & Intelligent Data System  
**Repository:** `C:\Users\Hp\Desktop\GlassDesk`  
**Branch:** `final-4-members-report` (branched from `main` at `6a2929e`)  

---

## 1. Project Objectives & Scope
Glass Desk is a civic grievance management platform designed to:
1. Provide citizens with a transparent, one-window portal to submit, track, and review municipal complaints.
2. Enforce role-based accountability across five municipal roles and five departments (`MS`, `WS`, `PH`, `PE`, `TR`).
3. Apply custom C# Data Structures & Algorithms (`CustomBinaryHeap`, `PublicComplaintDictionaryCache`, `CustomMergeSort`, `CustomBinarySearch`, `ComplaintSimilarityEngine`).
4. Separate operational OLTP writes (ASP.NET Core MVC + MongoDB) from analytical/predictive workloads (Python FastAPI `GlassDesk.IDS`).

## 2. Technology Stack (Verified)
- **Web & System of Record:** ASP.NET Core MVC, C#, .NET 10 (`GlassDesk.slnx`, `src/GlassDesk.Web/GlassDesk.Web.csproj`).
- **Database:** MongoDB Community Server (`glassdeskdb`) via `MongoDB.Driver` `3.13.0`.
- **IDS Service:** Python `3.13`, FastAPI, Pydantic, Pandas, scikit-learn, joblib (`GlassDesk.IDS/`).
- **Frontend:** Razor Views, CSS (`wwwroot/css/site.css`), Vanilla JS (`wwwroot/js/site.js`, `access.js`), local Chart.js (`wwwroot/lib/chartjs/chart.umd.min.js`).
- **Testing:** xUnit (`tests/GlassDesk.Tests/`) and pytest (`GlassDesk.IDS/tests/`).

## 3. System Architecture Diagram

```mermaid
flowchart LR
    User["User Browser (5 Roles)"] -->|HTTP/HTTPS + Cookie Auth| MVC["ASP.NET Core MVC (GlassDesk.Web)"]
    MVC -->|MongoDB.Driver 3.13.0| DB[("MongoDB: glassdeskdb\n10 Collections")]
    IDS["Python FastAPI (GlassDesk.IDS :8001)"] -->|GET /api/internal/v1/analytics-extract\nHeader: X-Ids-Service-Key| MVC
    MVC -->|POST /api/v1/predictions/* & /analytics/*\nHeader: X-Ids-Api-Key| IDS
```

## 4. Separation of Responsibilities
- **ASP.NET Core MVC (`GlassDesk.Web`):** Sole owner of authentication, RBAC, complaint lifecycle state machine, SLA deadlines, evidence storage, and MongoDB reads/writes.
- **Python FastAPI (`GlassDesk.IDS`):** Stateless analytical and ML inference service. Has **zero** MongoDB drivers or credentials; receives minimized, PII-free data exclusively via authenticated HTTP extraction.
