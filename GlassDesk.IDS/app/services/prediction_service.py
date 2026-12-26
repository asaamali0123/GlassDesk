from __future__ import annotations

import logging
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd

from app.core.config import get_settings
from app.data.synthetic_catalog import (
    CATEGORIES,
    DEPARTMENTS,
    DEPT_BY_CODE,
    DEPT_BY_ID,
    LAHORE_APPROXIMATE_AREAS,
    PROHIBITED_PII_KEYS,
)
from app.models.prediction_schemas import (
    ComplaintInferenceFeatures,
    DailyDemandPoint,
    DelayRiskPredictionRequest,
    DelayRiskPredictionResponse,
    DemandPredictionRequest,
    DemandPredictionResponse,
    DepartmentPerformanceComparisonItem,
    DepartmentPerformancePredictionRequest,
    DepartmentPerformancePredictionResponse,
    HistoricalDemandPoint,
    HotspotPredictionRequest,
    HotspotPredictionResponse,
    LocalityHotspotForecast,
    PerformanceMetricForecast,
)
from app.models.schemas import ModelDatasetProvenance, PredictionRiskTier
from app.services.descriptive_analytics import DescriptiveAnalyticsService
from app.services.feature_transformer import (
    DataReadinessChecker,
    FeatureTransformer,
    validate_provenance_isolation,
)
from app.training.config import ModelArtifactManager

logger = logging.getLogger(__name__)

_LOWER_IS_BETTER_KEYS = frozenset({"resolution_time", "overdue_percentage", "reopening_rate"})

_PERF_SPEC: tuple[tuple[str, str, str], ...] = (
    ("resolution_rate", "Complaint Resolution Rate", "%"),
    ("on_time_resolution_rate", "On-Time Resolution Rate", "%"),
    ("resolution_time", "Median Resolution Time", "hours"),
    ("overdue_percentage", "Overdue Complaint Percentage", "%"),
    ("reopening_rate", "Reopening Rate", "%"),
    ("citizen_satisfaction", "Citizen Satisfaction", "rating_1_to_5"),
    ("workload_management", "Workload Management", "%"),
)


def _parse_utc(series: pd.Series) -> pd.Series:
    return pd.to_datetime(series, utc=True, format="mixed", errors="coerce")


