from __future__ import annotations

from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

import pandas as pd
import pytest

from app.data.synthetic_catalog import DEPARTMENTS, ActionTypes, ComplaintStatus
from app.data.synthetic_generator import generate_synthetic_dataset
from app.etl.pipeline import CURATED_COLUMNS, AnalyticsEtlPipeline
from app.schemas.extraction import AnonymizedComplaintExtract
from app.schemas.synthetic import SyntheticGeneratorConfig
from app.services.descriptive_analytics import DescriptiveAnalyticsService


def _row(
    public_id: str,
    *,
    status: int,
    created_at: datetime | str = "2026-10-01T00:00:00Z",
    assigned_at: datetime | str | None = "2026-10-01T01:00:00Z",
    acknowledged_at: datetime | str | None = "2026-10-01T02:00:00Z",
    resolution_submitted_at: datetime | str | None = None,
    closed_at: datetime | str | None = None,
    ack_deadline: datetime | str | None = "2026-10-01T09:00:00Z",
    res_deadline: datetime | str | None = "2026-10-06T01:00:00Z",
    res_stopped: datetime | str | None = None,
    ack_sla_met: bool | None = True,
    resolution_sla_met: bool | None = None,
    reopen_count: int = 0,
    transfer_count: int = 0,
    has_feedback: bool = False,
    citizen_rating: float | None = None,
    dept_id: str | None = "syn_dept_ws",
    dept_name: str | None = "Water and Sanitation",
    cat_id: str = "syn_cat_04",
    cat_name: str = "Broken Water Pipe / Leak",
    priority: int | None = 2,
    area: str = "Gulberg III",
    is_synthetic: bool = False,
) -> dict[str, Any]:
    def _iso(v: datetime | str | None) -> str | None:
        if v is None:
            return None
        return v.isoformat() if isinstance(v, datetime) else v

    return {
        "source_dataset": "synthetic_glassdesk" if is_synthetic else "glassdesk_real",
        "is_synthetic": is_synthetic,
        "schema_version": "1.0.0",
        "public_complaint_id": public_id,
        "category_id": cat_id,
        "category_name": cat_name,
        "assigned_department_id": dept_id,
        "assigned_department_name": dept_name,
        "approximate_area": area,
        "citizen_urgency": 2,
        "official_priority": priority,
        "status": status,
        "transfer_count": transfer_count,
        "reopen_count": reopen_count,
        "dispute_count": 0,
        "has_citizen_feedback": has_feedback,
        "citizen_rating": citizen_rating,
        "citizen_evidence_count": 0,
        "department_operational_evidence_count": 0,
        "resolution_evidence_count": 1 if resolution_submitted_at else 0,
        "created_at_utc": _iso(created_at),
        "assigned_at_utc": _iso(assigned_at),
        "acknowledged_at_utc": _iso(acknowledged_at),
        "resolution_submitted_at_utc": _iso(resolution_submitted_at),
        "review_deadline_utc": None,
        "closed_at_utc": _iso(closed_at),
        "disputed_at_utc": None,
        "supervisor_decision_at_utc": None,
        "reopen_requested_at_utc": None,
        "reopened_at_utc": None,
        "updated_at_utc": _iso(created_at),
        "ack_deadline_utc": _iso(ack_deadline),
        "resolution_sla_deadline_utc": _iso(res_deadline),
        "resolution_sla_stopped_at_utc": _iso(res_stopped),
        "ack_sla_met": ack_sla_met,
        "resolution_sla_met": resolution_sla_met,
        "sla_policy_version": 1,
        "intake_verification_delay_hours": 1.0 if assigned_at else None,
        "initial_ack_delay_hours": 1.0 if acknowledged_at else None,
        "final_resolution_duration_hours": None,
        "total_lifecycle_hours": None,
        "department_hops_count": 1 if dept_id else 0,
        "department_hops_chain": dept_name,
        "ack_sla_met_count": 1 if ack_sla_met else 0,
        "ack_sla_breach_count": 1 if ack_sla_met is False else 0,
        "resolution_sla_met_count": 1 if resolution_sla_met else 0,
        "resolution_sla_breach_count": 1 if resolution_sla_met is False else 0,
        "is_valid_chronology": True,
    }


