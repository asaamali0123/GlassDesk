from __future__ import annotations

import json
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

import pandas as pd
import pytest
from fastapi.testclient import TestClient

from app.core.config import Settings, get_settings
from app.core.security import IDS_API_KEY_HEADER
from app.data.synthetic_catalog import PROHIBITED_PII_KEYS
from app.main import create_app
from app.models.prediction_schemas import (
    ComplaintInferenceFeatures,
    DelayRiskPredictionRequest,
    DemandPredictionRequest,
    DepartmentPerformancePredictionRequest,
    HotspotPredictionRequest,
)
from app.models.schemas import ModelDatasetProvenance, PredictionRiskTier
from app.training.trainer import ModelTrainer

SAMPLE_KEY = "test_prediction_api_key_32chars_01"


@pytest.fixture(scope="module")
def trained_artifacts_dir(tmp_path_factory: pytest.TempPathFactory) -> Path:
    temp_dir = tmp_path_factory.mktemp("artifacts")
    v2_path = get_settings().curated_data_path / "curated_synthetic_v2_complaints.parquet"
    if not v2_path.exists():
        pytest.skip("curated_synthetic_v2_complaints.parquet is required for prediction tests.")

    df_v2 = pd.read_parquet(v2_path)
    trainer = ModelTrainer(artifacts_dir=temp_dir)
    trainer.train_all_synthetic_v2(df_v2)
    return temp_dir


@pytest.fixture()
def client(trained_artifacts_dir: Path):
    app = create_app()
    test_settings = Settings(
        _env_file=None,
        IDS_API_KEY=SAMPLE_KEY,
    )
    app.dependency_overrides[get_settings] = lambda: test_settings

    from app.services import prediction_service
    orig_init = prediction_service.PredictionService.__init__
    prediction_service.PredictionService.__init__ = lambda s, a=None: orig_init(s, artifacts_dir=trained_artifacts_dir)

    yield TestClient(app)

    prediction_service.PredictionService.__init__ = orig_init
    app.dependency_overrides.clear()


def test_task3_training_artifacts_and_checksum_integrity(trained_artifacts_dir: Path):
    models_dir = trained_artifacts_dir / "models"
    meta_dir = trained_artifacts_dir / "metadata"

    expected_models = [
        "demand_forecast_synthetic_v1.0.0.joblib",
        "delay_risk_synthetic_v1.0.0.joblib",
        "dept_performance_synthetic_v1.0.0.joblib",
        "hotspot_forecast_synthetic_v1.0.0.joblib",
    ]
    for m in expected_models:
        assert (models_dir / m).exists()
        manifest_file = meta_dir / f"{m}.json"
        assert manifest_file.exists()

        content = json.loads(manifest_file.read_text(encoding="utf-8"))
        assert content["provenance"]["dataset_type"] == "synthetic"
        assert len(content["provenance"]["checksum_sha256"]) == 64
        assert content["is_advisory_only"] is True


def test_predictions_api_requires_auth(client: TestClient):
    for endpoint, req_body in [
        ("/api/v1/predictions/demand", {"horizon_days": 14}),
        ("/api/v1/predictions/department-performance", {"horizon_periods": 3}),
        ("/api/v1/predictions/hotspots", {"top_k": 3}),
    ]:
        resp = client.post(endpoint, json=req_body)
        assert resp.status_code == 401

        resp_bad_key = client.post(endpoint, headers={IDS_API_KEY_HEADER: "wrong_key"}, json=req_body)
        assert resp_bad_key.status_code == 401


def test_predict_demand_success_and_recursive_multistep(client: TestClient):
    req = DemandPredictionRequest(
        dataset=ModelDatasetProvenance.SYNTHETIC,
        horizon_days=14,
        department_id="syn_dept_ws",
    )
    resp = client.post(
        "/api/v1/predictions/demand",
        headers={IDS_API_KEY_HEADER: SAMPLE_KEY},
        json=req.model_dump(mode="json"),
    )
    assert resp.status_code == 200
    data = resp.json()

    assert data["is_advisory"] is True
    assert data["provenance"] == "synthetic"
    assert data["horizon_days"] == 14
    assert len(data["daily_forecasts"]) == 14
    assert data["total_forecasted_volume"] > 0
    assert "Trained ML Model Available" in data["readiness_status"]

    # Verify uncertainty intervals are present and valid
    for pt in data["daily_forecasts"]:
        assert pt["uncertainty_available"] is True
        assert pt["confidence_interval_p10"] <= pt["predicted_complaint_count"] <= pt["confidence_interval_p90"]

    assert "C:\\" not in resp.text
    assert "/Users/" not in resp.text


