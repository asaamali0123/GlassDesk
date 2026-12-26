# Glass Desk

> **Every Concern. Clear Progress.**  
> *Report It. Track It. Resolve It.*

A transparent, accountable citizen complaint-management and public service verification prototype.

---

## Academic Context
- **Courses:** Software Engineering • Data Structures & Algorithms in C# • Computer Networking
- **Architecture:** ASP.NET Core MVC (C#) + MongoDB Community Server + optional Python FastAPI IDS analytics microservice
- **Deployment:** LAN-ready single-host architecture (loopback by default; bind URLs and allow firewall ports for multi-device LAN access — see networking documentation)

## Team Members & Responsibilities
- **Member 1 (Team Lead):** Requirements Traceability, Architecture Coordination, MVC Foundation & Code Review
- **Member 2:** Citizen & Public Module (Registration, Intake, Tracking, Public Lookup)
- **Member 3:** Staff Workflow (Verification, Priority Engine, Department Queues, Transfers)
- **Member 4:** MongoDB & Data Layer Coordination, Action History, Auditing, LAN Deployment

---

## Key Features
- **Citizen & Public Module:** Registration, login, complaint intake with protected evidence, complaint tracking, and public reference lookup with rate limiting.
- **Staff Workflow:** Verification queue, priority/SLA rules, department task queues, transfers, disputes/overview for supervisors, and audit/notifications.
- **Case Chat (Citizen ↔ Verification Officer ↔ Department Officer):**
  - One conversation per complaint (unique MongoDB index).
  - Role-scoped access: Citizens chat only on their own complaints; Verification Officers while a complaint is under verification triage; Department Officers only for complaints assigned to their department.
  - Officer credential search: find citizens/cases by email, full name, complaint reference ID, or citizen account ID.
  - Text messages plus protected evidence files (`.jpg`, `.jpeg`, `.png`, `.webp`, `.pdf`; up to 5 files × 10 MB per message, validated by extension, size, and magic bytes).
  - Same-origin AJAX messaging with anti-forgery tokens, short HTTP polling (`fetch`), offline/session-expiry handling, and authorized attachment downloads from storage outside `wwwroot`.
- **Analytics & Predictive IDS:** Separate Python FastAPI microservice (`GlassDesk.IDS`) with API-key protected REST endpoints, consumed by typed `HttpClient`s, plus an authenticated anonymized extraction endpoint with fail-closed key validation and failed-auth rate limiting.

---

## Local Development Setup
1. **Prerequisites:** .NET SDK (10.0+), MongoDB Community Server running on `localhost:27017`. Optional: Python 3.11+ for the IDS microservice.
2. **Database:** `glassdeskdb` (seeded on first run in Development).
3. **Start the web app:**
   ```powershell
   dotnet run --project src/GlassDesk.Web
   ```
   - HTTP profile: `http://localhost:5278` (`--launch-profile http`)
   - HTTPS profile: `https://localhost:7045` + `http://localhost:5278` (`--launch-profile https`)
4. **Optional IDS service:**
   ```powershell
   cd GlassDesk.IDS
   python -m venv .venv
   .\.venv\Scripts\Activate.ps1
   pip install -r requirements.txt
   Copy-Item .env.example .env   # then set local API keys in .env
   # Curated data for Analytics (synthetic benchmark + real) and Predictions (synthetic v2)
   python scripts/generate_synthetic_analytics.py
   python scripts/generate_synthetic_v2.py --count 5000 --seed 42 --days 365
   python scripts/sync_real_data.py   # requires GlassDesk.Web running on port 5278
   uvicorn app.main:app --host 127.0.0.1 --port 8001 --reload
   ```
   Configure matching keys for the web app via .NET User Secrets, environment variables, or the gitignored `src/GlassDesk.Web/appsettings.Development.json` (see the networking documentation). If the IDS calls back to `http://localhost:5278`, set `CSHARP_API_BASE_URL=http://localhost:5278`, `CSHARP_VERIFY_SSL=false`, and copy the web app's `IdsExtractionSettings:ServiceApiKey` into `CSHARP_IDS_SERVICE_KEY`; `IDS_API_KEY` must match `IdsAnalyticsClientSettings:ApiKey`.

### Development Demo Data
On first run in Development against an empty database, `DatabaseSeeder` creates the core catalog, 500 demo complaints, and these demo accounts:
- `citizen@glassdesk.local` — Citizen
- `verifier@glassdesk.local` — Verification Officer
- `dept.water@glassdesk.local` — Department Officer (Water and Sanitation)
- `dept.roads@glassdesk.local` — Department Officer (Transport and Road Services)
- `supervisor@glassdesk.local` — Supervisor
- `admin@glassdesk.local` — Administrator

The development password is defined in `DatabaseSeeder` (`defaultPassword`); it is never seeded in Production. Development seeding also creates two sample Case Chat threads owned by the demo citizen:
1. **Verification triage thread** — traffic-signal outage (`UnderVerification`), visible to `citizen@glassdesk.local` and `verifier@glassdesk.local`.
2. **Water department thread** — water leak flooding a street (`InProgress`, assigned to Water and Sanitation), visible to `citizen@glassdesk.local` and `dept.water@glassdesk.local`.

Chat demo seeding is skipped if any chat conversation already exists, so existing discussions are never overwritten. Restart the web app with MongoDB running if you seeded before adding chat demo records and your `chatConversations` collection is still empty.

---

## Networking
Complete documentation of every network interaction in the project — browser ↔ Kestrel HTTP/HTTPS, cookie sessions and CSRF, case-chat AJAX polling/multipart uploads/downloads, MongoDB wire protocol, C# ↔ FastAPI IDS REST, and Python ↔ C# extraction API — including diagrams, port tables, failure handling, LAN deployment steps, and viva Q&A:

- **[NETWORKING_DOCUMENTATION.md](NETWORKING_DOCUMENTATION.md)**

Additional reports:
- [Final 4-Members Report — Networking and API Communication](Final_4_Members_Report/06_Networking_and_API_Communication.md)
- [GlassDesk Audit Report — Computer Networking Report](GlassDesk_Audit_Report/05_Computer_Networking_Report.md)

---

## Project Structure (Highlights)
- `src/GlassDesk.Web/` — ASP.NET Core MVC application (controllers, Razor views, services, MongoDB data access, protected evidence storage, chat)
- `tests/GlassDesk.Tests/` — automated test suite (175 tests, including 24 case-chat tests)
- `GlassDesk.IDS/` — Python FastAPI analytics/predictions microservice and extraction client
- `evidence/` — protected evidence files (repository root, outside `wwwroot`)
- `Final_4_Members_Report/`, `GlassDesk_Audit_Report/` — academic/audit reports

<!-- Contribution update: Muawiz architectural audit trace 1 -->
<!-- Contribution update: Muawiz architectural audit trace 2 -->
<!-- Contribution update: Muawiz architectural audit trace 3 -->
<!-- Contribution update: Muawiz architectural audit trace 4 -->
<!-- Contribution update: Muawiz architectural audit trace 5 -->
<!-- Contribution update: Muawiz architectural audit trace 6 -->
