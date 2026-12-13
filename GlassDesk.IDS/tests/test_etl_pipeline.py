from __future__ import annotations

import json
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any
from unittest.mock import patch

import httpx
import pandas as pd
import pytest

from app.client.checkpoint_manager import CheckpointManager
from app.client.extractor_client import (
    ExtractorAuthError,
    ExtractorClient,
    ExtractorDataError,
    ExtractorRateLimitError,
    ExtractorUnavailableError,
)
from app.core.config import Settings
from app.data.synthetic_catalog import PROHIBITED_PII_KEYS, ActionTypes, ComplaintStatus
from app.data.synthetic_generator import generate_synthetic_dataset
from app.etl.pipeline import CURATED_COLUMNS, AnalyticsEtlPipeline, EtlValidationError
from app.etl.reconstructor import EventReconstructor
from app.schemas.extraction import AnonymizedComplaintExtract
from app.schemas.synthetic import SyntheticGeneratorConfig


def _sample_complaint_dict(
    public_id: str = "GD-20261206-TEST",
    created_at: datetime | None = None,
    updated_at: datetime | None = None,
) -> dict[str, Any]:
    created = created_at or datetime(2026, 10, 1, 10, 0, 0, tzinfo=timezone.utc)
    updated = updated_at or created
    assigned = created + timedelta(hours=1)
    acked = created + timedelta(hours=3)
    resolved = created + timedelta(hours=20)
    closed = resolved + timedelta(days=2)

    return {
        "publicComplaintId": public_id,
        "categoryId": "syn_cat_04",
        "categoryName": "Broken Water Pipe / Leak",
        "assignedDepartmentId": "syn_dept_ws",
        "assignedDepartmentName": "Water and Sanitation",
        "approximateArea": "Gulberg III",
        "citizenUrgency": 2,
        "officialPriority": 2,
        "status": int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
        "transferCount": 0,
        "reopenCount": 0,
        "hasCitizenFeedback": True,
        "citizenRating": 4,
        "citizenEvidenceCount": 1,
        "departmentOperationalEvidenceCount": 0,
        "resolutionEvidenceCount": 1,
        "createdAtUtc": created.isoformat(),
        "assignedAtUtc": assigned.isoformat(),
        "acknowledgedAtUtc": acked.isoformat(),
        "resolutionSubmittedAtUtc": resolved.isoformat(),
        "reviewDeadlineUtc": (resolved + timedelta(days=7)).isoformat(),
        "closedAtUtc": closed.isoformat(),
        "disputedAtUtc": None,
        "supervisorDecisionAtUtc": None,
        "reopenRequestedAtUtc": None,
        "reopenedAtUtc": None,
        "updatedAtUtc": updated.isoformat(),
        "ackSlaStartedAtUtc": assigned.isoformat(),
        "ackDeadlineUtc": (assigned + timedelta(hours=8)).isoformat(),
        "ackSlaMet": True,
        "resolutionSlaStartedAtUtc": assigned.isoformat(),
        "resolutionSlaDeadlineUtc": (assigned + timedelta(hours=120)).isoformat(),
        "resolutionSlaStoppedAtUtc": resolved.isoformat(),
        "resolutionSlaMet": True,
        "slaPolicyVersion": 1,
        "slaPeriods": [
            {
                "periodId": "p_ack_1",
                "cycleNumber": 0,
                "periodType": "Acknowledgment",
                "triggerAction": ActionTypes.VERIFICATION_AND_ROUTING,
                "departmentId": "syn_dept_ws",
                "departmentName": "Water and Sanitation",
                "priority": 2,
                "targetHours": 8,
                "policyVersion": 1,
                "startedAtUtc": assigned.isoformat(),
                "deadlineUtc": (assigned + timedelta(hours=8)).isoformat(),
                "completedAtUtc": acked.isoformat(),
                "outcome": "Met",
                "metSla": True,
            },
            {
                "periodId": "p_res_1",
                "cycleNumber": 0,
                "periodType": "Resolution",
                "triggerAction": ActionTypes.VERIFICATION_AND_ROUTING,
                "departmentId": "syn_dept_ws",
                "departmentName": "Water and Sanitation",
                "priority": 2,
                "targetHours": 120,
                "policyVersion": 1,
                "startedAtUtc": assigned.isoformat(),
                "deadlineUtc": (assigned + timedelta(hours=120)).isoformat(),
                "completedAtUtc": resolved.isoformat(),
                "outcome": "Met",
                "metSla": True,
            },
        ],
        "events": [
            {
                "actionType": ActionTypes.SUBMISSION,
                "actorRole": 1,
                "toStatus": int(ComplaintStatus.SUBMITTED),
                "timestampUtc": created.isoformat(),
            },
            {
                "actionType": ActionTypes.VERIFICATION_AND_ROUTING,
                "actorRole": 2,
                "fromStatus": int(ComplaintStatus.SUBMITTED),
                "toStatus": int(ComplaintStatus.VERIFIED_ASSIGNED),
                "timestampUtc": assigned.isoformat(),
            },
            {
                "actionType": ActionTypes.DEPARTMENT_ACKNOWLEDGMENT,
                "actorRole": 3,
                "fromStatus": int(ComplaintStatus.VERIFIED_ASSIGNED),
                "toStatus": int(ComplaintStatus.IN_PROGRESS),
                "timestampUtc": acked.isoformat(),
            },
            {
                "actionType": ActionTypes.RESOLUTION_SUBMITTED,
                "actorRole": 3,
                "fromStatus": int(ComplaintStatus.IN_PROGRESS),
                "toStatus": int(ComplaintStatus.AWAITING_CITIZEN_REVIEW),
                "timestampUtc": resolved.isoformat(),
            },
            {
                "actionType": ActionTypes.RESOLUTION_ACCEPTED,
                "actorRole": 1,
                "fromStatus": int(ComplaintStatus.AWAITING_CITIZEN_REVIEW),
                "toStatus": int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
                "timestampUtc": closed.isoformat(),
            },
        ],
    }


