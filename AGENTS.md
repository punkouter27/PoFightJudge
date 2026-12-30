# AGENTS.md — PoFightJudge

Concise agent guide for **PoFightJudge** (.NET 10 Blazor WASM + Minimal API). See [README.md](README.md) for app overview and [docs/AGENTS_REFERENCE.md](docs/AGENTS_REFERENCE.md) for full architecture, environment matrix, deviations, and session history.

## Standard & Stack

- **Ownership:** This repo owns all its files; zero cross-repo code sharing. Only Azure resources in `PoShared` (`kv-poshared2`, `poappideinsights8f9c9a4e`, `po-aiservices-shared2`) are shared.
- **Build:** `PoFightJudge.slnx`, `global.json` (.NET `10.0.400`), `.editorconfig`, `Directory.Build.props` (`Nullable=enable`, `TreatWarningsAsErrors=true`, `PoBuildStamp`), `Directory.Packages.props`.
- **UI:** Radzen Blazor components only (no raw `<button|input|select|textarea>`), Radzen CSS loaded first via `js/theme.js` (no `<RadzenTheme>`), device theme (`prefers-color-scheme`), single `MainLayout`, title top-left, email top-right, `vYYMMDD` bottom-right (in-flow on mobile, zero horizontal overflow at `390px`).
- **Auth & Sign-in:** Microsoft Entra ID (dev guest only outside Production). Sign-in page renders title and sign-in control only, no card or nav when signed out.
- **API & Storage:** Carter feature modules (`src/PoFightJudge.Api/Features/*`), Serilog, `/health/live` (`X-Commit`), `/health`, `/api/diag` + anonymous `/diag` probing every configured service. Real Azure Table/Blob Storage via `DefaultAzureCredential` locally and in Azure — local storage emulators and connection strings are explicitly refused.
- **Git:** `master` branch only (local and remote), single worktree. Never `git push` unless explicitly instructed.
- **Agent rules:** Skip tests and `dotnet format` completely after code changes to speed up the development loop; restart the app (`dotnet run --project src/PoFightJudge.Api`) to review changes. Always ask 3 follow-up questions. Any answer >100 words must include a TL;DR ≤20 words.

## Verification & Caps

Test caps: Unit ≤ 100, Integration ≤ 50, E2EAPI ≤ 25, E2EUI ≤ 25 (enforced by `InfraTests`).

```powershell
dotnet run --project src/PoFightJudge.Api # fast loop: edit & restart to review
dotnet build PoFightJudge.slnx -c Release
```
