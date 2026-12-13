# 05 — Descriptive Analytics and Statistical Formulas

Implemented in `GlassDesk.IDS/` and orchestrated by `AnalyticsController.cs` / `AnalyticsOrchestrationService.cs`.

## 1. Seven Approved Indicators & Weights

| Indicator | Weight | Unit | Core Rule |
|---|---:|---|---|
| **Resolution Rate** | 20% | % | Excludes `Cancelled` and `Rejected`; `ClosedNoCitizenResponse` remains in denominator. |
| **On-Time Resolution** | 25% | % | Resolved within recorded/derived SLA deadline. |
| **Resolution Time** | 15% | Hours | Resolution submission timestamp minus assignment timestamp (invalid/negative excluded). |
| **Overdue Complaint %** | 15% | % | Active complaints past ack/resolution SLA without double counting. |
| **Reopening Rate** | 10% | % | Unique reopened complaints over eligible resolved base. |
| **Citizen Satisfaction** | 10% | `/ 5` | Mean of valid `1–5` ratings; private comments never exposed. |
| **Workload Management** | 5% | % | Acknowledgment SLA compliance rate. |

## 2. Thresholds & Composite Score
- **Minimum Sample Threshold:** `5`. Denominators `< 5` return `N/A` (never fabricated as `0`).
- **Composite Score (Admin-Only):**
  $$S = \frac{\sum_{i=1}^{7} W_i \cdot P_i}{100}$$
  Requires all 7 indicators to be valid; no partial renormalization is performed.
- **Role Access:** Department Officers see own department (`real`); Supervisors see cross-department indicators (`real`); Administrators see all departments + Composite Score + `real`/`synthetic` toggle.
