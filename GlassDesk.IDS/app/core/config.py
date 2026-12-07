from functools import lru_cache
from pathlib import Path

from pydantic import Field
from pydantic_settings import BaseSettings, SettingsConfigDict

IDS_ROOT_DIR = Path(__file__).resolve().parents[2]


class Settings(BaseSettings):
    """Typed configuration manager for GlassDesk.IDS loaded from environment / .env."""

    model_config = SettingsConfigDict(
        env_file=str(IDS_ROOT_DIR / ".env"),
        env_file_encoding="utf-8",
        case_sensitive=True,
        extra="ignore",
    )

    # Service metadata
    IDS_APP_NAME: str = "GlassDesk.IDS"
    IDS_APP_VERSION: str = "0.1.0"
    IDS_ENVIRONMENT: str = "development"
    IDS_HOST: str = "127.0.0.1"
    IDS_PORT: int = Field(default=8001, ge=1, le=65535)
    IDS_LOG_LEVEL: str = "INFO"

    # Inbound service-to-service API key protecting GlassDesk.IDS endpoints
    IDS_API_KEY: str = Field(default="", repr=False)

    # Outbound C# extraction endpoint settings (matching C# launchSettings.json: 7045 / 5278)
    CSHARP_API_BASE_URL: str = "https://localhost:7045"
    CSHARP_EXTRACT_ENDPOINT: str = "/api/internal/v1/analytics-extract"
    CSHARP_IDS_SERVICE_KEY: str = Field(default="", repr=False)
    CSHARP_REQUEST_TIMEOUT_SECONDS: float = Field(default=30.0, gt=0.0, le=300.0)
    CSHARP_VERIFY_SSL: bool = True

    # Local analytics data paths
    IDS_DATA_RAW_DIR: str = "app/data/raw"
    IDS_DATA_CURATED_DIR: str = "app/data/curated"

    @property
    def base_dir(self) -> Path:
        return IDS_ROOT_DIR

    @property
    def raw_data_path(self) -> Path:
        path = Path(self.IDS_DATA_RAW_DIR)
        return path if path.is_absolute() else IDS_ROOT_DIR / path

    @property
    def curated_data_path(self) -> Path:
        path = Path(self.IDS_DATA_CURATED_DIR)
        return path if path.is_absolute() else IDS_ROOT_DIR / path

    @property
    def is_inbound_auth_configured(self) -> bool:
        return bool(self.IDS_API_KEY.strip())

    @property
    def is_csharp_extractor_configured(self) -> bool:
        return bool(
            self.CSHARP_API_BASE_URL.strip() and self.CSHARP_IDS_SERVICE_KEY.strip()
        )

    @property
    def csharp_extract_url(self) -> str:
        base = self.CSHARP_API_BASE_URL.strip().rstrip("/")
        endpoint = "/" + self.CSHARP_EXTRACT_ENDPOINT.strip().lstrip("/")
        return f"{base}{endpoint}"


@lru_cache
def get_settings() -> Settings:
    return Settings()