from __future__ import annotations
import argparse
from datetime import datetime, timezone
from pathlib import Path
import sys
ROOT_DIR = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT_DIR))
from app.core.config import get_settings
from app.data.synthetic_generator import generate_synthetic_dataset, export_synthetic_dataset
from app.etl.pipeline import AnalyticsEtlPipeline
def main() -> None:
    parser = argparse.ArgumentParser(
        description="Generate and curate Glass Desk synthetic_v2 dataset (5,000 records, 365 days)."
    )
    parser.add_argument("--count", type=int, default=5000, help="Target raw complaint record count")
    parser.add_argument("--seed", type=int, default=42, help="Deterministic generator seed")
    parser.add_argument("--days", type=int, default=365, help="Time window span in days")
    args = parser.parse_args()
    print(f"=== Generating Synthetic Dataset v2 (Target: {args.count} records, Span: {args.days} days, Seed: {args.seed}) ===")
    end_utc = datetime.now(timezone.utc)
    start_utc = end_utc - __import__("datetime").timedelta(days=args.days)
    from app.schemas.synthetic import SyntheticGeneratorConfig
    config = SyntheticGeneratorConfig(
        record_count=args.count,
        seed=args.seed,
        start_utc=start_utc,
        end_utc=end_utc,
        dataset_version="2.0.0",
        generator_version="1.0.0"
    )
    bundle = generate_synthetic_dataset(config)
    print(f"Generated raw records: {len(bundle.complaints)}")
    print(f"Manifest: {bundle.manifest}")
    etl = AnalyticsEtlPipeline()
    df, manifest = etl.process_batch(
        bundle.complaints,
        source_dataset="synthetic_v2",
        is_synthetic=True,
        extraction_mode="Full",
        schema_version="2.0.0"
    )
    export_paths = etl.export_curated(df, manifest, prefix="curated_synthetic_v2_complaints")
    print("\n[SUCCESS] Synthetic v2 generated and curated successfully:")
    for k, p in export_paths.items():
        print(f" - {k}: {p}")
if __name__ == "__main__":
    main()
