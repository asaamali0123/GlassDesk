from __future__ import annotations

import json
import logging
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import pandas as pd

from app.core.config import get_settings
from app.data.synthetic_catalog import PROHIBITED_PII_KEYS
from app.etl.reconstructor import EventReconstructor
from app.schemas.extraction import AnonymizedComplaintExtract

logger = logging.getLogger(__name__)

CURATED_COLUMNS: tuple[str, ...] = (
    "source_dataset",
    "is_synthetic",
    "schema_version",
    "public_complaint_id",
    "category_id",
    "category_name",
    "assigned_department_id",
    "assigned_department_name",
    "approximate_area",
    "citizen_urgency",
    "official_priority",
    "status",
    "transfer_count",
    "reopen_count",
    "dispute_count",
    "has_citizen_feedback",
    "citizen_rating",
    "citizen_evidence_count",
    "department_operational_evidence_count",
    "resolution_evidence_count",
    "created_at_utc",
    "assigned_at_utc",
    "acknowledged_at_utc",
    "resolution_submitted_at_utc",
    "review_deadline_utc",
    "closed_at_utc",
    "disputed_at_utc",
    "supervisor_decision_at_utc",
    "reopen_requested_at_utc",
    "reopened_at_utc",
    "updated_at_utc",
    "ack_deadline_utc",
    "resolution_sla_deadline_utc",
    "resolution_sla_stopped_at_utc",
    "ack_sla_met",
    "resolution_sla_met",
    "sla_policy_version",
    "intake_verification_delay_hours",
    "initial_ack_delay_hours",
    "final_resolution_duration_hours",
    "total_lifecycle_hours",
    "department_hops_count",
    "department_hops_chain",
    "ack_sla_met_count",
    "ack_sla_breach_count",
    "resolution_sla_met_count",
    "resolution_sla_breach_count",
    "is_valid_chronology",
)


class EtlValidationError(Exception):
    """Raised when incoming extraction batch violates core ETL or provenance requirements."""