class PredictionService:
    """
    Loads trusted models via ModelArtifactManager with SHA-256 verification and curated
    datasets (5,000-record v2 synthetic vs. real operational extract), executing advisory
    predictions for all 4 capabilities with department/category filtering, k>=5 privacy
    suppression, grain-consistent lag updates, and honest baseline fallbacks.
    """

    def __init__(
        self,
        artifacts_dir: Path | None = None,
        curated_dir: Path | None = None,
    ) -> None:
        settings = get_settings()
        self.artifacts_dir = artifacts_dir or (settings.base_dir / "artifacts")
        self.curated_dir = curated_dir or settings.curated_data_path
        self.artifact_manager = ModelArtifactManager(self.artifacts_dir)

    def _load_curated_df(self, provenance: ModelDatasetProvenance) -> pd.DataFrame:
        """Load curated v2 synthetic (5,000 rows) or curated real dataset strictly isolated."""
        is_syn = provenance == ModelDatasetProvenance.SYNTHETIC
        prefix = "curated_synthetic_v2_complaints" if is_syn else "curated_real_complaints"
        pq_path = self.curated_dir / f"{prefix}.parquet"
        csv_path = self.curated_dir / f"{prefix}.csv"

        if pq_path.exists():
            df = pd.read_parquet(pq_path)
        elif csv_path.exists():
            df = pd.read_csv(csv_path)
        else:
            return pd.DataFrame()

        if len(df) > 0:
            validate_provenance_isolation(df, expected_is_synthetic=is_syn)
        return df

    @staticmethod
    def _filter_curated_df(
        df: pd.DataFrame,
        *,
        department_id: str | None = None,
        category_id: str | None = None,
    ) -> pd.DataFrame:
        """Filter curated DataFrame by department and/or category across synthetic, code, name, and Mongo IDs."""
        if df is None or len(df) == 0:
            return pd.DataFrame() if df is None else df

        work = df
        if department_id and department_id.strip():
            dep_key = department_id.strip()
            ref_dept = (
                DEPT_BY_ID.get(dep_key)
                or DEPT_BY_CODE.get(dep_key.upper())
                or next((d for d in DEPARTMENTS if d.name.lower() == dep_key.lower()), None)
            )
            col_id = work["assigned_department_id"].fillna("").astype(str)
            mask = col_id == dep_key
            if "assigned_department_name" in work.columns:
                col_name = work["assigned_department_name"].fillna("").astype(str)
                mask = mask | (col_name.str.lower() == dep_key.lower())
                if ref_dept is not None:
                    mask = mask | (col_name == ref_dept.name) | (col_id == ref_dept.id)
            work = work.loc[mask]

        if category_id and category_id.strip() and len(work) > 0:
            cat_key = category_id.strip()
            cat_by_id = {c.id: c for c in CATEGORIES}
            cat_by_name = {c.name: c for c in CATEGORIES}
            ref_cat = cat_by_id.get(cat_key) or cat_by_name.get(cat_key)
            col_cid = work["category_id"].fillna("").astype(str)
            mask = col_cid == cat_key
            if ref_cat is not None and "category_name" in work.columns:
                mask = mask | (work["category_name"].fillna("").astype(str) == ref_cat.name)
            elif "category_name" in work.columns:
                mask = mask | (work["category_name"].fillna("").astype(str) == cat_key)
            work = work.loc[mask]

        return work

    # ---------------------------------------------------------
    # 1. Predict Demand (Mathematically Anchored Rolling Baseline & ML Recursive)
    # ---------------------------------------------------------
    def predict_demand(self, req: DemandPredictionRequest) -> DemandPredictionResponse:
        is_syn = req.dataset == ModelDatasetProvenance.SYNTHETIC
        filename = f"demand_forecast_{'synthetic' if is_syn else 'real'}_v1.0.0.joblib"

        try:
            model, manifest = self.artifact_manager.load_artifact(filename)
            readiness_status = "Trained ML Model Available"
            rmse = float(manifest.metrics.additional_metrics.get("rmse", 0.53))
        except Exception as ex:
            logger.info("Demand ML model not loaded (%s); using statistical baseline mode.", ex)
            model = None
            manifest = None
            readiness_status = (
                "Statistical Baseline Mode (Real Operational Data)"
                if not is_syn
                else "Statistical Baseline Mode (Synthetic Fallback)"
            )
            rmse = 1.0

        curated_df = self._load_curated_df(req.dataset)
        filtered_df = self._filter_curated_df(
            curated_df,
            department_id=req.department_id,
            category_id=req.category_id,
        )

        historical_daily: list[HistoricalDemandPoint] = []
        pair_buffers: list[list[float]] = []
        historical_std = 0.0
        distinct_days = 0
        global_base_mean = 0.0
        recent_7_mean = 0.0
        weekend_factor = 0.88
        weekday_factor = 1.04

        if len(filtered_df) > 0 and "created_at_utc" in filtered_df.columns:
            created_days = _parse_utc(filtered_df["created_at_utc"]).dt.floor("D").dropna()
            if len(created_days) > 0:
                max_day = created_days.max()
                min_day = created_days.min()
                distinct_days = int(created_days.nunique())

                all_idx = pd.date_range(start=min_day, end=max_day, freq="D", tz="UTC")
                all_day_counts = created_days.value_counts().reindex(all_idx, fill_value=0).astype(float)

                hist_day_counts = all_day_counts.tail(30)
                historical_daily = [
                    HistoricalDemandPoint(
                        date_utc=dt.date().isoformat(),
                        actual_complaint_count=round(float(val), 1),
                    )
                    for dt, val in hist_day_counts.items()
                ]

                trailing_28 = all_day_counts.tail(28).to_numpy()
                trailing_7 = all_day_counts.tail(7).to_numpy()
                historical_std = float(np.std(trailing_28)) if len(trailing_28) > 1 else 0.0
                global_base_mean = float(np.mean(trailing_28)) if len(trailing_28) > 0 else 0.0
                recent_7_mean = float(np.mean(trailing_7)) if len(trailing_7) > 0 else global_base_mean

                if len(all_day_counts) >= 14 and global_base_mean > 0.0:
                    is_wknd_mask = all_day_counts.index.weekday >= 5
                    wknd_vals = all_day_counts[is_wknd_mask].tail(16).to_numpy()
                    wkdy_vals = all_day_counts[~is_wknd_mask].tail(40).to_numpy()
                    wknd_mean = float(np.mean(wknd_vals)) if len(wknd_vals) > 0 else global_base_mean
                    wkdy_mean = float(np.mean(wkdy_vals)) if len(wkdy_vals) > 0 else global_base_mean
                    weekend_factor = float(np.clip(wknd_mean / global_base_mean, 0.70, 1.15))
                    weekday_factor = float(np.clip(wkdy_mean / global_base_mean, 0.85, 1.25))

                if model is not None:
                    demand_frame = FeatureTransformer.build_daily_demand_frame(
                        filtered_df, expected_is_synthetic=is_syn
                    )
                    # Align every (department, category) pair to the latest observed
                    # UTC day. Without this, a pair whose last complaint was weeks
                    # ago is treated as if that stale day were "today", inflating
                    # forecasts for sparse departments/categories.
                    global_last_day = max_day.floor("D") if hasattr(max_day, "floor") else max_day
                    window_start = global_last_day - timedelta(days=13)
                    aligned_idx = pd.date_range(
                        start=window_start, end=global_last_day, freq="D", tz="UTC"
                    )
                    for (_, _), sub in demand_frame.groupby(
                        ["assigned_department_id", "category_id"], sort=True
                    ):
                        pair_series = (
                            sub.drop_duplicates(subset=["date_utc"], keep="last")
                            .set_index("date_utc")["complaint_count"]
                            .reindex(aligned_idx, fill_value=0)
                            .astype(float)
                        )
                        pair_buffers.append(pair_series.tolist())
                else:
                    pair_buffers = [all_day_counts.tail(14).astype(float).tolist()]

        if not pair_buffers:
            if len(curated_df) > 0:
                zero_points = [
                    DailyDemandPoint(
                        date_utc=(datetime.now(timezone.utc).date() + timedelta(days=i)).isoformat(),
                        predicted_complaint_count=0.0,
                        baseline_complaint_count=0.0,
                        confidence_interval_p10=None,
                        confidence_interval_p90=None,
                        uncertainty_available=False,
                    )
                    for i in range(1, req.horizon_days + 1)
                ]
                return DemandPredictionResponse(
                    is_advisory=True,
                    provenance=req.dataset,
                    model_name=manifest.algorithm_name if manifest else "Rolling Historical Mean",
                    model_version=manifest.provenance.model_version if manifest else "1.0.0",
                    dataset_version=manifest.provenance.dataset_version if manifest else ("2.0.0" if is_syn else "1.0.0"),
                    horizon_days=req.horizon_days,
                    department_id=req.department_id,
                    category_id=req.category_id,
                    total_forecasted_volume=0.0,
                    readiness_status="Insufficient Data (0 historical records matching filter)",
                    evaluation_wape=manifest.metrics.additional_metrics.get("wape") if manifest else None,
                    historical_window_days=0,
                    historical_daily=[],
                    daily_forecasts=zero_points,
                )

            base_rate = 13.7 if is_syn else 3.5
            if req.department_id:
                base_rate *= 0.25
            if req.category_id:
                base_rate *= 0.10
            pair_buffers = [[base_rate] * 7]
            global_base_mean = base_rate
            recent_7_mean = base_rate
            distinct_days = 30

        num_pairs = len(pair_buffers)
        uncertainty_ok = (model is not None) or (distinct_days >= 14)
        daily_sigma = (
            float(np.sqrt(max(1, num_pairs)) * rmse)
            if model is not None
            else max(0.5, historical_std)
        )

        today = datetime.now(timezone.utc).date()
        anchor_date = (
            datetime.fromisoformat(historical_daily[-1].date_utc).date()
            if historical_daily
            else today
        )
        if anchor_date > today + timedelta(days=2) or anchor_date < today - timedelta(days=365):
            anchor_date = today

        daily_points: list[DailyDemandPoint] = []
        total_vol = 0.0

        for day_offset in range(1, req.horizon_days + 1):
            target_dt = anchor_date + timedelta(days=day_offset)
            dow = target_dt.weekday()
            is_weekend = dow >= 5
            dow_sin = float(np.sin(2.0 * np.pi * dow / 7.0))
            dow_cos = float(np.cos(2.0 * np.pi * dow / 7.0))
            month_sin = float(np.sin(2.0 * np.pi * (target_dt.month - 1) / 12.0))
            month_cos = float(np.cos(2.0 * np.pi * (target_dt.month - 1) / 12.0))
            seasonal_mult = weekend_factor if is_weekend else weekday_factor

            if model is not None:
                batch_rows = []
                for buf in pair_buffers:
                    lag1 = float(buf[-1])
                    lag7 = float(buf[-7] if len(buf) >= 7 else np.mean(buf))
                    roll7 = float(np.mean(buf[-7:]))
                    batch_rows.append([lag1, lag7, roll7, dow_sin, dow_cos, month_sin, month_cos])
                feat = (
                    pd.DataFrame(batch_rows, columns=list(model.feature_names_in_))
                    if hasattr(model, "feature_names_in_")
                    else np.array(batch_rows)
                )
                pair_preds = np.maximum(0.0, model.predict(feat))
                for idx, buf in enumerate(pair_buffers):
                    buf.append(float(pair_preds[idx]))
                pred_cnt = float(np.sum(pair_preds))
            else:
                decay = 0.85 ** day_offset
                damped_level = (decay * recent_7_mean) + ((1.0 - decay) * global_base_mean)
                pred_cnt = damped_level * seasonal_mult

            pred_cnt = round(max(0.0, pred_cnt), 1)
            base_cnt = round(max(0.0, global_base_mean * seasonal_mult), 1)

            if uncertainty_ok:
                margin = 1.282 * daily_sigma
                p10 = max(0.0, round(pred_cnt - margin, 1))
                p90 = round(max(pred_cnt, pred_cnt + margin), 1)
            else:
                p10 = None
                p90 = None

            daily_points.append(
                DailyDemandPoint(
                    date_utc=target_dt.isoformat(),
                    predicted_complaint_count=pred_cnt,
                    baseline_complaint_count=base_cnt,
                    confidence_interval_p10=p10,
                    confidence_interval_p90=p90,
                    uncertainty_available=uncertainty_ok,
                )
            )
            total_vol += pred_cnt

        return DemandPredictionResponse(
            is_advisory=True,
            provenance=req.dataset,
            model_name=manifest.algorithm_name if manifest else "Damped Seasonal Moving Average",
            model_version=manifest.provenance.model_version if manifest else "1.0.0",
            dataset_version=manifest.provenance.dataset_version if manifest else ("2.0.0" if is_syn else "1.0.0"),
            horizon_days=req.horizon_days,
            department_id=req.department_id,
            category_id=req.category_id,
            total_forecasted_volume=round(total_vol, 1),
            readiness_status=readiness_status,
            evaluation_wape=manifest.metrics.additional_metrics.get("wape") if manifest else None,
            historical_window_days=len(historical_daily),
            historical_daily=historical_daily,
            daily_forecasts=daily_points,
        )

    # ---------------------------------------------------------
    # 2. Predict Delay Risk
    # ---------------------------------------------------------
    def predict_delay_risk(self, req: DelayRiskPredictionRequest) -> DelayRiskPredictionResponse:
        f = req.complaint_features
        is_syn = req.dataset == ModelDatasetProvenance.SYNTHETIC
        filename = f"delay_risk_{'synthetic' if is_syn else 'real'}_v1.0.0.joblib"

        try:
            artifact, manifest = self.artifact_manager.load_artifact(filename)
            transformer: FeatureTransformer = artifact["transformer"]
            classifier = artifact["classifier"]
            priors: dict[int, float] = artifact.get("priors", {})
            default_prior: float = artifact.get("default_prior", 0.20)
            model_name = manifest.algorithm_name
            model_ver = manifest.provenance.model_version
            ds_ver = manifest.provenance.dataset_version
            readiness = "Calibrated ML Model Available"
            pr_auc = manifest.metrics.primary_metric_value
        except Exception as ex:
            logger.info("Delay-risk ML model not loaded (%s); using priority-heuristic baseline.", ex)
            artifact = None
            manifest = None
            transformer = None
            classifier = None
            priors = {4: 0.70, 3: 0.35, 2: 0.18, 1: 0.08}
            default_prior = 0.20
            model_name = "Priority-Heuristic Baseline"
            model_ver = "1.0.0"
            ds_ver = "2.0.0" if is_syn else "1.0.0"
            readiness = "Statistical Baseline Mode (Priority Heuristic)"
            pr_auc = None

        baseline_prob = float(priors.get(f.official_priority, default_prior))

        row_dict = {
            "source_dataset": "synthetic_v2" if is_syn else "glassdesk_real",
            "is_synthetic": is_syn,
            "schema_version": "2.0.0" if is_syn else "1.0.0",
            "public_complaint_id": "GD-INFERENCE-TMP",
            "category_id": f.category_id,
            "category_name": "Inference Category",
            "assigned_department_id": f.assigned_department_id,
            "assigned_department_name": "Inference Department",
            "approximate_area": f.approximate_area,
            "citizen_urgency": f.citizen_urgency,
            "official_priority": f.official_priority,
            "transfer_count": f.transfer_count,
            "citizen_evidence_count": f.citizen_evidence_count,
            "created_at_utc": f.created_at_utc.isoformat(),
            "assigned_at_utc": f.assigned_at_utc.isoformat() if f.assigned_at_utc else None,
            "acknowledged_at_utc": f.acknowledged_at_utc.isoformat() if f.acknowledged_at_utc else None,
            "ack_deadline_utc": f.ack_deadline_utc.isoformat() if f.ack_deadline_utc else None,
            "resolution_sla_deadline_utc": f.resolution_sla_deadline_utc.isoformat() if f.resolution_sla_deadline_utc else None,
            "initial_ack_delay_hours": f.initial_ack_delay_hours,
        }
        df_single = pd.DataFrame([row_dict])

        contributing: list[str] = []
        if f.official_priority in (3, 4):
            contributing.append(f"Elevated Priority (Level {f.official_priority}) with shorter resolution SLA target")
        if f.transfer_count > 0:
            contributing.append(f"Department Transfer History ({f.transfer_count} transfer hop(s))")

        pred_time = f.prediction_time_utc or datetime.now(timezone.utc)
        created_utc = f.created_at_utc if f.created_at_utc.tzinfo else f.created_at_utc.replace(tzinfo=timezone.utc)
        age_hours = (pred_time - created_utc).total_seconds() / 3600.0
        if age_hours > 24.0:
            contributing.append(f"Elapsed Age at Evaluation ({round(age_hours, 1)}h since intake)")

        if f.resolution_sla_deadline_utc:
            dl_utc = f.resolution_sla_deadline_utc if f.resolution_sla_deadline_utc.tzinfo else f.resolution_sla_deadline_utc.replace(tzinfo=timezone.utc)
            rem_hours = (dl_utc - pred_time).total_seconds() / 3600.0
            if rem_hours < 0:
                contributing.append(f"Resolution SLA Deadline already elapsed ({round(abs(rem_hours), 1)}h overdue)")
            elif rem_hours < 12.0:
                contributing.append(f"Approaching Resolution SLA Deadline ({round(rem_hours, 1)}h remaining)")

        if classifier is not None and transformer is not None:
            X, _ = transformer.transform(df_single, prediction_time_utc=pred_time)
            model_prob = float(classifier.predict_proba(X)[0, 1])
        else:
            model_prob = baseline_prob

        prob = float(np.clip(round(model_prob, 3), 0.0, 1.0))

        if prob >= 0.70:
            tier = PredictionRiskTier.HIGH
            badge = f"High Risk ({int(round(prob * 100))}%)"
        elif prob >= 0.35:
            tier = PredictionRiskTier.MEDIUM
            badge = f"Medium Risk ({int(round(prob * 100))}%)"
        else:
            tier = PredictionRiskTier.LOW
            badge = f"Low Risk ({int(round(prob * 100))}%)"

        if not contributing:
            contributing.append("Standard operational parameters within normal limits")

        return DelayRiskPredictionResponse(
            is_advisory=True,
            provenance=req.dataset,
            model_name=model_name,
            model_version=model_ver,
            dataset_version=ds_ver,
            breach_probability=prob,
            risk_tier=tier,
            display_badge=badge,
            baseline_risk_probability=round(baseline_prob, 3),
            contributing_factors=contributing,
            readiness_status=readiness,
            evaluation_pr_auc=pr_auc,
        )

    # ---------------------------------------------------------
    # 3. Predict Department Performance (Real/Synthetic Sliced EWMA)
    # ---------------------------------------------------------
    @staticmethod
    def _ewma_forecast(series: list[float], alpha: float, unit: str, horizon_periods: int) -> float:
        ewma = series[0]
        for v in series[1:]:
            ewma = alpha * v + (1.0 - alpha) * ewma
        hist_mean = float(np.mean(series))
        step = ewma
        if len(series) >= 2:
            slope = (ewma - series[-2]) * 0.25
            for h in range(1, horizon_periods + 1):
                decay = 0.6 ** h
                step = step + slope * decay
            step = 0.75 * step + 0.25 * hist_mean
        if unit == "%":
            step = float(np.clip(step, 0.0, 100.0))
        elif unit == "rating_1_to_5":
            step = float(np.clip(step, 1.0, 5.0))
        else:
            step = max(0.1, float(step))
        return round(step, 2)

    @staticmethod
    def _classify_trend(key: str, last_val: float, forecast_val: float, unit: str) -> str:
        delta = forecast_val - last_val
        eps = 0.05 if unit == "rating_1_to_5" else 0.5
        if abs(delta) <= eps:
            return "stable"
        if key in _LOWER_IS_BETTER_KEYS:
            return "improving" if delta < 0 else "declining"
        return "improving" if delta > 0 else "declining"

    def _forecast_seven_indicators_from_df(
        self,
        df: pd.DataFrame,
        *,
        is_syn: bool,
        horizon_periods: int,
        alpha: float = 0.35,
    ) -> tuple[list[PerformanceMetricForecast], int, int]:
        if df is None or len(df) == 0:
            return [
                PerformanceMetricForecast(
                    metric_key=k,
                    metric_label=lbl,
                    historical_last_value=None,
                    forecasted_value=None,
                    unit=u,
                    trend_direction="insufficient_data",
                )
                for k, lbl, u in _PERF_SPEC
            ], 0, 0

        analytics = DescriptiveAnalyticsService(min_sample_threshold=5)
        rows = analytics._normalize_dataframe(df, expected_is_synthetic=is_syn)
        if not rows:
            return [
                PerformanceMetricForecast(
                    metric_key=k,
                    metric_label=lbl,
                    historical_last_value=None,
                    forecasted_value=None,
                    unit=u,
                    trend_direction="insufficient_data",
                )
                for k, lbl, u in _PERF_SPEC
            ], 0, 0

        as_of = max(r.created_at_utc for r in rows)
        month_groups: dict[str, list] = {}
        for r in rows:
            m_key = f"{r.created_at_utc.year:04d}-{r.created_at_utc.month:02d}"
            month_groups.setdefault(m_key, []).append(r)

        sorted_months = sorted(month_groups.keys())
        per_key_series: dict[str, list[float]] = {k: [] for k, _, _ in _PERF_SPEC}

        for m_key in sorted_months:
            bundle, _ = analytics.compute_seven_indicators(month_groups[m_key], as_of_utc=as_of)
            val_map = {
                "resolution_rate": bundle.resolution_rate.value if bundle.resolution_rate.is_sufficient else None,
                "on_time_resolution_rate": bundle.on_time_resolution_rate.value if bundle.on_time_resolution_rate.is_sufficient else None,
                "resolution_time": bundle.resolution_time.value if bundle.resolution_time.is_sufficient else None,
                "overdue_percentage": bundle.overdue_percentage.value if bundle.overdue_percentage.is_sufficient else None,
                "reopening_rate": bundle.reopening_rate.value if bundle.reopening_rate.is_sufficient else None,
                "citizen_satisfaction": bundle.citizen_satisfaction.value if bundle.citizen_satisfaction.is_sufficient else None,
                "workload_management": bundle.workload_management.value if bundle.workload_management.is_sufficient else None,
            }
            for k, val in val_map.items():
                if val is not None:
                    per_key_series[k].append(float(val))

        overall_bundle, _ = analytics.compute_seven_indicators(rows, as_of_utc=as_of)
        overall_map = {
            "resolution_rate": overall_bundle.resolution_rate.value if overall_bundle.resolution_rate.is_sufficient else None,
            "on_time_resolution_rate": overall_bundle.on_time_resolution_rate.value if overall_bundle.on_time_resolution_rate.is_sufficient else None,
            "resolution_time": overall_bundle.resolution_time.value if overall_bundle.resolution_time.is_sufficient else None,
            "overdue_percentage": overall_bundle.overdue_percentage.value if overall_bundle.overdue_percentage.is_sufficient else None,
            "reopening_rate": overall_bundle.reopening_rate.value if overall_bundle.reopening_rate.is_sufficient else None,
            "citizen_satisfaction": overall_bundle.citizen_satisfaction.value if overall_bundle.citizen_satisfaction.is_sufficient else None,
            "workload_management": overall_bundle.workload_management.value if overall_bundle.workload_management.is_sufficient else None,
        }

        forecasts: list[PerformanceMetricForecast] = []
        for k, lbl, unit in _PERF_SPEC:
            series = per_key_series[k]
            if not series and overall_map[k] is not None:
                series = [float(overall_map[k])]

            if not series:
                forecasts.append(
                    PerformanceMetricForecast(
                        metric_key=k,
                        metric_label=lbl,
                        historical_last_value=None,
                        forecasted_value=None,
                        unit=unit,
                        trend_direction="insufficient_data",
                    )
                )
                continue

            last_val = round(series[-1], 2)
            fc_val = self._ewma_forecast(series, alpha=alpha, unit=unit, horizon_periods=horizon_periods)
            trend = self._classify_trend(k, last_val, fc_val, unit)
            forecasts.append(
                PerformanceMetricForecast(
                    metric_key=k,
                    metric_label=lbl,
                    historical_last_value=last_val,
                    forecasted_value=fc_val,
                    unit=unit,
                    trend_direction=trend,
                )
            )

        return forecasts, len(sorted_months), len(rows)

    def predict_department_performance(
        self, req: DepartmentPerformancePredictionRequest
    ) -> DepartmentPerformancePredictionResponse:
        is_syn = req.dataset == ModelDatasetProvenance.SYNTHETIC
        filename = f"dept_performance_{'synthetic' if is_syn else 'real'}_v1.0.0.joblib"

        alpha = 0.35
        try:
            artifact, manifest = self.artifact_manager.load_artifact(filename)
            alpha = float(artifact.get("alpha", 0.35))
            mase = float(manifest.metrics.primary_metric_value)
        except Exception:
            artifact = None
            manifest = None
            mase = None

        curated_df = self._load_curated_df(req.dataset)
        filtered_df = self._filter_curated_df(curated_df, department_id=req.department_id)

        forecasts, month_cnt, row_cnt = self._forecast_seven_indicators_from_df(
            filtered_df,
            is_syn=is_syn,
            horizon_periods=req.horizon_periods,
            alpha=alpha,
        )

        if row_cnt == 0:
            readiness = "Insufficient Data (0 historical records matching filter)"
        elif artifact is not None:
            readiness = f"Statistical Baseline Available ({month_cnt} months < 24 months gate)"
        else:
            readiness = f"Statistical Curated Baseline ({month_cnt} months < 24 months gate)"

        comparisons: list[DepartmentPerformanceComparisonItem] = []
        if not req.department_id and len(curated_df) > 0:
            for dept in DEPARTMENTS:
                d_df = self._filter_curated_df(curated_df, department_id=dept.id)
                if len(d_df) == 0:
                    continue
                d_forecasts, _, d_count = self._forecast_seven_indicators_from_df(
                    d_df,
                    is_syn=is_syn,
                    horizon_periods=req.horizon_periods,
                    alpha=alpha,
                )
                f_map = {m.metric_key: m.forecasted_value for m in d_forecasts}
                resolved_id = str(d_df["assigned_department_id"].dropna().iloc[0]) if len(d_df) > 0 else dept.id
                comparisons.append(
                    DepartmentPerformanceComparisonItem(
                        department_id=resolved_id,
                        department_name=dept.name,
                        department_code=dept.code,
                        total_complaints=d_count,
                        resolution_rate_forecast=f_map.get("resolution_rate"),
                        on_time_resolution_forecast=f_map.get("on_time_resolution_rate"),
                        workload_management_forecast=f_map.get("workload_management"),
                        resolution_time_forecast=f_map.get("resolution_time"),
                    )
                )

        return DepartmentPerformancePredictionResponse(
            is_advisory=True,
            provenance=req.dataset,
            model_name=f"Holt's Exponential Smoothing (alpha={alpha:.2f})",
            model_version="1.0.0",
            dataset_version="2.0.0" if is_syn else "1.0.0",
            department_id=req.department_id,
            is_ml_trained=False,
            model_type="Statistical Baseline (Holt-EWMA / Rolling Mean)",
            readiness_status=readiness,
            evaluation_mase=mase,
            metric_forecasts=forecasts,
            department_comparisons=comparisons,
        )

    # ---------------------------------------------------------
    # 4. Predict Hotspots (Curated + Trained Poisson Model, k>=5 guard)
    # ---------------------------------------------------------
    def predict_hotspots(self, req: HotspotPredictionRequest) -> HotspotPredictionResponse:
        is_syn = req.dataset == ModelDatasetProvenance.SYNTHETIC
        filename = f"hotspot_forecast_{'synthetic' if is_syn else 'real'}_v1.0.0.joblib"

        try:
            artifact, manifest = self.artifact_manager.load_artifact(filename)
            model = artifact["model"]
            model_areas: list[str] = artifact["areas"]
            model_cats: list[str] = artifact["cats"]
            prec = float(manifest.metrics.primary_metric_value)
            readiness = "Trained Spatial Model Available (k>=5 Guard Enforced)"
        except Exception:
            artifact = None
            manifest = None
            model = None
            model_areas = []
            model_cats = []
            prec = None
            readiness = "Statistical Curated Baseline (k>=5 Guard Enforced)"

        curated_df = self._load_curated_df(req.dataset)
        filtered_df = self._filter_curated_df(
            curated_df,
            department_id=req.department_id,
            category_id=req.category_id,
        )

        if len(filtered_df) == 0:
            return HotspotPredictionResponse(
                is_advisory=True,
                provenance=req.dataset,
                model_name=manifest.algorithm_name if manifest else "Spatial Historical Rolling Mean",
                model_version=manifest.provenance.model_version if manifest else "1.0.0",
                dataset_version=manifest.provenance.dataset_version if manifest else ("2.0.0" if is_syn else "1.0.0"),
                horizon_weeks=req.horizon_weeks,
                department_id=req.department_id,
                category_id=req.category_id,
                top_hotspots=[],
                suppressed_localities_count=0,
                evaluation_top_k_precision=prec,
                readiness_status="Insufficient Data (0 historical records matching filter)",
            )

        work = filtered_df.copy()
        work["approximate_area"] = work["approximate_area"].fillna("Unknown").astype(str)
        work["category_id"] = work["category_id"].fillna("unknown").astype(str)
        created_ts = _parse_utc(work["created_at_utc"]).dropna()
        if len(created_ts) > 1:
            span_weeks = max(1.0, (created_ts.max() - created_ts.min()).total_seconds() / (7.0 * 86400.0))
        else:
            span_weeks = 1.0

        area_totals = work.groupby("approximate_area").size().to_dict()
        cat_filtered_base_df = self._filter_curated_df(curated_df, department_id=None, category_id=req.category_id)
        all_dept_area_totals = (
            cat_filtered_base_df.assign(approximate_area=cat_filtered_base_df["approximate_area"].fillna("Unknown").astype(str))
            .groupby("approximate_area")
            .size()
            .to_dict()
            if len(cat_filtered_base_df) > 0
            else area_totals
        )
        active_cats = sorted(work["category_id"].unique().tolist())

        scored_rows: list[tuple[str, float, float]] = []
        suppressed_count = 0

        if model is not None and model_areas and model_cats:
            allowed_cats = [c for c in active_cats if c in model_cats]
            for area_name, total_cnt in area_totals.items():
                if total_cnt < 5:
                    suppressed_count += 1
                    continue

                weekly_base = round((total_cnt / span_weeks) * req.horizon_weeks, 1)
                if area_name in model_areas and allowed_cats:
                    X_rows = []
                    for cat_id in allowed_cats:
                        area_vec = [1.0 if a == area_name else 0.0 for a in model_areas]
                        cat_vec = [1.0 if c == cat_id else 0.0 for c in model_cats]
                        X_rows.append(area_vec + cat_vec)
                    weekly_pred = float(np.sum(np.maximum(0.0, model.predict(np.array(X_rows)))))
                    dept_share = (
                        min(1.0, float(total_cnt) / max(1.0, float(all_dept_area_totals.get(area_name, total_cnt))))
                        if req.department_id
                        else 1.0
                    )
                    fc_count = round(weekly_pred * req.horizon_weeks * dept_share, 1)
                else:
                    fc_count = weekly_base

                if fc_count < 5.0:
                    suppressed_count += 1
                    continue

                scored_rows.append((area_name, fc_count, weekly_base))
        else:
            for area_name, total_cnt in area_totals.items():
                if total_cnt < 5:
                    suppressed_count += 1
                    continue

                fc_count = round((total_cnt / span_weeks) * req.horizon_weeks, 1)
                if fc_count < 5.0:
                    suppressed_count += 1
                    continue

                scored_rows.append((area_name, fc_count, fc_count))

        scored_rows.sort(key=lambda r: (-r[1], -r[2], r[0]))

        results: list[LocalityHotspotForecast] = []
        for idx, (area_name, fc_count, base_count) in enumerate(scored_rows[: req.top_k], start=1):
            tier = (
                PredictionRiskTier.HIGH
                if fc_count >= 30.0
                else (PredictionRiskTier.MEDIUM if fc_count >= 15.0 else PredictionRiskTier.LOW)
            )
            results.append(
                LocalityHotspotForecast(
                    rank=idx,
                    approximate_area=area_name,
                    category_id=req.category_id,
                    forecasted_complaint_count=fc_count,
                    baseline_count=base_count,
                    density_tier=tier,
                    is_suppressed=False,
                )
            )

        if not results and suppressed_count > 0:
            readiness = f"All {suppressed_count} localities suppressed below k>=5 privacy minimum"

        return HotspotPredictionResponse(
            is_advisory=True,
            provenance=req.dataset,
            model_name=manifest.algorithm_name if manifest else "Spatial Historical Rolling Mean",
            model_version=manifest.provenance.model_version if manifest else "1.0.0",
            dataset_version=manifest.provenance.dataset_version if manifest else ("2.0.0" if is_syn else "1.0.0"),
            horizon_weeks=req.horizon_weeks,
            department_id=req.department_id,
            category_id=req.category_id,
            top_hotspots=results,
            suppressed_localities_count=suppressed_count,
            evaluation_top_k_precision=prec,
            readiness_status=readiness,
        )