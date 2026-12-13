from __future__ import annotations

import logging

from fastapi import APIRouter, Depends, HTTPException, status

from app.core.security import require_ids_api_key
from app.models.prediction_schemas import (
    DelayRiskPredictionRequest,
    DelayRiskPredictionResponse,
    DemandPredictionRequest,
    DemandPredictionResponse,
    DepartmentPerformancePredictionRequest,
    DepartmentPerformancePredictionResponse,
    HotspotPredictionRequest,
    HotspotPredictionResponse,
)
from app.services.prediction_service import PredictionService

logger = logging.getLogger(__name__)

router = APIRouter(prefix="/predictions", tags=["Predictive Analytics"])


@router.post("/demand", response_model=DemandPredictionResponse)
def predict_complaint_demand(
    request: DemandPredictionRequest,
    _auth: str = Depends(require_ids_api_key),
) -> DemandPredictionResponse:
    """Predict daily complaint arrival volumes by department/category horizon."""
    try:
        service = PredictionService()
        return service.predict_demand(request)
    except Exception as ex:
        logger.error("Error predicting demand: %s", ex, exc_info=True)
        raise HTTPException(
            status_code=status.HTTP_500_INTERNAL_SERVER_ERROR,
            detail="Internal Server Error: Failed to generate demand forecast.",
        )


@router.post("/delay-risk", response_model=DelayRiskPredictionResponse)
def predict_complaint_delay_risk(
    request: DelayRiskPredictionRequest,
    _auth: str = Depends(require_ids_api_key),
) -> DelayRiskPredictionResponse:
    """Predict SLA resolution breach probability for an active complaint at prediction time."""
    try:
        service = PredictionService()
        return service.predict_delay_risk(request)
    except ValueError as ve:
        logger.warning("Delay risk request rejected: %s", ve)
        raise HTTPException(
            status_code=status.HTTP_400_BAD_REQUEST,
            detail=f"Validation error: {ve}",
        )
    except Exception as ex:
        logger.error("Error predicting delay risk: %s", ex, exc_info=True)
        raise HTTPException(
            status_code=status.HTTP_500_INTERNAL_SERVER_ERROR,
            detail="Internal Server Error: Failed to evaluate delay risk.",
        )


@router.post("/department-performance", response_model=DepartmentPerformancePredictionResponse)
def predict_department_performance(
    request: DepartmentPerformancePredictionRequest,
    _auth: str = Depends(require_ids_api_key),
) -> DepartmentPerformancePredictionResponse:
    """Project department performance indicators using a certified statistical baseline."""
    try:
        service = PredictionService()
        return service.predict_department_performance(request)
    except Exception as ex:
        logger.error("Error predicting department performance: %s", ex, exc_info=True)
        raise HTTPException(
            status_code=status.HTTP_500_INTERNAL_SERVER_ERROR,
            detail="Internal Server Error: Failed to project department performance.",
        )


@router.post("/hotspots", response_model=HotspotPredictionResponse)
def predict_complaint_hotspots(
    request: HotspotPredictionRequest,
    _auth: str = Depends(require_ids_api_key),
) -> HotspotPredictionResponse:
    """Forecast elevated complaint density localities with k>=5 privacy suppression."""
    try:
        service = PredictionService()
        return service.predict_hotspots(request)
    except Exception as ex:
        logger.error("Error predicting hotspots: %s", ex, exc_info=True)
        raise HTTPException(
            status_code=status.HTTP_500_INTERNAL_SERVER_ERROR,
            detail="Internal Server Error: Failed to generate hotspot forecast.",
        )