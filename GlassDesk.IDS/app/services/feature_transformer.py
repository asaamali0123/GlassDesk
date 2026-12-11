from __future__ import annotations

import logging
from datetime import datetime, timezone
from typing import Literal

import numpy as np
import pandas as pd
from pydantic import BaseModel, ConfigDict, Field
from sklearn.compose import ColumnTransformer
from sklearn.impute import SimpleImputer
from sklearn.pipeline import Pipeline
from sklearn.preprocessing import OneHotEncoder, StandardScaler

from app.data.synthetic_catalog import PROHIBITED_PII_KEYS
from app.models.schemas import PROHIBITED_FEATURE_SUBSTRINGS

logger = logging.getLogger(__name__)


class FeaturePipelineError(Exception):
    """Base error for feature engineering, provenance, or leakage violations."""


class LeakageViolationError(FeaturePipelineError):
    """Raised if prohibited post-prediction outcome or PII columns appear in features."""


class ProvenanceViolationError(FeaturePipelineError):
    """Raised if real and synthetic datasets are mixed."""


# Strictly excluded post-prediction / outcome / PII columns (never permitted as model inputs)
PROHIBITED_LEAKAGE_COLUMNS: frozenset[str] = frozenset(
    {
        "status",
        "closed_at_utc",
        "resolution_submitted_at_utc",
        "resolution_sla_stopped_at_utc",
        "final_resolution_duration_hours",
        "total_lifecycle_hours",
        "has_citizen_feedback",
        "citizen_rating",
        "disputed_at_utc",
        "dispute_count",
        "supervisor_decision_at_utc",
        "review_deadline_utc",
        "reopen_count",
        "reopened_at_utc",
        "reopen_requested_at_utc",
        "resolution_sla_met",
        "resolution_sla_met_count",
        "resolution_sla_breach_count",
        "resolution_evidence_count",
        "public_complaint_id",
        "is_valid_chronology",
    }
)

CATEGORICAL_INPUT_FEATURES: tuple[str, ...] = (
    "assigned_department_id",
    "category_id",
    "approximate_area",
)

NUMERIC_INPUT_FEATURES: tuple[str, ...] = (
    "official_priority",
    "citizen_urgency",
    "transfer_count",
    "citizen_evidence_count",
    "intake_verification_delay_hours",
    "initial_ack_delay_hours",
    "age_at_prediction_hours",
    "time_remaining_to_sla_hours",
    "dow_sin",
    "dow_cos",
    "month_sin",
    "month_cos",
    "hour_sin",
    "hour_cos",
    "is_weekend",
)


class DelayGateResult(BaseModel):
    model_config = ConfigDict(frozen=True)
    is_ready: bool
    eligible_closed_count: int = Field(ge=0)
    breach_count: int = Field(ge=0)
    on_time_count: int = Field(ge=0)
    min_cases_required: int = 50
    min_per_class_required: int = 10
    reason: str


class DemandGateResult(BaseModel):
    model_config = ConfigDict(frozen=True)
    is_ready: bool
    distinct_daily_buckets: int = Field(ge=0)
    min_days_required: int = 30
    recommended_mode: Literal["ml_and_baseline", "moving_average_baseline"]
    reason: str


class PerformanceGateResult(BaseModel):
    model_config = ConfigDict(frozen=True)
    is_ready_for_ml: bool
    distinct_monthly_periods: int = Field(ge=0)
    min_months_required_for_ml: int = 24
    recommended_mode: Literal["ml_regressor", "statistical_baseline"]
    reason: str


class HotspotGateResult(BaseModel):
    model_config = ConfigDict(frozen=True)
    is_ready: bool
    total_buckets: int = Field(ge=0)
    eligible_buckets: int = Field(ge=0)
    suppressed_buckets: int = Field(ge=0)
    min_bucket_threshold: int = 5
    reason: str


class DataReadinessReport(BaseModel):
    model_config = ConfigDict(frozen=True)
    is_synthetic: bool
    dataset_version: str
    source_dataset: str
    total_rows: int = Field(ge=0)
    delay_gate: DelayGateResult
    demand_gate: DemandGateResult
    performance_gate: PerformanceGateResult
    hotspot_gate: HotspotGateResult