def test_complete_coverage_all_seven_indicators_normalization_and_composite():
    # 5 closed + 5 active = 10 records -> full 7/7 coverage
    rows: list[dict[str, Any]] = []
    for i in range(1, 5):
        rows.append(
            _row(
                f"GD-20261001-C00{i}",
                status=int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
                resolution_submitted_at="2026-10-02T01:00:00Z",  # 24.0h after assigned
                closed_at="2026-10-03T01:00:00Z",
                res_stopped="2026-10-02T01:00:00Z",
                resolution_sla_met=True,
                has_feedback=True,
                citizen_rating=5,
            )
        )
    # 5th closed: Upheld, late, reopened, rating=3
    rows.append(
        _row(
            "GD-20261001-C005",
            status=int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
            resolution_submitted_at="2026-10-02T01:00:00Z",  # 24.0h
            closed_at="2026-10-04T01:00:00Z",
            res_stopped="2026-10-02T01:00:00Z",
            resolution_sla_met=False,
            reopen_count=1,
            has_feedback=True,
            citizen_rating=3,
        )
    )
    # 4 compliant active InProgress
    for i in range(1, 5):
        rows.append(
            _row(
                f"GD-20261001-A00{i}",
                status=int(ComplaintStatus.IN_PROGRESS),
                ack_deadline="2026-10-02T00:00:00Z",
                res_deadline="2026-10-15T00:00:00Z",
                ack_sla_met=True,
            )
        )
    # 1 overdue active InProgress (breached ack & res deadline passed by Oct 10)
    rows.append(
        _row(
            "GD-20261001-A005",
            status=int(ComplaintStatus.IN_PROGRESS),
            ack_deadline="2026-10-02T00:00:00Z",
            res_deadline="2026-10-08T00:00:00Z",
            ack_sla_met=False,
        )
    )

    df = pd.DataFrame(rows)
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(
        df,
        is_synthetic=False,
        as_of_utc=datetime(2026, 10, 10, 0, 0, 0, tzinfo=timezone.utc),
    )

    ind = report.overall_indicators
    # 1. Resolution rate: 5 / 10 = 50.0% (P1=50.0)
    assert ind.resolution_rate.numerator == 5.0
    assert ind.resolution_rate.denominator == 10
    assert ind.resolution_rate.value == 50.0
    assert ind.resolution_rate.normalized_score == 50.0

    # 2. On-time resolution: 4 / 5 = 80.0% (P2=80.0)
    assert ind.on_time_resolution_rate.numerator == 4.0
    assert ind.on_time_resolution_rate.denominator == 5
    assert ind.on_time_resolution_rate.value == 80.0
    assert ind.on_time_resolution_rate.normalized_score == 80.0

    # 3. Resolution time: 24.0h -> P3=100.0
    assert ind.resolution_time.denominator == 5
    assert ind.resolution_time.value == 24.0
    assert ind.resolution_time.normalized_score == 100.0
    assert ind.resolution_time_detail.p90_hours == 24.0
    assert ind.resolution_time_detail.average_hours == 24.0

    # 4. Overdue %: 1 / 5 = 20.0% -> P4=80.0
    assert ind.overdue_percentage.numerator == 1.0
    assert ind.overdue_percentage.denominator == 5
    assert ind.overdue_percentage.value == 20.0
    assert ind.overdue_percentage.normalized_score == 80.0

    # 5. Reopening rate: 1 / 5 = 20.0% -> P5=80.0
    assert ind.reopening_rate.numerator == 1.0
    assert ind.reopening_rate.denominator == 5
    assert ind.reopening_rate.value == 20.0
    assert ind.reopening_rate.normalized_score == 80.0

    # 6. Citizen satisfaction: avg=4.60 -> P6=90.0
    assert ind.citizen_satisfaction.denominator == 5
    assert ind.citizen_satisfaction.value == 4.6
    assert ind.citizen_satisfaction.normalized_score == 90.0
    assert ind.satisfaction_detail.response_rate_pct == 100.0

    # 7. Workload management: 4 / 5 = 80.0% -> P7=80.0
    assert ind.workload_management.numerator == 4.0
    assert ind.workload_management.denominator == 5
    assert ind.workload_management.value == 80.0
    assert ind.workload_management.normalized_score == 80.0

    # Composite: (20*50 + 25*80 + 15*100 + 15*80 + 10*80 + 10*90 + 5*80)/100 = 78.0
    comp = report.overall_composite_score
    assert comp is not None
    assert comp.is_sufficient_coverage is True
    assert comp.covered_indicators == 7
    assert comp.score == 78.0


