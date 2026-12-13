# 07 — MongoDB Database and Data Management

## 1. Collections in `glassdeskdb` (`GlassDeskDbContext.cs`)
1. `users` — Staff & Citizen accounts (PBKDF2 password hashes, `DepartmentId` claim source).
2. `departments` — 5 municipal departments (`MS`, `WS`, `PH`, `PE`, `TR`).
3. `categories` — 14 civic categories mapped to default departments.
4. `complaints` — Core complaint documents (`PublicComplaintId`, `Status`, `OfficialPriority`, SLA timestamps).
5. `complaintActions` — Immutable audit timeline (`ActorId`, `ActorRole`, `FromStatus`, `ToStatus`, `PublicSummary`, `InternalNotes`).
6. `notifications` — In-app alerts with unique `ux_notifications_event_key`.
7. `evidenceAttachments` — File metadata only (physical files stored outside `wwwroot`).
8. `complaintFeedback` — Citizen 1–5★ rating + private comment (`ux_feedback_complaint_id`).
9. `slaSettings` — Configurable SLA hours (`PolicyKey = "default"`).
10. `systemAuditLogs` — Administrative and security audit trail.

## 2. Indexes, Concurrency & Pagination
- **Indexes (`EnsureIndexesAsync`):** Unique `ux_complaints_public_id`, compound indexes on `CitizenId + CreatedAtUtc`, `Status + AssignedDepartmentId`, `ReviewDeadlineUtc`, `AckDeadlineUtc`, `ResolutionSlaDeadlineUtc`, and extraction watermarks (`CreatedAtUtc + PublicComplaintId`, `UpdatedAtUtc + PublicComplaintId`).
- **Concurrency:** Atomic compare-and-swap (`FindOneAndUpdateAsync` / `UpdateOneAsync` filtering by `Id` + expected `Status`) prevents race conditions on acknowledgment, transfer, and auto-closure.
- **Seeding (`DatabaseSeeder.cs`):** Core catalog (5 departments, 14 categories, default SLA) seeds in all environments; demo accounts and 500 demo complaints are guarded by `if (_environment.IsDevelopment())`.
