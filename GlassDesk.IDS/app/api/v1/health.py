from datetime import datetime, timezone

from fastapi import APIRouter, Depends
from pydantic import BaseModel

from app.core.config import Settings, get_settings
from app.core.security import require_ids_api_key

router = APIRouter(prefix="/health", tags=["Health"])


class HealthStatusResponse(BaseModel):
    status: str
    service: str
    version: str
    environment: str
    timestamp_utc: datetime
    inbound_auth_configured: bool
    csharp_extractor_configured: bool


class SecureAuthCheckResponse(BaseModel):
    status: str
    service: str
    timestamp_utc: datetime


@router.get("", response_model=HealthStatusResponse)
def get_health(settings: Settings = Depends(get_settings)) -> HealthStatusResponse:
    """Public service health & readiness endpoint (never exposes secrets)."""
    return HealthStatusResponse(
        status="ok",
        service=settings.IDS_APP_NAME,
        version=settings.IDS_APP_VERSION,
        environment=settings.IDS_ENVIRONMENT,
        timestamp_utc=datetime.now(timezone.utc),
        inbound_auth_configured=settings.is_inbound_auth_configured,
        csharp_extractor_configured=settings.is_csharp_extractor_configured,
    )


@router.get("/auth-check", response_model=SecureAuthCheckResponse)
def get_secure_health_check(
    _auth_state: str = Depends(require_ids_api_key),
    settings: Settings = Depends(get_settings),
) -> SecureAuthCheckResponse:
    """Protected endpoint verifying fail-closed X-Ids-Api-Key authentication."""
    return SecureAuthCheckResponse(
        status="authenticated",
        service=settings.IDS_APP_NAME,
        timestamp_utc=datetime.now(timezone.utc),
    )