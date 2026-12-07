# PoFightJudge — Agent Reference

Detailed operating reference moved out of [AGENTS.md](../AGENTS.md) to keep the root guide concise.

## 1. Deliberate deviations

| Deviation | Why | Commit sha / date | How to undo |
| --- | --- | --- | --- |
| Radzen exceptions: native `<audio controls>` in `Layout/Components/HighlightReel.razor`; `FormSparklines` as a hand-made SVG (display only) | native audio player; nothing to operate in a sparkline | `2274381` 2026-09-07; listed `d8e2823` 2026-11-21 | swap in Radzen controls; `DesignRulesTests` greps for any other raw control |
| `/diag` shows a service left unconfigured outside Production (Key Vault, sign-in, App Insights, in-memory storage, stand-in AI, optional Fish Audio) as a grey **Off** pill; in Production required services are Unhealthy (App Insights: Degraded) | dev/test hosts run offline on purpose | `0c91616`, `d8e2823` 2026-11-21 | `HealthEndpoints.NotConfigured()` |
| Outside Production the sign-in page keeps "Continue as Guest (Dev)"; Production shows only the Microsoft button | owner decision | `5ada637` 2026-09-06, kept `6be2537` | remove the guest button |
| Phones (<= 48rem): the `vYYMMDD` stamp is the last item in the shell column, not fixed over content | older fixed-stamp rule covered content | `6be2537` 2026-11-21 | `git revert 6be2537` |
| `.po-card` outlines use `--po-border-strong` | `--po-border` is a 1.3:1 hairline on white | 2026-11-18 | change the token; `PaletteContrastTests` checks the pair |
| E2E UI runs on a publish with `-p:WasmApplicationEnvironmentName=Test` | .NET 10 bakes the client environment at publish; Production has no FakeAuth | `d8e2823` 2026-11-21 | drop the flag (tests then need a real account) |
| Azure names `app-pofightjudge2`, `stpofightjudge2`, `asp-pofightjudge-f1` predate the naming rule | renaming means recreating | 2026-09-08 | owner-approved recreate |

**Hosting:** App Service F1 (Free, `asp-pofightjudge-f1`): 60 CPU-minutes and 165 MB of data out per day, no Always On.
Never run test suites against the live site; live checks = at most 6 page loads + `/diag` + `X-Commit`.

## 2. Environments

| | Development | Test | Production |
|---|---|---|---|
| Auth | FakeAuth (`X-Fake-User`) + guest cookie, and Entra ID sign-in beside them | FakeAuth + guest cookie | Entra ID, JWT bearer |
| Storage | Real Azure Storage (`stpofightjudge2`) via `DefaultAzureCredential` (`az login`) | in-memory repositories | Real Azure Storage (`stpofightjudge2`), managed identity |
| Secrets | Key Vault (`kv-poshared2`) via `az login` | none needed | Key Vault (`kv-poshared2`) via managed identity |
| AI | real when a key or Azure OpenAI endpoint is present, deterministic fakes when not | fakes, unless `POFIGHTJUDGE_E2E_REAL=1` | **real only** — the fakes refuse to register |
| Logs | console + optional Seq (5341) | console | Serilog → Application Insights |

`Test` is its own environment name, used by `ApiFactory` and by the E2EUI host. Anything that must never happen in Production is written as `!environment.IsProduction()`, never as `IsDevelopment()`.

## 3. Configuration & Non-Negotiable Rules

- Keys are `PoFightJudge:*` in configuration and `PoFightJudge--*` in Key Vault (`PoFightJudgeSecretManager`). Every key has a constant in `src/PoFightJudge.Shared/Configuration/ConfigKeys.cs`.
- Two switches are settable (`PoFightJudge:Toggles`): `UseFakes` and `TtsCache`.
- **No connection strings & no local storage emulators.** Storage uses `DefaultAzureCredential` and real Azure Storage endpoints everywhere. Connection-string constructors are in `BannedSymbols.txt`, and `StorageServiceExtensions.EnsureNotEmulatorEndpoint` refuses emulator/loopback endpoints and legacy emulator toggles.
- **No fakes in Production.** Registration is guarded, and a test asserts the guard.
- **`TimeProvider`, never `DateTime.UtcNow`.** Banned at build time.
- **Radzen for anything a person operates.** `DesignRulesTests` greps `.razor` files for raw `<button>`, `<input>`, `<select>`, `<textarea>`, `<table>`, and `<dialog>`.
- **Device theme only.** `css/po-tokens.css` is the only stylesheet that queries `prefers-color-scheme`; app colours use `light-dark()` or `--po-*` aliases.
- **Test caps:** Unit ≤ 100, Integration ≤ 50, E2EAPI ≤ 25, E2EUI ≤ 25 (`InfraTests.Every_test_tier_stays_under_its_cap`).
- **Ask first** before any `az` write, GitHub OIDC changes, `git push`, deleting user data, changing F1 plan / model tier, or adding new NuGet packages.

## 4. Architecture & Seams

`src/PoFightJudge.Api/Features/{Name}/` holds vertical slices (Profiles, Watch, Fight, Live, Analysis, Fighters, Records, Voice, Ai, Auth, Storage, Diagnostics). Slices communicate via `Shared` contracts and repositories.

- `IGeminiText` is transport; `IWatchAi` is prompting (WATCH fake sits there).
- `ILiveSocket` → `IGeminiLiveClient` → `DebateSession` (pure state machine, no I/O).
- Records/leaderboards are computed on read (`FighterStatsBuilder`, `StyleProfileBuilder`, `ProfileRecords`).
- Profiles are read-only built-in cast (`SeedOnStartup`) or written from play (`FighterPersonaWriter`).
- Effects layer (`wwwroot/js/{sfx,gfx,particles,terrain,fx}.js`) is optional and respects `prefers-reduced-motion`; `EffectCatalogueTests` keeps C#/JS names in sync.
- Diagnostics (`/api/diag` + `/diag`) probe `configuration`, `storage` (Table + Blob), `gemini-reachable`, `azure-openai`, `fish-audio`, `key-vault`, `sign-in`, `app-insights`, and local `seq` (in Development), cached via `DiagReportCache`.

## 5. Verification Commands

```powershell
dotnet build PoFightJudge.slnx -c Release
./scripts/ci-checks.ps1
dotnet test tests/PoFightJudge.Unit -c Release --no-build
dotnet test tests/PoFightJudge.Integration -c Release --no-build
dotnet test tests/PoFightJudge.E2EAPI -c Release --no-build
dotnet publish src/PoFightJudge.Api -c Release --no-build -p:WasmApplicationEnvironmentName=Test -o artifacts/e2e-publish
$env:POFIGHTJUDGE_E2E_PUBLISH_DIR="$PWD/artifacts/e2e-publish"; dotnet test tests/PoFightJudge.E2EUI -c Release --no-build
```

## 6. CI/CD & Azure

- `.github/workflows/deploy.yml` runs formatting, Release build, Unit tests, publish, App Service deploy to `AZURE_WEBAPP_NAME`, and `/health/live` `X-Commit` verification via GitHub OIDC (`AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`).
- Required Azure role assignments live in `scripts/ensure-azure-access.ps1`.
- Things that bite: `Arg.Any<MatchId>()` throws on uninitialized Vogen ids; bunit components owning `IAsyncDisposable` need `IAsyncLifetime`; `FakeTimeProvider.Advance` must run inside `cut.InvokeAsync`; `RadzenDataGrid` requires replacing the list reference to re-render; analyzers (`Meziantou`, `VS.Threading`, `BannedApi`) treat warnings as errors.