class FeatureMetadata(BaseModel):
    model_config = ConfigDict(frozen=True)
    is_synthetic: bool
    dataset_version: str
    source_dataset: str
    prediction_reference_rule: str
    raw_input_columns: list[str]
    encoded_feature_names: list[str]
    sample_count: int = Field(ge=0)


def _parse_utc_series(series: pd.Series) -> pd.Series:
    return pd.to_datetime(series, utc=True, format="mixed", errors="coerce")


def validate_provenance_isolation(
    df: pd.DataFrame, *, expected_is_synthetic: bool
) -> tuple[str, str]:
    """
    Strictly enforce real vs synthetic separation across the DataFrame.
    Returns (source_dataset, dataset_version).
    """
    if df is None or len(df) == 0:
        return (
            "synthetic_glassdesk" if expected_is_synthetic else "glassdesk_real",
            "1.0.0",
        )

    if "is_synthetic" in df.columns:
        flags = set(bool(v) for v in df["is_synthetic"].dropna().tolist())
        if len(flags) > 1:
            raise ProvenanceViolationError(
                "Provenance violation: DataFrame mixes real and synthetic records."
            )
        if flags and next(iter(flags)) != expected_is_synthetic:
            raise ProvenanceViolationError(
                f"Provenance mismatch: expected is_synthetic={expected_is_synthetic}, found {flags}."
            )

    source_ds = (
        str(df["source_dataset"].dropna().iloc[0])
        if "source_dataset" in df.columns and len(df["source_dataset"].dropna()) > 0
        else ("synthetic_glassdesk" if expected_is_synthetic else "glassdesk_real")
    )
    ds_ver = (
        str(df["schema_version"].dropna().iloc[0])
        if "schema_version" in df.columns and len(df["schema_version"].dropna()) > 0
        else "1.0.0"
    )
    return source_ds, ds_ver


def validate_no_leakage_or_pii(columns: list[str] | tuple[str, ...]) -> None:
    """Reject any input feature name matching prohibited PII or future-outcome leakage rules."""
    for col in columns:
        low = col.lower()
        if col in PROHIBITED_LEAKAGE_COLUMNS or col in PROHIBITED_PII_KEYS:
            raise LeakageViolationError(
                f"Leakage/Privacy violation: Column '{col}' is prohibited as a model input feature."
            )
        if any(sub in low for sub in PROHIBITED_FEATURE_SUBSTRINGS):
            raise LeakageViolationError(
                f"Privacy violation: Column '{col}' contains prohibited PII substring."
            )


def determine_delay_labels(df: pd.DataFrame) -> pd.Series:
    """
    Derive binary SLA breach label (1 = breached, 0 = on-time, NaN = indeterminable)
    strictly for closed/resolved target construction (NEVER passed as input feature).
    """
    if df is None or len(df) == 0:
        return pd.Series(dtype="float64")

    labels = pd.Series(np.nan, index=df.index, dtype="float64")
    sla_deadline = (
        _parse_utc_series(df["resolution_sla_deadline_utc"])
        if "resolution_sla_deadline_utc" in df.columns
        else pd.Series(pd.NaT, index=df.index)
    )
    stopped_at = (
        _parse_utc_series(df["resolution_sla_stopped_at_utc"])
        if "resolution_sla_stopped_at_utc" in df.columns
        else pd.Series(pd.NaT, index=df.index)
    )
    submitted_at = (
        _parse_utc_series(df["resolution_submitted_at_utc"])
        if "resolution_submitted_at_utc" in df.columns
        else pd.Series(pd.NaT, index=df.index)
    )
    effective_stop = stopped_at.fillna(submitted_at)

    for idx in df.index:
        met_val = df.at[idx, "resolution_sla_met"] if "resolution_sla_met" in df.columns else None
        if met_val is not None and not pd.isna(met_val):
            labels.at[idx] = 0.0 if bool(met_val) else 1.0
        else:
            dl = sla_deadline.at[idx]
            st = effective_stop.at[idx]
            if pd.notna(dl) and pd.notna(st):
                labels.at[idx] = 0.0 if st <= dl else 1.0

    return labels


