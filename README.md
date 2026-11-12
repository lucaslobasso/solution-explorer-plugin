# Solution Explorer Plus

A full-screen, keyboard-first replacement for Visual Studio's Solution Explorer. See `SPEC.md` (what and why) and `PLAN.md` (how, milestones). Current state: **M0 skeleton**.

## Layout

| Path | What |
|---|---|
| `src/Explorer.Core` | Host-free core library (no Visual Studio or WPF references; a test enforces this) |
| `src/Explorer.Vsix` | The Visual Studio extension (in-process VSSDK, WPF) |
| `tests/Explorer.Core.Tests` | xUnit tests for the core and architecture guards |
| `tools/Explorer.Bench` | Benchmark tool for index size and search speed (empty until M1) |
| `docs/decisions.md` | M0 spike checklist and findings |
| `scripts/run-exp.ps1` | Build, deploy to the experimental instance, and start it |

## Build and test

Needs Visual Studio 2026 (18.5 or later) with the "Visual Studio extension development" workload.

```powershell
dotnet test tests/Explorer.Core.Tests            # core tests
.\scripts\run-exp.ps1                            # build the VSIX and open the experimental instance
```

The VSIX itself must be built with Visual Studio's MSBuild (`dotnet build` cannot package a VSIX). `nuget.config` pins restore to nuget.org.
