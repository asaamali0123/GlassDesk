import logging
from datetime import datetime, timezone

import pytest
from fastapi.testclient import TestClient
from pydantic import ValidationError

from app.core.config import Settings, get_settings
from app.core.security import IDS_API_KEY_HEADER, verify_api_key_constant_time
from app.main import create_app
from app.schemas.extraction import AnalyticsExtractResponse

SAMPLE_IDS_KEY = "sample_python_ids_test_key_32chars_01"
WRONG_IDS_KEY = "wrong_python_ids_test_key_32chars_99"
SAMPLE_CSHARP_KEY = "sample_csharp_extract_key_32chars_01"


@pytest.fixture()
def make_client():
    app = create_app()

    def _build(ids_api_key: str = SAMPLE_IDS_KEY, csharp_key: str = SAMPLE_CSHARP_KEY) -> TestClient:
        test_settings = Settings(
            _env_file=None,
            IDS_API_KEY=ids_api_key,
            CSHARP_IDS_SERVICE_KEY=csharp_key,
        )
        app.dependency_overrides[get_settings] = lambda: test_settings
        return TestClient(app)

    yield _build
    app.dependency_overrides.clear()


def test_public_health_endpoints_return_200_and_never_expose_secrets(make_client):
    client = make_client(ids_api_key=SAMPLE_IDS_KEY, csharp_key=SAMPLE_CSHARP_KEY)

    for path in ("/api/v1/health", "/health"):
        resp = client.get(path)
        assert resp.status_code == 200
        body = resp.json()
        assert body["status"] == "ok"
        assert body["service"] == "GlassDesk.IDS"
        assert body["inbound_auth_configured"] is True
        assert body["csharp_extractor_configured"] is True
        assert SAMPLE_IDS_KEY not in resp.text
        assert SAMPLE_CSHARP_KEY not in resp.text

    settings_repr = repr(Settings(_env_file=None, IDS_API_KEY=SAMPLE_IDS_KEY, CSHARP_IDS_SERVICE_KEY=SAMPLE_CSHARP_KEY))
    assert SAMPLE_IDS_KEY not in settings_repr
    assert SAMPLE_CSHARP_KEY not in settings_repr


@pytest.mark.parametrize("configured_key", ["", "   \t  "])
def test_secure_endpoint_fails_closed_with_503_when_unconfigured(make_client, configured_key):
    client = make_client(ids_api_key=configured_key)
    resp = client.get("/api/v1/health/auth-check", headers={IDS_API_KEY_HEADER: SAMPLE_IDS_KEY})
    assert resp.status_code == 503
    assert SAMPLE_IDS_KEY not in resp.text


def test_secure_endpoint_rejects_missing_blank_duplicate_and_invalid_keys_with_401(make_client, caplog):
    client = make_client(ids_api_key=SAMPLE_IDS_KEY)

    with caplog.at_level(logging.WARNING):
        # 1. Missing header
        r_missing = client.get("/api/v1/health/auth-check")
        assert r_missing.status_code == 401

        # 2. Blank / whitespace header
        r_blank = client.get("/api/v1/health/auth-check", headers={IDS_API_KEY_HEADER: "   "})
        assert r_blank.status_code == 401

        # 3. Duplicate headers
        r_dup = client.get(
            "/api/v1/health/auth-check",
            headers=[(IDS_API_KEY_HEADER, SAMPLE_IDS_KEY), (IDS_API_KEY_HEADER, SAMPLE_IDS_KEY)],
        )
        assert r_dup.status_code == 401

        # 4. Wrong key
        r_wrong = client.get("/api/v1/health/auth-check", headers={IDS_API_KEY_HEADER: WRONG_IDS_KEY})
        assert r_wrong.status_code == 401

    assert SAMPLE_IDS_KEY not in caplog.text
    assert WRONG_IDS_KEY not in caplog.text


def test_secure_endpoint_accepts_valid_key_with_security_headers(make_client):
    client = make_client(ids_api_key=SAMPLE_IDS_KEY)
    resp = client.get("/api/v1/health/auth-check", headers={IDS_API_KEY_HEADER: SAMPLE_IDS_KEY})

    assert resp.status_code == 200
    assert resp.json()["status"] == "authenticated"
    assert resp.headers.get("X-Content-Type-Options") == "nosniff"
    assert resp.headers.get("Cache-Control") == "no-store"


def test_constant_time_verification_helper():
    assert verify_api_key_constant_time("abc123", "abc123") is True
    assert verify_api_key_constant_time("abc123", "abc124") is False
    assert verify_api_key_constant_time("abc123", "short") is False


