# 08 — Cybersecurity and Role-Based Access Control

## 1. Authentication & Cryptography
- **Session Auth:** Cookie authentication (`GlassDesk.SessionAuth`).
- **Password Hashing (`PasswordService.cs`):** PBKDF2 with per-user salt.
- **API Keys:** Constant-time comparison for `X-Ids-Service-Key` (C#) and SHA-256 constant-time verification for `X-Ids-Api-Key` (Python), failing closed (`503`) when unconfigured.

## 2. Role Permission Matrix (Verified from Controllers)

| Capability | Citizen | Verification Officer | Dept Officer | Supervisor | Administrator |
|---|---|---|---|---|---|
| Submit / Track Own Complaints | Yes | No | No | No | No |
| Verify & Assign Complaints | No | Yes | No | No | No |
| Acknowledge / Update / Transfer / Resolve | No | No | Own Dept Only | No | No |
| Review Disputes & Reopenings | No | No | No | Yes | No |
| Staff / SLA / Audit Logs | No | No | No | No | Yes |
| Analytics & Predictions (`real`) | No | No | Own Dept Only | Cross-Dept | Cross-Dept |
| Synthetic Dataset & Composite Score | No | No | No | No | Yes |

## 3. Privacy & Upload Protections
- **Protected Evidence:** Stored outside `wwwroot` (`LocalProtectedEvidenceStorage.cs`); validated by extension, magic bytes, `10 MB` max/file, `5` files/request, `20` active/complaint.
- **PII & Internal Notes:** `InternalNotes` and private feedback comments are never exposed to citizens or public lookup (`PublicLookupService.cs`).
- **CSRF:** `[ValidateAntiForgeryToken]` enforced on state-changing POST actions.