def test_indicator1_excludes_auto_closed_from_numerator_and_excludes_cancelled():
    rows = [
        _row("GD-1", status=int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED)),
        _row("GD-2", status=int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD)),
        _row("GD-3", status=int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE)),
        _row("GD-4", status=int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE)),
        _row("GD-5", status=int(ComplaintStatus.IN_PROGRESS)),
        _row("GD-6", status=int(ComplaintStatus.CANCELLED_OR_REJECTED)),
        _row("GD-7", status=int(ComplaintStatus.CANCELLED_OR_REJECTED)),
    ]
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(pd.DataFrame(rows), is_synthetic=False)

    ind1 = report.overall_indicators.resolution_rate
    # 7 total - 2 cancelled = 5 denom; 2 confirmed/upheld (2 auto-closed excluded from numerator) = 40.0%
    assert ind1.denominator == 5
    assert ind1.numerator == 2.0
    assert ind1.value == 40.0


def test_indicator2_derives_null_sla_met_only_when_valid_timestamps_exist():
    rows = [
        # Derived Met (stopped before deadline)
        _row(
            "GD-1",
            status=10,
            resolution_sla_met=None,
            res_deadline="2026-10-05T00:00:00Z",
            res_stopped="2026-10-04T00:00:00Z",
        ),
        # Derived Breached (submitted after deadline, stopped null)
        _row(
            "GD-2",
            status=10,
            resolution_sla_met=None,
            res_deadline="2026-10-05T00:00:00Z",
            resolution_submitted_at="2026-10-06T00:00:00Z",
            res_stopped=None,
        ),
        # Explicit True/False
        _row("GD-3", status=10, resolution_sla_met=True),
        _row("GD-4", status=10, resolution_sla_met=True),
        _row("GD-5", status=10, resolution_sla_met=False),
        # Indeterminable (both null) -> must be excluded from denominator!
        _row(
            "GD-6",
            status=10,
            resolution_sla_met=None,
            res_deadline=None,
            resolution_submitted_at=None,
            res_stopped=None,
        ),
    ]
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(pd.DataFrame(rows), is_synthetic=False)
    ind2 = report.overall_indicators.on_time_resolution_rate
    assert ind2.denominator == 5  # GD-6 excluded
    assert ind2.numerator == 3.0  # GD-1, GD-3, GD-4
    assert ind2.value == 60.0


def test_indicator3_resolution_time_ignores_created_at_and_excludes_invalid_negative():
    rows = [
        # Valid: 10h, 20h, 30h, 40h, 100h (assigned_at != created_at!)
        _row(f"GD-{i}", status=10, created_at="2026-10-01T00:00:00Z", assigned_at="2026-10-02T00:00:00Z",
             resolution_submitted_at=datetime(2026, 10, 2, tzinfo=timezone.utc) + timedelta(hours=h))
        for i, h in enumerate([10, 20, 30, 40, 100], start=1)
    ]
    # Negative (res_submitted before assigned_at) -> excluded!
    rows.append(
        _row("GD-NEG", status=10, assigned_at="2026-10-05T00:00:00Z", resolution_submitted_at="2026-10-04T00:00:00Z")
    )
    # Missing assigned_at -> must NOT fall back to created_at -> excluded!
    rows.append(
        _row("GD-NOASSIGN", status=10, assigned_at=None, resolution_submitted_at="2026-10-03T00:00:00Z")
    )

    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(pd.DataFrame(rows), is_synthetic=False)
    detail = report.overall_indicators.resolution_time_detail
    assert detail.sample_count == 5
    assert detail.excluded_invalid_count == 1
    assert detail.median_hours == 30.0
    assert detail.average_hours == 40.0
    assert detail.p90_hours == 76.0  # linear percentile on [10, 20, 30, 40, 100]