class AnalyticsEtlPipeline:
    """
    Transforms extracted or synthetic complaints into analytics-ready curated tables:
    Extract -> Validate -> Reconstruct -> Transform -> Curate -> Export
    Enforces strict privacy screening, schema retention on empty batches, and provenance isolation.
    """

    def __init__(self, curated_dir: Path | None = None) -> None:
        self.curated_dir = curated_dir or get_settings().curated_data_path

    @staticmethod
    def default_prefix_for_provenance(is_synthetic: bool) -> str:
        return "curated_synthetic_complaints" if is_synthetic else "curated_real_complaints"

    def process_batch(
        self,
        complaints: list[AnonymizedComplaintExtract],
        *,
        source_dataset: str,
        is_synthetic: bool,
        extraction_mode: str = "Full",
        schema_version: str = "1.0.0",
    ) -> tuple[pd.DataFrame, dict[str, Any]]:
        """
        Validate, reconstruct, and transform a batch of complaints into a curated DataFrame.
        Always returns the complete curated column schema, even for empty input.
        """
        logger.info(
            "Starting ETL pipeline for %d complaints (source=%s, synthetic=%s)",
            len(complaints),
            source_dataset,
            is_synthetic,
        )

        # 1. Deduplication by public_complaint_id (preserves latest updated_at_utc)
        unique_map: dict[str, AnonymizedComplaintExtract] = {}
        duplicate_count = 0

        for c in complaints:
            if c.public_complaint_id in unique_map:
                duplicate_count += 1
                existing = unique_map[c.public_complaint_id]
                existing_time = existing.updated_at_utc or existing.created_at_utc
                current_time = c.updated_at_utc or c.created_at_utc
                if current_time >= existing_time:
                    unique_map[c.public_complaint_id] = c
            else:
                unique_map[c.public_complaint_id] = c

        records = list(unique_map.values())
        curated_rows: list[dict[str, Any]] = []
        validation_warnings: list[str] = []
        rejected_rows = 0

        # 2. Reconstruct and extract features per complaint
        for comp in records:
            dumped_raw = comp.model_dump(mode="json")
            if any(k in PROHIBITED_PII_KEYS for k in dumped_raw):
                rejected_rows += 1
                validation_warnings.append(
                    f"Row rejected for {comp.public_complaint_id}: Contains prohibited PII field."
                )
                continue

            hist = EventReconstructor.reconstruct_complaint(comp)
            if hist.validation_warnings:
                validation_warnings.extend(
                    f"[{comp.public_complaint_id}] {w}" for w in hist.validation_warnings
                )

            row: dict[str, Any] = {
                "source_dataset": source_dataset,
                "is_synthetic": is_synthetic,
                "schema_version": schema_version,
                "public_complaint_id": comp.public_complaint_id,
                "category_id": comp.category_id,
                "category_name": comp.category_name,
                "assigned_department_id": comp.assigned_department_id,
                "assigned_department_name": comp.assigned_department_name,
                "approximate_area": comp.approximate_area,
                "citizen_urgency": comp.citizen_urgency,
                "official_priority": comp.official_priority,
                "status": comp.status,
                "transfer_count": comp.transfer_count,
                "reopen_count": comp.reopen_count,
                "dispute_count": hist.dispute_count,
                "has_citizen_feedback": comp.has_citizen_feedback,
                "citizen_rating": comp.citizen_rating,
                "citizen_evidence_count": comp.citizen_evidence_count,
                "department_operational_evidence_count": comp.department_operational_evidence_count,
                "resolution_evidence_count": comp.resolution_evidence_count,
                "created_at_utc": comp.created_at_utc.isoformat(),
                "assigned_at_utc": comp.assigned_at_utc.isoformat() if comp.assigned_at_utc else None,
                "acknowledged_at_utc": comp.acknowledged_at_utc.isoformat() if comp.acknowledged_at_utc else None,
                "resolution_submitted_at_utc": comp.resolution_submitted_at_utc.isoformat() if comp.resolution_submitted_at_utc else None,
                "review_deadline_utc": comp.review_deadline_utc.isoformat() if comp.review_deadline_utc else None,
                "closed_at_utc": comp.closed_at_utc.isoformat() if comp.closed_at_utc else None,
                "disputed_at_utc": comp.disputed_at_utc.isoformat() if comp.disputed_at_utc else None,
                "supervisor_decision_at_utc": comp.supervisor_decision_at_utc.isoformat() if comp.supervisor_decision_at_utc else None,
                "reopen_requested_at_utc": comp.reopen_requested_at_utc.isoformat() if comp.reopen_requested_at_utc else None,
                "reopened_at_utc": comp.reopened_at_utc.isoformat() if comp.reopened_at_utc else None,
                "updated_at_utc": comp.updated_at_utc.isoformat() if comp.updated_at_utc else None,
                "ack_deadline_utc": comp.ack_deadline_utc.isoformat() if comp.ack_deadline_utc else None,
                "resolution_sla_deadline_utc": comp.resolution_sla_deadline_utc.isoformat() if comp.resolution_sla_deadline_utc else None,
                "resolution_sla_stopped_at_utc": comp.resolution_sla_stopped_at_utc.isoformat() if comp.resolution_sla_stopped_at_utc else None,
                "ack_sla_met": comp.ack_sla_met,
                "resolution_sla_met": comp.resolution_sla_met,
                "sla_policy_version": comp.sla_policy_version,
                "intake_verification_delay_hours": hist.intake_verification_delay_hours,
                "initial_ack_delay_hours": hist.initial_ack_delay_hours,
                "final_resolution_duration_hours": hist.final_resolution_duration_hours,
                "total_lifecycle_hours": hist.total_lifecycle_hours,
                "department_hops_count": len(hist.department_hops),
                "department_hops_chain": " -> ".join(hist.department_hops) if hist.department_hops else None,
                "ack_sla_met_count": hist.ack_sla_met_count,
                "ack_sla_breach_count": hist.ack_sla_breach_count,
                "resolution_sla_met_count": hist.resolution_sla_met_count,
                "resolution_sla_breach_count": hist.resolution_sla_breach_count,
                "is_valid_chronology": hist.is_valid_chronology,
            }
            curated_rows.append(row)

        df = pd.DataFrame(curated_rows, columns=list(CURATED_COLUMNS))
        manifest: dict[str, Any] = {
            "processed_at_utc": datetime.now(timezone.utc).isoformat(),
            "source_dataset": source_dataset,
            "is_synthetic": is_synthetic,
            "schema_version": schema_version,
            "extraction_mode": extraction_mode,
            "input_records_count": len(complaints),
            "duplicates_resolved_count": duplicate_count,
            "curated_records_count": len(df),
            "rejected_records_count": rejected_rows,
            "validation_warnings_count": len(validation_warnings),
            "validation_warnings_sample": validation_warnings[:20],
        }

        return df, manifest

    def _allocate_collision_safe_archive_tag(self, prefix: str) -> str:
        """
        Generate a collision-safe archive tag so repeated exports within the same
        microsecond never overwrite an existing CSV, Parquet, or manifest archive.
        """
        base_ts = datetime.now(timezone.utc).strftime("%Y%m%d_%H%M%S_%f")
        candidate_tag = f"{prefix}_archive_{base_ts}"
        counter = 0

        while True:
            suffix = "" if counter == 0 else f"_{counter:02d}"
            tag = f"{candidate_tag}{suffix}"
            pq_arch = self.curated_dir / f"{tag}.parquet"
            csv_arch = self.curated_dir / f"{tag}.csv"
            man_arch = self.curated_dir / f"{tag}_manifest.json"
            if not (pq_arch.exists() or csv_arch.exists() or man_arch.exists()):
                return tag
            counter += 1

    def export_curated(
        self,
        df: pd.DataFrame,
        manifest: dict[str, Any],
        prefix: str | None = None,
    ) -> dict[str, Path]:
        """
        Export curated dataset to Parquet, CSV, and JSON manifest with strict synthetic/real
        provenance isolation and collision-safe archival of all existing output files.
        """
        is_synthetic = bool(manifest.get("is_synthetic", False))

        # Prevent mixing synthetic and real data inside one DataFrame
        if len(df) > 0 and "is_synthetic" in df.columns:
            unique_flags = set(bool(v) for v in df["is_synthetic"].dropna().unique())
            if len(unique_flags) > 1:
                raise EtlValidationError(
                    "Provenance violation: Cannot export mixed synthetic and real rows together."
                )
            if unique_flags and next(iter(unique_flags)) != is_synthetic:
                raise EtlValidationError(
                    "Provenance mismatch: DataFrame is_synthetic flag conflicts with manifest."
                )

        effective_prefix = prefix or self.default_prefix_for_provenance(is_synthetic)

        self.curated_dir.mkdir(parents=True, exist_ok=True)

        parquet_path = self.curated_dir / f"{effective_prefix}.parquet"
        csv_path = self.curated_dir / f"{effective_prefix}.csv"
        manifest_path = self.curated_dir / f"{effective_prefix}_manifest.json"

        # Prevent overriding a real dataset with synthetic or vice versa via custom prefix
        if manifest_path.exists():
            try:
                prev_manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
                if prev_manifest.get("is_synthetic") is not None and bool(prev_manifest["is_synthetic"]) != is_synthetic:
                    raise EtlValidationError(
                        f"Provenance collision: '{effective_prefix}' already holds "
                        f"is_synthetic={prev_manifest.get('is_synthetic')} data."
                    )
            except EtlValidationError:
                raise
            except Exception:
                pass

        # Collision-safe archival of ALL existing outputs (Parquet, CSV, Manifest)
        archived_files: list[str] = []
        if parquet_path.exists() or csv_path.exists() or manifest_path.exists():
            archive_tag = self._allocate_collision_safe_archive_tag(effective_prefix)
            if parquet_path.exists():
                arch_pq = self.curated_dir / f"{archive_tag}.parquet"
                parquet_path.replace(arch_pq)
                archived_files.append(arch_pq.name)
            if csv_path.exists():
                arch_csv = self.curated_dir / f"{archive_tag}.csv"
                csv_path.replace(arch_csv)
                archived_files.append(arch_csv.name)
            if manifest_path.exists():
                arch_man = self.curated_dir / f"{archive_tag}_manifest.json"
                manifest_path.replace(arch_man)
                archived_files.append(arch_man.name)

        # Ensure schema column order even for empty DataFrames
        ordered_df = df.reindex(columns=list(CURATED_COLUMNS))
        ordered_df.to_parquet(parquet_path, index=False)
        ordered_df.to_csv(csv_path, index=False, lineterminator="\n")

        export_manifest = dict(manifest)
        export_manifest["output_prefix"] = effective_prefix
        export_manifest["archived_previous_files"] = archived_files
        export_manifest["exported_files"] = [
            parquet_path.name,
            csv_path.name,
            manifest_path.name,
        ]
        manifest_path.write_text(
            json.dumps(export_manifest, indent=2) + "\n", encoding="utf-8"
        )

        logger.info(
            "Exported curated dataset (%s): %s, %s, %s (archived=%d)",
            effective_prefix,
            parquet_path.name,
            csv_path.name,
            manifest_path.name,
            len(archived_files),
        )
        return {
            "parquet": parquet_path,
            "csv": csv_path,
            "manifest": manifest_path,
        }