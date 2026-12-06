from __future__ import annotations

import argparse
import json
import random
from collections import Counter
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

import pandas as pd

from app.core.config import get_settings
from app.data.synthetic_catalog import (
    ACTIVE_SLA_POLICY,
    CATEGORIES_BY_DEPT_CODE,
    CLOSED_OUTCOME_STATUSES,
    DEPT_BY_CODE,
    LAHORE_APPROXIMATE_AREAS,
    MONSOON_AREA_WEIGHTS,
    PROHIBITED_PII_KEYS,
    PUBLIC_ID_ALPHABET,
    SLA_TARGETS_HOURS,
    ActionTypes,
    CategoryDef,
    ComplaintStatus,
    DepartmentDef,
    PriorityLevel,
    UserRole,
    build_category_extracts,
    build_department_extracts,
)
from app.schemas.extraction import AnonymizedLifecycleEvent, AnonymizedSlaPeriod
from app.schemas.synthetic import (
    SCENARIO_NAMES,
    SyntheticComplaintRecord,
    SyntheticDatasetBundle,
    SyntheticDatasetManifest,
    SyntheticGeneratorConfig,
)


def _allocate_counts(total: int, weights: dict[str, float]) -> dict[str, int]:
    """Largest-remainder (Hamilton) allocation so counts sum exactly to total."""
    if total == 0:
        return {k: 0 for k in weights}

    raw = {k: total * w for k, w in weights.items()}
    floored = {k: int(v) for k, v in raw.items()}
    remainder = total - sum(floored.values())

    if remainder > 0:
        ranked = sorted(
            weights.keys(),
            key=lambda k: (raw[k] - floored[k], weights[k], k),
            reverse=True,
        )
        for key in ranked[:remainder]:
            floored[key] += 1

    return floored


def _deterministic_period_id(rng: random.Random) -> str:
    return f"{rng.getrandbits(128):032x}"


def _generate_public_id(
    rng: random.Random, created_at_utc: datetime, seen_ids: set[str]
) -> str:
    date_part = created_at_utc.strftime("%Y%m%d")
    while True:
        suffix = "".join(rng.choice(PUBLIC_ID_ALPHABET) for _ in range(4))
        candidate = f"GD-{date_part}-{suffix}"
        if candidate not in seen_ids:
            seen_ids.add(candidate)
            return candidate


