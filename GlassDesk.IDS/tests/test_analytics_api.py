from __future__ import annotations

import json
from datetime import datetime, timezone
from pathlib import Path

import pandas as pd
import pytest
from fastapi.testclient import TestClient

from app.core.config import Settings, get_settings
from app.core.security import IDS_API_KEY_HEADER
from app.data.synthetic_catalog import PROHIBITED_PII_KEYS
from app.data.synthetic_generator import generate_synthetic_dataset
from app.etl.pipeline import AnalyticsEtlPipeline
from app.main import create_app
from app.schemas.extraction import AnonymizedComplaintExtract
from app.schemas.synthetic import SyntheticGeneratorConfig

SAMPLE_API_KEY = "sample_test_key_placeholder_32chars_len"
WRONG_API_KEY = "incorrect_sample_key_placeholder_val"


@pytest.fixture()
def client_with_curated_data(tmp_path: Path):
    curated_dir = tmp_path / "curated"
    curated_dir.mkdir(parents=True, exist_ok=True)

    # 1. Export 60 synthetic complaints to curated directory (across 2025-07 to 2027-01)
    bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=60, seed=42))
    extracts = [
        AnonymizedComplaintExtract.model_validate(
            r.model_dump(exclude={"is_synthetic", "dataset_version", "generator_version", "scenario_name"})
        )
        for r in bundle.complaints
    ]
    pipeline = AnalyticsEtlPipeline(curated_dir=curated_dir)
    df_syn, man_syn = pipeline.process_batch(
        extracts, source_dataset="synthetic_glassdesk", is_synthetic=True
    )
    pipeline.export_curated(df_syn, man_syn)

    # 2. Setup FastAPI test app overriding settings
    app = create_app()
    test_settings = Settings(
        _env_file=None,
        IDS_API_KEY=SAMPLE_API_KEY,
        IDS_DATA_CURATED_DIR=str(curated_dir),
    )
    app.dependency_overrides[get_settings] = lambda: test_settings

    yield TestClient(app)
    app.dependency_overrides.clear()


def test_analytics_report_unconfigured_key_returns_503(tmp_path: Path):
    app = create_app()
    unconfigured_settings = Settings(
        _env_file=None,
        IDS_API_KEY="",
        IDS_DATA_CURATED_DIR=str(tmp_path),
    )
    app.dependency_overrides[get_settings] = lambda: unconfigured_settings
    client = TestClient(app)

    resp = client.get(
        "/api/v1/analytics/report?dataset=synthetic",
        headers={IDS_API_KEY_HEADER: SAMPLE_API_KEY},
    )
    assert resp.status_code == 503
    assert "Service Unavailable" in resp.json()["detail"]
    app.dependency_overrides.clear()


def test_analytics_report_missing_or_invalid_key_returns_401(client_with_curated_data: TestClient):
    client = client_with_curated_data

    # Missing header
    r1 = client.get("/api/v1/analytics/report?dataset=synthetic")
    assert r1.status_code == 401

    # Invalid header
    r2 = client.get(
        "/api/v1/analytics/report?dataset=synthetic",
        headers={IDS_API_KEY_HEADER: WRONG_API_KEY},
    )
    assert r2.status_code == 401


def test_analytics_report_invalid_query_params_returns_400_or_422(client_with_curated_data: TestClient):
    client = client_with_curated_data
    headers = {IDS_API_KEY_HEADER: SAMPLE_API_KEY}

    # Invalid dataset literal
    r1 = client.get("/api/v1/analytics/report?dataset=unknown_dataset", headers=headers)
    assert r1.status_code == 422

    # from_utc > to_utc
    r2 = client.get(
        "/api/v1/analytics/report?dataset=synthetic&from_utc=2026-12-10T00:00:00Z&to_utc=2026-12-01T00:00:00Z",
        headers=headers,
    )
    assert r2.status_code == 400
    assert "cannot be later than to_utc" in r2.json()["detail"]


def test_analytics_report_synthetic_dataset_success(client_with_curated_data: TestClient):
    client = client_with_curated_data
    headers = {IDS_API_KEY_HEADER: SAMPLE_API_KEY}

    # Pass as_of_utc covering the full synthetic window (up to 2027-01-01)
    resp = client.get(
        "/api/v1/analytics/report?dataset=synthetic&as_of_utc=2027-01-01T00:00:00Z",
        headers=headers,
    )
    assert resp.status_code == 200

    data = resp.json()
    assert data["is_synthetic"] is True
    assert data["source_dataset"] == "synthetic_glassdesk"
    assert data["total_records_evaluated"] == 60
    assert "overall_indicators" in data
    assert "departments" in data
    assert len(data["departments"]) == 5
    assert len(data["monthly_trends"]) > 0
    assert len(data["quarterly_trends"]) > 0

    # Privacy check on JSON text
    json_text = json.dumps(data)
    for bad_key in PROHIBITED_PII_KEYS:
        assert f'"{bad_key}"' not in json_text


def test_analytics_report_empty_real_dataset_graceful_handling(client_with_curated_data: TestClient):
    client = client_with_curated_data
    headers = {IDS_API_KEY_HEADER: SAMPLE_API_KEY}

    # Real data has not been exported yet, returns graceful empty report
    resp = client.get("/api/v1/analytics/report?dataset=real", headers=headers)
    assert resp.status_code == 200

    data = resp.json()
    assert data["is_synthetic"] is False
    assert data["total_records_evaluated"] == 0
    assert data["overall_composite_score"]["score"] is None
    assert "Insufficient Coverage" in data["overall_composite_score"]["status_label"]
    assert data["monthly_trends"] == []