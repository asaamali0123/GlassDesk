from __future__ import annotations

import logging
from dataclasses import dataclass, field
from datetime import datetime
from typing import Any

from app.schemas.extraction import (
    AnonymizedComplaintExtract,
    AnonymizedLifecycleEvent,
    AnonymizedSlaPeriod,
)

logger = logging.getLogger(__name__)


@dataclass
class DepartmentStay:
    """Historical dwell record for active operational time spent in a specific department."""

    department_id: str | None
    department_name: str | None
    entered_at_utc: datetime
    exited_at_utc: datetime | None = None
    acknowledged_at_utc: datetime | None = None
    dwell_duration_hours: float | None = None
    was_transferred: bool = False
    was_resolved: bool = False


@dataclass
class ReconstructedComplaintHistory:
    """Analytical reconstructed lifecycle for a single complaint."""

    public_complaint_id: str
    is_valid_chronology: bool = True
    validation_warnings: list[str] = field(default_factory=list)

    # Reconstructed metrics (None if unknown / unsupported / invalid; distinct from 0.0)
    intake_verification_delay_hours: float | None = None
    initial_ack_delay_hours: float | None = None
    final_resolution_duration_hours: float | None = None
    total_lifecycle_hours: float | None = None

    # Transfer & rework history
    transfer_count: int = 0
    department_hops: list[str] = field(default_factory=list)
    department_stays: list[DepartmentStay] = field(default_factory=list)
    reopen_count: int = 0
    dispute_count: int = 0

    # Reconstructed SLA performance
    ack_sla_met_count: int = 0
    ack_sla_breach_count: int = 0
    resolution_sla_met_count: int = 0
    resolution_sla_breach_count: int = 0