def test_predict_delay_risk_success_and_display_bands(client: TestClient):
    now = datetime.now(timezone.utc)

    features_high = ComplaintInferenceFeatures(
        assigned_department_id="syn_dept_ws",
        category_id="syn_cat_04",
        approximate_area="Gulberg III",
        official_priority=4,
        citizen_urgency=3,
        transfer_count=2,
        citizen_evidence_count=1,
        created_at_utc=now - timedelta(hours=36),
        assigned_at_utc=now - timedelta(hours=34),
        acknowledged_at_utc=now - timedelta(hours=30),
        ack_deadline_utc=now - timedelta(hours=32),
        resolution_sla_deadline_utc=now + timedelta(hours=4),
        initial_ack_delay_hours=4.0,
        prediction_time_utc=now,
    )
    req_high = DelayRiskPredictionRequest(
        dataset=ModelDatasetProvenance.SYNTHETIC,
        complaint_features=features_high,
    )
    resp_high = client.post(
        "/api/v1/predictions/delay-risk",
        headers={IDS_API_KEY_HEADER: SAMPLE_KEY},
        json=req_high.model_dump(mode="json"),
    )
    assert resp_high.status_code == 200
    data_high = resp_high.json()

    assert 0.0 <= data_high["breach_probability"] <= 1.0
    assert data_high["risk_tier"] in ("Low", "Medium", "High")
    assert "%" in data_high["display_badge"]
    assert len(data_high["contributing_factors"]) >= 1

    features_low = ComplaintInferenceFeatures(
        assigned_department_id="syn_dept_ws",
        category_id="syn_cat_04",
        approximate_area="Gulberg III",
        official_priority=1,
        citizen_urgency=1,
        transfer_count=0,
        citizen_evidence_count=0,
        created_at_utc=now - timedelta(hours=2),
        assigned_at_utc=now - timedelta(hours=1),
        acknowledged_at_utc=now - timedelta(minutes=30),
        ack_deadline_utc=now + timedelta(hours=23),
        resolution_sla_deadline_utc=now + timedelta(hours=238),
        initial_ack_delay_hours=0.5,
        prediction_time_utc=now,
    )
    req_low = DelayRiskPredictionRequest(
        dataset=ModelDatasetProvenance.SYNTHETIC,
        complaint_features=features_low,
    )
    resp_low = client.post(
        "/api/v1/predictions/delay-risk",
        headers={IDS_API_KEY_HEADER: SAMPLE_KEY},
        json=req_low.model_dump(mode="json"),
    )
    assert resp_low.status_code == 200
    data_low = resp_low.json()
    assert data_low["breach_probability"] < 0.35
    assert data_low["risk_tier"] == "Low"


def test_predict_delay_risk_rejects_leakage_and_pii_fields(client: TestClient):
    payload = {
        "dataset": "synthetic",
        "complaint_features": {
            "assigned_department_id": "syn_dept_ws",
            "category_id": "syn_cat_04",
            "approximate_area": "Gulberg III",
            "official_priority": 2,
            "created_at_utc": datetime.now(timezone.utc).isoformat(),
            "status": 10,
        },
    }
    resp = client.post(
        "/api/v1/predictions/delay-risk",
        headers={IDS_API_KEY_HEADER: SAMPLE_KEY},
        json=payload,
    )
    assert resp.status_code in (400, 422)


def test_predict_department_performance_labels_statistical_baseline(client: TestClient):
    req = DepartmentPerformancePredictionRequest(
        dataset=ModelDatasetProvenance.SYNTHETIC,
        department_id="syn_dept_ws",
        horizon_periods=3,
    )
    resp = client.post(
        "/api/v1/predictions/department-performance",
        headers={IDS_API_KEY_HEADER: SAMPLE_KEY},
        json=req.model_dump(mode="json"),
    )
    assert resp.status_code == 200
    data = resp.json()

    assert data["is_advisory"] is True
    assert data["is_ml_trained"] is False
    assert "Statistical Baseline" in data["model_type"]
    assert len(data["metric_forecasts"]) == 7


def test_predict_hotspots_enforces_k_ge_5_suppression(client: TestClient):
    req = HotspotPredictionRequest(
        dataset=ModelDatasetProvenance.SYNTHETIC,
        horizon_weeks=2,
        top_k=3,
    )
    resp = client.post(
        "/api/v1/predictions/hotspots",
        headers={IDS_API_KEY_HEADER: SAMPLE_KEY},
        json=req.model_dump(mode="json"),
    )
    assert resp.status_code == 200
    data = resp.json()

    assert len(data["top_hotspots"]) <= 3
    for spot in data["top_hotspots"]:
        assert spot["forecasted_complaint_count"] >= 5.0
        assert spot["is_suppressed"] is False
        assert "@" not in spot["approximate_area"]


