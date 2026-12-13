from datetime import datetime, timezone
from typing import Literal

from pydantic import BaseModel, ConfigDict, Field, model_validator

from app.schemas.extraction import (
    ActiveSlaPolicyExtract,
    AnonymizedLifecycleEvent,
    AnonymizedSlaPeriod,
    CategoryExtract,
    DepartmentExtract,
)

SCENARIO_NAMES: tuple[str, ...] = (
    "baseline_resolved",
    "monsoon_surge",
    "multi_hop_transfer",
    "disputed_rework",
    "seven_day_auto_closure",
    "open_in_flight",
)

DEFAULT_SCENARIO_RATIOS: dict[str, float] = {
    "baseline_resolved": 0.47,
    "monsoon_surge": 0.18,
    "multi_hop_transfer": 0.12,
    "disputed_rework": 0.10,
    "seven_day_auto_closure": 0.08,
    "open_in_flight": 0.05,
}

DEFAULT_DEPARTMENT_WEIGHTS: dict[str, float] = {
    "WS": 0.28,
    "MS": 0.26,
    "TR": 0.22,
    "PH": 0.14,
    "PE": 0.10,
}

DEFAULT_PRIORITY_WEIGHTS: dict[int, float] = {
    1: 0.20,  # Low
    2: 0.45,  # Normal
    3: 0.25,  # High
    4: 0.10,  # Critical
}


def _ensure_utc(dt: datetime) -> datetime:
    if dt.tzinfo is None:
        return dt.replace(tzinfo=timezone.utc)
    return dt.astimezone(timezone.utc)


class SyntheticBaseModel(BaseModel):
    model_config = ConfigDict(
        populate_by_name=True,
        extra="forbid",
    )


class SyntheticGeneratorConfig(SyntheticBaseModel):
    """Validated deterministic configuration for the synthetic complaint generator."""

    record_count: int = Field(default=1200, ge=0, le=50000)
    seed: int = Field(default=20261207)
    start_utc: datetime = Field(
        default_factory=lambda: datetime(2025, 7, 1, 0, 0, 0, tzinfo=timezone.utc)
    )
    end_utc: datetime = Field(
        default_factory=lambda: datetime(2027, 1, 1, 0, 0, 0, tzinfo=timezone.utc)
    )
    as_of_utc: datetime | None = None
    dataset_version: str = Field(default="1.0.0", min_length=1)
    generator_version: str = Field(default="1.0.0", min_length=1)
    scenario_ratios: dict[str, float] = Field(
        default_factory=lambda: dict(DEFAULT_SCENARIO_RATIOS)
    )
    department_weights: dict[str, float] = Field(
        default_factory=lambda: dict(DEFAULT_DEPARTMENT_WEIGHTS)
    )
    priority_weights: dict[int, float] = Field(
        default_factory=lambda: dict(DEFAULT_PRIORITY_WEIGHTS)
    )
    missing_feedback_ratio: float = Field(default=0.45, ge=0.0, le=1.0)
    output_dir: str | None = None

    @model_validator(mode="after")
    def validate_business_rules(self) -> "SyntheticGeneratorConfig":
        self.start_utc = _ensure_utc(self.start_utc)
        self.end_utc = _ensure_utc(self.end_utc)
        if self.end_utc <= self.start_utc:
            raise ValueError("end_utc must be strictly greater than start_utc.")

        effective_as_of = self.end_utc if self.as_of_utc is None else _ensure_utc(self.as_of_utc)
        if effective_as_of < self.start_utc:
            raise ValueError("as_of_utc cannot be earlier than start_utc.")
        self.as_of_utc = effective_as_of

        # Validate scenario ratios
        expected_scenarios = set(SCENARIO_NAMES)
        if set(self.scenario_ratios.keys()) != expected_scenarios:
            raise ValueError(
                f"scenario_ratios keys must match exactly {sorted(expected_scenarios)}."
            )
        for name, ratio in self.scenario_ratios.items():
            if ratio < 0.0 or ratio > 1.0:
                raise ValueError(f"Scenario ratio for '{name}' must be between 0.0 and 1.0.")
        if abs(sum(self.scenario_ratios.values()) - 1.0) > 1e-6:
            raise ValueError("scenario_ratios must sum to 1.0.")

        # Validate department weights
        expected_depts = {"MS", "WS", "PH", "PE", "TR"}
        if set(self.department_weights.keys()) != expected_depts:
            raise ValueError(
                f"department_weights keys must match exactly {sorted(expected_depts)}."
            )
        for code, weight in self.department_weights.items():
            if weight <= 0.0 or weight > 1.0:
                raise ValueError(f"Department weight for '{code}' must be in (0.0, 1.0].")
        if abs(sum(self.department_weights.values()) - 1.0) > 1e-6:
            raise ValueError("department_weights must sum to 1.0.")

        # Validate priority weights (1=Low, 2=Normal, 3=High, 4=Critical)
        expected_priorities = {1, 2, 3, 4}
        if set(self.priority_weights.keys()) != expected_priorities:
            raise ValueError("priority_weights keys must be {1, 2, 3, 4}.")
        for level, weight in self.priority_weights.items():
            if weight < 0.0 or weight > 1.0:
                raise ValueError(f"Priority weight for level {level} must be between 0.0 and 1.0.")
        if abs(sum(self.priority_weights.values()) - 1.0) > 1e-6:
            raise ValueError("priority_weights must sum to 1.0.")

        return self