class EventReconstructor:
    """
    Reconstructs chronological complaint lifecycle histories, department dwell times,
    multi-hop transfer chains, and SLA cycle outcomes from extracted operational data.
    Never fabricates missing events or timestamps.
    """

    @staticmethod
    def reconstruct_complaint(
        complaint: AnonymizedComplaintExtract,
    ) -> ReconstructedComplaintHistory:
        history = ReconstructedComplaintHistory(
            public_complaint_id=complaint.public_complaint_id,
            transfer_count=complaint.transfer_count,
            reopen_count=complaint.reopen_count,
        )

        raw_events = complaint.events or []

        # 1. C2: Chronology validation BEFORE any sorting or normalization
        EventReconstructor._validate_source_chronology(complaint, raw_events, history)

        # Safe chronological sort for subsequent deterministic traversal
        events = sorted(raw_events, key=lambda e: e.timestamp_utc)

        # 2. Intake & Verification Delay (assigned_at_utc - created_at_utc)
        if complaint.assigned_at_utc and complaint.created_at_utc:
            diff_sec = (complaint.assigned_at_utc - complaint.created_at_utc).total_seconds()
            diff_hours = diff_sec / 3600.0
            if diff_hours >= 0:
                history.intake_verification_delay_hours = round(diff_hours, 2)
            else:
                history.is_valid_chronology = False
                history.validation_warnings.append(
                    f"assigned_at_utc ({complaint.assigned_at_utc.isoformat()}) is earlier than "
                    f"created_at_utc ({complaint.created_at_utc.isoformat()})."
                )

        # 3. Initial Acknowledgment Delay (first acknowledgment - assigned_at_utc)
        first_ack_event = next(
            (e for e in events if e.action_type == "Department Acknowledgment"),
            None,
        )
        if first_ack_event and complaint.assigned_at_utc:
            ack_sec = (first_ack_event.timestamp_utc - complaint.assigned_at_utc).total_seconds()
            ack_diff = ack_sec / 3600.0
            if ack_diff >= 0:
                history.initial_ack_delay_hours = round(ack_diff, 2)
            else:
                history.is_valid_chronology = False
                history.validation_warnings.append(
                    f"first acknowledgment ({first_ack_event.timestamp_utc.isoformat()}) is earlier than "
                    f"assigned_at_utc ({complaint.assigned_at_utc.isoformat()})."
                )

        # 4. Total Lifecycle and Resolution Durations
        if complaint.closed_at_utc and complaint.created_at_utc:
            tot_sec = (complaint.closed_at_utc - complaint.created_at_utc).total_seconds()
            tot_diff = tot_sec / 3600.0
            if tot_diff >= 0:
                history.total_lifecycle_hours = round(tot_diff, 2)
            else:
                history.is_valid_chronology = False
                history.validation_warnings.append(
                    f"closed_at_utc ({complaint.closed_at_utc.isoformat()}) is earlier than "
                    f"created_at_utc ({complaint.created_at_utc.isoformat()})."
                )

        if complaint.resolution_submitted_at_utc and complaint.assigned_at_utc:
            res_sec = (complaint.resolution_submitted_at_utc - complaint.assigned_at_utc).total_seconds()
            res_diff = res_sec / 3600.0
            if res_diff >= 0:
                history.final_resolution_duration_hours = round(res_diff, 2)
            else:
                history.is_valid_chronology = False
                history.validation_warnings.append(
                    f"resolution_submitted_at_utc ({complaint.resolution_submitted_at_utc.isoformat()}) "
                    f"is earlier than assigned_at_utc ({complaint.assigned_at_utc.isoformat()})."
                )

        # 5. C1 & Mandatory #1/#2: Department Transfer Routing, Dwell Times, and Reopen Splitting
        EventReconstructor._reconstruct_department_stays(complaint, events, history)

        # 6. Reopen & Dispute Counts from Timeline Events
        history.dispute_count = sum(
            1 for e in events if e.action_type == "Resolution Disputed"
        )
        approved_reopens = sum(
            1
            for e in events
            if e.action_type in ("Reopening Approved", "Dispute Approved (Reopened for Rework)")
        )
        if approved_reopens > history.reopen_count:
            history.reopen_count = approved_reopens

        # 7. SLA Outcome Aggregations
        EventReconstructor._summarize_sla_periods(complaint.sla_periods, history)

        return history

    @staticmethod
    def _validate_source_chronology(
        complaint: AnonymizedComplaintExtract,
        raw_events: list[AnonymizedLifecycleEvent],
        history: ReconstructedComplaintHistory,
    ) -> None:
        if not raw_events:
            history.validation_warnings.append("Complaint contains zero lifecycle events.")
            return

        # Check non-decreasing event timestamps directly on raw source order
        for i in range(1, len(raw_events)):
            prev_ev = raw_events[i - 1]
            curr_ev = raw_events[i]
            if curr_ev.timestamp_utc < prev_ev.timestamp_utc:
                history.is_valid_chronology = False
                history.validation_warnings.append(
                    f"Out-of-order source events detected: event {i-1} ('{prev_ev.action_type}' at {prev_ev.timestamp_utc.isoformat()}) "
                    f"is later than event {i} ('{curr_ev.action_type}' at {curr_ev.timestamp_utc.isoformat()})."
                )

        # First event timestamp should match created_at_utc within tolerance
        if abs((raw_events[0].timestamp_utc - complaint.created_at_utc).total_seconds()) > 2.0:
            history.validation_warnings.append(
                f"Initial event timestamp ({raw_events[0].timestamp_utc.isoformat()}) does not match "
                f"created_at_utc ({complaint.created_at_utc.isoformat()})."
            )

    @staticmethod
    def _reconstruct_department_stays(
        complaint: AnonymizedComplaintExtract,
        events: list[AnonymizedLifecycleEvent],
        history: ReconstructedComplaintHistory,
    ) -> None:
        stays: list[DepartmentStay] = []
        hops: list[str] = []

        # C1: Identify originating department accurately from Cycle 0 SLA or first transfer
        initial_dept_id, initial_dept_name = EventReconstructor._resolve_originating_department(
            complaint, events
        )

        current_stay: DepartmentStay | None = None
        is_reopened_awaiting_ack = False

        for ev in events:
            # 1. Verification & Routing starts initial department stay
            if ev.action_type == "Verification & Routing":
                current_stay = DepartmentStay(
                    department_id=initial_dept_id,
                    department_name=initial_dept_name,
                    entered_at_utc=ev.timestamp_utc,
                )
                if initial_dept_name:
                    hops.append(initial_dept_name)

            # 2. Acknowledgment stamps acknowledged_at_utc (or starts post-reopen stay)
            elif ev.action_type == "Department Acknowledgment":
                if is_reopened_awaiting_ack:
                    # Mandatory #2: Post-reopen stay starts at department re-acknowledgment
                    current_stay = DepartmentStay(
                        department_id=complaint.assigned_department_id,
                        department_name=complaint.assigned_department_name,
                        entered_at_utc=ev.timestamp_utc,
                        acknowledged_at_utc=ev.timestamp_utc,
                    )
                    is_reopened_awaiting_ack = False
                elif current_stay:
                    current_stay.acknowledged_at_utc = ev.timestamp_utc

            # 3. Mandatory #1: Transfer closes source department stay at transfer event
            elif ev.action_type == "Department Transfer":
                if current_stay:
                    current_stay.exited_at_utc = ev.timestamp_utc
                    current_stay.was_transferred = True
                    dwell_sec = (ev.timestamp_utc - current_stay.entered_at_utc).total_seconds()
                    dwell = dwell_sec / 3600.0
                    current_stay.dwell_duration_hours = round(dwell, 2) if dwell >= 0 else None
                    stays.append(current_stay)

                dest_id = ev.to_department_id or complaint.assigned_department_id
                dest_name = ev.to_department_name or complaint.assigned_department_name
                current_stay = DepartmentStay(
                    department_id=dest_id,
                    department_name=dest_name,
                    entered_at_utc=ev.timestamp_utc,
                    acknowledged_at_utc=None,
                )
                if dest_name and (not hops or hops[-1] != dest_name):
                    hops.append(dest_name)

            # 4. Mandatory #2: Resolution closes stay; citizen review window is excluded from dwell time
            elif ev.action_type == "Resolution Submitted":
                if current_stay:
                    current_stay.exited_at_utc = ev.timestamp_utc
                    current_stay.was_resolved = True
                    dwell_sec = (ev.timestamp_utc - current_stay.entered_at_utc).total_seconds()
                    dwell = dwell_sec / 3600.0
                    current_stay.dwell_duration_hours = round(dwell, 2) if dwell >= 0 else None
                    stays.append(current_stay)
                    current_stay = None

            # 5. Mandatory #2: Reopening approval flags supervisor rework; waiting for re-ack
            elif ev.action_type in ("Reopening Approved", "Dispute Approved (Reopened for Rework)"):
                is_reopened_awaiting_ack = True

        # Append any unclosed active stay (e.g., in-flight active case)
        if current_stay and current_stay not in stays:
            stays.append(current_stay)

        history.department_stays = stays
        history.department_hops = hops

    @staticmethod
    def _resolve_originating_department(
        complaint: AnonymizedComplaintExtract,
        events: list[AnonymizedLifecycleEvent],
    ) -> tuple[str | None, str | None]:
        """
        C1: Resolve initial department using Cycle 0 SLA period or first transfer event
        from-department, avoiding override by final assigned department.
        """
        # A. Inspect Cycle 0 SLA period
        for p in complaint.sla_periods or []:
            if p.cycle_number == 0 and p.department_name:
                return p.department_id, p.department_name

        # B. Inspect first transfer event
        for ev in events:
            if ev.action_type == "Department Transfer" and ev.from_department_name:
                return ev.from_department_id, ev.from_department_name

        # C. Fallback: complaint level if no transfers ever occurred
        return complaint.assigned_department_id, complaint.assigned_department_name

    @staticmethod
    def _summarize_sla_periods(
        sla_periods: list[AnonymizedSlaPeriod],
        history: ReconstructedComplaintHistory,
    ) -> None:
        for p in sla_periods:
            if p.period_type == "Acknowledgment":
                if p.met_sla is True or p.outcome in ("Met", "TransferredOnTime"):
                    history.ack_sla_met_count += 1
                elif p.met_sla is False or p.outcome in ("Breached", "TransferredOverdue"):
                    history.ack_sla_breach_count += 1
            elif p.period_type == "Resolution":
                if p.met_sla is True or p.outcome in ("Met", "ClosedOnReopen"):
                    history.resolution_sla_met_count += 1
                elif p.met_sla is False or p.outcome in ("Breached", "BreachedBeforeReopen"):
                    history.resolution_sla_breach_count += 1