def test_department_filtering_produces_distinct_forecasts_across_all_capabilities(client: TestClient):
    headers = {IDS_API_KEY_HEADER: SAMPLE_KEY}

    # All departments vs Water & Sanitation vs Public Education
    d_all = client.post("/api/v1/predictions/demand", headers=headers, json={"dataset": "synthetic", "horizon_days": 14}).json()
    d_ws = client.post("/api/v1/predictions/demand", headers=headers, json={"dataset": "synthetic", "horizon_days": 14, "department_id": "syn_dept_ws"}).json()
    d_pe = client.post("/api/v1/predictions/demand", headers=headers, json={"dataset": "synthetic", "horizon_days": 14, "department_id": "syn_dept_pe"}).json()

    assert d_all["total_forecasted_volume"] > d_ws["total_forecasted_volume"] > d_pe["total_forecasted_volume"]
    assert len(d_all["historical_daily"]) >= 14
    assert len(d_ws["historical_daily"]) >= 14

    # Performance comparisons present when unfiltered, distinct per department
    p_all = client.post("/api/v1/predictions/department-performance", headers=headers, json={"dataset": "synthetic", "horizon_periods": 3}).json()
    p_ws = client.post("/api/v1/predictions/department-performance", headers=headers, json={"dataset": "synthetic", "horizon_periods": 3, "department_id": "syn_dept_ws"}).json()
    p_pe = client.post("/api/v1/predictions/department-performance", headers=headers, json={"dataset": "synthetic", "horizon_periods": 3, "department_id": "syn_dept_pe"}).json()

    assert len(p_all["department_comparisons"]) == 5
    assert p_ws["department_comparisons"] == []
    ws_vals = {m["metric_key"]: m["forecasted_value"] for m in p_ws["metric_forecasts"]}
    pe_vals = {m["metric_key"]: m["forecasted_value"] for m in p_pe["metric_forecasts"]}
    assert ws_vals != pe_vals

    # Hotspots filtered by department return department-filtered results
    h_all = client.post("/api/v1/predictions/hotspots", headers=headers, json={"dataset": "synthetic", "horizon_weeks": 4, "top_k": 5}).json()
    h_pe = client.post("/api/v1/predictions/hotspots", headers=headers, json={"dataset": "synthetic", "horizon_weeks": 4, "department_id": "syn_dept_pe", "top_k": 5}).json()
    assert h_pe["department_id"] == "syn_dept_pe"
    assert sum(x["forecasted_complaint_count"] for x in h_all["top_hotspots"]) > sum(x["forecasted_complaint_count"] for x in h_pe["top_hotspots"])


def test_real_dataset_and_missing_filter_handle_readiness_and_suppression(client: TestClient):
    headers = {IDS_API_KEY_HEADER: SAMPLE_KEY}

    # Unknown department yields honest insufficient-data 0 volume with uncertainty disabled
    d_empty = client.post(
        "/api/v1/predictions/demand",
        headers=headers,
        json={"dataset": "synthetic", "horizon_days": 7, "department_id": "nonexistent_dept"},
    ).json()
    assert d_empty["total_forecasted_volume"] == 0.0
    assert "Insufficient Data" in d_empty["readiness_status"]
    assert all(pt["uncertainty_available"] is False for pt in d_empty["daily_forecasts"])

    # Real dataset uses real curated records (never synthetic baseline leakage)
    d_real = client.post("/api/v1/predictions/demand", headers=headers, json={"dataset": "real", "horizon_days": 7}).json()
    assert d_real["provenance"] == "real"
    assert "Baseline Mode" in d_real["readiness_status"]

    p_real = client.post("/api/v1/predictions/department-performance", headers=headers, json={"dataset": "real", "horizon_periods": 3}).json()
    assert p_real["provenance"] == "real"
    assert len(p_real["metric_forecasts"]) == 7

    # Sparse category on real data triggers k>=5 suppression
    h_real_cat = client.post(
        "/api/v1/predictions/hotspots",
        headers=headers,
        json={"dataset": "real", "horizon_weeks": 2, "category_id": "School Facility Damage", "top_k": 5},
    ).json()
    assert h_real_cat["provenance"] == "real"
    assert h_real_cat["suppressed_localities_count"] >= 0
    for spot in h_real_cat["top_hotspots"]:
        assert spot["forecasted_complaint_count"] >= 5.0