def _sample_csharp_page_json(
    complaints: list[dict[str, Any]],
    *,
    has_more: bool = False,
    next_cursor_created: str | None = None,
    next_cursor_updated: str | None = None,
    next_cursor_id: str | None = None,
    extraction_mode: str = "Full",
) -> str:
    now_iso = datetime.now(timezone.utc).isoformat()
    payload = {
        "schemaVersion": "1.0.0",
        "extractedAtUtc": now_iso,
        "page": 1,
        "pageSize": 100,
        "totalPages": 1,
        "totalComplaints": len(complaints),
        "activeSlaPolicy": {
            "version": 1,
            "criticalAckHours": 2,
            "criticalResolutionHours": 24,
            "highAckHours": 4,
            "highResolutionHours": 48,
            "normalAckHours": 8,
            "normalResolutionHours": 120,
            "lowAckHours": 24,
            "lowResolutionHours": 240,
        },
        "departments": [{"id": "syn_dept_ws", "name": "Water and Sanitation", "code": "WS"}],
        "categories": [
            {"id": "syn_cat_04", "name": "Broken Water Pipe / Leak", "defaultDepartmentId": "syn_dept_ws"}
        ],
        "complaints": complaints,
        "snapshotUpperBoundUtc": now_iso,
        "hasMore": has_more,
        "nextCursorUpdatedAtUtc": next_cursor_updated,
        "nextCursorCreatedAtUtc": next_cursor_created,
        "nextCursorPublicComplaintId": next_cursor_id,
        "extractionMode": extraction_mode,
    }
    return json.dumps(payload)


# ---------------------------------------------------------
# 1. ExtractorClient Tests
# ---------------------------------------------------------


def test_extractor_client_fails_closed_when_key_or_url_missing():
    settings_no_key = Settings(
        _env_file=None,
        CSHARP_API_BASE_URL="https://localhost:7045",
        CSHARP_IDS_SERVICE_KEY="",
    )
    with pytest.raises(ExtractorUnavailableError):
        ExtractorClient(settings=settings_no_key).extract_page()

    settings_no_url = Settings(
        _env_file=None,
        CSHARP_API_BASE_URL="",
        CSHARP_IDS_SERVICE_KEY="test_key_32_chars_placeholder_00",
    )
    with pytest.raises(ExtractorUnavailableError):
        ExtractorClient(settings=settings_no_url).extract_page()


def test_extractor_client_handles_401_429_503_and_timeouts():
    test_settings = Settings(
        _env_file=None,
        CSHARP_API_BASE_URL="https://localhost:7045",
        CSHARP_IDS_SERVICE_KEY="valid_test_key_32_chars_len_01",
    )

    c_401 = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(
            transport=httpx.MockTransport(lambda req: httpx.Response(401, json={"error": "Unauthorized"}))
        ),
    )
    with pytest.raises(ExtractorAuthError):
        c_401.extract_page()

    c_429 = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(
            transport=httpx.MockTransport(
                lambda req: httpx.Response(429, headers={"Retry-After": "120"}, json={"error": "Too Many Requests"})
            )
        ),
    )
    with pytest.raises(ExtractorRateLimitError) as exc_info:
        c_429.extract_page()
    assert exc_info.value.retry_after == 120

    c_503 = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(
            transport=httpx.MockTransport(lambda req: httpx.Response(503, json={"error": "Service Unavailable"}))
        ),
    )
    with pytest.raises(ExtractorUnavailableError):
        c_503.extract_page()

    def _timeout_handler(req):
        raise httpx.ReadTimeout("Request timed out.")

    c_timeout = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(transport=httpx.MockTransport(_timeout_handler)),
    )
    with pytest.raises(ExtractorUnavailableError):
        c_timeout.extract_page()