def _sample_created_timestamp(
    rng: random.Random,
    scenario: str,
    start_utc: datetime,
    effective_end_utc: datetime,
) -> datetime:
    total_seconds = int((effective_end_utc - start_utc).total_seconds())
    if total_seconds <= 60:
        return start_utc

    if scenario == "monsoon_surge":
        monsoon_spans: list[tuple[datetime, datetime]] = []
        for year in range(start_utc.year, effective_end_utc.year + 1):
            m_start = max(start_utc, datetime(year, 7, 1, 0, 0, 0, tzinfo=timezone.utc))
            m_end = min(
                effective_end_utc,
                datetime(year, 10, 1, 0, 0, 0, tzinfo=timezone.utc),
            )
            if m_end > m_start + timedelta(days=3):
                monsoon_spans.append((m_start, m_end))
        if monsoon_spans:
            span_start, span_end = rng.choice(monsoon_spans)
            buffered_end = max(span_start + timedelta(minutes=1), span_end - timedelta(days=2))
            offset = rng.randint(0, max(1, int((buffered_end - span_start).total_seconds()) - 1))
            return span_start + timedelta(seconds=offset)

    if scenario == "open_in_flight":
        window_days = min(14, max(1, total_seconds // 86400))
        low_bound = max(start_utc, effective_end_utc - timedelta(days=window_days))
        span_sec = max(60, int((effective_end_utc - low_bound).total_seconds()))
        return low_bound + timedelta(seconds=rng.randint(0, span_sec - 1))

    buffer_days = {
        "seven_day_auto_closure": 35,
        "disputed_rework": 55,
        "multi_hop_transfer": 35,
        "baseline_resolved": 28,
    }.get(scenario, 2)

    buffered_end = effective_end_utc - timedelta(days=buffer_days)
    if buffered_end <= start_utc + timedelta(hours=1):
        buffered_end = effective_end_utc

    span_sec = max(1, int((buffered_end - start_utc).total_seconds()))
    return start_utc + timedelta(seconds=rng.randint(0, span_sec - 1))


def _pick_duration_hours(
    rng: random.Random, target_hours: int, breach_probability: float
) -> timedelta:
    will_breach = rng.random() < breach_probability
    if will_breach:
        factor = rng.uniform(1.05, 1.85)
    else:
        factor = rng.uniform(0.18, 0.92)
    minutes = max(15, int(round(target_hours * factor * 60)))
    return timedelta(minutes=minutes)


def _close_open_sla_period(
    periods: list[AnonymizedSlaPeriod],
    period_type: str,
    completed_at: datetime,
    met_outcome: str = "Met",
    breached_outcome: str = "Breached",
) -> bool:
    for period in reversed(periods):
        if period.period_type == period_type and period.completed_at_utc is None:
            met = completed_at <= period.deadline_utc
            period.completed_at_utc = completed_at
            period.met_sla = met
            period.outcome = met_outcome if met else breached_outcome
            return met
    return True


def _apply_overdue_flags(
    periods: list[AnonymizedSlaPeriod],
    as_of_utc: datetime,
) -> None:
    for period in periods:
        if period.completed_at_utc is None and period.deadline_utc <= as_of_utc:
            flag_time = min(as_of_utc, period.deadline_utc + timedelta(minutes=15))
            period.overdue_flagged_at_utc = flag_time


def _choose_rating(
    rng: random.Random,
    ack_met: bool | None,
    res_met: bool | None,
    reopen_count: int,
    status: int,
) -> int:
    if reopen_count > 0 or res_met is False:
        weights = (0.18, 0.28, 0.30, 0.16, 0.08)
    elif status == int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE):
        weights = (0.08, 0.12, 0.32, 0.30, 0.18)
    elif ack_met and res_met:
        weights = (0.02, 0.05, 0.16, 0.37, 0.40)
    else:
        weights = (0.05, 0.10, 0.25, 0.35, 0.25)
    return rng.choices([1, 2, 3, 4, 5], weights=weights, k=1)[0]


def _simulate_complaint(
    rng: random.Random,
    scenario: str,
    category: CategoryDef,
    config: SyntheticGeneratorConfig,
    seen_ids: set[str],
) -> SyntheticComplaintRecord:
    as_of_utc = config.as_of_utc or config.end_utc
    effective_end_utc = min(config.end_utc, as_of_utc)
    created_at = _sample_created_timestamp(rng, scenario, config.start_utc, effective_end_utc)
    public_id = _generate_public_id(rng, created_at, seen_ids)

    if scenario == "monsoon_surge":
        area = rng.choices(LAHORE_APPROXIMATE_AREAS, weights=MONSOON_AREA_WEIGHTS, k=1)[0]
    else:
        area = rng.choice(LAHORE_APPROXIMATE_AREAS)

    priority_levels = [1, 2, 3, 4]
    priority_weights = [config.priority_weights[lvl] for lvl in priority_levels]
    chosen_priority = rng.choices(priority_levels, weights=priority_weights, k=1)[0]
    if scenario == "monsoon_surge" and chosen_priority == int(PriorityLevel.LOW) and rng.random() < 0.5:
        chosen_priority = int(PriorityLevel.HIGH)

    citizen_urgency = min(3, max(1, chosen_priority if chosen_priority <= 3 else 3))
    if rng.random() < 0.25:
        citizen_urgency = rng.choice([1, 2, 3])

    citizen_ev_count = 1 if rng.random() < 0.45 else 0
    dept_op_ev_count = 0
    res_ev_count = 0

    events: list[AnonymizedLifecycleEvent] = [
        AnonymizedLifecycleEvent(
            action_type=ActionTypes.SUBMISSION,
            actor_role=int(UserRole.CITIZEN),
            from_status=None,
            to_status=int(ComplaintStatus.SUBMITTED),
            timestamp_utc=created_at,
        )
    ]
    sla_periods: list[AnonymizedSlaPeriod] = []

    status = int(ComplaintStatus.SUBMITTED)
    assigned_dept_id: str | None = None
    assigned_dept_name: str | None = None
    official_priority: int | None = None
    assigned_at: datetime | None = None
    acknowledged_at: datetime | None = None
    res_submitted_at: datetime | None = None
    review_deadline: datetime | None = None
    closed_at: datetime | None = None
    disputed_at: datetime | None = None
    sup_decision_at: datetime | None = None
    reopen_requested_at: datetime | None = None
    reopened_at: datetime | None = None
    updated_at: datetime | None = None

    ack_sla_started: datetime | None = None
    ack_deadline: datetime | None = None
    ack_sla_met: bool | None = None
    res_sla_started: datetime | None = None
    res_sla_deadline: datetime | None = None
    res_sla_stopped: datetime | None = None
    res_sla_met: bool | None = None
    sla_policy_ver: int | None = None

    transfer_count = 0
    reopen_count = 0

    in_flight_target = (
        rng.choices(
            ["submitted", "verified", "transferred", "in_progress", "awaiting_review", "disputed"],
            weights=(0.15, 0.20, 0.15, 0.30, 0.12, 0.08),
            k=1,
        )[0]
        if scenario == "open_in_flight"
        else None
    )

    current_ts = created_at

    # 1. Verification & Routing
    if in_flight_target != "submitted":
        ver_delay = timedelta(minutes=rng.randint(20, 360))
        candidate_ts = current_ts + ver_delay
        if candidate_ts <= as_of_utc:
            current_ts = candidate_ts
            official_priority = chosen_priority
            assigned_dept_id = category.department_id
            assigned_dept_name = category.department_name
            assigned_at = current_ts
            sla_policy_ver = ACTIVE_SLA_POLICY.version

            ack_hours, res_hours = SLA_TARGETS_HOURS[official_priority]
            ack_sla_started = current_ts
            ack_deadline = current_ts + timedelta(hours=ack_hours)
            res_sla_started = current_ts
            res_sla_deadline = current_ts + timedelta(hours=res_hours)

            sla_periods.extend(
                [
                    AnonymizedSlaPeriod(
                        period_id=_deterministic_period_id(rng),
                        cycle_number=0,
                        period_type="Acknowledgment",
                        trigger_action=ActionTypes.VERIFICATION_AND_ROUTING,
                        department_id=assigned_dept_id,
                        department_name=assigned_dept_name,
                        priority=official_priority,
                        target_hours=ack_hours,
                        policy_version=ACTIVE_SLA_POLICY.version,
                        started_at_utc=current_ts,
                        deadline_utc=ack_deadline,
                    ),
                    AnonymizedSlaPeriod(
                        period_id=_deterministic_period_id(rng),
                        cycle_number=0,
                        period_type="Resolution",
                        trigger_action=ActionTypes.VERIFICATION_AND_ROUTING,
                        department_id=assigned_dept_id,
                        department_name=assigned_dept_name,
                        priority=official_priority,
                        target_hours=res_hours,
                        policy_version=ACTIVE_SLA_POLICY.version,
                        started_at_utc=current_ts,
                        deadline_utc=res_sla_deadline,
                    ),
                ]
            )
            events.append(
                AnonymizedLifecycleEvent(
                    action_type=ActionTypes.VERIFICATION_AND_ROUTING,
                    actor_role=int(UserRole.VERIFICATION_OFFICER),
                    from_status=status,
                    to_status=int(ComplaintStatus.VERIFIED_ASSIGNED),
                    timestamp_utc=current_ts,
                )
            )
            status = int(ComplaintStatus.VERIFIED_ASSIGNED)
            updated_at = current_ts

    ack_breach_prob = 0.36 if scenario in ("monsoon_surge", "multi_hop_transfer") else 0.18
    res_breach_prob = 0.38 if scenario in ("monsoon_surge", "multi_hop_transfer") else 0.20

    def _do_ack(ts_limit: datetime) -> bool:
        nonlocal current_ts, status, acknowledged_at, ack_sla_met, updated_at
        assert official_priority is not None and ack_deadline is not None
        ack_hours, _ = SLA_TARGETS_HOURS[official_priority]
        ack_dur = _pick_duration_hours(rng, ack_hours, ack_breach_prob)
        candidate = current_ts + ack_dur
        if candidate > ts_limit:
            return False
        current_ts = candidate
        met = _close_open_sla_period(sla_periods, "Acknowledgment", current_ts)
        events.append(
            AnonymizedLifecycleEvent(
                action_type=ActionTypes.DEPARTMENT_ACKNOWLEDGMENT,
                actor_role=int(UserRole.DEPARTMENT_OFFICER),
                from_status=status,
                to_status=int(ComplaintStatus.IN_PROGRESS),
                timestamp_utc=current_ts,
            )
        )
        status = int(ComplaintStatus.IN_PROGRESS)
        acknowledged_at = current_ts
        ack_sla_met = met
        updated_at = current_ts
        return True

    def _do_transfer(dest_dept: DepartmentDef, ts_limit: datetime) -> bool:
        nonlocal current_ts, status, assigned_dept_id, assigned_dept_name
        nonlocal transfer_count, acknowledged_at, ack_sla_started, ack_deadline, ack_sla_met, updated_at
        assert official_priority is not None and assigned_dept_id is not None
        ack_hours, _ = SLA_TARGETS_HOURS[official_priority]
        step_delay = timedelta(minutes=rng.randint(30, max(45, ack_hours * 45)))
        candidate = current_ts + step_delay
        if candidate > ts_limit:
            return False
        current_ts = candidate
        prev_ack = acknowledged_at
        prev_dept_id = assigned_dept_id
        prev_dept_name = assigned_dept_name

        _close_open_sla_period(
            sla_periods,
            "Acknowledgment",
            current_ts,
            met_outcome="TransferredOnTime",
            breached_outcome="TransferredOverdue",
        )
        next_ack_cycle = sum(1 for p in sla_periods if p.period_type == "Acknowledgment")
        new_ack_deadline = current_ts + timedelta(hours=ack_hours)
        sla_periods.append(
            AnonymizedSlaPeriod(
                period_id=_deterministic_period_id(rng),
                cycle_number=next_ack_cycle,
                period_type="Acknowledgment",
                trigger_action=ActionTypes.DEPARTMENT_TRANSFER,
                department_id=dest_dept.id,
                department_name=dest_dept.name,
                priority=official_priority,
                target_hours=ack_hours,
                policy_version=ACTIVE_SLA_POLICY.version,
                started_at_utc=current_ts,
                deadline_utc=new_ack_deadline,
            )
        )
        events.append(
            AnonymizedLifecycleEvent(
                action_type=ActionTypes.DEPARTMENT_TRANSFER,
                actor_role=int(UserRole.DEPARTMENT_OFFICER),
                from_status=status,
                to_status=int(ComplaintStatus.TRANSFERRED),
                from_department_id=prev_dept_id,
                from_department_name=prev_dept_name,
                to_department_id=dest_dept.id,
                to_department_name=dest_dept.name,
                previous_acknowledged_at_utc=prev_ack,
                timestamp_utc=current_ts,
            )
        )
        status = int(ComplaintStatus.TRANSFERRED)
        assigned_dept_id = dest_dept.id
        assigned_dept_name = dest_dept.name
        transfer_count += 1
        acknowledged_at = None
        ack_sla_started = current_ts
        ack_deadline = new_ack_deadline
        ack_sla_met = None
        updated_at = current_ts
        return True

    def _do_resolution(ts_limit: datetime) -> bool:
        nonlocal current_ts, status, res_submitted_at, review_deadline
        nonlocal res_sla_stopped, res_sla_met, res_ev_count, dept_op_ev_count, updated_at
        assert official_priority is not None and res_sla_started is not None
        _, res_hours = SLA_TARGETS_HOURS[official_priority]

        if rng.random() < 0.45:
            prog_ts = current_ts + timedelta(minutes=rng.randint(30, 180))
            if prog_ts < ts_limit:
                current_ts = prog_ts
                events.append(
                    AnonymizedLifecycleEvent(
                        action_type=ActionTypes.PROGRESS_UPDATE,
                        actor_role=int(UserRole.DEPARTMENT_OFFICER),
                        from_status=int(ComplaintStatus.IN_PROGRESS),
                        to_status=int(ComplaintStatus.IN_PROGRESS),
                        timestamp_utc=current_ts,
                    )
                )
                if rng.random() < 0.4:
                    dept_op_ev_count += 1
                updated_at = current_ts

        target_res_dur = _pick_duration_hours(rng, res_hours, res_breach_prob)
        min_res_ts = current_ts + timedelta(minutes=30)
        candidate = max(min_res_ts, res_sla_started + target_res_dur)
        if candidate > ts_limit:
            return False

        current_ts = candidate
        res_ev_count += 1
        met = _close_open_sla_period(sla_periods, "Resolution", current_ts)
        deadline_7d = current_ts + timedelta(days=7)
        events.append(
            AnonymizedLifecycleEvent(
                action_type=ActionTypes.RESOLUTION_SUBMITTED,
                actor_role=int(UserRole.DEPARTMENT_OFFICER),
                from_status=int(ComplaintStatus.IN_PROGRESS),
                to_status=int(ComplaintStatus.AWAITING_CITIZEN_REVIEW),
                timestamp_utc=current_ts,
            )
        )
        status = int(ComplaintStatus.AWAITING_CITIZEN_REVIEW)
        res_submitted_at = current_ts
        review_deadline = deadline_7d
        res_sla_stopped = current_ts
        res_sla_met = met
        updated_at = current_ts
        return True

    # 2. Routing & Transfers
    if status == int(ComplaintStatus.VERIFIED_ASSIGNED) and in_flight_target != "verified":
        if scenario == "multi_hop_transfer":
            num_hops = rng.choice([2, 3])
            for hop_idx in range(num_hops):
                if hop_idx == 0 and rng.random() < 0.35:
                    pass
                else:
                    if not _do_ack(as_of_utc):
                        break
                other_depts = [d for d in DEPT_BY_CODE.values() if d.id != assigned_dept_id]
                dest = rng.choice(other_depts)
                if not _do_transfer(dest, as_of_utc):
                    break
            if status == int(ComplaintStatus.TRANSFERRED):
                _do_ack(as_of_utc)
        elif in_flight_target == "transferred":
            other_depts = [d for d in DEPT_BY_CODE.values() if d.id != assigned_dept_id]
            _do_transfer(rng.choice(other_depts), as_of_utc)
        else:
            _do_ack(as_of_utc)

    # 3. Resolution & Review
    if status == int(ComplaintStatus.IN_PROGRESS) and in_flight_target != "in_progress":
        if _do_resolution(as_of_utc) and in_flight_target != "awaiting_review":
            if scenario == "seven_day_auto_closure":
                assert review_deadline is not None
                auto_ts = review_deadline + timedelta(minutes=rng.randint(1, 20))
                if auto_ts <= as_of_utc:
                    current_ts = auto_ts
                    events.append(
                        AnonymizedLifecycleEvent(
                            action_type=ActionTypes.AUTO_CLOSED_NO_RESPONSE,
                            actor_role=int(UserRole.ADMINISTRATOR),
                            from_status=status,
                            to_status=int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE),
                            timestamp_utc=current_ts,
                        )
                    )
                    status = int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE)
                    closed_at = current_ts
                    updated_at = current_ts
            elif scenario == "disputed_rework":
                disp_ts = current_ts + timedelta(hours=rng.randint(2, 96))
                if disp_ts <= as_of_utc and (review_deadline is None or disp_ts <= review_deadline):
                    current_ts = disp_ts
                    events.append(
                        AnonymizedLifecycleEvent(
                            action_type=ActionTypes.RESOLUTION_DISPUTED,
                            actor_role=int(UserRole.CITIZEN),
                            from_status=status,
                            to_status=int(ComplaintStatus.DISPUTED),
                            timestamp_utc=current_ts,
                        )
                    )
                    status = int(ComplaintStatus.DISPUTED)
                    disputed_at = current_ts
                    updated_at = current_ts

                    if in_flight_target != "disputed":
                        sup_ts = current_ts + timedelta(hours=rng.randint(2, 48))
                        if sup_ts <= as_of_utc:
                            current_ts = sup_ts
                            sup_decision_at = current_ts
                            if rng.random() < 0.85:
                                assert official_priority is not None
                                for open_p in sla_periods:
                                    if open_p.completed_at_utc is None:
                                        on_time = current_ts <= open_p.deadline_utc
                                        open_p.completed_at_utc = current_ts
                                        open_p.met_sla = on_time
                                        open_p.outcome = (
                                            "ClosedOnReopen" if on_time else "BreachedBeforeReopen"
                                        )
                                next_cycle = max(
                                    sum(1 for p in sla_periods if p.period_type == "Acknowledgment"),
                                    sum(1 for p in sla_periods if p.period_type == "Resolution"),
                                )
                                ack_h, res_h = SLA_TARGETS_HOURS[official_priority]
                                new_ack_dl = current_ts + timedelta(hours=ack_h)
                                new_res_dl = current_ts + timedelta(hours=res_h)
                                sla_periods.extend(
                                    [
                                        AnonymizedSlaPeriod(
                                            period_id=_deterministic_period_id(rng),
                                            cycle_number=next_cycle,
                                            period_type="Acknowledgment",
                                            trigger_action=ActionTypes.DISPUTE_APPROVED_REOPEN,
                                            department_id=assigned_dept_id,
                                            department_name=assigned_dept_name,
                                            priority=official_priority,
                                            target_hours=ack_h,
                                            policy_version=ACTIVE_SLA_POLICY.version,
                                            started_at_utc=current_ts,
                                            deadline_utc=new_ack_dl,
                                        ),
                                        AnonymizedSlaPeriod(
                                            period_id=_deterministic_period_id(rng),
                                            cycle_number=next_cycle,
                                            period_type="Resolution",
                                            trigger_action=ActionTypes.DISPUTE_APPROVED_REOPEN,
                                            department_id=assigned_dept_id,
                                            department_name=assigned_dept_name,
                                            priority=official_priority,
                                            target_hours=res_h,
                                            policy_version=ACTIVE_SLA_POLICY.version,
                                            started_at_utc=current_ts,
                                            deadline_utc=new_res_dl,
                                        ),
                                    ]
                                )
                                events.append(
                                    AnonymizedLifecycleEvent(
                                        action_type=ActionTypes.DISPUTE_APPROVED_REOPEN,
                                        actor_role=int(UserRole.SUPERVISOR),
                                        from_status=status,
                                        to_status=int(ComplaintStatus.REOPENED),
                                        timestamp_utc=current_ts,
                                    )
                                )
                                status = int(ComplaintStatus.REOPENED)
                                reopened_at = current_ts
                                reopen_count += 1
                                acknowledged_at = None
                                review_deadline = None
                                ack_sla_started = current_ts
                                ack_deadline = new_ack_dl
                                ack_sla_met = None
                                res_sla_started = current_ts
                                res_sla_deadline = new_res_dl
                                res_sla_stopped = None
                                res_sla_met = None
                                updated_at = current_ts

                                if _do_ack(as_of_utc) and _do_resolution(as_of_utc):
                                    accept_ts = current_ts + timedelta(hours=rng.randint(2, 72))
                                    if accept_ts <= as_of_utc:
                                        current_ts = accept_ts
                                        events.append(
                                            AnonymizedLifecycleEvent(
                                                action_type=ActionTypes.RESOLUTION_ACCEPTED,
                                                actor_role=int(UserRole.CITIZEN),
                                                from_status=status,
                                                to_status=int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
                                                timestamp_utc=current_ts,
                                            )
                                        )
                                        status = int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED)
                                        closed_at = current_ts
                                        updated_at = current_ts
                            else:
                                events.append(
                                    AnonymizedLifecycleEvent(
                                        action_type=ActionTypes.DISPUTE_REJECTED_UPHELD,
                                        actor_role=int(UserRole.SUPERVISOR),
                                        from_status=status,
                                        to_status=int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
                                        timestamp_utc=current_ts,
                                    )
                                )
                                status = int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD)
                                closed_at = current_ts
                                updated_at = current_ts
            elif scenario in ("baseline_resolved", "monsoon_surge", "multi_hop_transfer"):
                accept_ts = current_ts + timedelta(hours=rng.randint(1, 120))
                if accept_ts <= as_of_utc and (review_deadline is None or accept_ts <= review_deadline):
                    current_ts = accept_ts
                    events.append(
                        AnonymizedLifecycleEvent(
                            action_type=ActionTypes.RESOLUTION_ACCEPTED,
                            actor_role=int(UserRole.CITIZEN),
                            from_status=status,
                            to_status=int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
                            timestamp_utc=current_ts,
                        )
                    )
                    status = int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED)
                    closed_at = current_ts
                    updated_at = current_ts

    _apply_overdue_flags(sla_periods, as_of_utc)

    return SyntheticComplaintRecord(
        is_synthetic=True,
        dataset_version=config.dataset_version,
        generator_version=config.generator_version,
        scenario_name=scenario,
        public_complaint_id=public_id,
        category_id=category.id,
        category_name=category.name,
        assigned_department_id=assigned_dept_id,
        assigned_department_name=assigned_dept_name,
        approximate_area=area,
        citizen_urgency=citizen_urgency,
        official_priority=official_priority,
        status=status,
        transfer_count=transfer_count,
        reopen_count=reopen_count,
        has_citizen_feedback=False,
        citizen_rating=None,
        citizen_evidence_count=citizen_ev_count,
        department_operational_evidence_count=dept_op_ev_count,
        resolution_evidence_count=res_ev_count,
        created_at_utc=created_at,
        assigned_at_utc=assigned_at,
        acknowledged_at_utc=acknowledged_at,
        resolution_submitted_at_utc=res_submitted_at,
        review_deadline_utc=review_deadline,
        closed_at_utc=closed_at,
        disputed_at_utc=disputed_at,
        supervisor_decision_at_utc=sup_decision_at,
        reopen_requested_at_utc=reopen_requested_at,
        reopened_at_utc=reopened_at,
        updated_at_utc=updated_at,
        ack_sla_started_at_utc=ack_sla_started,
        ack_deadline_utc=ack_deadline,
        ack_sla_met=ack_sla_met,
        resolution_sla_started_at_utc=res_sla_started,
        resolution_sla_deadline_utc=res_sla_deadline,
        resolution_sla_stopped_at_utc=res_sla_stopped,
        resolution_sla_met=res_sla_met,
        sla_policy_version=sla_policy_ver,
        sla_periods=sla_periods,
        events=events,
    )


