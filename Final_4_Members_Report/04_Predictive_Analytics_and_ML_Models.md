# 04 — Predictive Analytics and Machine Learning Models

All predictive models live in `GlassDesk.IDS/` with trained `.joblib` artifacts in `GlassDesk.IDS/artifacts/`.

## 1. Implemented Models & Honest Evaluation

| Capability | Algorithm / Estimator | Artifact | Key Safeguards & Honest Limitations |
|---|---|---|---|
| **Demand Forecasting** | Poisson `HistGradientBoostingRegressor` with recursive lag features & P10/P90 intervals | `demand_forecast_synthetic_v1.0.0.joblib` | Trained on synthetic v2 (`5,000` rows); daily forecast sum matches 30-day total. |
| **Delay / SLA Breach Risk** | `CalibratedClassifierCV` + `FrozenEstimator` on pre-resolution features | `delay_risk_synthetic_v1.0.0.joblib` | Zero future outcome leakage; thresholds: Low `<35%`, Medium `35%–<70%`, High `>=70%`. Tuned on `feature/ids-ml-tuning` (`bada514`): PR-AUC **`0.3039`** vs `0.2132` baseline (`is_better_than_baseline = True`). |
| **Department Performance** | EWMA (`alpha = 0.35`) statistical projection | `dept_performance_synthetic_v1.0.0.joblib` | Used instead of complex ML due to limited 13-month historical observations. MASE **`0.7929`** vs `1.0` baseline (`is_better_than_baseline = True`). |
| **Hotspot Forecasting** | Locality/category Poisson forecast | `hotspot_forecast_synthetic_v1.0.0.joblib` | Privacy-enforced minimum bucket threshold `k >= 5`; small groups suppressed. Tuned on `feature/ids-ml-tuning` (`bada514`): top-3 precision **`0.2083`** (up from `0.0625`). |

## 2. Provenance, Leakage Prevention & Safety
- **Data Separation:** Every request/response carries `provenance` (`real` vs `synthetic`). Only Administrators can select `synthetic`.
- **Advisory-Only:** Predictions never mutate official priority, assignment, transfer, status, closure, or reopening.
- **Viva Honesty:** Synthetic-trained models demonstrate pipeline architecture and uncertainty intervals, not real-world municipal accuracy.
