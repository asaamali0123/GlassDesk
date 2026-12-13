# 04 — Seed Data and Citizen Feedback

- **Root Cause:** `DatabaseSeeder.SeedDiverseComplaintsAsync` set `c.HasCitizenFeedback = true` on `ResolvedCitizenConfirmed` complaints without inserting `ComplaintFeedback` documents.
- **Fix (`src/GlassDesk.Web/Data/DatabaseSeeder.cs`):**
  - Seeds `ComplaintFeedback` documents for ~78% of `ResolvedCitizenConfirmed` demo complaints with weighted 1–5★ ratings (`35%` 5★, `35%` 4★, `18%` 3★, `8%` 2★, `4%` 1★) and private comments.
  - Added idempotent `BackfillDemoFeedbackAsync()` inside `if (_environment.IsDevelopment())` when `ComplaintFeedbacks` count is 0.
- **Business Rules Preserved:** No feedback on rejected, cancelled, or `ClosedNoCitizenResponse` complaints; private comments remain hidden from public lookup.
