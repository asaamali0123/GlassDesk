# 06 — Predictive Analytics Audit

- **Root Cause Fixed (`src/GlassDesk.Web/Controllers/PredictionsController.cs`):**
  - `PredictionsController.Department` passed raw `effectiveDeptId` instead of `refData.ApiDepartmentId ?? effectiveDeptId` to `GetDemandForecastAsync` and `GetDepartmentPerformanceForecastAsync`.
- **Capabilities Verified:** Demand Forecasting (Poisson `HistGradientBoostingRegressor`), Delay/SLA Breach Risk (calibrated pre-resolution classifier, `<35% / 35-<70% / >=70%`), Department Performance (EWMA `alpha=0.35`), Hotspot Forecasting (`k >= 5` suppression).
- **Safety:** Strictly advisory; never mutates complaint priority, status, or ownership.
