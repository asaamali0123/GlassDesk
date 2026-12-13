from __future__ import annotations

import logging
from datetime import datetime
from typing import Any

import httpx

from app.core.config import Settings, get_settings
from app.schemas.extraction import AnalyticsExtractResponse

logger = logging.getLogger(__name__)

CSHARP_SERVICE_KEY_HEADER = "X-Ids-Service-Key"


class ExtractorClientError(Exception):
    """Base exception for C# analytics extraction client errors."""


class ExtractorAuthError(ExtractorClientError):
    """Raised when authentication fails (HTTP 401)."""


class ExtractorRateLimitError(ExtractorClientError):
    """Raised when rate-limited by C# backend (HTTP 429)."""

    def __init__(self, message: str, retry_after: int | None = None) -> None:
        super().__init__(message)
        self.retry_after = retry_after


class ExtractorUnavailableError(ExtractorClientError):
    """Raised when C# service is unavailable or key unconfigured on server (HTTP 503)."""


class ExtractorDataError(ExtractorClientError):
    """Raised when response payload violates schema, contains loops, or pagination overflows."""


class ExtractorClient:
    """
    Authenticated HTTP client consuming C# internal analytics extraction API:
    GET /api/internal/v1/analytics-extract
    Fail-closed, safe logging (never logs API keys or payload contents).
    """

    def __init__(
        self,
        settings: Settings | None = None,
        http_client: httpx.Client | None = None,
    ) -> None:
        self.settings = settings or get_settings()
        self._custom_http_client = http_client

    def _ensure_configured(self) -> tuple[str, str]:
        base_url = self.settings.CSHARP_API_BASE_URL.strip()
        service_key = self.settings.CSHARP_IDS_SERVICE_KEY.strip()

        if not base_url:
            logger.error("ExtractorClient failed closed: CSHARP_API_BASE_URL is missing.")
            raise ExtractorUnavailableError(
                "ExtractorClient unavailable: CSHARP_API_BASE_URL is not configured."
            )
        if not service_key:
            logger.error("ExtractorClient failed closed: CSHARP_IDS_SERVICE_KEY is missing.")
            raise ExtractorUnavailableError(
                "ExtractorClient unavailable: CSHARP_IDS_SERVICE_KEY is not configured."
            )
        return self.settings.csharp_extract_url, service_key

    def _build_client(self) -> httpx.Client:
        if self._custom_http_client is not None:
            return self._custom_http_client

        return httpx.Client(
            timeout=httpx.Timeout(self.settings.CSHARP_REQUEST_TIMEOUT_SECONDS),
            verify=self.settings.CSHARP_VERIFY_SSL,
            headers={"User-Agent": "GlassDesk-IDS-ExtractorClient/1.0"},
        )

    def extract_page(
        self,
        *,
        page: int = 1,
        page_size: int = 100,
        updated_since_utc: datetime | None = None,
        snapshot_upper_bound_utc: datetime | None = None,
        after_updated_at_utc: datetime | None = None,
        after_created_at_utc: datetime | None = None,
        after_public_complaint_id: str | None = None,
    ) -> AnalyticsExtractResponse:
        """Fetch a single page of anonymized complaints matching C# contract."""
        extract_url, service_key = self._ensure_configured()

        params: dict[str, Any] = {
            "page": page,
            "pageSize": page_size,
        }
        if updated_since_utc is not None:
            params["updatedSinceUtc"] = updated_since_utc.isoformat()
        if snapshot_upper_bound_utc is not None:
            params["snapshotUpperBoundUtc"] = snapshot_upper_bound_utc.isoformat()
        if after_updated_at_utc is not None:
            params["afterUpdatedAtUtc"] = after_updated_at_utc.isoformat()
        if after_created_at_utc is not None:
            params["afterCreatedAtUtc"] = after_created_at_utc.isoformat()
        if after_public_complaint_id is not None:
            params["afterPublicComplaintId"] = after_public_complaint_id

        headers = {
            CSHARP_SERVICE_KEY_HEADER: service_key,
            "Accept": "application/json",
        }

        client = self._build_client()
        should_close = self._custom_http_client is None

        try:
            resp = client.get(extract_url, params=params, headers=headers)
        except httpx.TimeoutException as ex:
            logger.error("ExtractorClient request timed out connecting to extraction endpoint.")
            raise ExtractorUnavailableError("Extraction request timed out.") from ex
        except httpx.RequestError as ex:
            logger.error("ExtractorClient network error occurred: %s", type(ex).__name__)
            raise ExtractorUnavailableError(f"Network error during extraction: {type(ex).__name__}") from ex
        finally:
            if should_close:
                client.close()

        if resp.status_code == 200:
            try:
                data = resp.json()
                return AnalyticsExtractResponse.model_validate(data)
            except Exception as ex:
                logger.error("ExtractorClient received response that failed schema validation.")
                raise ExtractorDataError(f"Invalid extraction response payload: {ex}") from ex

        if resp.status_code == 401:
            logger.warning("ExtractorClient rejected with HTTP 401 (Invalid/missing service key).")
            raise ExtractorAuthError("Authentication failed: C# rejected X-Ids-Service-Key.")

        if resp.status_code == 429:
            retry_header = resp.headers.get("Retry-After")
            retry_seconds = int(retry_header) if retry_header and retry_header.isdigit() else None
            logger.warning("ExtractorClient rate-limited by C# backend with HTTP 429.")
            raise ExtractorRateLimitError(
                "Rate-limited by extraction endpoint.", retry_after=retry_seconds
            )

        if resp.status_code == 503:
            logger.error("ExtractorClient received HTTP 503 (C# server key unconfigured or down).")
            raise ExtractorUnavailableError("C# analytics extraction endpoint is unavailable.")

        if resp.status_code == 400:
            try:
                err_msg = resp.json().get("error", resp.text)
            except Exception:
                err_msg = resp.text
            logger.error("ExtractorClient received HTTP 400 bad request.")
            raise ExtractorDataError(f"Extraction request rejected (HTTP 400): {err_msg}")

        logger.error("ExtractorClient received unexpected HTTP status %d.", resp.status_code)
        raise ExtractorClientError(f"Extraction failed with unexpected HTTP status {resp.status_code}.")

    def extract_full_snapshot(
        self,
        *,
        page_size: int = 100,
        max_pages: int = 1000,
    ) -> list[AnalyticsExtractResponse]:
        """
        Extract all pages belonging to one consistent full snapshot using keyset cursor.
        Guarantees zero duplicate complaints, detects cursor loops, and raises ExtractorDataError
        if max_pages is exhausted while more records remain (never silently returns partial data).
        """
        pages: list[AnalyticsExtractResponse] = []
        seen_public_ids: set[str] = set()
        seen_cursors: set[tuple[datetime | None, str | None]] = set()

        snapshot_bound: datetime | None = None
        after_created: datetime | None = None
        after_id: str | None = None

        for page_idx in range(1, max_pages + 1):
            cursor_key = (after_created, after_id)
            if cursor_key in seen_cursors and after_id is not None:
                raise ExtractorDataError(
                    f"Cursor loop detected at page {page_idx} with cursor {cursor_key}."
                )
            seen_cursors.add(cursor_key)

            page_resp = self.extract_page(
                page=page_idx,
                page_size=page_size,
                snapshot_upper_bound_utc=snapshot_bound,
                after_created_at_utc=after_created,
                after_public_complaint_id=after_id,
            )
            pages.append(page_resp)

            if snapshot_bound is None:
                snapshot_bound = page_resp.snapshot_upper_bound_utc

            for c in page_resp.complaints:
                if c.public_complaint_id in seen_public_ids:
                    raise ExtractorDataError(
                        f"Duplicate complaint {c.public_complaint_id} detected across extraction pages."
                    )
                seen_public_ids.add(c.public_complaint_id)

            if not page_resp.has_more or not page_resp.complaints:
                return pages

            if page_idx == max_pages:
                raise ExtractorDataError(
                    f"Extraction reached max_pages limit ({max_pages}) but more records remain (hasMore=True). "
                    "Aborting to prevent partial dataset consumption."
                )

            after_created = page_resp.next_cursor_created_at_utc
            after_id = page_resp.next_cursor_public_complaint_id

            if after_id is None:
                return pages

        return pages

    def extract_incremental(
        self,
        *,
        updated_since_utc: datetime,
        page_size: int = 100,
        max_pages: int = 1000,
    ) -> list[AnalyticsExtractResponse]:
        """
        Extract modified records since updated_since_utc using keyset cursor.
        Raises ExtractorDataError on cursor loop or max_pages exhaustion with hasMore=True.
        """
        pages: list[AnalyticsExtractResponse] = []
        seen_public_ids: set[str] = set()
        seen_cursors: set[tuple[datetime | None, str | None]] = set()

        snapshot_bound: datetime | None = None
        after_updated: datetime | None = None
        after_id: str | None = None

        for page_idx in range(1, max_pages + 1):
            cursor_key = (after_updated, after_id)
            if cursor_key in seen_cursors and after_id is not None:
                raise ExtractorDataError(
                    f"Cursor loop detected in incremental sync at page {page_idx} with cursor {cursor_key}."
                )
            seen_cursors.add(cursor_key)

            page_resp = self.extract_page(
                page=page_idx,
                page_size=page_size,
                updated_since_utc=updated_since_utc,
                snapshot_upper_bound_utc=snapshot_bound,
                after_updated_at_utc=after_updated,
                after_public_complaint_id=after_id,
            )
            pages.append(page_resp)

            if snapshot_bound is None:
                snapshot_bound = page_resp.snapshot_upper_bound_utc

            for c in page_resp.complaints:
                if c.public_complaint_id in seen_public_ids:
                    raise ExtractorDataError(
                        f"Duplicate complaint {c.public_complaint_id} detected during incremental sync."
                    )
                seen_public_ids.add(c.public_complaint_id)

            if not page_resp.has_more or not page_resp.complaints:
                return pages

            if page_idx == max_pages:
                raise ExtractorDataError(
                    f"Incremental extraction reached max_pages limit ({max_pages}) but more records remain (hasMore=True). "
                    "Aborting to prevent partial sync checkpointing."
                )

            after_updated = page_resp.next_cursor_updated_at_utc
            after_id = page_resp.next_cursor_public_complaint_id

            if after_id is None:
                return pages

        return pages