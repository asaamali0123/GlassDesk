from __future__ import annotations
from pathlib import Path
import pytest
from sklearn.linear_model import LogisticRegression
from app.models.schemas import (
    ModelArtifactManifest,
    ModelDatasetProvenance,
    ModelEvaluationMetrics,
    ModelProvenance,
    PredictionRiskTier,
    PredictionResult,
)
from app.training.config import (
    ArtifactCorruptedError,
    ArtifactNotFoundError,
    DeterministicTrainingConfig,
    ModelArtifactManager,
)
def create_dummy_manifest(checksum: str, dataset_type: ModelDatasetProvenance = ModelDatasetProvenance.SYNTHETIC) -> ModelArtifactManifest:
    return ModelArtifactManifest(
        provenance=ModelProvenance(
            dataset_type=dataset_type,
            dataset_version="1.0.0",
            generator_version="1.0.0" if dataset_type == ModelDatasetProvenance.SYNTHETIC else None,
            model_name="dummy_delay_model",
            model_version="1.0.0",
            training_sample_count=500,
            checksum_sha256=checksum,
        ),
        algorithm_name="LogisticRegression",
        feature_names=["official_priority", "transfer_count", "elapsed_hours"],
        target_name="is_sla_breached",
        metrics=ModelEvaluationMetrics(
            metric_name="pr_auc",
            primary_metric_value=0.78,
            baseline_metric_value=0.55,
            is_better_than_baseline=True,
            evaluation_sample_count=100,
        ),
    )
def test_deterministic_training_config():
    config = DeterministicTrainingConfig()
    assert config.random_state == 42
    assert config.test_size_ratio == 0.20
    assert config.cv_folds == 5
def test_manifest_rejects_pii_features():
    with pytest.raises(ValueError, match="Privacy violation"):
        ModelArtifactManifest(
            provenance=ModelProvenance(
                dataset_type=ModelDatasetProvenance.SYNTHETIC,
                dataset_version="1.0.0",
                generator_version="1.0.0",
                model_name="bad_model",
                model_version="1.0.0",
                training_sample_count=100,
                checksum_sha256="a" * 64,
            ),
            algorithm_name="Test",
            feature_names=["priority", "citizen_name_leak"],
            target_name="target",
            metrics=ModelEvaluationMetrics(
                metric_name="acc",
                primary_metric_value=0.9,
                baseline_metric_value=0.5,
                is_better_than_baseline=True,
                evaluation_sample_count=50,
            ),
        )
def test_manifest_provenance_requires_generator_version_for_synthetic():
    with pytest.raises(ValueError, match="generator_version is mandatory"):
        ModelProvenance(
            dataset_type=ModelDatasetProvenance.SYNTHETIC,
            dataset_version="1.0.0",
            generator_version=None,
            model_name="bad_prov",
            model_version="1.0.0",
            training_sample_count=100,
            checksum_sha256="b" * 64,
        )
def test_artifact_manager_save_and_load_success(tmp_path: Path):
    manager = ModelArtifactManager(tmp_path)
    model = LogisticRegression(random_state=42)
    dummy_checksum = "0" * 64
    manifest = create_dummy_manifest(dummy_checksum)
    model_path, meta_path = manager.save_artifact(model, manifest, "test_model.joblib")
    assert model_path.exists()
    assert meta_path.exists()
    loaded_model, loaded_manifest = manager.load_artifact("test_model.joblib")
    assert loaded_manifest.provenance.model_name == "dummy_delay_model"
    assert loaded_manifest.provenance.checksum_sha256 == manager.compute_file_sha256(model_path)
    assert isinstance(loaded_model, LogisticRegression)
def test_artifact_manager_detects_corrupted_artifact(tmp_path: Path):
    manager = ModelArtifactManager(tmp_path)
    model = LogisticRegression()
    dummy_checksum = "0" * 64
    manifest = create_dummy_manifest(dummy_checksum)
    model_path, _ = manager.save_artifact(model, manifest, "corrupt_test.joblib")
    with open(model_path, "ab") as f:
        f.write(b"CORRUPTED_BYTES")
    with pytest.raises(ArtifactCorruptedError, match="integrity violation"):
        manager.load_artifact("corrupt_test.joblib")
def test_artifact_manager_missing_file_raises_not_found(tmp_path: Path):
    manager = ModelArtifactManager(tmp_path)
    with pytest.raises(ArtifactNotFoundError, match="not found"):
        manager.load_artifact("non_existent_model.joblib")
def test_prediction_result_schema_validation():
    pred = PredictionResult(
        prediction_id="pred_001",
        target_name="is_sla_breached",
        predicted_value=1,
        probability=0.82,
        risk_tier=PredictionRiskTier.HIGH,
        provenance=ModelDatasetProvenance.SYNTHETIC,
        model_version="1.0.0",
    )
    assert pred.risk_tier == PredictionRiskTier.HIGH
    assert pred.is_advisory is True