def _apply_feedback_to_eligible_complaints(
    rng: random.Random,
    complaints: list[SyntheticComplaintRecord],
    missing_feedback_ratio: float,
    as_of_utc: datetime,
) -> None:
    eligible_indices = [
        idx
        for idx, rec in enumerate(complaints)
        if rec.status in CLOSED_OUTCOME_STATUSES
        and rec.closed_at_utc is not None
        and rec.closed_at_utc + timedelta(minutes=10) <= as_of_utc
    ]
    if not eligible_indices:
        return

    shuffled = list(eligible_indices)
    rng.shuffle(shuffled)
    missing_count = int(round(len(shuffled) * missing_feedback_ratio))
    rated_indices = set(shuffled[missing_count:])

    for idx in eligible_indices:
        if idx not in rated_indices:
            continue
        rec = complaints[idx]
        assert rec.closed_at_utc is not None
        max_delay_mins = max(10, int((as_of_utc - rec.closed_at_utc).total_seconds() // 60))
        fb_delay = timedelta(minutes=rng.randint(10, min(max_delay_mins, 72 * 60)))
        fb_ts = rec.closed_at_utc + fb_delay
        rating = _choose_rating(
            rng, rec.ack_sla_met, rec.resolution_sla_met, rec.reopen_count, rec.status
        )

        rec.has_citizen_feedback = True
        rec.citizen_rating = rating
        rec.events.append(
            AnonymizedLifecycleEvent(
                action_type=ActionTypes.CITIZEN_FEEDBACK_SUBMITTED,
                actor_role=int(UserRole.CITIZEN),
                from_status=rec.status,
                to_status=rec.status,
                timestamp_utc=fb_ts,
            )
        )
        rec.updated_at_utc = fb_ts


def _scan_prohibited_fields(obj: Any) -> list[str]:
    violations: list[str] = []
    if isinstance(obj, dict):
        for k, v in obj.items():
            if k in PROHIBITED_PII_KEYS:
                violations.append(k)
            violations.extend(_scan_prohibited_fields(v))
    elif isinstance(obj, list):
        for item in obj:
            violations.extend(_scan_prohibited_fields(item))
    return violations


def generate_synthetic_dataset(config: SyntheticGeneratorConfig) -> SyntheticDatasetBundle:
    """Deterministically generate synthetic Glass Desk complaints for IDS pipeline/testing."""
    as_of_utc = config.as_of_utc or config.end_utc
    if config.record_count > 0 and min(config.end_utc, as_of_utc) <= config.start_utc:
        raise ValueError("as_of_utc must be strictly greater than start_utc when record_count > 0.")

    rng = random.Random(config.seed)
    scenario_counts = _allocate_counts(config.record_count, config.scenario_ratios)
    dept_counts_target = _allocate_counts(config.record_count, config.department_weights)

    scenario_pool: list[str] = []
    for name in SCENARIO_NAMES:
        scenario_pool.extend([name] * scenario_counts[name])
    rng.shuffle(scenario_pool)

    dept_pool: list[str] = []
    for code in sorted(config.department_weights.keys()):
        dept_pool.extend([code] * dept_counts_target[code])
    rng.shuffle(dept_pool)

    seen_ids: set[str] = set()
    complaints: list[SyntheticComplaintRecord] = []

    for scenario, dept_code in zip(scenario_pool, dept_pool):
        category = rng.choice(CATEGORIES_BY_DEPT_CODE[dept_code])
        record = _simulate_complaint(rng, scenario, category, config, seen_ids)
        complaints.append(record)

    _apply_feedback_to_eligible_complaints(
        rng, complaints, config.missing_feedback_ratio, as_of_utc
    )

    complaints.sort(key=lambda r: (r.created_at_utc, r.public_complaint_id))

    dept_counter: Counter[str] = Counter()
    cat_counter: Counter[str] = Counter()
    status_counter: Counter[str] = Counter()
    priority_counter: Counter[str] = Counter()
    ack_met_count = 0
    ack_breached_count = 0
    res_met_count = 0
    res_breached_count = 0
    fb_present = 0
    fb_missing_eligible = 0

    for rec in complaints:
        dept_counter[rec.assigned_department_name or "Unassigned"] += 1
        cat_counter[rec.category_name] += 1
        status_counter[str(rec.status)] += 1
        priority_counter[
            str(rec.official_priority) if rec.official_priority is not None else "Unassigned"
        ] += 1

        if rec.ack_sla_met is True:
            ack_met_count += 1
        elif rec.ack_sla_met is False:
            ack_breached_count += 1

        if rec.resolution_sla_met is True:
            res_met_count += 1
        elif rec.resolution_sla_met is False:
            res_breached_count += 1

        if rec.status in CLOSED_OUTCOME_STATUSES:
            if rec.has_citizen_feedback:
                fb_present += 1
            else:
                fb_missing_eligible += 1

    manifest = SyntheticDatasetManifest(
        is_synthetic=True,
        dataset_version=config.dataset_version,
        generator_version=config.generator_version,
        schema_version="1.0.0",
        seed=config.seed,
        start_utc=config.start_utc,
        end_utc=config.end_utc,
        as_of_utc=as_of_utc,
        total_complaints=len(complaints),
        scenario_counts=scenario_counts,
        department_counts=dict(sorted(dept_counter.items())),
        category_counts=dict(sorted(cat_counter.items())),
        status_counts=dict(sorted(status_counter.items(), key=lambda x: int(x[0]))),
        priority_counts=dict(sorted(priority_counter.items())),
        sla_summary={
            "ack_met": ack_met_count,
            "ack_breached": ack_breached_count,
            "resolution_met": res_met_count,
            "resolution_breached": res_breached_count,
        },
        feedback_summary={
            "eligible_closed_complaints": fb_present + fb_missing_eligible,
            "feedback_present": fb_present,
            "feedback_missing": fb_missing_eligible,
        },
    )

    bundle = SyntheticDatasetBundle(
        manifest=manifest,
        active_sla_policy=ACTIVE_SLA_POLICY,
        departments=build_department_extracts(),
        categories=build_category_extracts(),
        complaints=complaints,
    )

    violations = _scan_prohibited_fields(bundle.model_dump(mode="json"))
    if violations:
        raise ValueError(f"Privacy violation detected in synthetic output: {sorted(set(violations))}")

    return bundle


def _complaints_to_flat_dataframe(complaints: list[SyntheticComplaintRecord]) -> pd.DataFrame:
    columns = [
        "is_synthetic",
        "dataset_version",
        "generator_version",
        "scenario_name",
        "public_complaint_id",
        "category_id",
        "category_name",
        "assigned_department_id",
        "assigned_department_name",
        "approximate_area",
        "citizen_urgency",
        "official_priority",
        "status",
        "transfer_count",
        "reopen_count",
        "has_citizen_feedback",
        "citizen_rating",
        "citizen_evidence_count",
        "department_operational_evidence_count",
        "resolution_evidence_count",
        "created_at_utc",
        "assigned_at_utc",
        "acknowledged_at_utc",
        "resolution_submitted_at_utc",
        "review_deadline_utc",
        "closed_at_utc",
        "disputed_at_utc",
        "supervisor_decision_at_utc",
        "reopen_requested_at_utc",
        "reopened_at_utc",
        "updated_at_utc",
        "ack_sla_started_at_utc",
        "ack_deadline_utc",
        "ack_sla_met",
        "resolution_sla_started_at_utc",
        "resolution_sla_deadline_utc",
        "resolution_sla_stopped_at_utc",
        "resolution_sla_met",
        "sla_policy_version",
        "sla_period_count",
        "event_count",
    ]
    rows: list[dict[str, Any]] = []
    for rec in complaints:
        dumped = rec.model_dump(mode="json")
        rows.append(
            {
                **{c: dumped.get(c) for c in columns if c not in ("sla_period_count", "event_count")},
                "sla_period_count": len(rec.sla_periods),
                "event_count": len(rec.events),
            }
        )
    return pd.DataFrame(rows, columns=columns)


def export_synthetic_dataset(
    bundle: SyntheticDatasetBundle,
    output_dir: Path | None = None,
) -> dict[str, Path]:
    """Write synthetic_complaints.json, synthetic_complaints.csv, and synthetic_manifest.json."""
    target_dir = output_dir if output_dir is not None else get_settings().raw_data_path
    target_dir.mkdir(parents=True, exist_ok=True)

    json_path = target_dir / "synthetic_complaints.json"
    csv_path = target_dir / "synthetic_complaints.csv"
    manifest_path = target_dir / "synthetic_manifest.json"

    bundle.manifest.output_files = [
        json_path.name,
        csv_path.name,
        manifest_path.name,
    ]

    bundle_payload = bundle.model_dump(mode="json")
    json_path.write_text(
        json.dumps(bundle_payload, indent=2, sort_keys=False) + "\n",
        encoding="utf-8",
    )

    df = _complaints_to_flat_dataframe(bundle.complaints)
    df.to_csv(csv_path, index=False, lineterminator="\n")

    manifest_payload = bundle.manifest.model_dump(mode="json")
    manifest_path.write_text(
        json.dumps(manifest_payload, indent=2, sort_keys=False) + "\n",
        encoding="utf-8",
    )

    return {
        "json": json_path,
        "csv": csv_path,
        "manifest": manifest_path,
    }


def _parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Generate deterministic synthetic Glass Desk dataset for IDS testing."
    )
    parser.add_argument("--count", type=int, default=1200, help="Number of synthetic complaints (0-50000).")
    parser.add_argument("--seed", type=int, default=20261207, help="Deterministic RNG seed.")
    parser.add_argument(
        "--output-dir",
        type=str,
        default=None,
        help="Optional output directory (defaults to GlassDesk.IDS/app/data/raw).",
    )
    return parser.parse_args()


def main() -> None:
    args = _parse_args()
    config = SyntheticGeneratorConfig(
        record_count=args.count,
        seed=args.seed,
        output_dir=args.output_dir,
    )
    bundle = generate_synthetic_dataset(config)
    out_dir = Path(args.output_dir) if args.output_dir else None
    paths = export_synthetic_dataset(bundle, output_dir=out_dir)
    print(
        f"Generated {bundle.manifest.total_complaints} synthetic records "
        f"(seed={bundle.manifest.seed}) -> {', '.join(str(p) for p in paths.values())}"
    )


if __name__ == "__main__":
    main()