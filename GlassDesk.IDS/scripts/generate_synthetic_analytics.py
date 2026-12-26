from __future__ import annotations

import argparse
import sys
from pathlib import Path

ROOT_DIR = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT_DIR))

from app.data.synthetic_generator import generate_synthetic_dataset  # noqa: E402
from app.etl.pipeline import AnalyticsEtlPipeline  # noqa: E402
from app.schemas.extraction import AnonymizedComplaintExtract  # noqa: E402
from app.schemas.synthetic import SyntheticGeneratorConfig  # noqa: E402


def main() -> None:
    parser = argparse.ArgumentParser(
        description=(
            "Generate and export curated synthetic sample data used by the GlassDesk.IDS "
            "descriptive Analytics dashboard (synthetic benchmark mode)."
        )
    )
    parser.add_argument("--count", type=int, default=1200, help="Synthetic complaint count")
    parser.add_argument("--seed", type=int, default=20261207, help="Deterministic RNG seed")
    args = parser.parse_args()

    bundle = generate_synthetic_dataset(
        SyntheticGeneratorConfig(record_count=args.count, seed=args.seed)
    )
    extracts = [
        AnonymizedComplaintExtract.model_validate(
            record.model_dump(
                exclude={"is_synthetic", "dataset_version", "generator_version", "scenario_name"}
            )
        )
        for record in bundle.complaints
    ]
    pipeline = AnalyticsEtlPipeline()
    df, manifest = pipeline.process_batch(
        extracts,
        source_dataset="synthetic_glassdesk",
        is_synthetic=True,
    )
    paths = pipeline.export_curated(df, manifest)

    print(f"Exported {len(df)} curated synthetic analytics record(s):")
    for key, path in paths.items():
        print(f" - {key}: {path}")


if __name__ == "__main__":
    main()
