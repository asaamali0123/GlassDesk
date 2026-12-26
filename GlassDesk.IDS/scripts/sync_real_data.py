from __future__ import annotations

import argparse
import sys
from pathlib import Path

ROOT_DIR = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT_DIR))

from app.client.extractor_client import ExtractorClient  # noqa: E402
from app.etl.pipeline import AnalyticsEtlPipeline  # noqa: E402


def main() -> None:
    parser = argparse.ArgumentParser(
        description=(
            "Pull anonymized complaints from the C# GlassDesk analytics extraction endpoint "
            "and export curated real operational data for GlassDesk.IDS."
        )
    )
    parser.add_argument("--page-size", type=int, default=200, help="Extraction page size (1-500)")
    args = parser.parse_args()

    client = ExtractorClient()
    pages = client.extract_full_snapshot(page_size=args.page_size)
    complaints = [complaint for page in pages for complaint in page.complaints]

    pipeline = AnalyticsEtlPipeline()
    df, manifest = pipeline.process_batch(
        complaints,
        source_dataset="real_operational",
        is_synthetic=False,
        extraction_mode="Full",
        schema_version=pages[0].schema_version if pages else "1.0.0",
    )
    paths = pipeline.export_curated(
        df,
        manifest,
        prefix=AnalyticsEtlPipeline.default_prefix_for_provenance(False),
    )

    print(f"Fetched {len(pages)} page(s) containing {len(complaints)} complaint(s).")
    print(f"Exported {len(df)} curated real record(s):")
    for key, path in paths.items():
        print(f" - {key}: {path}")


if __name__ == "__main__":
    main()
