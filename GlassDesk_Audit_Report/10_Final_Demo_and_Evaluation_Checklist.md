# 10 — Final Demo and Evaluation Checklist

## 1. Pre-Demo Environment Checklist
- [ ] **MongoDB Community Server** running on `localhost:27017` (`glassdeskdb` seeded).
- [ ] **Python IDS (`GlassDesk.IDS`)** running via `.\.venv\Scripts\uvicorn.exe app.main:app --host 127.0.0.1 --port 8001` with `IDS_API_KEY` configured.
- [ ] **ASP.NET Core MVC (`GlassDesk.Web`)** running via `dotnet run --project src\GlassDesk.Web --launch-profile http` (`http://localhost:5278`) with matching `IdsAnalyticsClientSettings:ApiKey`.
- [ ] **Local Chart.js** verified at `src/GlassDesk.Web/wwwroot/lib/chartjs/chart.umd.min.js` (no internet/CDN required).

## 2. Live Demonstration Flow (All 5 Roles)
1. **Public & Citizen:** Open `/` (Light/Dark + Urdu toggle), `Home/Track`, register/login as Citizen, submit complaint (`GD-YYYYMMDD-XXXX`), upload evidence.
2. **Verification Officer:** Open `Verification/Queue`, inspect `ComplaintSimilarityEngine` advisory suggestions, assign department & priority.
3. **Department Officer:** Open `Department/Queue`, acknowledge (`VerifiedAssigned` → `InProgress`), post progress update, view `Analytics/Department` & `Predictions/Department`.
4. **Supervisor:** Open `Supervisor/Reviews` & `Supervisor/Transfers`, view `Analytics/Index` & `Predictions/Index` (real data only).
5. **Administrator:** Open `Admin/Staff`, `Admin/SlaSettings`, `Analytics/Index` (Composite Score), `Predictions/Index` (Real vs Synthetic toggle).
