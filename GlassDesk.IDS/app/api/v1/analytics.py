from __future__ import annotations

import logging
from datetime import datetime, timezone
from typing import Literal

from fastapi import APIRouter, Depends, HTTPException, Query, status

from app.core.config import Settings, get_settings
from app.core.security import require_ids_api_key
from app.schemas.analytics import DescriptiveAnalyticsReport
from app.services.descriptive_analytics import (
    DEFAULT_MIN_SAMPLE_THRESHOLD,
    DescriptiveAnalyticsService,
)

logger = logging.getLogger(__name__)

router = APIRouter(prefix="/analytics", tags=["Descriptive Analytics"])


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