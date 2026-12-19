from __future__ import annotations

import logging
import threading
from datetime import datetime, timezone
from typing import Literal

from fastapi import APIRouter, Depends, HTTPException, Query, status
from pydantic import BaseModel

from app.client.extractor_client import (
    ExtractorAuthError,
    ExtractorClient,
    ExtractorClientError,
    ExtractorUnavailableError,
)
from app.core.config import Settings, get_settings
from app.core.security import require_ids_api_key
from app.etl.pipeline import AnalyticsEtlPipeline
from app.schemas.analytics import DescriptiveAnalyticsReport
from app.services.descriptive_analytics import (
    DEFAULT_MIN_SAMPLE_THRESHOLD,
    DescriptiveAnalyticsService,
)

logger = logging.getLogger(__name__)

router = APIRouter(prefix="/analytics", tags=["Descriptive Analytics"])
_sync_lock = threading.Lock()


class SyncRealDataResponse(BaseModel):
    status: str
    total_complaints: int
    synced_at_utc: datetime


@router.post("/sync", response_model=SyncRealDataResponse)
def sync_real_complaints(
    _auth_claim: str = Depends(require_ids_api_key),
    settings: Settings = Depends(get_settings),
) -> SyncRealDataResponse:
    """
    Pulls a fresh anonymized snapshot from C# GET /api/internal/v1/analytics-extract
    and updates curated_real_complaints.parquet. Requires header X-Ids-Api-Key.
    """
    with _sync_lock:
        try:
            extractor = ExtractorClient(settings=settings)
            pages = extractor.extract_full_snapshot(page_size=200)
            complaints = [c for p in pages for c in p.complaints]

            pipeline = AnalyticsEtlPipeline(curated_dir=settings.curated_data_path)
            df_real, manifest = pipeline.process_batch(
                complaints,
                source_dataset="glassdesk_real",
                is_synthetic=False,
            )
            pipeline.export_curated(df_real, manifest)

            synced_at = datetime.now(timezone.utc)
            logger.info("Synced %d real complaints into curated_real_complaints.", len(df_real))
            return SyncRealDataResponse(
                status="synced",
                total_complaints=len(df_real),
                synced_at_utc=synced_at,
            )
        except ExtractorUnavailableError as ex:
            logger.error("Real analytics sync unavailable: %s", ex)
            raise HTTPException(
                status_code=status.HTTP_503_SERVICE_UNAVAILABLE,
                detail=str(ex),
            )
        except ExtractorAuthError as ex:
            logger.error("Real analytics sync auth failed: %s", ex)
            raise HTTPException(
                status_code=status.HTTP_401_UNAUTHORIZED,
                detail=str(ex),
            )
        except ExtractorClientError as ex:
            logger.error("Real analytics sync extraction failed: %s", ex)
            raise HTTPException(
                status_code=status.HTTP_502_BAD_GATEWAY,
                detail=str(ex),
            )
        except Exception as ex:
            logger.error("Unexpected error syncing real complaints: %s", ex, exc_info=True)
            raise HTTPException(
                status_code=status.HTTP_500_INTERNAL_SERVER_ERROR,
                detail="Internal Server Error: Failed to sync real analytics snapshot.",
            )


@router.get("/report", response_model=DescriptiveAnalyticsReport)
def get_descriptive_report(
    dataset: Literal["real", "synthetic"] = Query(
        default="real",
        description="Dataset type: 'real' operational data or 'synthetic' test benchmark.",
    ),
    from_utc: datetime | None = Query(
        default=None,
        description="Optional inclusive lower bound for created_at_utc.",
    ),
    to_utc: datetime | None = Query(
        default=None,
        description="Optional inclusive upper bound for created_at_utc.",
    ),
    as_of_utc: datetime | None = Query(
        default=None,
        description="Reporting cutoff for lifecycle eligibility and active overdue calculations.",
    ),
    department_id: str | None = Query(
        default=None,
        description="Optional department ID filter.",
    ),
    min_sample_threshold: int = Query(
        default=DEFAULT_MIN_SAMPLE_THRESHOLD,
        ge=1,
        le=100,
        description="Minimum sample count required to compute an indicator.",
    ),
    _auth_claim: str = Depends(require_ids_api_key),
    settings: Settings = Depends(get_settings),
) -> DescriptiveAnalyticsReport:
    """
    Authenticated internal endpoint returning comprehensive descriptive analytics.
    Requires header: X-Ids-Api-Key matching IDS_API_KEY.
    """
    if from_utc and to_utc and from_utc > to_utc:
        raise HTTPException(
            status_code=status.HTTP_400_BAD_REQUEST,
            detail="Validation error: from_utc cannot be later than to_utc.",
        )

    try:
        service = DescriptiveAnalyticsService(min_sample_threshold=min_sample_threshold)
        df = service.load_curated_dataframe(dataset=dataset, curated_dir=settings.curated_data_path)
        is_synthetic = dataset == "synthetic"

        report = service.generate_report(
            df,
            is_synthetic=is_synthetic,
            from_utc=from_utc,
            to_utc=to_utc,
            as_of_utc=as_of_utc,
            department_id=department_id,
        )
        return report
    except ValueError as ve:
        logger.warning("Analytics report generation rejected: %s", ve)
        raise HTTPException(
            status_code=status.HTTP_400_BAD_REQUEST,
            detail=f"Validation error: {ve}",
        )
    except Exception as ex:
        logger.error("Unexpected error generating descriptive analytics report: %s", ex, exc_info=True)
        raise HTTPException(
            status_code=status.HTTP_500_INTERNAL_SERVER_ERROR,
            detail="Internal Server Error: Failed to generate analytics report.",
        )