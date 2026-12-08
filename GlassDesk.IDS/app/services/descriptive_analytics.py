from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Literal

import numpy as np
import pandas as pd

from app.core.config import get_settings
from app.data.synthetic_catalog import (
    CATEGORIES,
    DEPARTMENTS,
    DEPT_BY_ID,
    ComplaintStatus,
)
from app.etl.pipeline import CURATED_COLUMNS
from app.schemas.analytics import (
    AreaAggregateSummary,
    CategoryTrendSummary,
    CompositeScoreResult,
    DepartmentPerformanceSummary,
    DescriptiveAnalyticsReport,
    IndicatorMetric,
    OverdueDetail,
    PeriodTrendBucket,
    ResolutionTimeDetail,
    SatisfactionDetail,
    SevenIndicatorsBundle,
    SlaPatternRow,
    StatusDistributionItem,
    WorkloadDetail,
)

DEFAULT_MIN_SAMPLE_THRESHOLD = 5

ACTIVE_ASSIGNED_STATUSES: frozenset[int] = frozenset(
    {
        int(ComplaintStatus.VERIFIED_ASSIGNED),
        int(ComplaintStatus.ACKNOWLEDGMENT_PENDING),
        int(ComplaintStatus.IN_PROGRESS),
        int(ComplaintStatus.TRANSFERRED),
        int(ComplaintStatus.REOPENED),
    }
)

ACK_PENDING_STATUSES: frozenset[int] = frozenset(
    {
        int(ComplaintStatus.VERIFIED_ASSIGNED),
        int(ComplaintStatus.ACKNOWLEDGMENT_PENDING),
        int(ComplaintStatus.TRANSFERRED),
        int(ComplaintStatus.REOPENED),
    }
)

CLOSED_OUTCOME_STATUSES: frozenset[int] = frozenset(
    {
        int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
        int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE),
        int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
    }
)

STATUS_NAMES: dict[int, str] = {
    int(ComplaintStatus.SUBMITTED): "Submitted",
    int(ComplaintStatus.UNDER_VERIFICATION): "UnderVerification",
    int(ComplaintStatus.AWAITING_CITIZEN_INFO): "AwaitingCitizenInformation",
    int(ComplaintStatus.VERIFIED_ASSIGNED): "VerifiedAssigned",
    int(ComplaintStatus.ACKNOWLEDGMENT_PENDING): "AcknowledgmentPending",
    int(ComplaintStatus.IN_PROGRESS): "InProgress",
    int(ComplaintStatus.TRANSFERRED): "Transferred",
    int(ComplaintStatus.AWAITING_CITIZEN_REVIEW): "AwaitingCitizenReview",
    int(ComplaintStatus.DISPUTED): "Disputed",
    int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED): "ResolvedCitizenConfirmed",
    int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE): "ClosedNoCitizenResponse",
    int(ComplaintStatus.REOPENING_REQUESTED): "ReopeningRequested",
    int(ComplaintStatus.REOPENED): "Reopened",
    int(ComplaintStatus.CANCELLED_OR_REJECTED): "CancelledOrRejected",
    int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD): "ResolvedSupervisorUpheld",
}

PRIORITY_NAMES: dict[int, str] = {
    4: "Critical",
    3: "High",
    2: "Normal",
    1: "Low",
}


def _clamp(value: float, low: float = 0.0, high: float = 100.0) -> float:
    return max(low, min(high, value))


def _ensure_utc(dt: datetime) -> datetime:
    if dt.tzinfo is None:
        return dt.replace(tzinfo=timezone.utc)
    return dt.astimezone(timezone.utc)


def _parse_utc(value: Any) -> datetime | None:
    if value is None:
        return None
    try:
        if pd.isna(value):
            return None
    except TypeError:
        pass

    if isinstance(value, pd.Timestamp):
        ts = value.tz_localize("UTC") if value.tzinfo is None else value.tz_convert("UTC")
        return ts.to_pydatetime()
    if isinstance(value, datetime):
        return _ensure_utc(value)
    if isinstance(value, str):
        text = value.strip()
        if not text or text.lower() in ("none", "null", "nan", "nat"):
            return None
        parsed = datetime.fromisoformat(text.replace("Z", "+00:00"))
        return _ensure_utc(parsed)
    return None


def _safe_bool(value: Any) -> bool | None:
    if value is None:
        return None
    try:
        if pd.isna(value):
            return None
    except TypeError:
        pass
    if isinstance(value, (bool, np.bool_)):
        return bool(value)
    if isinstance(value, str):
        low = value.strip().lower()
        if low in ("true", "1", "yes"):
            return True
        if low in ("false", "0", "no"):
            return False
    return None


def _safe_int(value: Any, default: int | None = None) -> int | None:
    if value is None:
        return default
    try:
        if pd.isna(value):
            return default
    except TypeError:
        pass
    try:
        return int(float(value))
    except (TypeError, ValueError):
        return default


def _safe_float(value: Any) -> float | None:
    if value is None:
        return None
    try:
        if pd.isna(value):
            return None
    except TypeError:
        pass
    try:
        return float(value)
    except (TypeError, ValueError):
        return None