def test_settings_url_and_path_resolution():
    s = Settings(
        _env_file=None,
        CSHARP_API_BASE_URL="https://localhost:7142/",
        CSHARP_EXTRACT_ENDPOINT="api/internal/v1/analytics-extract",
    )
    assert s.csharp_extract_url == "https://localhost:7142/api/internal/v1/analytics-extract"
    assert s.raw_data_path.name == "raw"
    assert s.curated_data_path.name == "curated"


def _sample_csharp_payload() -> dict:
    now_iso = datetime.now(timezone.utc).isoformat()
    return {
        "schemaVersion": "1.0.0",
        "extractedAtUtc": now_iso,
        "page": 1,
        "pageSize": 100,
        "totalPages": 1,
        "totalComplaints": 1,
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
        "departments": [
            {"id": "dept_ms", "name": "Municipal Services", "code": "MS"},
            {"id": "dept_ws", "name": "Water and Sanitation", "code": "WS"},
        ],
        "categories": [
            {"id": "cat_1", "name": "Water Leakage", "defaultDepartmentId": "dept_ws"},
        ],
        "complaints": [
            {
                "publicComplaintId": "GD-20261206-7K9A",
                "categoryId": "cat_1",
                "categoryName": "Water Leakage",
                "assignedDepartmentId": "dept_ws",
                "assignedDepartmentName": "Water and Sanitation",
                "approximateArea": "Sector G-10/4",
                "citizenUrgency": 3,
                "officialPriority": 3,
                "status": 3,
                "transferCount": 0,
                "reopenCount": 0,
                "hasCitizenFeedback": True,
                "citizenRating": 5,
                "citizenEvidenceCount": 1,
                "departmentOperationalEvidenceCount": 0,
                "resolutionEvidenceCount": 1,
                "createdAtUtc": now_iso,
                "assignedAtUtc": now_iso,
                "acknowledgedAtUtc": now_iso,
                "resolutionSubmittedAtUtc": None,
                "reviewDeadlineUtc": None,
                "closedAtUtc": None,
                "disputedAtUtc": None,
                "supervisorDecisionAtUtc": None,
                "reopenRequestedAtUtc": None,
                "reopenedAtUtc": None,
                "updatedAtUtc": now_iso,
                "ackSlaStartedAtUtc": now_iso,
                "ackDeadlineUtc": now_iso,
                "ackSlaMet": True,
                "resolutionSlaStartedAtUtc": now_iso,
                "resolutionSlaDeadlineUtc": now_iso,
                "resolutionSlaStoppedAtUtc": None,
                "resolutionSlaMet": None,
                "slaPolicyVersion": 1,
                "slaPeriods": [],
                "events": [
                    {
                        "actionType": "Department Acknowledgment",
                        "actorRole": 3,
                        "fromStatus": 2,
                        "toStatus": 3,
                        "fromDepartmentId": None,
                        "fromDepartmentName": None,
                        "toDepartmentId": "dept_ws",
                        "toDepartmentName": "Water and Sanitation",
                        "previousAcknowledgedAtUtc": None,
                        "timestampUtc": now_iso,
                    }
                ],
            }
        ],
        "snapshotUpperBoundUtc": now_iso,
        "hasMore": False,
        "nextCursorUpdatedAtUtc": None,
        "nextCursorCreatedAtUtc": None,
        "nextCursorPublicComplaintId": None,
        "extractionMode": "Incremental",
    }


def test_extraction_schema_validates_csharp_camel_case_payload():
    payload = _sample_csharp_payload()
    parsed = AnalyticsExtractResponse.model_validate(payload)

    assert parsed.schema_version == "1.0.0"
    assert parsed.extraction_mode == "Incremental"
    assert parsed.complaints[0].public_complaint_id == "GD-20261206-7K9A"
    assert parsed.complaints[0].citizen_rating == 5
    assert parsed.complaints[0].events[0].actor_role == 3


def test_extraction_schema_forbids_pii_title_and_out_of_range_rating():
    payload_with_title = _sample_csharp_payload()
    payload_with_title["complaints"][0]["title"] = "Leakage at House 12"

    with pytest.raises(ValidationError):
        AnalyticsExtractResponse.model_validate(payload_with_title)

    payload_with_email = _sample_csharp_payload()
    payload_with_email["complaints"][0]["citizenEmail"] = "user@example.com"

    with pytest.raises(ValidationError):
        AnalyticsExtractResponse.model_validate(payload_with_email)

    payload_bad_rating = _sample_csharp_payload()
    payload_bad_rating["complaints"][0]["citizenRating"] = 0

    with pytest.raises(ValidationError):
        AnalyticsExtractResponse.model_validate(payload_bad_rating)