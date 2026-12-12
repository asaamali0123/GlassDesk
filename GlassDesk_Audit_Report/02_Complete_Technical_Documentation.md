# 02 — Complete Technical Documentation

## 1. Technology Stack & Solution Structure
- **Solution:** `GlassDesk.slnx`
- **Web Application:** `src/GlassDesk.Web` — ASP.NET Core MVC (.NET 10), C#, `MongoDB.Driver` 3.13.0, local Chart.js (`wwwroot/lib/chartjs/chart.umd.min.js`).
- **Test Suite:** `tests/GlassDesk.Tests` — xUnit (`151` tests across 10 test files).
- **IDS Service:** `GlassDesk.IDS/` — Python 3.13, FastAPI, Pydantic, Pandas, scikit-learn, joblib, pytest (`88` tests).

## 2. System Architecture Diagram

```mermaid
flowchart LR
    Browser["User Browser (5 Roles)"] -->|HTTPS / Cookie Auth| MVC["ASP.NET Core MVC (GlassDesk.Web :5278)"]
    MVC -->|MongoDB.Driver| DB[("MongoDB: glassdeskdb (10 Collections)")]
    IDS["Python FastAPI (GlassDesk.IDS :8001)"] -->|GET /api/internal/v1/analytics-extract\nHeader: X-Ids-Service-Key| MVC
    MVC -->|POST /api/v1/predictions/* & /analytics/*\nHeader: X-Ids-Api-Key| IDS
```

## 3. Role-Based Access & Module Inventory

| Role | Primary Controllers | Core Capabilities |
|---|---|---|
| **Citizen** | `CitizenController`, `NotificationsController` | Register/Login, Submit complaint (`GD-YYYYMMDD-XXXX`), upload evidence, view timeline, confirm/dispute resolution, 1–5★ feedback, request reopening. |
| **Verification Officer** | `VerificationController` | Review `Submitted` complaints, inspect duplicate/recurring suggestions (`ComplaintSimilarityEngine`), assign department & official priority, or reject. |
| **Department Officer** | `DepartmentController`, `AnalyticsController`, `PredictionsController`, `ReportsController` | View own department queue (`DepartmentId` claim), acknowledge (`VerifiedAssigned`/`Transferred`/`Reopened` → `InProgress`), post progress updates, transfer to peer department, submit resolution + evidence, view department analytics/predictions. |
| **Supervisor** | `SupervisorController`, `AnalyticsController`, `PredictionsController`, `ReportsController` | Cross-department oversight, read-only transfer oversight, approve/reject disputes (`ResolvedSupervisorUpheld`), approve/reject reopenings, view real-data analytics & predictions. |
| **Administrator** | `AdminController`, `AnalyticsController`, `PredictionsController`, `ReportsController` | Staff CRUD + last-active-admin protection, SLA settings, system audit logs, full analytics (including Composite Score) & synthetic/real predictive dashboards. |

## 4. Database Collections (`GlassDeskDbContext`)
1. `users`
2. `departments` (5 municipal departments: MS, WS, PH, PE, TR)
3. `categories` (14 predefined civic categories)
4. `complaints` (Unique index `ux_complaints_public_id`, compound indexes on citizen, status+dept, review/ack/res SLA deadlines, extraction watermarks)
5. `complaintActions` (Immutable audit timeline)
6. `notifications` (In-app alerts)
7. `evidenceAttachments` (Metadata only; physical files stored outside `wwwroot`)
8. `complaintFeedback` (1–5★ rating + private comment)
9. `slaSettings` (Configurable acknowledgment & resolution SLA hours)
10. `systemAuditLogs` (Admin & security audit trail)
