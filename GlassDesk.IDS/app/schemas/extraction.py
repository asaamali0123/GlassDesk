from datetime import datetime
from typing import Literal

from pydantic import BaseModel, ConfigDict, Field
from pydantic.alias_generators import to_camel


class CamelSchemaModel(BaseModel):
    """Base Pydantic v2 model aligned with ASP.NET Core camelCase JSON contracts."""

    model_config = ConfigDict(
        alias_generator=to_camel,
        populate_by_name=True,
        extra="forbid",
    )


class AnalyticsExtractQueryParams(CamelSchemaModel):
    """Query parameters matching C# GET /api/internal/v1/analytics-extract."""

    page: int = Field(default=1, ge=1)
    page_size: int = Field(default=100, ge=1, le=500)
    updated_since_utc: datetime | None = None
    snapshot_upper_bound_utc: datetime | None = None
    after_updated_at_utc: datetime | None = None
    after_created_at_utc: datetime | None = None
    after_public_complaint_id: str | None = None


class ActiveSlaPolicyExtract(CamelSchemaModel):
    version: int
    critical_ack_hours: int
    critical_resolution_hours: int
    high_ack_hours: int
    high_resolution_hours: int
    normal_ack_hours: int
    normal_resolution_hours: int
    low_ack_hours: int
    low_resolution_hours: int


class DepartmentExtract(CamelSchemaModel):
    id: str
    name: str
    code: str


class CategoryExtract(CamelSchemaModel):
    id: str
    name: str
    default_department_id: str


class AnonymizedSlaPeriod(CamelSchemaModel):
    period_id: str
    cycle_number: int
    period_type: str
    trigger_action: str
    department_id: str | None = None
    department_name: str | None = None
    priority: int
    target_hours: int
    policy_version: int
    started_at_utc: datetime
    deadline_utc: datetime
    completed_at_utc: datetime | None = None
    outcome: str | None = None
    met_sla: bool | None = None
    overdue_flagged_at_utc: datetime | None = None


class AnonymizedLifecycleEvent(CamelSchemaModel):
    action_type: str
    actor_role: int
    from_status: int | None = None
    to_status: int
    from_department_id: str | None = None
    from_department_name: str | None = None
    to_department_id: str | None = None
    to_department_name: str | None = None
    previous_acknowledged_at_utc: datetime | None = None
    timestamp_utc: datetime


class AnonymizedComplaintExtract(CamelSchemaModel):
    public_complaint_id: str
    category_id: str
    category_name: str
    assigned_department_id: str | None = None
    assigned_department_name: str | None = None
    approximate_area: str
    citizen_urgency: int
    official_priority: int | None = None
    status: int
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


class AnalyticsExtractResponse(CamelSchemaModel):
    schema_version: str
    extracted_at_utc: datetime
    page: int = Field(ge=1)
    page_size: int = Field(ge=1, le=500)
    total_pages: int = Field(ge=0)
    total_complaints: int = Field(ge=0)
    active_sla_policy: ActiveSlaPolicyExtract
    departments: list[DepartmentExtract]
    categories: list[CategoryExtract]
    complaints: list[AnonymizedComplaintExtract]
    snapshot_upper_bound_utc: datetime | None = None
    has_more: bool = False
    next_cursor_updated_at_utc: datetime | None = None
    next_cursor_created_at_utc: datetime | None = None
    next_cursor_public_complaint_id: str | None = None
    extraction_mode: Literal["Full", "Incremental"] = "Full"