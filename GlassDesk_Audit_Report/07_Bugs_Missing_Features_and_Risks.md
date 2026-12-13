# 07 — Errors, Bugs, Missing Features & Risks

## 1. Confirmed Test Failures (Observed in `dotnet test GlassDesk.slnx`)
| Issue ID | Severity | Test / Location | Observed Behavior | Recommended Fix |
|---|---|---|---|---|
| **GD-TEST-01** | **High** | `Phase3Module3ExtractionTests` (4 tests) | `Assert.NotNull` / `Sequence contains no matching element` when querying extracted records against `glassdeskdb`. | Inspect test fixture seeding/cleanup isolation in `Phase3Module3ExtractionTests.cs`. |
| **GD-TEST-02** | **High** | `Module2Point5StabilizationTests.DemoCredentials_ShouldBeGuardedOutsideDevelopment_WhileProductionStillSeedsCoreCatalogAndIndexes` | `Assert.Equal` failure during non-Development seeding check. | Verify `DatabaseSeeder` vs `glassdeskdb` state in `Module2Point5StabilizationTests.cs`. |
| **GD-TEST-03** | **Medium** | `Module2Point5StabilizationTests.Evidence_MultipartBoundaryTests_MaxValid5x10MBBatchPasses_AndOversizedRejected` | `SocketException` / `HttpConnection.WriteAsync` reset on large 5×10 MB multipart stream. | Check Kestrel/TestServer `MaxRequestBodySize` and stream disposal in test host. |

## 2. Warnings & Environment Observations
- **C# Build:** `0 Warning(s)`, `0 Error(s)`.
- **Python `pytest`:** `88 passed`, `2,679 warnings` (`joblib/numpy_pickle.py:188` NumPy 2.5 `array.shape` `DeprecationWarning`).

## 3. Not Verified in This Read-Only Audit
- **Live Browser Visual QA:** Light/dark theme rendering, Urdu RTL toggle (`access.js`), Chart.js canvas rendering, and responsive mobile/desktop layout were **not** verified in a live browser session during this read-only audit.
