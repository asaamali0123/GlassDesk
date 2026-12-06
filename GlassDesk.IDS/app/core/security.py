import hashlib
import hmac
import logging

from fastapi import Depends, HTTPException, Request, Security, status
from fastapi.security import APIKeyHeader

from app.core.config import Settings, get_settings

logger = logging.getLogger(__name__)

IDS_API_KEY_HEADER = "X-Ids-Api-Key"
_api_key_header_scheme = APIKeyHeader(name=IDS_API_KEY_HEADER, auto_error=False)


def verify_api_key_constant_time(configured_key: str, provided_key: str) -> bool:
    """Compare two keys in constant time using fixed-size SHA-256 digests."""
    configured_digest = hashlib.sha256(configured_key.encode("utf-8")).digest()
    provided_digest = hashlib.sha256(provided_key.encode("utf-8")).digest()
    return hmac.compare_digest(configured_digest, provided_digest)


def require_ids_api_key(
    request: Request,
    _header_hint: str | None = Security(_api_key_header_scheme),
    settings: Settings = Depends(get_settings),
) -> str:
    """
    Fail-closed dependency protecting GlassDesk.IDS endpoints.
    - HTTP 503 if IDS_API_KEY is not configured on the server.
    - HTTP 401 if X-Ids-Api-Key header is missing, duplicated, whitespace, or invalid.
    Never logs configured or client-supplied secret values.
    """
    configured_key = settings.IDS_API_KEY.strip()
    if not configured_key:
        logger.error("IDS request rejected: IDS_API_KEY is not configured on the server.")
        raise HTTPException(
            status_code=status.HTTP_503_SERVICE_UNAVAILABLE,
            detail="Service Unavailable: IDS API key is not configured.",
        )

    header_values = request.headers.getlist(IDS_API_KEY_HEADER)
    if len(header_values) == 0:
        logger.warning("IDS authentication failed: missing %s header.", IDS_API_KEY_HEADER)
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail=f"Unauthorized: Missing {IDS_API_KEY_HEADER} header.",
        )

    if len(header_values) > 1:
        logger.warning("IDS authentication failed: duplicate %s headers.", IDS_API_KEY_HEADER)
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail=f"Unauthorized: Duplicate {IDS_API_KEY_HEADER} headers are not allowed.",
        )

    provided_key = header_values[0].strip()
    if not provided_key:
        logger.warning("IDS authentication failed: blank %s header.", IDS_API_KEY_HEADER)
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail=f"Unauthorized: Missing {IDS_API_KEY_HEADER} header.",
        )

    if not verify_api_key_constant_time(configured_key, provided_key):
        logger.warning("IDS authentication failed: invalid %s header.", IDS_API_KEY_HEADER)
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail=f"Unauthorized: Invalid {IDS_API_KEY_HEADER}.",
        )

    return "authenticated"