def test_extractor_client_handles_http_400_and_malformed_200_response():
    test_settings = Settings(
        _env_file=None,
        CSHARP_API_BASE_URL="https://localhost:7045",
        CSHARP_IDS_SERVICE_KEY="valid_test_key_32_chars_len_01",
    )

    c_400 = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(
            transport=httpx.MockTransport(lambda req: httpx.Response(400, json={"error": "Invalid cursor"}))
        ),
    )
    with pytest.raises(ExtractorDataError, match="HTTP 400"):
        c_400.extract_page()

    c_bad_json = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(
            transport=httpx.MockTransport(lambda req: httpx.Response(200, text="{not valid json"))
        ),
    )
    with pytest.raises(ExtractorDataError):
        c_bad_json.extract_page()

    c_bad_schema = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(
            transport=httpx.MockTransport(lambda req: httpx.Response(200, json={"schemaVersion": "1.0.0"}))
        ),
    )
    with pytest.raises(ExtractorDataError):
        c_bad_schema.extract_page()


def test_extractor_full_snapshot_pagination_and_deduplication():
    c1 = _sample_complaint_dict(public_id="GD-20261001-0001")
    c2 = _sample_complaint_dict(public_id="GD-20261001-0002")

    p1_json = _sample_csharp_page_json(
        [c1],
        has_more=True,
        next_cursor_created=c1["createdAtUtc"],
        next_cursor_id="GD-20261001-0001",
    )
    p2_json = _sample_csharp_page_json([c2], has_more=False)

    call_count = 0

    def _page_handler(req: httpx.Request) -> httpx.Response:
        nonlocal call_count
        call_count += 1
        return httpx.Response(200, text=p1_json if call_count == 1 else p2_json)

    test_settings = Settings(
        _env_file=None,
        CSHARP_API_BASE_URL="https://localhost:7045",
        CSHARP_IDS_SERVICE_KEY="test_key_valid_32_chars_long_01",
    )
    client = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(transport=httpx.MockTransport(_page_handler)),
    )

    pages = client.extract_full_snapshot()
    assert len(pages) == 2
    assert pages[0].complaints[0].public_complaint_id == "GD-20261001-0001"
    assert pages[1].complaints[0].public_complaint_id == "GD-20261001-0002"

    # Duplicate across pages raises ExtractorDataError
    c_dup_client = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(
            transport=httpx.MockTransport(lambda req: httpx.Response(200, text=p1_json))
        ),
    )
    with pytest.raises(ExtractorDataError):
        c_dup_client.extract_full_snapshot()


def test_extractor_incremental_cursor_pagination():
    since = datetime(2026, 12, 1, 0, 0, 0, tzinfo=timezone.utc)
    c_null = _sample_complaint_dict(public_id="GD-20261201-N001")
    c_null["updatedAtUtc"] = None
    c_upd = _sample_complaint_dict(
        public_id="GD-20261201-U002",
        updated_at=datetime(2026, 12, 2, 10, 0, 0, tzinfo=timezone.utc),
    )

    p1_json = _sample_csharp_page_json(
        [c_null],
        has_more=True,
        next_cursor_updated=None,
        next_cursor_id="GD-20261201-N001",
        extraction_mode="Incremental",
    )
    p2_json = _sample_csharp_page_json(
        [c_upd],
        has_more=False,
        extraction_mode="Incremental",
    )

    observed_params: list[dict[str, str]] = []

    def _inc_handler(req: httpx.Request) -> httpx.Response:
        observed_params.append(dict(req.url.params))
        return httpx.Response(200, text=p1_json if len(observed_params) == 1 else p2_json)

    test_settings = Settings(
        _env_file=None,
        CSHARP_API_BASE_URL="https://localhost:7045",
        CSHARP_IDS_SERVICE_KEY="test_key_valid_32_chars_long_01",
    )
    client = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(transport=httpx.MockTransport(_inc_handler)),
    )

    pages = client.extract_incremental(updated_since_utc=since, page_size=1)
    assert len(pages) == 2
    assert pages[0].complaints[0].public_complaint_id == "GD-20261201-N001"
    assert pages[1].complaints[0].public_complaint_id == "GD-20261201-U002"
    assert observed_params[1]["afterPublicComplaintId"] == "GD-20261201-N001"
    assert "afterUpdatedAtUtc" not in observed_params[1]


