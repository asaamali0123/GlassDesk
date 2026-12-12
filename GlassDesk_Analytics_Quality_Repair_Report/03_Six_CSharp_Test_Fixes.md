# 03 — Six C# Test Fixes

1. **`Phase3Module3ExtractionTests` (4 failures):**
   - **Root Cause:** `page: 1, pageSize: 500` missed newly inserted test complaints when `glassdeskdb` already contained 500 seeded complaints.
   - **Fix:** Added `ExtractAllComplaintsAsync` pagination helper in `tests/GlassDesk.Tests/Phase3Module3ExtractionTests.cs`.
2. **`Module2Point5StabilizationTests.DemoCredentials_ShouldBeGuardedOutsideDevelopment_WhileProductionStillSeedsCoreCatalogAndIndexes`:**
   - **Root Cause:** `DatabaseSeeder.cs` seeded demo users and 500 complaints unconditionally without checking `_environment.IsDevelopment()`.
   - **Fix:** Wrapped demo user seeding and demo complaint seeding in `if (_environment.IsDevelopment())`.
3. **`Module2Point5StabilizationTests.Evidence_MultipartBoundaryTests_MaxValid5x10MBBatchPasses_AndOversizedRejected`:**
   - **Result:** Passed in full `151/151` suite run after stopping the locked `GlassDesk.Web` process.
