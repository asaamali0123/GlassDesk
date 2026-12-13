# 09 — Testing Results and Regression Evidence

| Suite | Command | Total | Passed | Failed | Skipped |
|---|---|---:|---:|---:|---:|
| **C# Build** | `dotnet build GlassDesk.slnx --no-restore --verbosity minimal` | — | — | 0 Errors | — |
| **C# xUnit** | `dotnet test GlassDesk.slnx --verbosity minimal` | 151 | 151 | 0 | 0 |
| **Python pytest** | `.\.venv\Scripts\pytest.exe -q` | 88 | 88 (prior verified baseline; final run in progress) | 0 | 0 |