def test_extractor_max_pages_exhaustion_and_repeated_cursor_loop():
    c1 = _sample_complaint_dict(public_id="GD-20261001-0001")
    c2 = _sample_complaint_dict(public_id="GD-20261001-0002")

    p1_more = _sample_csharp_page_json(
        [c1], has_more=True, next_cursor_created=c1["createdAtUtc"], next_cursor_id="GD-20261001-0001"
    )
    p2_loop_cursor = _sample_csharp_page_json(
        [c2], has_more=True, next_cursor_created=c1["createdAtUtc"], next_cursor_id="GD-20261001-0001"
    )

    test_settings = Settings(
        _env_file=None,
        CSHARP_API_BASE_URL="https://localhost:7045",
        CSHARP_IDS_SERVICE_KEY="test_key_valid_32_chars_long_01",
    )

    # 1. max_pages exhaustion with hasMore=True must raise (never return partial)
    client_max = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(
            transport=httpx.MockTransport(lambda req: httpx.Response(200, text=p1_more))
        ),
    )
    with pytest.raises(ExtractorDataError, match="max_pages"):
        client_max.extract_full_snapshot(max_pages=1)

    with pytest.raises(ExtractorDataError, match="max_pages"):
        client_max.extract_incremental(
            updated_since_utc=datetime(2026, 1, 1, tzinfo=timezone.utc), max_pages=1
        )

    # 2. Repeated cursor loop raises ExtractorDataError
    seq = 0

    def _loop_handler(req: httpx.Request) -> httpx.Response:
        nonlocal seq
        seq += 1
        return httpx.Response(200, text=p1_more if seq == 1 else p2_loop_cursor)

    client_loop = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(transport=httpx.MockTransport(_loop_handler)),
    )
    with pytest.raises(ExtractorDataError, match="Cursor loop"):
        client_loop.extract_full_snapshot(max_pages=5)


# ---------------------------------------------------------
# 2. CheckpointManager Hardening Tests
# ---------------------------------------------------------


def test_checkpoint_manager_atomic_commit_and_watermark_overlap(tmp_path: Path):
    mgr = CheckpointManager(checkpoint_dir=tmp_path, overlap_minutes=5)
    assert mgr.get_last_checkpoint() is None
    assert mgr.get_incremental_watermark() is None

    sync_time = datetime(2026, 12, 1, 12, 0, 0, tzinfo=timezone.utc)
    cp = mgr.commit_checkpoint(
        snapshot_upper_bound_utc=sync_time,
        extraction_mode="Full",
        records_extracted=150,
    )

    assert cp.last_successful_sync_utc == sync_time
    assert cp.last_successful_sync_utc.tzinfo == timezone.utc
    assert cp.records_extracted == 150
    assert not mgr.checkpoint_file.with_suffix(".tmp").exists()

    loaded = mgr.get_last_checkpoint()
    assert loaded is not None
    assert loaded.last_successful_sync_utc == sync_time
    assert mgr.get_incremental_watermark() == sync_time - timedelta(minutes=5)


def test_failed_extraction_does_not_advance_checkpoint(tmp_path: Path):
    mgr = CheckpointManager(checkpoint_dir=tmp_path, overlap_minutes=5)
    initial_sync = datetime(2026, 12, 1, 10, 0, 0, tzinfo=timezone.utc)
    mgr.commit_checkpoint(
        snapshot_upper_bound_utc=initial_sync,
        extraction_mode="Full",
        records_extracted=100,
    )

    test_settings = Settings(
        _env_file=None,
        CSHARP_API_BASE_URL="https://localhost:7045",
        CSHARP_IDS_SERVICE_KEY="test_key_valid_32_chars_long_01",
    )
    failing_client = ExtractorClient(
        settings=test_settings,
        http_client=httpx.Client(
            transport=httpx.MockTransport(lambda req: httpx.Response(503, json={"error": "Down"}))
        ),
    )

    with pytest.raises(ExtractorUnavailableError):
        pages = failing_client.extract_incremental(
            updated_since_utc=mgr.get_incremental_watermark()  # type: ignore[arg-type]
        )
        mgr.commit_checkpoint(
            snapshot_upper_bound_utc=pages[-1].snapshot_upper_bound_utc or datetime.now(timezone.utc),
            extraction_mode="Incremental",
            records_extracted=len(pages),
        )

    unchanged = mgr.get_last_checkpoint()
    assert unchanged is not None
    assert unchanged.last_successful_sync_utc == initial_sync
    assert unchanged.records_extracted == 100


def test_corrupt_checkpoint_preserves_original_file(tmp_path: Path):
    mgr = CheckpointManager(checkpoint_dir=tmp_path)
    corrupt_text = "{broken json content !!!"
    mgr.checkpoint_file.write_text(corrupt_text, encoding="utf-8")

    assert mgr.get_last_checkpoint() is None
    assert mgr.checkpoint_file.exists()
    assert mgr.checkpoint_file.read_text(encoding="utf-8") == corrupt_text


