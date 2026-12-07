from __future__ import annotations

import json
import logging
from datetime import datetime, timedelta, timezone
from pathlib import Path

from pydantic import BaseModel, Field

from app.core.config import get_settings

logger = logging.getLogger(__name__)


class SyncCheckpoint(BaseModel):
    """Immutable snapshot checkpoint tracking successful C# extractions."""

    schema_version: str = "1.0.0"
    last_successful_sync_utc: datetime
    extraction_mode: str
    records_extracted: int = Field(ge=0)
    status: str = "Success"
    updated_at_utc: datetime = Field(
        default_factory=lambda: datetime.now(timezone.utc)
    )


class CheckpointManager:
    """
    Manages atomic local file checkpoints for incremental extraction synchronization.
    Never advances checkpoint if an extraction fails or is incomplete.
    """

    DEFAULT_CHECKPOINT_FILENAME = "sync_checkpoint.json"
    DEFAULT_OVERLAP_WINDOW_MINUTES = 5

    def __init__(
        self,
        checkpoint_dir: Path | None = None,
        filename: str = DEFAULT_CHECKPOINT_FILENAME,
        overlap_minutes: int = DEFAULT_OVERLAP_WINDOW_MINUTES,
    ) -> None:
        self.target_dir = checkpoint_dir or get_settings().raw_data_path
        self.checkpoint_file = self.target_dir / filename
        self.overlap_minutes = overlap_minutes

    def get_last_checkpoint(self) -> SyncCheckpoint | None:
        """Read and validate the last successful checkpoint if it exists."""
        if not self.checkpoint_file.exists():
            return None

        try:
            content = self.checkpoint_file.read_text(encoding="utf-8")
            data = json.loads(content)
            return SyncCheckpoint.model_validate(data)
        except Exception as ex:
            logger.warning(
                "Corrupt or invalid extraction checkpoint detected in %s; preserving original file and treating as None: %s",
                self.checkpoint_file.name,
                ex,
            )
            return None

    def get_incremental_watermark(self) -> datetime | None:
        """
        Calculate lower watermark with safety overlap window.
        Returns None if no previous successful extraction exists (triggers full sync).
        """
        cp = self.get_last_checkpoint()
        if cp is None:
            return None

        watermark = cp.last_successful_sync_utc - timedelta(
            minutes=self.overlap_minutes
        )
        return watermark

    def commit_checkpoint(
        self,
        *,
        snapshot_upper_bound_utc: datetime,
        extraction_mode: str,
        records_extracted: int,
    ) -> SyncCheckpoint:
        """
        Atomically write the new checkpoint file upon 100% extraction completion.
        Never called on failed or partial batches.
        """
        self.target_dir.mkdir(parents=True, exist_ok=True)

        checkpoint = SyncCheckpoint(
            schema_version="1.0.0",
            last_successful_sync_utc=snapshot_upper_bound_utc,
            extraction_mode=extraction_mode,
            records_extracted=records_extracted,
            status="Success",
            updated_at_utc=datetime.now(timezone.utc),
        )

        temp_file = self.checkpoint_file.with_suffix(".tmp")
        temp_file.write_text(
            checkpoint.model_dump_json(indent=2) + "\n", encoding="utf-8"
        )
        temp_file.replace(self.checkpoint_file)

        logger.info(
            "Extraction checkpoint committed: mode=%s, watermark=%s, count=%d",
            extraction_mode,
            snapshot_upper_bound_utc.isoformat(),
            records_extracted,
        )
        return checkpoint