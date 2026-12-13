# 12 — Deployment and Environment Configuration

## 1. Prerequisites
- **.NET SDK:** .NET 10 (`GlassDesk.slnx`)
- **Python:** Python 3.13 (`GlassDesk.IDS/.venv`)
- **Database:** MongoDB Community Server (`localhost:27017`, `glassdeskdb`)

## 2. Startup Commands & Ports
1. **MongoDB:** Running on `localhost:27017`.
2. **Python IDS (`:8001`):**
   ```powershell
   Set-Location GlassDesk.IDS
   .\.venv\Scripts\uvicorn.exe app.main:app --host 127.0.0.1 --port 8001
   ```
3. **ASP.NET Core MVC (`:5278` / `:7045`):**
   ```powershell
   dotnet run --project src\GlassDesk.Web --launch-profile http
   ```

## 3. Secrets & Storage
- Configure `IdsAnalyticsClientSettings:ApiKey` (C#) and `IDS_API_KEY` / `CSHARP_SERVICE_KEY` (Python `.env` / User Secrets) using matching non-empty keys. Never commit secrets.
- Evidence files are stored outside `wwwroot` via `LocalProtectedEvidenceStorage`; trained `.joblib` artifacts reside in `GlassDesk.IDS/artifacts/`.