# ---------------------------------------------------------
# 3. EventReconstructor Tests (C1, C2, Stay/Reopen Splitting)
# ---------------------------------------------------------


def test_event_reconstructor_normal_lifecycle_excludes_citizen_review_wait():
    raw_dict = _sample_complaint_dict()
    complaint = AnonymizedComplaintExtract.model_validate(raw_dict)

    hist = EventReconstructor.reconstruct_complaint(complaint)
    assert hist.is_valid_chronology is True
    assert hist.intake_verification_delay_hours == 1.0  # assigned - created
    assert hist.initial_ack_delay_hours == 2.0  # ack - assigned
    assert hist.final_resolution_duration_hours == 19.0  # resolved - assigned
    assert hist.total_lifecycle_hours == 68.0  # closed - created
    assert hist.ack_sla_met_count == 1
    assert hist.resolution_sla_met_count == 1

    # Citizen review waiting time (48h) must NOT be inside department stay dwell time
    assert len(hist.department_stays) == 1
    stay = hist.department_stays[0]
    assert stay.department_name == "Water and Sanitation"
    assert stay.was_resolved is True
    assert stay.dwell_duration_hours == 19.0


def test_event_reconstructor_c1_initial_dept_and_multi_hop_split():
    # C1: Starts in Water and Sanitation, transfers to Municipal Services, then Transport and Road Services
    t0 = datetime(2026, 10, 1, 10, 0, 0, tzinfo=timezone.utc)
    t_ver = t0 + timedelta(hours=1)
    t_ack1 = t0 + timedelta(hours=3)
    t_tr1 = t0 + timedelta(hours=6)
    t_ack2 = t0 + timedelta(hours=8)
    t_tr2 = t0 + timedelta(hours=11)
    t_ack3 = t0 + timedelta(hours=12)
    t_res = t0 + timedelta(hours=18)
    t_close = t_res + timedelta(days=7)

    c_dict = _sample_complaint_dict(created_at=t0)
    c_dict["assignedDepartmentId"] = "syn_dept_tr"
    c_dict["assignedDepartmentName"] = "Transport and Road Services"
    c_dict["transferCount"] = 2
    c_dict["status"] = int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE)
    c_dict["resolutionSubmittedAtUtc"] = t_res.isoformat()
    c_dict["closedAtUtc"] = t_close.isoformat()
    c_dict["slaPeriods"] = [
        {
            "periodId": "p0_ack",
            "cycleNumber": 0,
            "periodType": "Acknowledgment",
            "triggerAction": ActionTypes.VERIFICATION_AND_ROUTING,
            "departmentId": "syn_dept_ws",
            "departmentName": "Water and Sanitation",
            "priority": 2,
            "targetHours": 8,
            "policyVersion": 1,
            "startedAtUtc": t_ver.isoformat(),
            "deadlineUtc": (t_ver + timedelta(hours=8)).isoformat(),
            "completedAtUtc": t_ack1.isoformat(),
            "outcome": "Met",
            "metSla": True,
        }
    ]
    c_dict["events"] = [
        {"actionType": ActionTypes.SUBMISSION, "actorRole": 1, "toStatus": 1, "timestampUtc": t0.isoformat()},
        {"actionType": ActionTypes.VERIFICATION_AND_ROUTING, "actorRole": 2, "fromStatus": 1, "toStatus": 4, "timestampUtc": t_ver.isoformat()},
        {"actionType": ActionTypes.DEPARTMENT_ACKNOWLEDGMENT, "actorRole": 3, "fromStatus": 4, "toStatus": 6, "timestampUtc": t_ack1.isoformat()},
        {
            "actionType": ActionTypes.DEPARTMENT_TRANSFER,
            "actorRole": 3,
            "fromStatus": 6,
            "toStatus": 7,
            "fromDepartmentId": "syn_dept_ws",
            "fromDepartmentName": "Water and Sanitation",
            "toDepartmentId": "syn_dept_ms",
            "toDepartmentName": "Municipal Services",
            "previousAcknowledgedAtUtc": t_ack1.isoformat(),
            "timestampUtc": t_tr1.isoformat(),
        },
        {"actionType": ActionTypes.DEPARTMENT_ACKNOWLEDGMENT, "actorRole": 3, "fromStatus": 7, "toStatus": 6, "timestampUtc": t_ack2.isoformat()},
        {
            "actionType": ActionTypes.DEPARTMENT_TRANSFER,
            "actorRole": 3,
            "fromStatus": 6,
            "toStatus": 7,
            "fromDepartmentId": "syn_dept_ms",
            "fromDepartmentName": "Municipal Services",
            "toDepartmentId": "syn_dept_tr",
            "toDepartmentName": "Transport and Road Services",
            "previousAcknowledgedAtUtc": t_ack2.isoformat(),
            "timestampUtc": t_tr2.isoformat(),
        },
        {"actionType": ActionTypes.DEPARTMENT_ACKNOWLEDGMENT, "actorRole": 3, "fromStatus": 7, "toStatus": 6, "timestampUtc": t_ack3.isoformat()},
        {"actionType": ActionTypes.RESOLUTION_SUBMITTED, "actorRole": 3, "fromStatus": 6, "toStatus": 8, "timestampUtc": t_res.isoformat()},
        {"actionType": ActionTypes.AUTO_CLOSED_NO_RESPONSE, "actorRole": 5, "fromStatus": 8, "toStatus": 11, "timestampUtc": t_close.isoformat()},
    ]

    complaint = AnonymizedComplaintExtract.model_validate(c_dict)
    hist = EventReconstructor.reconstruct_complaint(complaint)

    assert hist.department_hops == [
        "Water and Sanitation",
        "Municipal Services",
        "Transport and Road Services",
    ]
    assert len(hist.department_stays) == 3

    # Stay 0: WS (t_ver -> t_tr1 = 5h)
    assert hist.department_stays[0].department_name == "Water and Sanitation"
    assert hist.department_stays[0].was_transferred is True
    assert hist.department_stays[0].dwell_duration_hours == 5.0

    # Stay 1: MS (t_tr1 -> t_tr2 = 5h)
    assert hist.department_stays[1].department_name == "Municipal Services"
    assert hist.department_stays[1].was_transferred is True
    assert hist.department_stays[1].dwell_duration_hours == 5.0

    # Stay 2: TR (t_tr2 -> t_res = 7h; excludes 7-day citizen review wait)
    assert hist.department_stays[2].department_name == "Transport and Road Services"
    assert hist.department_stays[2].was_resolved is True
    assert hist.department_stays[2].dwell_duration_hours == 7.0