def test_indicator4_overdue_avoids_double_counting_and_respects_cutoff():
    cutoff = datetime(2026, 10, 10, 0, 0, 0, tzinfo=timezone.utc)
    rows = [
        # Both ack and res deadlines passed -> counts ONCE in overdue_count
        _row(
            "GD-1",
            status=int(ComplaintStatus.VERIFIED_ASSIGNED),
            ack_sla_met=None,
            ack_deadline="2026-10-02T00:00:00Z",
            res_deadline="2026-10-08T00:00:00Z",
        ),
        # Only res overdue
        _row(
            "GD-2",
            status=int(ComplaintStatus.IN_PROGRESS),
            ack_sla_met=True,
            ack_deadline="2026-10-02T00:00:00Z",
            res_deadline="2026-10-09T00:00:00Z",
        ),
        # Not overdue at cutoff (deadlines Oct 12 & Oct 20)
        _row("GD-3", status=int(ComplaintStatus.VERIFIED_ASSIGNED), ack_sla_met=None,
             ack_deadline="2026-10-12T00:00:00Z", res_deadline="2026-10-20T00:00:00Z"),
        _row("GD-4", status=int(ComplaintStatus.IN_PROGRESS), ack_sla_met=True,
             ack_deadline="2026-10-02T00:00:00Z", res_deadline="2026-10-20T00:00:00Z"),
        _row("GD-5", status=int(ComplaintStatus.IN_PROGRESS), ack_sla_met=True,
             ack_deadline="2026-10-02T00:00:00Z", res_deadline="2026-10-20T00:00:00Z"),
    ]
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(pd.DataFrame(rows), is_synthetic=False, as_of_utc=cutoff)
    od = report.overall_indicators.overdue_detail
    assert od.active_assigned_count == 5
    assert od.overdue_count == 2  # GD-1 once + GD-2 once
    assert od.ack_overdue_count == 1
    assert od.resolution_overdue_count == 2
    assert od.overdue_pct == 40.0


def test_indicator7_workload_excludes_pending_within_deadline_and_flags_breached_pending():
    cutoff = datetime(2026, 10, 10, 0, 0, 0, tzinfo=timezone.utc)
    rows = [
        # 3 acknowledged compliant
        _row("GD-1", status=int(ComplaintStatus.IN_PROGRESS), ack_sla_met=True),
        _row("GD-2", status=int(ComplaintStatus.IN_PROGRESS), ack_sla_met=True),
        _row("GD-3", status=int(ComplaintStatus.IN_PROGRESS), ack_sla_met=True),
        # 1 acknowledged late
        _row("GD-4", status=int(ComplaintStatus.IN_PROGRESS), ack_sla_met=False),
        # 1 pending whose ack deadline PASSED by cutoff -> breach!
        _row("GD-5", status=int(ComplaintStatus.VERIFIED_ASSIGNED), ack_sla_met=None, ack_deadline="2026-10-09T00:00:00Z"),
        # 2 pending whose ack deadline has NOT passed yet -> excluded (not failure!)
        _row("GD-6", status=int(ComplaintStatus.VERIFIED_ASSIGNED), ack_sla_met=None, ack_deadline="2026-10-12T00:00:00Z"),
        _row("GD-7", status=int(ComplaintStatus.TRANSFERRED), ack_sla_met=None, ack_deadline="2026-10-12T00:00:00Z"),
    ]
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(pd.DataFrame(rows), is_synthetic=False, as_of_utc=cutoff)
    wl = report.overall_indicators.workload_detail
    assert wl.active_backlog_count == 7
    assert wl.excluded_pending_within_sla_count == 2
    assert wl.eligible_active_ack_count == 5
    assert wl.compliant_ack_count == 3
    assert wl.overdue_ack_count == 1
    assert wl.compliance_rate_pct == 60.0


def test_indicator5_reopening_rate_option_a_includes_active_reopened_in_denominator():
    rows = [
        _row("GD-1", status=int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED), reopen_count=0),
        _row("GD-2", status=int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE), reopen_count=0),
        _row("GD-3", status=int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD), reopen_count=0),
        _row("GD-4", status=int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED), reopen_count=1),
        # Currently in Reopened(13) or InProgress(6) with reopen_count > 0 -> included in BOTH num & denom!
        _row("GD-5", status=int(ComplaintStatus.REOPENED), reopen_count=1),
        # Never closed and reopen_count == 0 -> excluded from reopening rate
        _row("GD-6", status=int(ComplaintStatus.IN_PROGRESS), reopen_count=0),
    ]
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(pd.DataFrame(rows), is_synthetic=False)
    ind5 = report.overall_indicators.reopening_rate
    assert ind5.denominator == 5
    assert ind5.numerator == 2.0
    assert ind5.value == 40.0