class SyntheticComplaintRecord(SyntheticBaseModel):
    """
    Synthetic complaint aligned with C# AnonymizedComplaintExtractDto plus
    explicit synthetic provenance metadata (never mixed with real records).
    """

    # Explicit synthetic labelling (Master Handover v2.0)
    is_synthetic: Literal[True] = True
    dataset_version: str
    generator_version: str
    scenario_name: str

    # Operational anonymized fields matching C# schema 1.0.0
    public_complaint_id: str
    category_id: str
    category_name: str
    assigned_department_id: str | None = None
    assigned_department_name: str | None = None
    approximate_area: str
    citizen_urgency: int = Field(ge=1, le=3)
    official_priority: int | None = Field(default=None, ge=1, le=4)
    status: int = Field(ge=1, le=15)
    transfer_count: int = Field(ge=0)
    reopen_count: int = Field(ge=0)
    has_citizen_feedback: bool
    citizen_rating: int | None = Field(default=None, ge=1, le=5)
    citizen_evidence_count: int = Field(ge=0)
    department_operational_evidence_count: int = Field(ge=0)
    resolution_evidence_count: int = Field(ge=0)
    created_at_utc: datetime
    assigned_at_utc: datetime | None = None
    acknowledged_at_utc: datetime | None = None
    resolution_submitted_at_utc: datetime | None = None
    review_deadline_utc: datetime | None = None
    closed_at_utc: datetime | None = None
    disputed_at_utc: datetime | None = None
    supervisor_decision_at_utc: datetime | None = None
    reopen_requested_at_utc: datetime | None = None
    reopened_at_utc: datetime | None = None
    updated_at_utc: datetime | None = None
    ack_sla_started_at_utc: datetime | None = None
    ack_deadline_utc: datetime | None = None
    ack_sla_met: bool | None = None
    resolution_sla_started_at_utc: datetime | None = None
    resolution_sla_deadline_utc: datetime | None = None
    resolution_sla_stopped_at_utc: datetime | None = None
    resolution_sla_met: bool | None = None
    sla_policy_version: int | None = None
    sla_periods: list[AnonymizedSlaPeriod] = Field(default_factory=list)
    events: list[AnonymizedLifecycleEvent] = Field(default_factory=list)


class SyntheticDatasetManifest(SyntheticBaseModel):
    is_synthetic: Literal[True] = True
    dataset_version: str
    generator_version: str
    schema_version: str = "1.0.0"
    seed: int
    start_utc: datetime
    end_utc: datetime
    as_of_utc: datetime
    total_complaints: int = Field(ge=0)
    scenario_counts: dict[str, int]
    department_counts: dict[str, int]
    category_counts: dict[str, int]
    status_counts: dict[str, int]
    priority_counts: dict[str, int]
    sla_summary: dict[str, int]
    feedback_summary: dict[str, int]
    output_files: list[str] = Field(default_factory=list)


class SyntheticDatasetBundle(SyntheticBaseModel):
    manifest: SyntheticDatasetManifest
    active_sla_policy: ActiveSlaPolicyExtract
    departments: list[DepartmentExtract]
    categories: list[CategoryExtract]
    complaints: list[SyntheticComplaintRecord]