def test_event_reconstructor_dispute_reopen_splits_cycles_and_excludes_reack_wait():
    t0 = datetime(2026, 10, 1, 10, 0, 0, tzinfo=timezone.utc)
    t_ver = t0 + timedelta(hours=1)
    t_ack1 = t0 + timedelta(hours=2)
    t_res1 = t0 + timedelta(hours=10)       # Stay 0: 9h (t_res1 - t_ver)
    t_disp = t0 + timedelta(hours=30)       # 20h review wait (excluded)
    t_reopen = t0 + timedelta(hours=35)     # Supervisor reopens
    t_ack2 = t0 + timedelta(hours=40)       # 5h wait before re-ack (excluded!)
    t_res2 = t0 + timedelta(hours=48)       # Stay 1: 8h (t_res2 - t_ack2)
    t_close = t0 + timedelta(hours=60)      # 12h review wait (excluded)

    c_dict = _sample_complaint_dict(created_at=t0)
    c_dict["reopenCount"] = 1
    c_dict["disputedAtUtc"] = t_disp.isoformat()
    c_dict["supervisorDecisionAtUtc"] = t_reopen.isoformat()
    c_dict["reopenedAtUtc"] = t_reopen.isoformat()
    c_dict["resolutionSubmittedAtUtc"] = t_res2.isoformat()
    c_dict["closedAtUtc"] = t_close.isoformat()
    c_dict["events"] = [
        {"actionType": ActionTypes.SUBMISSION, "actorRole": 1, "toStatus": 1, "timestampUtc": t0.isoformat()},
        {"actionType": ActionTypes.VERIFICATION_AND_ROUTING, "actorRole": 2, "fromStatus": 1, "toStatus": 4, "timestampUtc": t_ver.isoformat()},
        {"actionType": ActionTypes.DEPARTMENT_ACKNOWLEDGMENT, "actorRole": 3, "fromStatus": 4, "toStatus": 6, "timestampUtc": t_ack1.isoformat()},
        {"actionType": ActionTypes.RESOLUTION_SUBMITTED, "actorRole": 3, "fromStatus": 6, "toStatus": 8, "timestampUtc": t_res1.isoformat()},
        {"actionType": ActionTypes.RESOLUTION_DISPUTED, "actorRole": 1, "fromStatus": 8, "toStatus": 9, "timestampUtc": t_disp.isoformat()},
        {"actionType": ActionTypes.DISPUTE_APPROVED_REOPEN, "actorRole": 4, "fromStatus": 9, "toStatus": 13, "timestampUtc": t_reopen.isoformat()},
        {"actionType": ActionTypes.DEPARTMENT_ACKNOWLEDGMENT, "actorRole": 3, "fromStatus": 13, "toStatus": 6, "timestampUtc": t_ack2.isoformat()},
        {"actionType": ActionTypes.RESOLUTION_SUBMITTED, "actorRole": 3, "fromStatus": 6, "toStatus": 8, "timestampUtc": t_res2.isoformat()},
        {"actionType": ActionTypes.RESOLUTION_ACCEPTED, "actorRole": 1, "fromStatus": 8, "toStatus": 10, "timestampUtc": t_close.isoformat()},
    ]

    complaint = AnonymizedComplaintExtract.model_validate(c_dict)
    hist = EventReconstructor.reconstruct_complaint(complaint)

    assert len(hist.department_stays) == 2
    assert hist.department_stays[0].dwell_duration_hours == 9.0
    assert hist.department_stays[1].entered_at_utc == t_ack2
    assert hist.department_stays[1].exited_at_utc == t_res2
    assert hist.department_stays[1].dwell_duration_hours == 8.0
    assert hist.dispute_count == 1
    assert hist.reopen_count == 1