def test_indicator6_satisfaction_handles_missing_and_invalid_ratings():
    rows = [
        _row("GD-1", status=10, has_feedback=True, citizen_rating=5),
        _row("GD-2", status=10, has_feedback=True, citizen_rating=4),
        _row("GD-3", status=11, has_feedback=True, citizen_rating=3),
        _row("GD-4", status=15, has_feedback=True, citizen_rating=4),
        _row("GD-5", status=10, has_feedback=True, citizen_rating=4),
        # Missing rating on closed complaint
        _row("GD-6", status=10, has_feedback=False, citizen_rating=None),
        # Invalid ratings (0 and 6) -> excluded!
        _row("GD-7", status=10, has_feedback=True, citizen_rating=0),
        _row("GD-8", status=10, has_feedback=True, citizen_rating=6),
    ]
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(pd.DataFrame(rows), is_synthetic=False)
    sat = report.overall_indicators.satisfaction_detail
    assert sat.response_count == 5
    assert sat.eligible_closed_count == 8
    assert sat.missing_rating_count == 3  # GD-6, GD-7, GD-8
    assert sat.excluded_invalid_rating_count == 2
    assert sat.average_rating == 4.0
    assert sat.response_rate_pct == 62.5


def test_minimum_sample_threshold_4_vs_5_and_no_composite_renormalization():
    # 4 confirmed (denom=4 < 5) -> N/A; 5th complaint makes denom=5 -> computed
    rows_4 = [_row(f"GD-{i}", status=10, has_feedback=True, citizen_rating=5) for i in range(1, 5)]
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    rep_4 = svc.generate_report(pd.DataFrame(rows_4), is_synthetic=False)
    assert rep_4.overall_indicators.resolution_rate.is_sufficient is False
    assert rep_4.overall_indicators.resolution_rate.value is None
    assert "N/A (n=4)" in rep_4.overall_indicators.resolution_rate.display_value

    # 5 closed (with ratings) + 4 active (active_denom=4 < 5) -> 5/7 indicators covered -> composite WITHHELD!
    rows_partial = [_row(f"GD-C{i}", status=10, resolution_sla_met=True,
                         resolution_submitted_at="2026-10-02T01:00:00Z", has_feedback=True, citizen_rating=5)
                    for i in range(1, 6)]
    rows_partial.extend([_row(f"GD-A{i}", status=int(ComplaintStatus.IN_PROGRESS), ack_sla_met=True)
                         for i in range(1, 5)])

    rep_partial = svc.generate_report(
        pd.DataFrame(rows_partial),
        is_synthetic=False,
        as_of_utc=datetime(2026, 10, 10, tzinfo=timezone.utc),
    )
    assert rep_partial.overall_indicators.resolution_rate.is_sufficient is True
    assert rep_partial.overall_indicators.overdue_percentage.is_sufficient is False  # n=4 < 5
    assert rep_partial.overall_indicators.workload_management.is_sufficient is False  # n=4 < 5
    assert rep_partial.overall_composite_score is not None
    assert rep_partial.overall_composite_score.is_sufficient_coverage is False
    assert rep_partial.overall_composite_score.covered_indicators == 5
    assert rep_partial.overall_composite_score.score is None
    assert "Insufficient Coverage (5/7 indicators)" in rep_partial.overall_composite_score.status_label


def test_monthly_quarterly_boundaries_and_utc_timezone_correctness():
    rows = [
        # 2026-10-01 02:00+05:00 == 2026-09-30 21:00Z -> MUST bucket into 2026-09 & 2026-Q3!
        _row("GD-SEP", status=10, created_at="2026-10-01T02:00:00+05:00", assigned_at="2026-10-01T03:00:00+05:00"),
        # 2026-10-01 00:30:00Z -> 2026-10 & 2026-Q4!
        _row("GD-OCT", status=10, created_at="2026-10-01T00:30:00Z", assigned_at="2026-10-01T01:30:00Z"),
    ]
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(pd.DataFrame(rows), is_synthetic=False)

    assert [m.period_label for m in report.monthly_trends] == ["2026-09", "2026-10"]
    assert [q.period_label for q in report.quarterly_trends] == ["2026-Q3", "2026-Q4"]


