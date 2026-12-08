from __future__ import annotations

from datetime import datetime
from typing import Literal

from pydantic import BaseModel, ConfigDict, Field


class AnalyticsBaseModel(BaseModel):
    model_config = ConfigDict(
        populate_by_name=True,
        extra="forbid",
    )


class IndicatorMetric(AnalyticsBaseModel):
    key: str
    label: str
    weight_pct: int = Field(ge=0, le=100)
    value: float | None = None
    unit: Literal["%", "hours", "rating_1_to_5"]
    numerator: float | None = None
    denominator: int = Field(ge=0)
    sample_count: int = Field(ge=0)
    min_sample_threshold: int = Field(default=5, ge=1)
    is_sufficient: bool
    normalized_score: float | None = Field(default=None, ge=0.0, le=100.0)
    display_value: str


class ResolutionTimeDetail(AnalyticsBaseModel):
    median_hours: float | None = None
    p90_hours: float | None = None
    average_hours: float | None = None
    sample_count: int = Field(ge=0)
    excluded_invalid_count: int = Field(ge=0)


class SatisfactionDetail(AnalyticsBaseModel):
    average_rating: float | None = None
    response_count: int = Field(ge=0)
    eligible_closed_count: int = Field(ge=0)
    response_rate_pct: float | None = None
    missing_rating_count: int = Field(ge=0)
    excluded_invalid_rating_count: int = Field(ge=0)


class OverdueDetail(AnalyticsBaseModel):
    active_assigned_count: int = Field(ge=0)
    overdue_count: int = Field(ge=0)
    ack_overdue_count: int = Field(ge=0)
    resolution_overdue_count: int = Field(ge=0)
    overdue_pct: float | None = None


class WorkloadDetail(AnalyticsBaseModel):
    eligible_active_ack_count: int = Field(ge=0)
    compliant_ack_count: int = Field(ge=0)
    overdue_ack_count: int = Field(ge=0)
    excluded_pending_within_sla_count: int = Field(ge=0)
    excluded_indeterminable_count: int = Field(ge=0)
    active_backlog_count: int = Field(ge=0)
    compliance_rate_pct: float | None = None


class SevenIndicatorsBundle(AnalyticsBaseModel):
    resolution_rate: IndicatorMetric
    on_time_resolution_rate: IndicatorMetric
    resolution_time: IndicatorMetric
    overdue_percentage: IndicatorMetric
    reopening_rate: IndicatorMetric
    citizen_satisfaction: IndicatorMetric
    workload_management: IndicatorMetric
    resolution_time_detail: ResolutionTimeDetail
    satisfaction_detail: SatisfactionDetail
    overdue_detail: OverdueDetail
    workload_detail: WorkloadDetail


class CompositeScoreResult(AnalyticsBaseModel):
    score: float | None = Field(default=None, ge=0.0, le=100.0)
    covered_indicators: int = Field(ge=0, le=7)
    total_indicators: int = 7
    is_sufficient_coverage: bool
    status_label: str


class DepartmentPerformanceSummary(AnalyticsBaseModel):
    department_id: str
    department_name: str
    department_code: str
    total_complaints: int = Field(ge=0)
    confirmed_or_upheld_count: int = Field(ge=0)
    auto_closed_count: int = Field(ge=0)
    cancelled_count: int = Field(ge=0)
    active_assigned_count: int = Field(ge=0)
    indicators: SevenIndicatorsBundle
    composite_score: CompositeScoreResult | None = None


class PeriodTrendBucket(AnalyticsBaseModel):
    period_label: str
    period_type: Literal["monthly", "quarterly"]
    total_received: int = Field(ge=0)
    confirmed_or_upheld_count: int = Field(ge=0)
    auto_closed_count: int = Field(ge=0)
    cancelled_count: int = Field(ge=0)
    active_open_count: int = Field(ge=0)
    resolution_rate_pct: float | None = None
    on_time_resolution_rate_pct: float | None = None
    median_resolution_hours: float | None = None
    p90_resolution_hours: float | None = None
    reopening_rate_pct: float | None = None


class CategoryTrendSummary(AnalyticsBaseModel):
    category_id: str
    category_name: str
    department_id: str
    department_name: str
    total_complaints: int = Field(ge=0)
    confirmed_or_upheld_count: int = Field(ge=0)
    auto_closed_count: int = Field(ge=0)
    active_open_count: int = Field(ge=0)
    median_resolution_hours: float | None = None


class StatusDistributionItem(AnalyticsBaseModel):
    status_code: int
    status_name: str
    count: int = Field(ge=0)
    percentage: float = Field(ge=0.0, le=100.0)


class SlaPatternRow(AnalyticsBaseModel):
    group_name: str
    total_cases: int = Field(ge=0)
    ack_eligible_count: int = Field(ge=0)
    ack_compliance_pct: float | None = None
    resolution_eligible_count: int = Field(ge=0)
    resolution_compliance_pct: float | None = None
    median_resolution_hours: float | None = None
    p90_resolution_hours: float | None = None


class AreaAggregateSummary(AnalyticsBaseModel):
    approximate_area: str
    total_complaints: int = Field(ge=0)
    active_open_count: int = Field(ge=0)
    suppressed: bool = False


class DescriptiveAnalyticsReport(AnalyticsBaseModel):
    is_synthetic: bool
    source_dataset: str
    dataset_version: str
    schema_version: str = "1.0.0"
    generated_at_utc: datetime
    as_of_utc: datetime
    from_utc: datetime | None = None
    to_utc: datetime | None = None
    department_filter_id: str | None = None
    min_sample_threshold: int = 5
    total_records_evaluated: int = Field(ge=0)
    overall_indicators: SevenIndicatorsBundle
    overall_composite_score: CompositeScoreResult | None = None
    departments: list[DepartmentPerformanceSummary] = Field(default_factory=list)
    monthly_trends: list[PeriodTrendBucket] = Field(default_factory=list)
    quarterly_trends: list[PeriodTrendBucket] = Field(default_factory=list)
    category_trends: list[CategoryTrendSummary] = Field(default_factory=list)
    status_distribution: list[StatusDistributionItem] = Field(default_factory=list)
    sla_patterns: list[SlaPatternRow] = Field(default_factory=list)
    area_summaries: list[AreaAggregateSummary] = Field(default_factory=list)