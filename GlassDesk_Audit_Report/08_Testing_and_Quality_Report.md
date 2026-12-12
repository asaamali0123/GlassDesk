# 08 — Testing and Quality Report

## 1. Executed Test Suites (Read-Only Run)

| Test Suite | Command | Total | Passed | Failed | Skipped | Warnings |
|---|---|---:|---:|---:|---:|---:|
| **C# Build** | `dotnet build GlassDesk.slnx --no-restore --verbosity minimal` | — | — | 0 Errors | — | 0 Warnings |
| **C# xUnit (`GlassDesk.Tests`)** | `dotnet test GlassDesk.slnx --verbosity minimal` | 151 | 145 | 6 | 0 | 0 |
| **Python pytest (`GlassDesk.IDS`)** | `.\.venv\Scripts\pytest.exe -q` | 88 | 88 | 0 | 0 | 2,679 (`joblib` NumPy 2.5 deprecation) |

## 2. Coverage Breakdown
- **C# (`tests/GlassDesk.Tests/`):**
  - `UnitTest1.cs` (Phase 1 & Phase 2 Module 1–3 core workflow, auth, transfers, evidence)
  - `Module2Point5StabilizationTests.cs` (CAS concurrency, notification isolation, upload limits — 2 failures)
  - `Module4ResolutionAndDisputeTests.cs` (Resolution, 7-day review, disputes, reopening, auto-closure)
  - `Phase3Module1DeferredTests.cs` (Staff management, public tracking, SLA settings, reports)
  - `Phase3Module2DsaTests.cs` (Binary heap, priority queue, TTL cache, merge sort, binary search, similarity engine)
  - `Phase3Module3ExtractionTests.cs` (Internal analytics extraction API — 4 failures)
  - `Phase3Module4AnalyticsIntegrationTests.cs`, `Phase3Module4DashboardTests.cs`, `Phase3Module4ReportsTests.cs`
  - `Phase3Module5PredictiveTests.cs` (15 predictive integration, RBAC, provenance, and offline-degradation tests)
- **Python (`GlassDesk.IDS/tests/`):**
  - `test_api_auth_and_schemas.py`, `test_analytics_api.py`, `test_descriptive_analytics.py`, `test_etl_pipeline.py`, `test_feature_engineering.py`, `test_ml_scaffolding.py`, `test_predictions.py`, `test_synthetic_generator.py`, `test_synthetic_v2.py` — **88/88 passed**.