def test_event_reconstructor_c2_detects_out_of_order_source_events_and_negative_durations():
    t0 = datetime(2026, 10, 1, 10, 0, 0, tzinfo=timezone.utc)
    # 1. Out-of-order source events (ack before verification)
    ooo_dict = _sample_complaint_dict(created_at=t0)
    ooo_dict["events"][1], ooo_dict["events"][2] = ooo_dict["events"][2], ooo_dict["events"][1]
    hist_ooo = EventReconstructor.reconstruct_complaint(AnonymizedComplaintExtract.model_validate(ooo_dict))
    assert hist_ooo.is_valid_chronology is False
    assert any("Out-of-order" in w for w in hist_ooo.validation_warnings)

    # 2. Negative duration (assigned before created)
    neg_dict = _sample_complaint_dict(created_at=t0)
    neg_dict["assignedAtUtc"] = (t0 - timedelta(hours=2)).isoformat()
    hist_neg = EventReconstructor.reconstruct_complaint(AnonymizedComplaintExtract.model_validate(neg_dict))
    assert hist_neg.is_valid_chronology is False
    assert hist_neg.intake_verification_delay_hours is None


def test_event_reconstructor_missing_timestamps_keeps_none():
    t0 = datetime(2026, 10, 1, 10, 0, 0, tzinfo=timezone.utc)
    open_dict = _sample_complaint_dict(created_at=t0)
    open_dict["status"] = int(ComplaintStatus.SUBMITTED)
    open_dict["assignedDepartmentId"] = None
    open_dict["assignedDepartmentName"] = None
    open_dict["officialPriority"] = None
    open_dict["assignedAtUtc"] = None
    open_dict["acknowledgedAtUtc"] = None
    open_dict["resolutionSubmittedAtUtc"] = None
    open_dict["closedAtUtc"] = None
    open_dict["slaPeriods"] = []
    open_dict["events"] = [open_dict["events"][0]]

    hist = EventReconstructor.reconstruct_complaint(AnonymizedComplaintExtract.model_validate(open_dict))
    assert hist.intake_verification_delay_hours is None
    assert hist.initial_ack_delay_hours is None
    assert hist.final_resolution_duration_hours is None
    assert hist.total_lifecycle_hours is None


# ---------------------------------------------------------
# 4. AnalyticsEtlPipeline Tests (C3, Archival, Empty Schema)
# ---------------------------------------------------------


def test_etl_pipeline_isolates_synthetic_and_real_exports(tmp_path: Path):
    real_c = AnonymizedComplaintExtract.model_validate(_sample_complaint_dict("GD-20261001-REAL"))
    syn_c = AnonymizedComplaintExtract.model_validate(_sample_complaint_dict("GD-20261001-SYNT"))

    pipeline = AnalyticsEtlPipeline(curated_dir=tmp_path)

    df_real, man_real = pipeline.process_batch([real_c], source_dataset="glassdesk_real", is_synthetic=False)
    real_paths = pipeline.export_curated(df_real, man_real)

    df_syn, man_syn = pipeline.process_batch([syn_c], source_dataset="synthetic_glassdesk", is_synthetic=True)
    syn_paths = pipeline.export_curated(df_syn, man_syn)

    assert real_paths["parquet"].name == "curated_real_complaints.parquet"
    assert syn_paths["parquet"].name == "curated_synthetic_complaints.parquet"
    assert real_paths["parquet"].exists() and syn_paths["parquet"].exists()
    assert len(pd.read_parquet(real_paths["parquet"])) == 1
    assert len(pd.read_parquet(syn_paths["parquet"])) == 1
    assert bool(pd.read_parquet(real_paths["parquet"])["is_synthetic"].iloc[0]) is False
    assert bool(pd.read_parquet(syn_paths["parquet"])["is_synthetic"].iloc[0]) is True


