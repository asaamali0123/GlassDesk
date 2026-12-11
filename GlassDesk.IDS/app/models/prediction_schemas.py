from __future__ import annotations

from datetime import datetime, timezone
from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator

from app.models.schemas import (
    PROHIBITED_FEATURE_SUBSTRINGS,
    ModelDatasetProvenance,
    PredictionRiskTier,
)


class BasePredictionModel(BaseModel):
    model_config = ConfigDict(
        populate_by_name=True,
        extra="forbid",
    )


# ---------------------------------------------------------
# 1. Demand Forecasting Schemas
# ---------------------------------------------------------


class DemandPredictionRequest(BasePredictionModel):
    dataset: ModelDatasetProvenance = ModelDatasetProvenance.SYNTHETIC
    horizon_days: int = Field(default=30, ge=1, le=90)
    department_id: str | None = None
    category_id: str | None = None

class DailyDemandPoint(BaseModel):
    model_config = ConfigDict(populate_by_name=True)

    date_utc: str
    predicted_complaint_count: float = Field(ge=0.0)
    baseline_complaint_count: float = Field(ge=0.0)
    confidence_interval_p10: float | None = Field(default=None, ge=0.0)
    confidence_interval_p90: float | None = Field(default=None, ge=0.0)
    uncertainty_available: bool = True


class HistoricalDemandPoint(BaseModel):
    model_config = ConfigDict(populate_by_name=True)

    date_utc: str
    actual_complaint_count: float = Field(ge=0.0)


class DemandPredictionResponse(BasePredictionModel):
    is_advisory: bool = True
    provenance: ModelDatasetProvenance
    model_name: str
    model_version: str
    dataset_version: str
    generated_at_utc: datetime = Field(
        default_factory=lambda: datetime.now(timezone.utc)
    )
    horizon_days: int
    department_id: str | None = None
    category_id: str | None = None
    total_forecasted_volume: float = Field(ge=0.0)
    readiness_status: str
    evaluation_wape: float | None = None
    historical_window_days: int = 0
    historical_daily: list[HistoricalDemandPoint] = Field(default_factory=list)
    daily_forecasts: list[DailyDemandPoint] = Field(default_factory=list)
    limitations: str = (
        "Advisory count estimate. Evaluated with strictly past lag features."
    )


# ---------------------------------------------------------
# 2. Delay-Risk Classification Schemas
# ---------------------------------------------------------


PROHIBITED_DELAY_INPUT_KEYS: frozenset[str] = frozenset(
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
        "title",
        "description",
        "internal_notes",
        "citizen_id",
        "citizen_name",
        "citizen_email",
    }
)


class ComplaintInferenceFeatures(BasePredictionModel):
    assigned_department_id: str
    category_id: str
    approximate_area: str
    official_priority: int = Field(default=2, ge=1, le=4)
    citizen_urgency: int = Field(default=2, ge=1, le=3)
    transfer_count: int = Field(default=0, ge=0)
    citizen_evidence_count: int = Field(default=0, ge=0)
    created_at_utc: datetime
    assigned_at_utc: datetime | None = None
    acknowledged_at_utc: datetime | None = None
    ack_deadline_utc: datetime | None = None
    resolution_sla_deadline_utc: datetime | None = None
    initial_ack_delay_hours: float | None = Field(default=None, ge=0.0)
    prediction_time_utc: datetime | None = None

    @field_validator("*", mode="before")
    @classmethod
    def check_prohibited_keys(cls, value: Any, info: Any) -> Any:
        field_name = info.field_name
        if field_name in PROHIBITED_DELAY_INPUT_KEYS:
            raise ValueError(
                f"Leakage/Privacy violation: '{field_name}' is not permitted for delay-risk inference."
            )
        return value


class DelayRiskPredictionRequest(BasePredictionModel):
    dataset: ModelDatasetProvenance = ModelDatasetProvenance.SYNTHETIC
    complaint_features: ComplaintInferenceFeatures


