# GlassDesk.IDS — Introduction to Data Science (IDS) Analytics Service

`GlassDesk.IDS` is a separate sibling Python FastAPI service for read-only analytics, ETL, synthetic data generation, and data science workloads in the **Glass Desk** project.

## Architectural Boundaries

1. **System of Record:** `src/GlassDesk.Web` (ASP.NET Core MVC / C#) owns authentication, authorization, complaint workflows, and all MongoDB reads/writes.
2. **No Direct Database Access:** `GlassDesk.IDS` has **no** MongoDB driver, connection string, or database credentials. Operational data is pulled strictly through the authenticated, anonymized C# extraction endpoint (`GET /api/internal/v1/analytics-extract` with `X-Ids-Service-Key`).
3. **Fail-Closed Security:** Protected endpoints in `GlassDesk.IDS` require `X-Ids-Api-Key` (`HTTP 503` if `IDS_API_KEY` is not configured on the server; `HTTP 401` if missing or invalid).
4. **Solution Isolation:** This directory is intentionally kept outside `GlassDesk.slnx`.

## Local Setup (Windows PowerShell)

```powershell
cd C:\Users\Hp\Desktop\GlassDesk\GlassDesk.IDS

# 1. Create and activate virtual environment
python -m venv .venv
.\.venv\Scripts\Activate.ps1

# 2. Install dependencies
pip install -r requirements.txt

# 3. Create local .env from template and fill strong local keys
Copy-Item .env.example .env

# 4. Run tests
pytest

# 5. Start FastAPI server (development)
uvicorn app.main:app --host 127.0.0.1 --port 8001 --reload