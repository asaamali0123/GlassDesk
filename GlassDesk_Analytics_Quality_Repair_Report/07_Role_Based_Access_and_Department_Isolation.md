# 07 — Role-Based Access and Department Isolation

- **Administrator:** Full real & synthetic analytics, Composite Score, all-department & department-specific predictions.
- **Supervisor:** Cross-department real-data analytics & predictive oversight; no synthetic dataset access; no Composite Score.
- **Department Officer:** Own-department real-data analytics & predictions via `DepartmentId` claim; cross-department requests return `403 Forbid`.
- **Citizen / Verification Officer:** Blocked from internal `AnalyticsController` and `PredictionsController` (`[Authorize(Roles = "Administrator,Supervisor,DepartmentOfficer")]`).