class DataReadinessChecker:
    """
    Evaluates curated DataFrames against all four Module 5 data-readiness gates
    before allowing ML training or forecasting.
    """

    def __init__(
        self,
        *,
        min_delay_cases: int = 50,
        min_delay_per_class: int = 10,
        min_demand_days: int = 30,
        min_performance_months_ml: int = 24,
        min_hotspot_bucket_cases: int = 5,
    ) -> None:
        self.min_delay_cases = min_delay_cases
        self.min_delay_per_class = min_delay_per_class
        self.min_demand_days = min_demand_days
        self.min_performance_months_ml = min_performance_months_ml
        self.min_hotspot_bucket_cases = min_hotspot_bucket_cases

    def evaluate(
        self, df: pd.DataFrame, *, expected_is_synthetic: bool
    ) -> DataReadinessReport:
        source_ds, ds_ver = validate_provenance_isolation(
            df, expected_is_synthetic=expected_is_synthetic
        )
        total_rows = len(df) if df is not None else 0

        # 1. Delay classification gate
        labels = determine_delay_labels(df) if total_rows > 0 else pd.Series(dtype="float64")
        valid_labels = labels.dropna()
        eligible_closed = int(len(valid_labels))
        breach_cnt = int((valid_labels == 1.0).sum())
        on_time_cnt = int((valid_labels == 0.0).sum())
        delay_ready = (
            eligible_closed >= self.min_delay_cases
            and breach_cnt >= self.min_delay_per_class
            and on_time_cnt >= self.min_delay_per_class
        )
        delay_reason = (
            "Sufficient closed cases and balanced SLA classes."
            if delay_ready
            else (
                f"Insufficient delay-risk samples (eligible={eligible_closed}/{self.min_delay_cases}, "
                f"breach={breach_cnt}/{self.min_delay_per_class}, on_time={on_time_cnt}/{self.min_delay_per_class})."
            )
        )

        # 2. Demand & performance period counts (strip UTC tz before to_period)
        if total_rows > 0 and "created_at_utc" in df.columns:
            created_ts = _parse_utc_series(df["created_at_utc"]).dropna()
            distinct_days = int(created_ts.dt.floor("D").nunique())
            distinct_months = int(created_ts.dt.tz_localize(None).dt.to_period("M").nunique())
        else:
            distinct_days = 0
            distinct_months = 0

        demand_ready = distinct_days >= self.min_demand_days
        demand_gate = DemandGateResult(
            is_ready=demand_ready,
            distinct_daily_buckets=distinct_days,
            min_days_required=self.min_demand_days,
            recommended_mode="ml_and_baseline" if demand_ready else "moving_average_baseline",
            reason=(
                f"Sufficient daily history ({distinct_days} distinct days)."
                if demand_ready
                else f"Insufficient daily buckets ({distinct_days} < {self.min_demand_days}); use moving-average baseline."
            ),
        )

        perf_ml_ready = distinct_months >= self.min_performance_months_ml
        performance_gate = PerformanceGateResult(
            is_ready_for_ml=perf_ml_ready,
            distinct_monthly_periods=distinct_months,
            min_months_required_for_ml=self.min_performance_months_ml,
            recommended_mode="ml_regressor" if perf_ml_ready else "statistical_baseline",
            reason=(
                f"Sufficient monthly series ({distinct_months} months) for ML regression."
                if perf_ml_ready
                else f"Insufficient monthly coverage ({distinct_months} < {self.min_performance_months_ml}); use statistical baseline."
            ),
        )

        if total_rows > 0 and "approximate_area" in df.columns and "category_id" in df.columns:
            grouped = df.groupby(["approximate_area", "category_id"], dropna=False).size()
            total_buckets = int(len(grouped))
            eligible_buckets = int((grouped >= self.min_hotspot_bucket_cases).sum())
            suppressed_buckets = total_buckets - eligible_buckets
        else:
            total_buckets = eligible_buckets = suppressed_buckets = 0

        hotspot_ready = eligible_buckets > 0
        hotspot_gate = HotspotGateResult(
            is_ready=hotspot_ready,
            total_buckets=total_buckets,
            eligible_buckets=eligible_buckets,
            suppressed_buckets=suppressed_buckets,
            min_bucket_threshold=self.min_hotspot_bucket_cases,
            reason=(
                f"{eligible_buckets} locality/category buckets meet k>={self.min_hotspot_bucket_cases} "
                f"({suppressed_buckets} sparse buckets suppressed)."
            ),
        )

        return DataReadinessReport(
            is_synthetic=expected_is_synthetic,
            dataset_version=ds_ver,
            source_dataset=source_ds,
            total_rows=total_rows,
            delay_gate=DelayGateResult(
                is_ready=delay_ready,
                eligible_closed_count=eligible_closed,
                breach_count=breach_cnt,
                on_time_count=on_time_cnt,
                min_cases_required=self.min_delay_cases,
                min_per_class_required=self.min_delay_per_class,
                reason=delay_reason,
            ),
            demand_gate=demand_gate,
            performance_gate=performance_gate,
            hotspot_gate=hotspot_gate,
        )


