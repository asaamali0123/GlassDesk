import logging

from fastapi import Depends, FastAPI, Request
from fastapi.responses import JSONResponse

from app.api.v1.analytics import router as analytics_router
from app.api.v1.health import HealthStatusResponse, get_health, router as health_router
from app.api.v1.predictions import router as predictions_router
from app.core.config import Settings, get_settings


def _configure_logging(log_level: str) -> None:
    level = getattr(logging, log_level.upper(), logging.INFO)
    logging.basicConfig(
        level=level,
        format="%(asctime)s | %(levelname)s | %(name)s | %(message)s",
    )


def create_app() -> FastAPI:
    settings = get_settings()
    _configure_logging(settings.IDS_LOG_LEVEL)

    is_dev = settings.IDS_ENVIRONMENT.strip().lower() == "development"
    app = FastAPI(
        title=settings.IDS_APP_NAME,
        version=settings.IDS_APP_VERSION,
        description="Read-only Introduction to Data Science (IDS) analytics microservice for Glass Desk.",
        docs_url="/docs" if is_dev else None,
        redoc_url="/redoc" if is_dev else None,
    )

    @app.middleware("http")
    async def add_security_headers(request: Request, call_next):
        response = await call_next(request)
        response.headers["X-Content-Type-Options"] = "nosniff"
        if request.url.path.startswith("/api/"):
            response.headers["Cache-Control"] = "no-store"
        return response

    # Mount v1 routers
    app.include_router(health_router, prefix="/api/v1")
    app.include_router(analytics_router, prefix="/api/v1")
    app.include_router(predictions_router, prefix="/api/v1")

    @app.get("/health", response_model=HealthStatusResponse, tags=["Health"])
    def root_health(current_settings: Settings = Depends(get_settings)) -> HealthStatusResponse:
        return get_health(current_settings)

    @app.get("/", include_in_schema=False)
    def root() -> JSONResponse:
        return JSONResponse(
            {
                "service": settings.IDS_APP_NAME,
                "version": settings.IDS_APP_VERSION,
                "health": "/api/v1/health",
                "analytics": "/api/v1/analytics/report",
                "predictions": "/api/v1/predictions",
            }
        )

    return app


app = create_app()