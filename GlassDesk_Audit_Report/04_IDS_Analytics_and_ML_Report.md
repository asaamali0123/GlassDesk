# 04 — Intelligent Data Systems (IDS), Analytics & ML Report

## 1. IDS Architecture & Data Isolation
- **Python Service:** `GlassDesk.IDS/` (FastAPI, Python 3.13, port `8001`).
- **MongoDB Isolation:** Verified zero MongoDB drivers or connection strings in `GlassDesk.IDS/`. All real data enters via C# `GET /api/internal/v1/analytics-extract` authenticated with `X-Ids-Service-Key`.
- **PII Shielding:** Extraction DTOs omit citizen IDs, names, emails, titles, descriptions, internal notes, feedback comments, and exact addresses.

## 2. Datasets & Provenance
- **Synthetic v1:** `1,200` generated records → `1,140` eligible curated records.
- **Synthetic v2:** `5,000` curated records (used for Module 5 predictive model training).
- **Real Curated Dataset:** `202` operational records.
- **Provenance Separation:** Every analytics and prediction payload carries `is_synthetic` / `provenance` (`real` vs `synthetic`). Only Administrators can select `synthetic` mode.

## 3. Descriptive Analytics (Module 4) — 7 Weighted Indicators
Minimum sample threshold: `5` (insufficient denominators return `N/A`, never `0`). Admin-only Composite Score requires all 7 indicators valid (no partial renormalization).

| Indicator | Weight | Unit |
|---|---:|---|
| Resolution Rate | 20% | % |
| On-Time Resolution | 25% | % |
| Resolution Time | 15% | Hours |
| Overdue Complaint % | 15% | % |
| Reopening Rate | 10% | % |
| Citizen Satisfaction | 10% | `/ 5` |
| Workload Management | 5% | % |

## 4. Predictive Analytics (Module 5) — 4 Capabilities & Honest Evaluation
Model artifacts in `GlassDesk.IDS/artifacts/`:
1. **Demand Forecasting (`demand_forecast_synthetic_v1.0.0.joblib`):** Poisson `HistGradientBoostingRegressor` with recursive lag features and P10/P90 intervals.
2. **Delay / SLA Breach Risk (`delay_risk_synthetic_v1.0.0.joblib`):** Calibrated classifier on pre-resolution features only (zero future leakage). Thresholds: Low `< 35%`, Medium `35% – < 70%`, High `>= 70%`.
3. **Department Performance (`dept_performance_synthetic_v1.0.0.joblib`):** EWMA (`alpha = 0.35`) due to limited 13-month history.
4. **Hotspot Forecasting (`hotspot_forecast_synthetic_v1.0.0.joblib`):** Locality/category Poisson forecast with privacy suppression `k >= 5`.

**Evaluation Honesty:** Synthetic-trained models are strictly **advisory** and never mutate official priority, assignment, transfer, status, closure, or reopening.