class DelayRiskPredictionResponse(BasePredictionModel):
    is_advisory: bool = True
    provenance: ModelDatasetProvenance
    model_name: str
    model_version: str
    dataset_version: str
    generated_at_utc: datetime = Field(
        default_factory=lambda: datetime.now(timezone.utc)
    )
    breach_probability: float = Field(ge=0.0, le=1.0)
    risk_tier: PredictionRiskTier
    display_badge: str
    baseline_risk_probability: float = Field(ge=0.0, le=1.0)
    contributing_factors: list[str] = Field(default_factory=list)
    readiness_status: str
    evaluation_pr_auc: float | None = None
    threshold_policy: str = "Low (<35%), Medium (35% to <70%), High (>=70%)"
    limitations: str = (
        "Probability that this complaint will exceed its Resolution SLA deadline. "
        "Advisory only; does not alter official workflow or priority."
    )


# ---------------------------------------------------------
# 3. Department Performance Forecasting Schemas
# ---------------------------------------------------------


class DepartmentPerformancePredictionRequest(BasePredictionModel):
    dataset: ModelDatasetProvenance = ModelDatasetProvenance.SYNTHETIC
    department_id: str | None = None
    horizon_periods: int = Field(default=3, ge=1, le=6)


class PerformanceMetricForecast(BasePredictionModel):
    metric_key: str
    metric_label: str
    historical_last_value: float | None = None
    forecasted_value: float | None = None
    unit: str
    trend_direction: Literal["improving", "stable", "declining", "insufficient_data"]


class DepartmentPerformanceComparisonItem(BasePredictionModel):
    department_id: str
    department_name: str
    department_code: str
    total_complaints: int = 0
    resolution_rate_forecast: float | None = None
    on_time_resolution_forecast: float | None = None
    workload_management_forecast: float | None = None
    resolution_time_forecast: float | None = None


class DepartmentPerformancePredictionResponse(BasePredictionModel):
    is_advisory: bool = True
    provenance: ModelDatasetProvenance
    model_name: str
    model_version: str
    dataset_version: str
    generated_at_utc: datetime = Field(
        default_factory=lambda: datetime.now(timezone.utc)
    )
    department_id: str | None = None
    is_ml_trained: bool = False
    model_type: str = "Statistical Baseline (Holt's Exponential Smoothing / Rolling Mean)"
    readiness_status: str
    evaluation_mase: float | None = None
    metric_forecasts: list[PerformanceMetricForecast] = Field(default_factory=list)
    department_comparisons: list[DepartmentPerformanceComparisonItem] = Field(default_factory=list)
    limitations: str = (
        "Statistical baseline forecast. ML regressor is withheld because historical series "
        "has fewer than 24 monthly periods."
    )


# ---------------------------------------------------------
# 4. Hotspot Forecasting Schemas
# ---------------------------------------------------------


class HotspotPredictionRequest(BasePredictionModel):
    dataset: ModelDatasetProvenance = ModelDatasetProvenance.SYNTHETIC
    horizon_weeks: int = Field(default=4, ge=1, le=8)
    department_id: str | None = None
    category_id: str | None = None
    top_k: int = Field(default=3, ge=1, le=10)


class LocalityHotspotForecast(BasePredictionModel):
    rank: int = Field(ge=1)
    approximate_area: str
    category_id: str | None = None
    forecasted_complaint_count: float = Field(ge=0.0)
    baseline_count: float = Field(ge=0.0)
    density_tier: PredictionRiskTier
    is_suppressed: bool = False


class HotspotPredictionResponse(BasePredictionModel):
    is_advisory: bool = True
    provenance: ModelDatasetProvenance
    model_name: str
    model_version: str
    dataset_version: str
    generated_at_utc: datetime = Field(
        default_factory=lambda: datetime.now(timezone.utc)
    )
    horizon_weeks: int
    department_id: str | None = None
    category_id: str | None = None
    top_hotspots: list[LocalityHotspotForecast] = Field(default_factory=list)
    suppressed_localities_count: int = Field(ge=0)
    evaluation_top_k_precision: float | None = None
    readiness_status: str
    limitations: str = (
        "Coarse locality density forecast. Localities with fewer than 5 historical cases are suppressed. "
        "No pinpoint coordinates or private street addresses are processed or output."
    )