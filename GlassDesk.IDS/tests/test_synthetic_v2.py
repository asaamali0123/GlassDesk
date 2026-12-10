from __future__ import annotations
from pathlib import Path
import pytest
from app.data.synthetic_generator import generate_synthetic_dataset
from app.etl.pipeline import AnalyticsEtlPipeline
from app.schemas.synthetic import SyntheticGeneratorConfig
def test_synthetic_v2_deterministic_generation():
    cfg1 = SyntheticGeneratorConfig(record_count=500, seed=42)
    cfg2 = SyntheticGeneratorConfig(record_count=500, seed=42)
    b1 = generate_synthetic_dataset(cfg1)
    b2 = generate_synthetic_dataset(cfg2)
    assert len(b1.complaints) == len(b2.complaints)
    assert b1.manifest.model_dump(mode="json") == b2.manifest.model_dump(mode="json")
def test_synthetic_v2_scale_and_deduplication(tmp_path: Path):
    cfg = SyntheticGeneratorConfig(record_count=5000, seed=42)
    bundle = generate_synthetic_dataset(cfg)
    assert len(bundle.complaints) == 5000
    etl = AnalyticsEtlPipeline(curated_dir=tmp_path)
    df, manifest = etl.process_batch(
        bundle.complaints,
        source_dataset="synthetic_v2",
        is_synthetic=True,
        extraction_mode="Full",
        schema_version="2.0.0"
    )
    assert manifest["input_records_count"] == 5000
    assert manifest["duplicates_resolved_count"] >= 0
    assert manifest["curated_records_count"] <= 5000
    assert manifest["rejected_records_count"] == 0
    assert len(df) == manifest["curated_records_count"]
    assert df["is_synthetic"].all() == True
    assert (df["source_dataset"] == "synthetic_v2").all() == True
    assert len(df["assigned_department_id"].dropna().unique()) == 5
    assert len(df["category_name"].unique()) == 14
    paths = etl.export_curated(df, manifest, prefix="curated_synthetic_v2_test")
    assert paths["parquet"].exists()
    assert paths["csv"].exists()
    assert paths["manifest"].exists()