def test_transferred_complaint_attribution_across_five_departments():
    rows = [
        _row(
            "GD-TR1",
            status=int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
            transfer_count=2,
            dept_id="syn_dept_tr",
            dept_name="Transport and Road Services",
        )
    ]
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)
    report = svc.generate_report(pd.DataFrame(rows), is_synthetic=False)
    by_code = {d.department_code: d for d in report.departments}
    assert set(by_code.keys()) == {d.code for d in DEPARTMENTS}
    assert by_code["TR"].total_complaints == 1
    assert by_code["WS"].total_complaints == 0


def test_empty_dataset_and_missing_deadline_columns_backwards_compatibility():
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)

    # 1. Completely empty curated schema
    empty_df = pd.DataFrame(columns=list(CURATED_COLUMNS))
    rep_empty = svc.generate_report(empty_df, is_synthetic=False)
    assert rep_empty.total_records_evaluated == 0
    assert rep_empty.overall_composite_score is not None
    assert rep_empty.overall_composite_score.score is None
    assert rep_empty.monthly_trends == []

    # 2. Legacy curated DataFrame lacking ack_deadline_utc / resolution_sla_deadline_utc / resolution_sla_stopped_at_utc
    legacy_df = pd.DataFrame([_row("GD-LEG1", status=int(ComplaintStatus.IN_PROGRESS))]).drop(
        columns=["ack_deadline_utc", "resolution_sla_deadline_utc", "resolution_sla_stopped_at_utc"]
    )
    rep_legacy = svc.generate_report(legacy_df, is_synthetic=False)
    assert rep_legacy.total_records_evaluated == 1
    assert rep_legacy.overall_indicators.overdue_detail.overdue_count == 0


def test_real_synthetic_isolation_and_etl_roundtrip(tmp_path: Path):
    svc = DescriptiveAnalyticsService(min_sample_threshold=5)

    # Mixed DataFrame rejected
    mixed_df = pd.DataFrame(
        [
            _row("GD-R1", status=10, is_synthetic=False),
            _row("GD-S1", status=10, is_synthetic=True),
        ]
    )
    with pytest.raises(ValueError, match="Provenance mismatch"):
        svc.generate_report(mixed_df, is_synthetic=False)

    # End-to-end synthetic ETL -> DescriptiveAnalyticsService
    bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=120, seed=20261207))
    extracts = [
        AnonymizedComplaintExtract.model_validate(
            r.model_dump(exclude={"is_synthetic", "dataset_version", "generator_version", "scenario_name"})
        )
        for r in bundle.complaints
    ]
    pipeline = AnalyticsEtlPipeline(curated_dir=tmp_path)
    df_curated, manifest = pipeline.process_batch(
        extracts, source_dataset="synthetic_glassdesk", is_synthetic=True
    )
    assert "ack_deadline_utc" in df_curated.columns
    assert "resolution_sla_deadline_utc" in df_curated.columns
    assert "resolution_sla_stopped_at_utc" in df_curated.columns

    pipeline.export_curated(df_curated, manifest)
    loaded_syn = DescriptiveAnalyticsService.load_curated_dataframe("synthetic", curated_dir=tmp_path)
    loaded_real = DescriptiveAnalyticsService.load_curated_dataframe("real", curated_dir=tmp_path)
    assert len(loaded_syn) == 120
    assert len(loaded_real) == 0

    rep_syn = svc.generate_report(
        loaded_syn,
        is_synthetic=True,
        as_of_utc=datetime(2027, 1, 1, 0, 0, 0, tzinfo=timezone.utc),
    )
    assert rep_syn.is_synthetic is True
    assert rep_syn.total_records_evaluated == 120
    assert len(rep_syn.departments) == 5
    assert len(rep_syn.monthly_trends) > 0
    assert len(rep_syn.quarterly_trends) > 0