def _safe_str(value: Any) -> str | None:
    if value is None:
        return None
    try:
        if pd.isna(value):
            return None
    except TypeError:
        pass
    text = str(value).strip()
    if not text or text.lower() in ("none", "nan", "null"):
        return None
    return text


@dataclass(frozen=True)
class NormalizedComplaintRow:
    is_synthetic: bool
    source_dataset: str
    public_complaint_id: str
    category_id: str
    category_name: str
    assigned_department_id: str | None
    assigned_department_name: str | None
    approximate_area: str
    official_priority: int | None
    status: int
    transfer_count: int
    reopen_count: int
    has_citizen_feedback: bool
    citizen_rating: float | None
    created_at_utc: datetime
    assigned_at_utc: datetime | None
    acknowledged_at_utc: datetime | None
    resolution_submitted_at_utc: datetime | None
    closed_at_utc: datetime | None
    ack_deadline_utc: datetime | None
    resolution_sla_deadline_utc: datetime | None
    resolution_sla_stopped_at_utc: datetime | None
    ack_sla_met: bool | None
    resolution_sla_met: bool | None


class DescriptiveAnalyticsService:
    """
    Computes the seven approved performance indicators, fixed-target normalization,
    Administrator-only composite scores, monthly/quarterly trends, category/status
    breakdowns, and SLA patterns strictly from anonymized curated records.
    """

    def __init__(self, min_sample_threshold: int = DEFAULT_MIN_SAMPLE_THRESHOLD) -> None:
        if min_sample_threshold < 1:
            raise ValueError("min_sample_threshold must be >= 1.")
        self.min_sample_threshold = min_sample_threshold

    @staticmethod
    def load_curated_dataframe(
        dataset: Literal["real", "synthetic"],
        curated_dir: Path | None = None,
    ) -> pd.DataFrame:
        """
        Load curated Parquet (or CSV fallback) strictly keeping real and synthetic separate.
        Returns an empty DataFrame with CURATED_COLUMNS if no curated export exists yet.
        """
        base_dir = curated_dir or get_settings().curated_data_path
        prefix = (
            "curated_synthetic_complaints"
            if dataset == "synthetic"
            else "curated_real_complaints"
        )
        expected_synthetic = dataset == "synthetic"

        parquet_path = base_dir / f"{prefix}.parquet"
        csv_path = base_dir / f"{prefix}.csv"

        if parquet_path.exists():
            df = pd.read_parquet(parquet_path)
        elif csv_path.exists():
            df = pd.read_csv(csv_path)
        else:
            return pd.DataFrame(columns=list(CURATED_COLUMNS))

        if len(df) > 0 and "is_synthetic" in df.columns:
            flags = {b for v in df["is_synthetic"].dropna().tolist() if (b := _safe_bool(v)) is not None}
            if len(flags) > 1 or (flags and next(iter(flags)) != expected_synthetic):
                raise ValueError(
                    f"Dataset provenance violation in {prefix}: expected is_synthetic={expected_synthetic}, found {flags}."
                )

        return df

    def _normalize_dataframe(
        self,
        df: pd.DataFrame,
        *,
        expected_is_synthetic: bool,
    ) -> list[NormalizedComplaintRow]:
        if df is None or len(df) == 0:
            return []

        rows: list[NormalizedComplaintRow] = []
        for record in df.to_dict(orient="records"):
            row_syn = _safe_bool(record.get("is_synthetic"))
            if row_syn is None:
                row_syn = expected_is_synthetic
            elif row_syn != expected_is_synthetic:
                raise ValueError(
                    f"Provenance mismatch: expected is_synthetic={expected_is_synthetic}, "
                    f"but encountered is_synthetic={row_syn}."
                )

            created_at = _parse_utc(record.get("created_at_utc"))
            status_val = _safe_int(record.get("status"))
            pub_id = _safe_str(record.get("public_complaint_id"))
            if created_at is None or status_val is None or pub_id is None:
                continue

            rows.append(
                NormalizedComplaintRow(
                    is_synthetic=row_syn,
                    source_dataset=_safe_str(record.get("source_dataset"))
                    or ("synthetic_glassdesk" if expected_is_synthetic else "glassdesk_real"),
                    public_complaint_id=pub_id,
                    category_id=_safe_str(record.get("category_id")) or "unknown",
                    category_name=_safe_str(record.get("category_name")) or "Unknown",
                    assigned_department_id=_safe_str(record.get("assigned_department_id")),
                    assigned_department_name=_safe_str(record.get("assigned_department_name")),
                    approximate_area=_safe_str(record.get("approximate_area")) or "Unknown",
                    official_priority=_safe_int(record.get("official_priority")),
                    status=status_val,
                    transfer_count=_safe_int(record.get("transfer_count"), 0) or 0,
                    reopen_count=_safe_int(record.get("reopen_count"), 0) or 0,
                    has_citizen_feedback=_safe_bool(record.get("has_citizen_feedback")) or False,
                    citizen_rating=_safe_float(record.get("citizen_rating")),
                    created_at_utc=created_at,
                    assigned_at_utc=_parse_utc(record.get("assigned_at_utc")),
                    acknowledged_at_utc=_parse_utc(record.get("acknowledged_at_utc")),
                    resolution_submitted_at_utc=_parse_utc(record.get("resolution_submitted_at_utc")),
                    closed_at_utc=_parse_utc(record.get("closed_at_utc")),
                    ack_deadline_utc=_parse_utc(record.get("ack_deadline_utc")),
                    resolution_sla_deadline_utc=_parse_utc(record.get("resolution_sla_deadline_utc")),
                    resolution_sla_stopped_at_utc=_parse_utc(record.get("resolution_sla_stopped_at_utc")),
                    ack_sla_met=_safe_bool(record.get("ack_sla_met")),
                    resolution_sla_met=_safe_bool(record.get("resolution_sla_met")),
                )
            )
        return rows

    def _determine_resolution_sla_outcome(self, r: NormalizedComplaintRow) -> bool | None:
        """
        Indicator 2 helper:
        Use resolution_sla_met if valid; otherwise derive ONLY when valid deadline and
        actual stop/resolution timestamp are both available.
        """
        if r.resolution_sla_met is not None:
            return r.resolution_sla_met

        stop_or_res = r.resolution_sla_stopped_at_utc or r.resolution_submitted_at_utc
        if r.resolution_sla_deadline_utc is not None and stop_or_res is not None:
            return stop_or_res <= r.resolution_sla_deadline_utc

        return None

    def compute_seven_indicators(
        self,
        rows: list[NormalizedComplaintRow],
        *,
        as_of_utc: datetime,
    ) -> tuple[SevenIndicatorsBundle, CompositeScoreResult]:
        t = self.min_sample_threshold

        # ------------------------------------------------------------------
        # Indicator 1: Complaint Resolution Rate (20%)
        # Numerator: ResolvedCitizenConfirmed (10) + ResolvedSupervisorUpheld (15)
        # Denominator: Total complaints excluding CancelledOrRejected (14)
        # ClosedNoCitizenResponse (11) stays in denominator, excluded from numerator
        # ------------------------------------------------------------------
        non_cancelled = [
            r for r in rows if r.status != int(ComplaintStatus.CANCELLED_OR_REJECTED)
        ]
        ind1_denom = len(non_cancelled)
        ind1_num = sum(
            1
            for r in non_cancelled
            if r.status
            in (
                int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
                int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
            )
        )
        ind1_sufficient = ind1_denom >= t
        ind1_val = round(ind1_num / ind1_denom * 100.0, 2) if ind1_sufficient else None
        p1 = round(_clamp(ind1_val), 2) if ind1_val is not None else None
        ind1 = IndicatorMetric(
            key="resolution_rate",
            label="Complaint Resolution Rate",
            weight_pct=20,
            value=ind1_val,
            unit="%",
            numerator=float(ind1_num),
            denominator=ind1_denom,
            sample_count=ind1_denom,
            min_sample_threshold=t,
            is_sufficient=ind1_sufficient,
            normalized_score=p1,
            display_value=f"{ind1_val:.1f}%" if ind1_val is not None else f"N/A (n={ind1_denom})",
        )

        # ------------------------------------------------------------------
        # Indicator 2: On-Time Resolution Rate (25%)
        # ------------------------------------------------------------------
        sla_outcomes: list[bool] = []
        for r in rows:
            outcome = self._determine_resolution_sla_outcome(r)
            if outcome is not None:
                sla_outcomes.append(outcome)

        ind2_denom = len(sla_outcomes)
        ind2_num = sum(1 for met in sla_outcomes if met)
        ind2_sufficient = ind2_denom >= t
        ind2_val = round(ind2_num / ind2_denom * 100.0, 2) if ind2_sufficient else None
        p2 = round(_clamp(ind2_val), 2) if ind2_val is not None else None
        ind2 = IndicatorMetric(
            key="on_time_resolution_rate",
            label="On-Time Resolution Rate",
            weight_pct=25,
            value=ind2_val,
            unit="%",
            numerator=float(ind2_num),
            denominator=ind2_denom,
            sample_count=ind2_denom,
            min_sample_threshold=t,
            is_sufficient=ind2_sufficient,
            normalized_score=p2,
            display_value=f"{ind2_val:.1f}%" if ind2_val is not None else f"N/A (n={ind2_denom})",
        )

        # ------------------------------------------------------------------
        # Indicator 3: Resolution Time (15%) — resolution_submitted - assigned
        # Never substitute created_at for assigned_at; exclude negative/invalid
        # ------------------------------------------------------------------
        durations: list[float] = []
        excluded_invalid_durations = 0
        for r in rows:
            if r.resolution_submitted_at_utc is not None and r.assigned_at_utc is not None:
                hours = (
                    r.resolution_submitted_at_utc - r.assigned_at_utc
                ).total_seconds() / 3600.0
                if hours >= 0.0:
                    durations.append(hours)
                else:
                    excluded_invalid_durations += 1

        ind3_denom = len(durations)
        if ind3_denom > 0:
            arr = np.array(durations, dtype=float)
            median_h = round(float(np.median(arr)), 2)
            p90_h = round(float(np.percentile(arr, 90)), 2)
            avg_h = round(float(np.mean(arr)), 2)
        else:
            median_h = p90_h = avg_h = None

        ind3_sufficient = ind3_denom >= t
        ind3_val = median_h if ind3_sufficient else None
        p3 = (
            round(_clamp((240.0 - ind3_val) / (240.0 - 24.0) * 100.0), 2)
            if ind3_val is not None
            else None
        )
        ind3 = IndicatorMetric(
            key="resolution_time",
            label="Median Resolution Time",
            weight_pct=15,
            value=ind3_val,
            unit="hours",
            numerator=None,
            denominator=ind3_denom,
            sample_count=ind3_denom,
            min_sample_threshold=t,
            is_sufficient=ind3_sufficient,
            normalized_score=p3,
            display_value=f"{ind3_val:.1f}h" if ind3_val is not None else f"N/A (n={ind3_denom})",
        )
        res_time_detail = ResolutionTimeDetail(
            median_hours=median_h,
            p90_hours=p90_h,
            average_hours=avg_h,
            sample_count=ind3_denom,
            excluded_invalid_count=excluded_invalid_durations,
        )

        # ------------------------------------------------------------------
        # Indicator 4: Overdue Complaint Percentage (15%)
        # Active assigned complaints at as_of_utc with ack or resolution deadline passed
        # Never double-count when both deadlines passed
        # ------------------------------------------------------------------
        active_assigned = [r for r in rows if r.status in ACTIVE_ASSIGNED_STATUSES]
        ack_overdue_cnt = 0
        res_overdue_cnt = 0
        total_overdue_cnt = 0

        for r in active_assigned:
            ack_od = (
                r.status in ACK_PENDING_STATUSES
                and r.ack_deadline_utc is not None
                and r.ack_deadline_utc <= as_of_utc
            )
            res_od = (
                r.resolution_sla_stopped_at_utc is None
                and r.resolution_sla_deadline_utc is not None
                and r.resolution_sla_deadline_utc <= as_of_utc
            )
            if ack_od:
                ack_overdue_cnt += 1
            if res_od:
                res_overdue_cnt += 1
            if ack_od or res_od:
                total_overdue_cnt += 1

        ind4_denom = len(active_assigned)
        ind4_sufficient = ind4_denom >= t
        ind4_val = round(total_overdue_cnt / ind4_denom * 100.0, 2) if ind4_sufficient else None
        p4 = round(_clamp(100.0 - ind4_val), 2) if ind4_val is not None else None
        ind4 = IndicatorMetric(
            key="overdue_percentage",
            label="Overdue Complaint Percentage",
            weight_pct=15,
            value=ind4_val,
            unit="%",
            numerator=float(total_overdue_cnt),
            denominator=ind4_denom,
            sample_count=ind4_denom,
            min_sample_threshold=t,
            is_sufficient=ind4_sufficient,
            normalized_score=p4,
            display_value=f"{ind4_val:.1f}%" if ind4_val is not None else f"N/A (n={ind4_denom})",
        )
        overdue_detail = OverdueDetail(
            active_assigned_count=ind4_denom,
            overdue_count=total_overdue_cnt,
            ack_overdue_count=ack_overdue_cnt,
            resolution_overdue_count=res_overdue_cnt,
            overdue_pct=ind4_val,
        )

        # ------------------------------------------------------------------
        # Indicator 5: Reopening Rate (10%) — Option A Finalized
        # Denominator: unique complaints where status in {10, 11, 15} OR reopen_count > 0
        # Numerator: unique complaints in denominator where reopen_count > 0
        # ------------------------------------------------------------------
        reopen_eligible = [
            r for r in rows if (r.status in CLOSED_OUTCOME_STATUSES) or (r.reopen_count > 0)
        ]
        ind5_denom = len(reopen_eligible)
        ind5_num = sum(1 for r in reopen_eligible if r.reopen_count > 0)
        ind5_sufficient = ind5_denom >= t
        ind5_val = round(ind5_num / ind5_denom * 100.0, 2) if ind5_sufficient else None
        p5 = round(_clamp(100.0 - ind5_val), 2) if ind5_val is not None else None
        ind5 = IndicatorMetric(
            key="reopening_rate",
            label="Reopening Rate",
            weight_pct=10,
            value=ind5_val,
            unit="%",
            numerator=float(ind5_num),
            denominator=ind5_denom,
            sample_count=ind5_denom,
            min_sample_threshold=t,
            is_sufficient=ind5_sufficient,
            normalized_score=p5,
            display_value=f"{ind5_val:.1f}%" if ind5_val is not None else f"N/A (n={ind5_denom})",
        )

        # ------------------------------------------------------------------
        # Indicator 6: Citizen Satisfaction (10%) — Valid ratings 1..5 only
        # ------------------------------------------------------------------
        eligible_closed = [r for r in rows if r.status in CLOSED_OUTCOME_STATUSES]
        valid_ratings: list[float] = []
        excluded_invalid_ratings = 0
        missing_closed_ratings = 0

        for r in rows:
            if r.citizen_rating is not None:
                if 1.0 <= r.citizen_rating <= 5.0:
                    valid_ratings.append(r.citizen_rating)
                else:
                    excluded_invalid_ratings += 1

        for r in eligible_closed:
            if r.citizen_rating is None or not (1.0 <= r.citizen_rating <= 5.0):
                missing_closed_ratings += 1

        ind6_denom = len(valid_ratings)
        eligible_closed_count = len(eligible_closed)
        response_rate_pct = (
            round(ind6_denom / eligible_closed_count * 100.0, 2)
            if eligible_closed_count > 0
            else None
        )
        ind6_sufficient = ind6_denom >= t
        ind6_val = round(sum(valid_ratings) / ind6_denom, 2) if ind6_sufficient else None
        p6 = (
            round(_clamp(((ind6_val - 1.0) / 4.0) * 100.0), 2)
            if ind6_val is not None
            else None
        )
        ind6 = IndicatorMetric(
            key="citizen_satisfaction",
            label="Citizen Satisfaction",
            weight_pct=10,
            value=ind6_val,
            unit="rating_1_to_5",
            numerator=round(sum(valid_ratings), 2) if ind6_denom > 0 else 0.0,
            denominator=ind6_denom,
            sample_count=ind6_denom,
            min_sample_threshold=t,
            is_sufficient=ind6_sufficient,
            normalized_score=p6,
            display_value=f"{ind6_val:.2f} / 5" if ind6_val is not None else f"N/A (n={ind6_denom})",
        )
        satisfaction_detail = SatisfactionDetail(
            average_rating=ind6_val,
            response_count=ind6_denom,
            eligible_closed_count=eligible_closed_count,
            response_rate_pct=response_rate_pct,
            missing_rating_count=missing_closed_ratings,
            excluded_invalid_rating_count=excluded_invalid_ratings,
        )

        # ------------------------------------------------------------------
        # Indicator 7: Workload Management (5%)
        # Acknowledgment SLA compliance of eligible active assigned cases
        # ------------------------------------------------------------------
        eligible_ack = 0
        compliant_ack = 0
        overdue_ack_breach = 0
        excluded_pending_within_sla = 0
        excluded_indeterminable = 0

        for r in active_assigned:
            is_acknowledged = (r.status == int(ComplaintStatus.IN_PROGRESS)) or (
                r.ack_sla_met is not None
            )
            if is_acknowledged:
                if r.ack_sla_met is True:
                    eligible_ack += 1
                    compliant_ack += 1
                elif r.ack_sla_met is False:
                    eligible_ack += 1
                elif r.acknowledged_at_utc is not None and r.ack_deadline_utc is not None:
                    eligible_ack += 1
                    if r.acknowledged_at_utc <= r.ack_deadline_utc:
                        compliant_ack += 1
                else:
                    excluded_indeterminable += 1
            else:
                # Pending acknowledgment (VerifiedAssigned, AcknowledgmentPending, Transferred, Reopened)
                if r.ack_deadline_utc is None:
                    excluded_indeterminable += 1
                elif r.ack_deadline_utc > as_of_utc:
                    excluded_pending_within_sla += 1
                else:
                    eligible_ack += 1
                    overdue_ack_breach += 1

        ind7_sufficient = eligible_ack >= t
        ind7_val = round(compliant_ack / eligible_ack * 100.0, 2) if ind7_sufficient else None
        p7 = round(_clamp(ind7_val), 2) if ind7_val is not None else None
        ind7 = IndicatorMetric(
            key="workload_management",
            label="Workload Management (Active Ack SLA)",
            weight_pct=5,
            value=ind7_val,
            unit="%",
            numerator=float(compliant_ack),
            denominator=eligible_ack,
            sample_count=eligible_ack,
            min_sample_threshold=t,
            is_sufficient=ind7_sufficient,
            normalized_score=p7,
            display_value=f"{ind7_val:.1f}%" if ind7_val is not None else f"N/A (n={eligible_ack})",
        )
        workload_detail = WorkloadDetail(
            eligible_active_ack_count=eligible_ack,
            compliant_ack_count=compliant_ack,
            overdue_ack_count=overdue_ack_breach,
            excluded_pending_within_sla_count=excluded_pending_within_sla,
            excluded_indeterminable_count=excluded_indeterminable,
            active_backlog_count=len(active_assigned),
            compliance_rate_pct=ind7_val,
        )

        # ------------------------------------------------------------------
        # Official Composite Score: S = sum(Wi * Pi) / 100
        # Only computed if ALL 7 indicators meet threshold; NEVER renormalize!
        # ------------------------------------------------------------------
        weighted_pairs = [
            (20, p1),
            (25, p2),
            (15, p3),
            (15, p4),
            (10, p5),
            (10, p6),
            (5, p7),
        ]
        covered = sum(1 for _, p in weighted_pairs if p is not None)
        if covered == 7:
            score_val = round(sum(w * p for w, p in weighted_pairs if p is not None) / 100.0, 2)
            composite = CompositeScoreResult(
                score=score_val,
                covered_indicators=7,
                total_indicators=7,
                is_sufficient_coverage=True,
                status_label="Valid (7/7 indicators)",
            )
        else:
            composite = CompositeScoreResult(
                score=None,
                covered_indicators=covered,
                total_indicators=7,
                is_sufficient_coverage=False,
                status_label=f"Insufficient Coverage ({covered}/7 indicators)",
            )

        bundle = SevenIndicatorsBundle(
            resolution_rate=ind1,
            on_time_resolution_rate=ind2,
            resolution_time=ind3,
            overdue_percentage=ind4,
            reopening_rate=ind5,
            citizen_satisfaction=ind6,
            workload_management=ind7,
            resolution_time_detail=res_time_detail,
            satisfaction_detail=satisfaction_detail,
            overdue_detail=overdue_detail,
            workload_detail=workload_detail,
        )
        return bundle, composite

    def _build_period_trends(
        self,
        rows: list[NormalizedComplaintRow],
        period_type: Literal["monthly", "quarterly"],
        as_of_utc: datetime,
    ) -> list[PeriodTrendBucket]:
        if not rows:
            return []

        grouped: dict[str, list[NormalizedComplaintRow]] = {}
        for r in rows:
            dt = r.created_at_utc
            if period_type == "monthly":
                label = f"{dt.year:04d}-{dt.month:02d}"
            else:
                quarter = ((dt.month - 1) // 3) + 1
                label = f"{dt.year:04d}-Q{quarter}"
            grouped.setdefault(label, []).append(r)

        buckets: list[PeriodTrendBucket] = []
        for label in sorted(grouped.keys()):
            bucket_rows = grouped[label]
            bundle, _ = self.compute_seven_indicators(bucket_rows, as_of_utc=as_of_utc)
            buckets.append(
                PeriodTrendBucket(
                    period_label=label,
                    period_type=period_type,
                    total_received=len(bucket_rows),
                    confirmed_or_upheld_count=sum(
                        1
                        for r in bucket_rows
                        if r.status
                        in (
                            int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
                            int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
                        )
                    ),
                    auto_closed_count=sum(
                        1
                        for r in bucket_rows
                        if r.status == int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE)
                    ),
                    cancelled_count=sum(
                        1
                        for r in bucket_rows
                        if r.status == int(ComplaintStatus.CANCELLED_OR_REJECTED)
                    ),
                    active_open_count=sum(
                        1 for r in bucket_rows if r.status in ACTIVE_ASSIGNED_STATUSES
                    ),
                    resolution_rate_pct=bundle.resolution_rate.value,
                    on_time_resolution_rate_pct=bundle.on_time_resolution_rate.value,
                    median_resolution_hours=bundle.resolution_time_detail.median_hours
                    if bundle.resolution_time.is_sufficient
                    else None,
                    p90_resolution_hours=bundle.resolution_time_detail.p90_hours
                    if bundle.resolution_time.is_sufficient
                    else None,
                    reopening_rate_pct=bundle.reopening_rate.value,
                )
            )
        return buckets

    def _build_department_summaries(
        self,
        rows: list[NormalizedComplaintRow],
        *,
        as_of_utc: datetime,
        department_filter_id: str | None,
    ) -> list[DepartmentPerformanceSummary]:
        # Support both synthetic IDs ("syn_dept_*") and real Mongo ObjectIds matched by name or ID
        summaries: list[DepartmentPerformanceSummary] = []

        # Map rows to departments cleanly by department_id or department_name
        for dept in DEPARTMENTS:
            dept_rows = [
                r
                for r in rows
                if r.assigned_department_id == dept.id
                or (r.assigned_department_name and r.assigned_department_name == dept.name)
            ]
            if department_filter_id is not None:
                matches_filter = (department_filter_id == dept.id) or any(
                    r.assigned_department_id == department_filter_id for r in dept_rows
                )
                if not matches_filter:
                    continue

            resolved_id = (
                dept_rows[0].assigned_department_id
                if dept_rows and dept_rows[0].assigned_department_id
                else dept.id
            )
            bundle, composite = self.compute_seven_indicators(dept_rows, as_of_utc=as_of_utc)
            summaries.append(
                DepartmentPerformanceSummary(
                    department_id=resolved_id,
                    department_name=dept.name,
                    department_code=dept.code,
                    total_complaints=len(dept_rows),
                    confirmed_or_upheld_count=sum(
                        1
                        for r in dept_rows
                        if r.status
                        in (
                            int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
                            int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
                        )
                    ),
                    auto_closed_count=sum(
                        1
                        for r in dept_rows
                        if r.status == int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE)
                    ),
                    cancelled_count=sum(
                        1
                        for r in dept_rows
                        if r.status == int(ComplaintStatus.CANCELLED_OR_REJECTED)
                    ),
                    active_assigned_count=sum(
                        1 for r in dept_rows if r.status in ACTIVE_ASSIGNED_STATUSES
                    ),
                    indicators=bundle,
                    composite_score=composite,
                )
            )

        # Include any non-catalog department ID if filtered directly on real Mongo ID not in static IDs
        if department_filter_id is not None and not summaries and rows:
            sample = rows[0]
            bundle, composite = self.compute_seven_indicators(rows, as_of_utc=as_of_utc)
            summaries.append(
                DepartmentPerformanceSummary(
                    department_id=department_filter_id,
                    department_name=sample.assigned_department_name or "Department",
                    department_code="DEPT",
                    total_complaints=len(rows),
                    confirmed_or_upheld_count=sum(
                        1
                        for r in rows
                        if r.status
                        in (
                            int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
                            int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
                        )
                    ),
                    auto_closed_count=sum(
                        1
                        for r in rows
                        if r.status == int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE)
                    ),
                    cancelled_count=sum(
                        1
                        for r in rows
                        if r.status == int(ComplaintStatus.CANCELLED_OR_REJECTED)
                    ),
                    active_assigned_count=sum(
                        1 for r in rows if r.status in ACTIVE_ASSIGNED_STATUSES
                    ),
                    indicators=bundle,
                    composite_score=composite,
                )
            )

        return summaries

    def _build_category_trends(
        self, rows: list[NormalizedComplaintRow], as_of_utc: datetime
    ) -> list[CategoryTrendSummary]:
        if not rows:
            return []

        cat_by_name = {c.name: c for c in CATEGORIES}
        grouped: dict[str, list[NormalizedComplaintRow]] = {}
        for r in rows:
            grouped.setdefault(r.category_name, []).append(r)

        items: list[CategoryTrendSummary] = []
        for cat_name, cat_rows in grouped.items():
            ref = cat_by_name.get(cat_name)
            first = cat_rows[0]
            bundle, _ = self.compute_seven_indicators(cat_rows, as_of_utc=as_of_utc)
            items.append(
                CategoryTrendSummary(
                    category_id=first.category_id,
                    category_name=cat_name,
                    department_id=ref.department_id if ref else (first.assigned_department_id or ""),
                    department_name=ref.department_name if ref else (first.assigned_department_name or "Unassigned"),
                    total_complaints=len(cat_rows),
                    confirmed_or_upheld_count=sum(
                        1
                        for r in cat_rows
                        if r.status
                        in (
                            int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
                            int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
                        )
                    ),
                    auto_closed_count=sum(
                        1
                        for r in cat_rows
                        if r.status == int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE)
                    ),
                    active_open_count=sum(
                        1 for r in cat_rows if r.status in ACTIVE_ASSIGNED_STATUSES
                    ),
                    median_resolution_hours=bundle.resolution_time_detail.median_hours
                    if bundle.resolution_time.is_sufficient
                    else None,
                )
            )

        items.sort(key=lambda x: (-x.total_complaints, x.category_name))
        return items

    def _build_status_distribution(
        self, rows: list[NormalizedComplaintRow]
    ) -> list[StatusDistributionItem]:
        total = len(rows)
        if total == 0:
            return []

        counts: dict[int, int] = {}
        for r in rows:
            counts[r.status] = counts.get(r.status, 0) + 1

        return [
            StatusDistributionItem(
                status_code=code,
                status_name=STATUS_NAMES.get(code, f"Status_{code}"),
                count=cnt,
                percentage=round(cnt / total * 100.0, 2),
            )
            for code, cnt in sorted(counts.items())
        ]

    def _build_sla_patterns(
        self, rows: list[NormalizedComplaintRow], as_of_utc: datetime
    ) -> list[SlaPatternRow]:
        if not rows:
            return []

        groups: list[tuple[str, list[NormalizedComplaintRow]]] = []
        for level in (4, 3, 2, 1):
            sub = [r for r in rows if r.official_priority == level]
            if sub:
                groups.append((f"Priority: {PRIORITY_NAMES[level]}", sub))

        no_transfer = [r for r in rows if r.transfer_count == 0]
        transferred = [r for r in rows if r.transfer_count > 0]
        if no_transfer:
            groups.append(("Transfers: 0", no_transfer))
        if transferred:
            groups.append(("Transfers: 1+", transferred))

        first_pass = [r for r in rows if r.reopen_count == 0]
        reopened = [r for r in rows if r.reopen_count > 0]
        if first_pass:
            groups.append(("Reopened: No", first_pass))
        if reopened:
            groups.append(("Reopened: Yes (1+)", reopened))

        pattern_rows: list[SlaPatternRow] = []
        for group_name, sub_rows in groups:
            bundle, _ = self.compute_seven_indicators(sub_rows, as_of_utc=as_of_utc)
            # Ack compliance across all rows in subgroup with determinable ack_sla_met
            ack_determinable = [r.ack_sla_met for r in sub_rows if r.ack_sla_met is not None]
            ack_elig = len(ack_determinable)
            ack_pct = (
                round(sum(1 for x in ack_determinable if x) / ack_elig * 100.0, 2)
                if ack_elig >= self.min_sample_threshold
                else None
            )
            pattern_rows.append(
                SlaPatternRow(
                    group_name=group_name,
                    total_cases=len(sub_rows),
                    ack_eligible_count=ack_elig,
                    ack_compliance_pct=ack_pct,
                    resolution_eligible_count=bundle.on_time_resolution_rate.denominator,
                    resolution_compliance_pct=bundle.on_time_resolution_rate.value,
                    median_resolution_hours=bundle.resolution_time_detail.median_hours
                    if bundle.resolution_time.is_sufficient
                    else None,
                    p90_resolution_hours=bundle.resolution_time_detail.p90_hours
                    if bundle.resolution_time.is_sufficient
                    else None,
                )
            )
        return pattern_rows

    def _build_area_summaries(
        self, rows: list[NormalizedComplaintRow]
    ) -> list[AreaAggregateSummary]:
        if not rows:
            return []

        grouped: dict[str, list[NormalizedComplaintRow]] = {}
        for r in rows:
            grouped.setdefault(r.approximate_area, []).append(r)

        areas: list[AreaAggregateSummary] = []
        for area_name, area_rows in grouped.items():
            cnt = len(area_rows)
            suppressed = cnt < self.min_sample_threshold
            areas.append(
                AreaAggregateSummary(
                    approximate_area=area_name,
                    total_complaints=0 if suppressed else cnt,
                    active_open_count=0
                    if suppressed
                    else sum(1 for r in area_rows if r.status in ACTIVE_ASSIGNED_STATUSES),
                    suppressed=suppressed,
                )
            )
        areas.sort(key=lambda a: (-a.total_complaints, a.approximate_area))
        return areas

    def generate_report(
        self,
        df: pd.DataFrame,
        *,
        is_synthetic: bool,
        source_dataset: str | None = None,
        dataset_version: str = "1.0.0",
        from_utc: datetime | None = None,
        to_utc: datetime | None = None,
        as_of_utc: datetime | None = None,
        department_id: str | None = None,
    ) -> DescriptiveAnalyticsReport:
        """
        Compute complete descriptive analytics report from a curated DataFrame.
        Enforces strict synthetic/real isolation, UTC bounds, and min_sample_threshold.
        """
        norm_from = _ensure_utc(from_utc) if from_utc is not None else None
        norm_to = _ensure_utc(to_utc) if to_utc is not None else None
        if norm_from is not None and norm_to is not None and norm_from > norm_to:
            raise ValueError("from_utc cannot be later than to_utc.")

        effective_as_of = (
            _ensure_utc(as_of_utc)
            if as_of_utc is not None
            else (norm_to if norm_to is not None else datetime.now(timezone.utc))
        )

        all_rows = self._normalize_dataframe(df, expected_is_synthetic=is_synthetic)

        # Apply UTC date & department filters
        filtered: list[NormalizedComplaintRow] = []
        for r in all_rows:
            if r.created_at_utc > effective_as_of:
                continue
            if norm_from is not None and r.created_at_utc < norm_from:
                continue
            if norm_to is not None and r.created_at_utc > norm_to:
                continue
            if department_id is not None:
                dept_def = DEPT_BY_ID.get(department_id)
                matches_id = r.assigned_department_id == department_id
                matches_name = dept_def is not None and r.assigned_department_name == dept_def.name
                if not (matches_id or matches_name):
                    continue
            filtered.append(r)

        overall_bundle, overall_composite = self.compute_seven_indicators(
            filtered, as_of_utc=effective_as_of
        )

        resolved_source = source_dataset or (
            filtered[0].source_dataset
            if filtered
            else ("synthetic_glassdesk" if is_synthetic else "glassdesk_real")
        )

        return DescriptiveAnalyticsReport(
            is_synthetic=is_synthetic,
            source_dataset=resolved_source,
            dataset_version=dataset_version,
            schema_version="1.0.0",
            generated_at_utc=datetime.now(timezone.utc),
            as_of_utc=effective_as_of,
            from_utc=norm_from,
            to_utc=norm_to,
            department_filter_id=department_id,
            min_sample_threshold=self.min_sample_threshold,
            total_records_evaluated=len(filtered),
            overall_indicators=overall_bundle,
            overall_composite_score=overall_composite,
            departments=self._build_department_summaries(
                filtered,
                as_of_utc=effective_as_of,
                department_filter_id=department_id,
            ),
            monthly_trends=self._build_period_trends(filtered, "monthly", effective_as_of),
            quarterly_trends=self._build_period_trends(filtered, "quarterly", effective_as_of),
            category_trends=self._build_category_trends(filtered, effective_as_of),
            status_distribution=self._build_status_distribution(filtered),
            sla_patterns=self._build_sla_patterns(filtered, effective_as_of),
            area_summaries=self._build_area_summaries(filtered),
        )