def test_etl_pipeline_rejects_mixed_or_colliding_provenance(tmp_path: Path):
    c1 = AnonymizedComplaintExtract.model_validate(_sample_complaint_dict("GD-20261001-0001"))
    pipeline = AnalyticsEtlPipeline(curated_dir=tmp_path)

    df_real, man_real = pipeline.process_batch([c1], source_dataset="glassdesk_real", is_synthetic=False)
    pipeline.export_curated(df_real, man_real, prefix="shared_export")

    df_syn, man_syn = pipeline.process_batch([c1], source_dataset="synthetic_glassdesk", is_synthetic=True)
    with pytest.raises(EtlValidationError, match="Provenance collision"):
        pipeline.export_curated(df_syn, man_syn, prefix="shared_export")


def test_etl_pipeline_preserves_and_archives_multiple_runs_without_collision(tmp_path: Path):
    c1 = AnonymizedComplaintExtract.model_validate(_sample_complaint_dict("GD-20261001-0001"))
    c2 = AnonymizedComplaintExtract.model_validate(_sample_complaint_dict("GD-20261001-0002"))
    pipeline = AnalyticsEtlPipeline(curated_dir=tmp_path)

    df1, man1 = pipeline.process_batch([c1], source_dataset="glassdesk_real", is_synthetic=False)
    df2, man2 = pipeline.process_batch([c1, c2], source_dataset="glassdesk_real", is_synthetic=False)

    # Simulate exact timestamp collision across rapid export runs
    fixed_dt = datetime(2026, 12, 7, 12, 0, 0, 123456, tzinfo=timezone.utc)
    with patch("app.etl.pipeline.datetime") as mock_dt:
        mock_dt.now.return_value = fixed_dt
        pipeline.export_curated(df1, man1)
        pipeline.export_curated(df1, man1)
        pipeline.export_curated(df2, man2)

    archived_parquets = list(tmp_path.glob("curated_real_complaints_archive_*.parquet"))
    archived_csvs = list(tmp_path.glob("curated_real_complaints_archive_*.csv"))
    archived_manifests = list(tmp_path.glob("curated_real_complaints_archive_*_manifest.json"))

    assert len(archived_parquets) == 2
    assert len(archived_csvs) == 2
    assert len(archived_manifests) == 2
    assert len(pd.read_parquet(tmp_path / "curated_real_complaints.parquet")) == 2


def test_etl_pipeline_empty_batch_preserves_complete_schema(tmp_path: Path):
    pipeline = AnalyticsEtlPipeline(curated_dir=tmp_path)
    df_empty, man_empty = pipeline.process_batch([], source_dataset="glassdesk_real", is_synthetic=False)

    assert len(df_empty) == 0
    assert tuple(df_empty.columns) == CURATED_COLUMNS
    assert "supervisor_decision_at_utc" in df_empty.columns
    assert "reopen_requested_at_utc" in df_empty.columns

    paths = pipeline.export_curated(df_empty, man_empty)
    df_loaded = pd.read_parquet(paths["parquet"])
    assert len(df_loaded) == 0
    assert tuple(df_loaded.columns) == CURATED_COLUMNS


def test_etl_pipeline_deduplicates_overlapping_extractions_and_synthetic_integration(tmp_path: Path):
    now = datetime(2026, 12, 1, 10, 0, 0, tzinfo=timezone.utc)
    old_c = AnonymizedComplaintExtract.model_validate(
        _sample_complaint_dict("GD-20261201-AAAA", updated_at=now)
    )
    new_c = AnonymizedComplaintExtract.model_validate(
        _sample_complaint_dict("GD-20261201-AAAA", updated_at=now + timedelta(hours=2))
    )

    pipeline = AnalyticsEtlPipeline(curated_dir=tmp_path)
    df_dedup, man_dedup = pipeline.process_batch([old_c, new_c], source_dataset="overlap", is_synthetic=False)
    assert len(df_dedup) == 1
    assert man_dedup["duplicates_resolved_count"] == 1

    # End-to-end reconstruction & ETL over Step 3 synthetic dataset
    syn_bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=60, seed=42))
    validated = [AnonymizedComplaintExtract.model_validate(r.model_dump(exclude={"is_synthetic", "dataset_version", "generator_version", "scenario_name"})) for r in syn_bundle.complaints]
    df_syn, man_syn = pipeline.process_batch(validated, source_dataset="synthetic_glassdesk", is_synthetic=True)
    assert len(df_syn) == 60
    assert bool(df_syn["is_valid_chronology"].all()) is True
    assert set(df_syn.columns).isdisjoint(PROHIBITED_PII_KEYS)