class FeatureTransformer:
    """
    Leakage-safe tabular feature transformer for Glass Desk initial-cycle complaint analytics.

    Prediction Time & Feature Availability Contract:
    - During training on historical records, features are evaluated strictly at
      t_pred = acknowledged_at_utc (fallback: assigned_at_utc, fallback: created_at_utc),
      which precedes resolution submission and closure.
    - During active-complaint inference, an explicit prediction_time_utc is used.
    - Post-resolution outcomes and post-resolution rework indicators (including reopen_count,
      closed_at_utc, resolution_submitted_at_utc, status, final_resolution_duration_hours,
      citizen_rating, disputed_at_utc) are strictly blocked from initial-cycle features.
    - Reconstructed initial_ack_delay_hours is preferred and never overwritten by later
      transfer or reopening acknowledgment timestamps.
    """

    def __init__(self, *, expected_is_synthetic: bool = True) -> None:
        self.expected_is_synthetic = expected_is_synthetic
        self._is_fitted = False
        self._source_dataset = "synthetic_glassdesk" if expected_is_synthetic else "glassdesk_real"
        self._dataset_version = "1.0.0"

        self._pipeline = ColumnTransformer(
            transformers=[
                (
                    "cat",
                    Pipeline(
                        steps=[
                            ("imputer", SimpleImputer(strategy="constant", fill_value="Unknown")),
                            ("encoder", OneHotEncoder(handle_unknown="ignore", sparse_output=False)),
                        ]
                    ),
                    list(CATEGORICAL_INPUT_FEATURES),
                ),
                (
                    "num",
                    Pipeline(
                        steps=[
                            ("imputer", SimpleImputer(strategy="median")),
                            ("scaler", StandardScaler()),
                        ]
                    ),
                    list(NUMERIC_INPUT_FEATURES),
                ),
            ],
            remainder="drop",
        )

    def _build_raw_feature_frame(
        self,
        df: pd.DataFrame,
        *,
        prediction_time_utc: datetime | None = None,
    ) -> pd.DataFrame:
        validate_provenance_isolation(df, expected_is_synthetic=self.expected_is_synthetic)

        if len(df) == 0:
            cols = list(CATEGORICAL_INPUT_FEATURES) + list(NUMERIC_INPUT_FEATURES)
            return pd.DataFrame(columns=cols)

        out = pd.DataFrame(index=df.index)

        for col in CATEGORICAL_INPUT_FEATURES:
            if col in df.columns:
                out[col] = df[col].fillna("Unknown").astype(str)
            else:
                out[col] = "Unknown"

        created_ts = _parse_utc_series(df["created_at_utc"])
        assigned_ts = (
            _parse_utc_series(df["assigned_at_utc"])
            if "assigned_at_utc" in df.columns
            else pd.Series(pd.NaT, index=df.index)
        )
        acked_ts = (
            _parse_utc_series(df["acknowledged_at_utc"])
            if "acknowledged_at_utc" in df.columns
            else pd.Series(pd.NaT, index=df.index)
        )
        res_deadline_ts = (
            _parse_utc_series(df["resolution_sla_deadline_utc"])
            if "resolution_sla_deadline_utc" in df.columns
            else pd.Series(pd.NaT, index=df.index)
        )

        if prediction_time_utc is not None:
            ref_utc = (
                prediction_time_utc.replace(tzinfo=timezone.utc)
                if prediction_time_utc.tzinfo is None
                else prediction_time_utc.astimezone(timezone.utc)
            )
            t_pred = pd.Series(pd.Timestamp(ref_utc), index=df.index)
        else:
            t_pred = acked_ts.fillna(assigned_ts).fillna(created_ts)

        # Read reopen_count ONLY for H2 fallback guard; never emit reopen_count as a feature
        reopen_guard_series = (
            pd.to_numeric(df["reopen_count"], errors="coerce").fillna(0.0)
            if "reopen_count" in df.columns
            else pd.Series(0.0, index=df.index)
        )

        for col, default_val in (
            ("official_priority", np.nan),
            ("citizen_urgency", 2.0),
            ("transfer_count", 0.0),
            ("citizen_evidence_count", 0.0),
        ):
            if col in df.columns:
                out[col] = pd.to_numeric(df[col], errors="coerce")
                if not np.isnan(default_val):
                    out[col] = out[col].fillna(default_val)
            else:
                out[col] = default_val

        ver_delay = (assigned_ts - created_ts).dt.total_seconds() / 3600.0
        out["intake_verification_delay_hours"] = ver_delay.where(ver_delay >= 0, np.nan)

        # H2: Prefer reconstructed initial_ack_delay_hours; fallback ONLY when transfer_count == 0,
        # reopen_count == 0, and acknowledged_at_utc <= t_pred
        existing_ack = (
            pd.to_numeric(df["initial_ack_delay_hours"], errors="coerce")
            if "initial_ack_delay_hours" in df.columns
            else pd.Series(np.nan, index=df.index, dtype="float64")
        )
        existing_ack_valid = existing_ack.notna() & (existing_ack >= 0.0)
        if prediction_time_utc is not None:
            # Ensure reconstructed initial ack did not happen in the future relative to explicit t_pred
            est_first_ack = assigned_ts + pd.to_timedelta(existing_ack.fillna(0.0), unit="h")
            existing_ack_valid = existing_ack_valid & (assigned_ts.isna() | (est_first_ack <= t_pred))

        fallback_eligible = (
            (~existing_ack_valid)
            & (out["transfer_count"] == 0.0)
            & (reopen_guard_series == 0.0)
            & acked_ts.notna()
            & assigned_ts.notna()
            & (acked_ts <= t_pred)
        )
        fallback_delay = pd.Series(np.nan, index=df.index, dtype="float64")
        if bool(fallback_eligible.any()):
            computed_fb = (
                (acked_ts.loc[fallback_eligible] - assigned_ts.loc[fallback_eligible]).dt.total_seconds()
                / 3600.0
            )
            fallback_delay.loc[fallback_eligible] = computed_fb.where(computed_fb >= 0.0, np.nan)

        resolved_ack_delay = pd.Series(np.nan, index=df.index, dtype="float64")
        resolved_ack_delay.loc[existing_ack_valid] = existing_ack.loc[existing_ack_valid]
        resolved_ack_delay.loc[fallback_eligible] = fallback_delay.loc[fallback_eligible]
        out["initial_ack_delay_hours"] = resolved_ack_delay

        age_hours = (t_pred - created_ts).dt.total_seconds() / 3600.0
        out["age_at_prediction_hours"] = age_hours.where(age_hours >= 0, 0.0)

        rem_hours = (res_deadline_ts - t_pred).dt.total_seconds() / 3600.0
        out["time_remaining_to_sla_hours"] = rem_hours

        dow = created_ts.dt.dayofweek.fillna(0).astype(float)
        month = created_ts.dt.month.fillna(1).astype(float)
        hour = created_ts.dt.hour.fillna(0).astype(float)

        out["dow_sin"] = np.sin(2.0 * np.pi * dow / 7.0)
        out["dow_cos"] = np.cos(2.0 * np.pi * dow / 7.0)
        out["month_sin"] = np.sin(2.0 * np.pi * (month - 1.0) / 12.0)
        out["month_cos"] = np.cos(2.0 * np.pi * (month - 1.0) / 12.0)
        out["hour_sin"] = np.sin(2.0 * np.pi * hour / 24.0)
        out["hour_cos"] = np.cos(2.0 * np.pi * hour / 24.0)
        out["is_weekend"] = (dow >= 5.0).astype(float)

        validate_no_leakage_or_pii(list(out.columns))
        return out

    def fit(
        self,
        train_df: pd.DataFrame,
        *,
        prediction_time_utc: datetime | None = None,
    ) -> "FeatureTransformer":
        source_ds, ds_ver = validate_provenance_isolation(
            train_df, expected_is_synthetic=self.expected_is_synthetic
        )
        if len(train_df) == 0:
            raise FeaturePipelineError("Cannot fit FeatureTransformer on an empty training DataFrame.")

        self._source_dataset = source_ds
        self._dataset_version = ds_ver

        raw_X = self._build_raw_feature_frame(train_df, prediction_time_utc=prediction_time_utc)
        self._pipeline.fit(raw_X)
        self._is_fitted = True
        return self

    def transform(
        self,
        df: pd.DataFrame,
        *,
        prediction_time_utc: datetime | None = None,
    ) -> tuple[np.ndarray, FeatureMetadata]:
        if not self._is_fitted:
            raise FeaturePipelineError("FeatureTransformer must be fitted on training split before transform().")

        validate_provenance_isolation(df, expected_is_synthetic=self.expected_is_synthetic)
        feature_names = self.get_encoded_feature_names()

        if len(df) == 0:
            empty_arr = np.empty((0, len(feature_names)), dtype=float)
            meta = FeatureMetadata(
                is_synthetic=self.expected_is_synthetic,
                dataset_version=self._dataset_version,
                source_dataset=self._source_dataset,
                prediction_reference_rule="acknowledged_at_utc -> assigned_at_utc -> created_at_utc (or explicit cutoff)",
                raw_input_columns=list(CATEGORICAL_INPUT_FEATURES) + list(NUMERIC_INPUT_FEATURES),
                encoded_feature_names=feature_names,
                sample_count=0,
            )
            return empty_arr, meta

        raw_X = self._build_raw_feature_frame(df, prediction_time_utc=prediction_time_utc)
        transformed = np.asarray(self._pipeline.transform(raw_X), dtype=float)

        meta = FeatureMetadata(
            is_synthetic=self.expected_is_synthetic,
            dataset_version=self._dataset_version,
            source_dataset=self._source_dataset,
            prediction_reference_rule="acknowledged_at_utc -> assigned_at_utc -> created_at_utc (or explicit cutoff)",
            raw_input_columns=list(raw_X.columns),
            encoded_feature_names=feature_names,
            sample_count=len(df),
        )
        return transformed, meta

    def fit_transform(
        self,
        train_df: pd.DataFrame,
        *,
        prediction_time_utc: datetime | None = None,
    ) -> tuple[np.ndarray, FeatureMetadata]:
        self.fit(train_df, prediction_time_utc=prediction_time_utc)
        return self.transform(train_df, prediction_time_utc=prediction_time_utc)

    def get_encoded_feature_names(self) -> list[str]:
        if not self._is_fitted:
            raise FeaturePipelineError("FeatureTransformer is not fitted yet.")
        names = [str(n) for n in self._pipeline.get_feature_names_out()]
        validate_no_leakage_or_pii(names)
        return names

    @staticmethod
    def build_daily_demand_frame(
        df: pd.DataFrame, *, expected_is_synthetic: bool
    ) -> pd.DataFrame:
        """
        H1: Aggregate daily UTC complaint counts by (department, category, date_utc),
        reindex each series over its contiguous daily UTC date range with zero-fill,
        and compute strictly past-only lag_1d, lag_7d, and rolling_mean_7d.
        """
        validate_provenance_isolation(df, expected_is_synthetic=expected_is_synthetic)
        cols = [
            "date_utc",
            "assigned_department_id",
            "category_id",
            "complaint_count",
            "lag_1d",
            "lag_7d",
            "rolling_mean_7d",
            "dow_sin",
            "dow_cos",
            "month_sin",
            "month_cos",
        ]
        if df is None or len(df) == 0:
            return pd.DataFrame(columns=cols)

        work = df.copy()
        work["date_utc"] = _parse_utc_series(work["created_at_utc"]).dt.floor("D")
        work = work.loc[work["date_utc"].notna()].copy()
        if len(work) == 0:
            return pd.DataFrame(columns=cols)

        work["assigned_department_id"] = work["assigned_department_id"].fillna("Unassigned").astype(str)
        work["category_id"] = work["category_id"].fillna("unknown").astype(str)

        agg = (
            work.groupby(["assigned_department_id", "category_id", "date_utc"], as_index=False)
            .size()
            .rename(columns={"size": "complaint_count"})
            .sort_values(["assigned_department_id", "category_id", "date_utc"])
            .reset_index(drop=True)
        )

        reindexed_frames: list[pd.DataFrame] = []
        for (dept_id, cat_id), sub in agg.groupby(["assigned_department_id", "category_id"], sort=True):
            min_date = sub["date_utc"].min()
            max_date = sub["date_utc"].max()
            full_idx = pd.date_range(start=min_date, end=max_date, freq="D", tz="UTC")
            counts = (
                sub.set_index("date_utc")["complaint_count"]
                .reindex(full_idx, fill_value=0)
            )
            part = pd.DataFrame(
                {
                    "date_utc": full_idx,
                    "assigned_department_id": dept_id,
                    "category_id": cat_id,
                    "complaint_count": counts.astype(int).to_numpy(),
                }
            )
            part["lag_1d"] = part["complaint_count"].shift(1)
            part["lag_7d"] = part["complaint_count"].shift(7)
            part["rolling_mean_7d"] = part["complaint_count"].shift(1).rolling(7, min_periods=1).mean()
            reindexed_frames.append(part)

        if not reindexed_frames:
            return pd.DataFrame(columns=cols)

        result = (
            pd.concat(reindexed_frames, ignore_index=True)
            .sort_values(["assigned_department_id", "category_id", "date_utc"])
            .reset_index(drop=True)
        )

        dow = result["date_utc"].dt.dayofweek.astype(float)
        month = result["date_utc"].dt.month.astype(float)
        result["dow_sin"] = np.sin(2.0 * np.pi * dow / 7.0)
        result["dow_cos"] = np.cos(2.0 * np.pi * dow / 7.0)
        result["month_sin"] = np.sin(2.0 * np.pi * (month - 1.0) / 12.0)
        result["month_cos"] = np.cos(2.0 * np.pi * (month - 1.0) / 12.0)
        return result[cols]

    @staticmethod
    def build_hotspot_frame(
        df: pd.DataFrame,
        *,
        expected_is_synthetic: bool,
        min_bucket_cases: int = 5,
    ) -> pd.DataFrame:
        validate_provenance_isolation(df, expected_is_synthetic=expected_is_synthetic)
        cols = [
            "week_utc",
            "approximate_area",
            "category_id",
            "complaint_count",
            "pair_total_count",
            "is_suppressed",
        ]
        if df is None or len(df) == 0:
            return pd.DataFrame(columns=cols)

        work = df.copy()
        work["week_utc"] = (
            _parse_utc_series(work["created_at_utc"])
            .dt.tz_localize(None)
            .dt.to_period("W-MON")
            .dt.start_time.dt.tz_localize("UTC")
        )
        work["approximate_area"] = work["approximate_area"].fillna("Unknown").astype(str)
        work["category_id"] = work["category_id"].fillna("unknown").astype(str)

        pair_totals = (
            work.groupby(["approximate_area", "category_id"], as_index=False)
            .size()
            .rename(columns={"size": "pair_total_count"})
        )
        weekly = (
            work.groupby(["week_utc", "approximate_area", "category_id"], as_index=False)
            .size()
            .rename(columns={"size": "complaint_count"})
        )
        merged = weekly.merge(pair_totals, on=["approximate_area", "category_id"], how="left")
        merged["is_suppressed"] = merged["pair_total_count"] < min_bucket_cases
        merged.loc[merged["is_suppressed"], "complaint_count"] = 0
        return merged.sort_values(["week_utc", "approximate_area", "category_id"]).reset_index(drop=True)[cols]