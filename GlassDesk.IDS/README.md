# GlassDesk.IDS — Introduction to Data Science (IDS) Analytics Service

`GlassDesk.IDS` is a separate sibling Python FastAPI microservice for read-only analytics, historical ETL, synthetic data generation, and data science workloads in the **Glass Desk** project.

## Architectural Boundaries

1. **System of Record:** `src/GlassDesk.Web` (ASP.NET Core MVC / C#) owns authentication, authorization, complaint workflows, and all MongoDB reads/writes.
2. **No Direct Database Access:** `GlassDesk.IDS` has **no** MongoDB driver, connection string, or database credentials. Operational data is pulled strictly through the authenticated, anonymized C# extraction endpoint (`GET /api/internal/v1/analytics-extract` with header `X-Ids-Service-Key`).
3. **Fail-Closed Security:**
   - Inbound endpoints in `GlassDesk.IDS` require `X-Ids-Api-Key` (`HTTP 503` if `IDS_API_KEY` is unconfigured; `HTTP 401` if missing/invalid).
   - Outbound `ExtractorClient` fails closed if `CSHARP_API_BASE_URL` or `CSHARP_IDS_SERVICE_KEY` is missing.
4. **Strict Isolation:** This directory is kept outside `GlassDesk.slnx`.
5. **Zero PII & Title Shielding:** Complaint title, descriptions, internal notes, reasons, citizen PII, staff identities, evidence paths, and coordinates are strictly excluded from all extraction schemas and curated tables.

---

## Local Development & Ports

C# backend launch URLs (`src/GlassDesk.Web/Properties/launchSettings.json`):
- **HTTPS:** `https://localhost:7045`
- **HTTP:** `http://localhost:5278`

Python FastAPI service:
- **Host / Port:** `127.0.0.1:8001`
- **Health Check:** `http://127.0.0.1:8001/api/v1/health`

---

## Local Setup (PowerShell)

```powershell
cd C:\Users\Hp\Desktop\GlassDesk\GlassDesk.IDS

# 1. Virtual environment
python -m venv .venv
.\.venv\Scripts\Activate.ps1

# 2. Dependencies
pip install -r requirements.txt

# 3. Environment configuration
Copy-Item .env.example .env
# Edit .env and supply your local keys:
# IDS_API_KEY=<strong_inbound_key>
# CSHARP_IDS_SERVICE_KEY=<shared_extraction_key>

# 4. Run tests
pytest -v

# 5. Start FastAPI development server
uvicorn app.main:app --host 127.0.0.1 --port 8001 --reload
<!-- Contribution update: Mamoon IDS pipeline trace 1 -->
<!-- Contribution update: Mamoon IDS pipeline trace 2 -->
<!-- Contribution update: Mamoon IDS pipeline trace 3 -->
<!-- Contribution update: Mamoon IDS pipeline trace 4 -->
<!-- Contribution update: Mamoon IDS pipeline trace 5 -->
<!-- Contribution update: Mamoon IDS pipeline trace 6 -->
<!-- Contribution update: Mamoon IDS pipeline trace 7 -->
