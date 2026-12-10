from __future__ import annotations
import hashlib
from dataclasses import dataclass
from pathlib import Path
from typing import Any
import joblib
from app.models.schemas import ModelArtifactManifest
class ArtifactError(Exception):
    """Base exception for model artifact failures."""
class ArtifactNotFoundError(ArtifactError):
    """Raised when the specified model file does not exist."""
class ArtifactCorruptedError(ArtifactError):
    """Raised when the artifact file's SHA-256 checksum fails verification."""
@dataclass(frozen=True)
class DeterministicTrainingConfig:
    random_state: int = 42
    test_size_ratio: float = 0.20
    validation_size_ratio: float = 0.15
    cv_folds: int = 5
    default_n_jobs: int = 1
class ModelArtifactManager:
    """
    Safely stores and loads serialized scikit-learn models using joblib
    with cryptographic SHA-256 checksum verification and manifest tracking.
    """
    def __init__(self, artifacts_dir: Path) -> None:
        self.artifacts_dir = artifacts_dir
        self.models_dir = artifacts_dir / "models"
        self.metadata_dir = artifacts_dir / "metadata"
        self.models_dir.mkdir(parents=True, exist_ok=True)
        self.metadata_dir.mkdir(parents=True, exist_ok=True)
    @staticmethod
    def compute_file_sha256(file_path: Path) -> str:
        sha256 = hashlib.sha256()
        with open(file_path, "rb") as f:
            while chunk := f.read(65536):
                sha256.update(chunk)
        return sha256.hexdigest()
    def save_artifact(
        self,
        model_object: Any,
        manifest: ModelArtifactManifest,
        filename: str,
    ) -> tuple[Path, Path]:
        model_path = self.models_dir / filename
        metadata_path = self.metadata_dir / f"{filename}.json"
        joblib.dump(model_object, model_path, compress=3)
        actual_checksum = self.compute_file_sha256(model_path)
        if manifest.provenance.checksum_sha256 != actual_checksum:
            manifest = manifest.model_copy(
                update={
                    "provenance": manifest.provenance.model_copy(
                        update={"checksum_sha256": actual_checksum}
                    )
                }
            )
        metadata_path.write_text(
            manifest.model_dump_json(indent=2) + "\n", encoding="utf-8"
        )
        return model_path, metadata_path
    def load_artifact(
        self,
        filename: str,
    ) -> tuple[Any, ModelArtifactManifest]:
        model_path = self.models_dir / filename
        metadata_path = self.metadata_dir / f"{filename}.json"
        if not model_path.exists():
            raise ArtifactNotFoundError(
                f"Model artifact '{filename}' not found at {model_path}."
            )
        if not metadata_path.exists():
            raise ArtifactNotFoundError(
                f"Model metadata manifest '{filename}.json' not found at {metadata_path}."
            )
        manifest = ModelArtifactManifest.model_validate_json(
            metadata_path.read_text(encoding="utf-8")
        )
        actual_checksum = self.compute_file_sha256(model_path)
        if actual_checksum != manifest.provenance.checksum_sha256:
            raise ArtifactCorruptedError(
                f"Artifact integrity violation: Checksum mismatch for '{filename}'. "
                f"Expected {manifest.provenance.checksum_sha256}, got {actual_checksum}."
            )
        model_object = joblib.load(model_path)
        return model_object, manifest
