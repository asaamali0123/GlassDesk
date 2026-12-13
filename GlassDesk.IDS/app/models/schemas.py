from __future__ import annotations
from datetime import datetime, timezone
from enum import Enum
from typing import Any
from pydantic import BaseModel, ConfigDict, Field, field_validator
PROHIBITED_FEATURE_SUBSTRINGS: tuple[str, ...] = (
    "name",
    "email",
    "phone",
    "title",
    "description",
    "internal_notes",
    "public_summary",
    "reason",
    "comment",
    "password",
    "address",
    "citizen_id",
)
class ModelDatasetProvenance(str, Enum):
    REAL = "real"
    SYNTHETIC = "synthetic"
class PredictionRiskTier(str, Enum):
    LOW = "Low"
    MEDIUM = "Medium"
    HIGH = "High"
class ModelProvenance(BaseModel):
    model_config = ConfigDict(frozen=True)
    dataset_type: ModelDatasetProvenance
    dataset_version: str = Field(..., min_length=1)
    generator_version: str | None = None
    model_name: str = Field(..., min_length=1)
    model_version: str = Field(..., min_length=1)
    feature_schema_version: str = "1.0.0"
    training_timestamp_utc: datetime = Field(
        default_factory=lambda: datetime.now(timezone.utc)
    )
    training_sample_count: int = Field(..., ge=1)
    checksum_sha256: str = Field(..., min_length=64, max_length=64)
    @field_validator("generator_version")
    @classmethod
    def validate_generator_version(cls, v: str | None, info: Any) -> str | None:
        dataset_type = info.data.get("dataset_type")
        if dataset_type == ModelDatasetProvenance.SYNTHETIC and not v:
            raise ValueError(
                "generator_version is mandatory for synthetic model provenance."
            )
        return v
class ModelEvaluationMetrics(BaseModel):
    model_config = ConfigDict(frozen=True)
    metric_name: str
    primary_metric_value: float
    baseline_metric_value: float
    is_better_than_baseline: bool
    additional_metrics: dict[str, float] = Field(default_factory=dict)
    evaluation_sample_count: int = Field(..., ge=1)
class ModelArtifactManifest(BaseModel):
    model_config = ConfigDict(frozen=True)
    provenance: ModelProvenance
    algorithm_name: str
    hyperparameters: dict[str, Any] = Field(default_factory=dict)
    feature_names: list[str] = Field(..., min_length=1)
    target_name: str
    metrics: ModelEvaluationMetrics
    is_advisory_only: bool = True
    disclaimer: str = (
        "Advisory intelligence estimate only. Never used for automated decision-making."
    )
    @field_validator("feature_names")
    @classmethod
    def validate_zero_pii_features(cls, features: list[str]) -> list[str]:
        for f in features:
            f_lower = f.lower()
            if any(p in f_lower for p in PROHIBITED_FEATURE_SUBSTRINGS):
                raise ValueError(
                    f"Privacy violation: Feature '{f}' contains prohibited PII or free-text reference."
                )
        return features
class PredictionResult(BaseModel):
    model_config = ConfigDict(frozen=True)
    prediction_id: str
    target_name: str
    predicted_value: float | int | str
    probability: float | None = None
    risk_tier: PredictionRiskTier | None = None
    confidence_interval_p10: float | None = None
    confidence_interval_p90: float | None = None
    contributing_factors: list[str] = Field(default_factory=list)
    provenance: ModelDatasetProvenance
    model_version: str
    is_advisory: bool = True
    generated_at_utc: datetime = Field(
        default_factory=lambda: datetime.now(timezone.utc)
    )
