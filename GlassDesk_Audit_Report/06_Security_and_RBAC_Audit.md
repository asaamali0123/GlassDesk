# 06 — Security and RBAC Audit

## 1. Authentication & Session Security
- **Cookie Authentication:** `GlassDesk.SessionAuth` with PBKDF2 password hashing (`PasswordService.cs`).
- **Role-Based Access Control:** `[Authorize(Roles = "...")]` enforced on all protected MVC controllers (`CitizenController`, `VerificationController`, `DepartmentController`, `SupervisorController`, `AdminController`, `AnalyticsController`, `PredictionsController`, `ReportsController`, `EvidenceController`, `NotificationsController`).
- **Department Isolation:** `DepartmentOfficer` endpoints read `DepartmentId` from authenticated `ClaimsPrincipal`, rejecting cross-department requests with `403 Forbid`.
- **CSRF Protection:** `[ValidateAntiForgeryToken]` on state-changing POST actions.

## 2. Data Privacy & Evidence Protection
- **Evidence Storage:** Stored outside `wwwroot` via `LocalProtectedEvidenceStorage.cs`; MongoDB stores metadata only. Magic-byte + extension + size (`10 MB` max, `5` files/request, `20` active/complaint) validated server-side.
- **Internal Notes Isolation:** `ComplaintAction.InternalNotes` is never rendered on citizen-facing views or public lookup DTOs.
- **IDS API Security:**
  - C# → Python: `X-Ids-Api-Key` (fail-closed `503` if unconfigured, `401` on mismatch).
  - Python → C#: `X-Ids-Service-Key` on `/api/internal/v1/analytics-extract` with constant-time comparison and strict PII/Title exclusion.
- **Synthetic Data Guard:** Only `Administrator` can toggle `dataset=synthetic`; `DepartmentOfficer` and `Supervisor` are locked to `real`.

## 3. Security Findings Summary
| Finding | Severity | Status | Evidence |
|---|---|---|---|
| Python MongoDB isolation | Info | **PASS** | Zero MongoDB drivers/credentials in `GlassDesk.IDS/`. |
| API key fail-closed behavior | Info | **PASS** | Verified in `IdsPredictionClient.cs` & `test_api_auth_and_schemas.py`. |
| Last-active-admin protection | Info | **PASS** | Enforced in `AdminStaffService.cs` & `AdminController.cs`. |
| Evidence outside `wwwroot` | Info | **PASS** | `LocalProtectedEvidenceStorage.cs` + `EvidenceController.cs`. |
