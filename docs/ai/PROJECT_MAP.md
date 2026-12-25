# Modulix – Project Map (for agents)

> Short, factual map for the agent team. Source of truth: code, `CLAUDE.md`, `README.md` (search the
> relevant section, do not read it whole), `docs/adr/`. Last verified: 2026-12-02 at commit `d6f2e80`.
> If something here disagrees with the code, the code wins; report it via project-reviewer.

## Technology
- .NET 10 (`global.json`: SDK 10.0.100, rollForward latestFeature). Solution: `Modulix.slnx`.
- Backend: ASP.NET Core **minimal API** host `src/Modulix.Api` (no MVC controllers, no Razor Pages).
- UI: **Blazor WebAssembly** `src/Modulix.Web` (Pages/, Components/, Layout/, Services/), served by the API host.
  Same .NET solution as backend → one `developer` agent (no backend/frontend split).
- Data: EF Core + SQL Server 2025, single `ModulixDbContext`, one migration chain
  `src/Modulix.Infrastructure/Persistence/Migrations` (~300 files).
- Auth: ASP.NET Core Identity + encrypted HttpOnly cookie (`src/Modulix.Api/Auth/Auth.cs`). 2FA exists.
- Local infra: `compose.yaml` (sqlserver :14333, mailpit, s3 test store), `scripts/db-up.ps1` (Windows).
- Design system: `docs/design-system/` (Manrope, `--mx-*` tokens, component catalog).

## Layers (`src/`)
| Project | Role |
|---|---|
| `Modulix.Core.Contracts` | Only Core project modules may see (namespaces fixed by test) |
| `Modulix.Core.Hosting` | Endpoint helpers for modules: `RequirePermission`, `RequireModule`, `ResourceEndpoints.MapResource`, `RecordProblems` |
| `Modulix.Core` | Tenancy, authorization, entitlements/license, record pipeline, audit, outbox, metadata, localization |
| `Modulix.Infrastructure` | EF Core, SQL Server, RLS (`Persistence/TenantIsolationSql.cs`), files, email |
| `Modulix.Shared` | API DTOs + validation rules (only reference of `Modulix.Web`) |
| `Modulix.Api` | Host; `ModulixModules.cs` registers modules; platform/admin endpoints in feature folders |
| `Modulix.Web` | Blazor WASM UI |
| `Modulix.AI` | `ai` module: model gateway, default "not configured" provider (ADR-0047 slice 1); ledger in `Infrastructure/Ai` |

## Modules (`IModule`, registered in `src/Modulix.Api/ModulixModules.cs`)
| Key | Project | Contracts project |
|---|---|---|
| `crm` (reference module) | `Modulix.Modules.Crm` (Domain, Persistence, Records, Endpoints, Leads, Opportunities, Quotes, Activities, Pricing, Reporting) | `Modulix.Modules.Crm.Contracts` |
| `contracts` (contract management; not a `*.Contracts` interface project) | `Modulix.Modules.Contracts` | – |
| `orders` | `Modulix.Modules.Orders` | – |
| `support` | `Modulix.Modules.Support` | – |
| `marketing` | `Modulix.Modules.Marketing` | `Modulix.Modules.Marketing.Contracts` |
| `logistics` | `Modulix.Modules.Logistics` | – |
| `warehouse` | `Modulix.Modules.Warehouse` | `Modulix.Modules.Warehouse.Contracts` |
| `fleet` | `Modulix.Modules.Fleet` | `Modulix.Modules.Fleet.Contracts` |
| `hr` | `Modulix.Modules.Hr` | – |
| `ai` | `Modulix.AI` (skeleton only; contracts in `Modulix.Core.Contracts.Ai`) | – |

Module endpoints: `IModuleEndpoints` inside the module project (examples `Modulix.Modules.Warehouse/Endpoints`,
`Modulix.Modules.Hr/Endpoints`). Jobs: `IModule.Jobs` → `IModuleJob` (example `Modulix.Modules.Orders/Lifecycle/OrderJobs`).
UI pages per module: `src/Modulix.Web/Pages/<Crm|Orders|Support|...>`.

## Multi-tenancy
- **Single shared database** `Modulix` for all tenants (ADR-0002, ADR-0020). No DB per tenant.
- Platform tables (schema `platform`: users, tenants, memberships, module access, sessions, email queue) are global, outside RLS.
- Business tables carry `TenantId`, schema = module key; protected twice: EF query filter + SQL Server Row-Level Security.
- Tenant resolved from the session, re-validated each request; never from client header/param.
- Company layer inside tenant: `ICompanyShared` / `ICompanyScoped` (ADR-0008).
- Tenant export/delete CLI: `tenant-export`, `tenant-delete` (see `CLAUDE.md` commands). Ops doc: `docs/tenant-isletim.md`.

## Authorization and licensing
- Model: User – Membership – Company – BusinessUnit – Team – Role – Permission. Code: `src/Modulix.Core/Authorization`,
  `src/Modulix.Core.Contracts/Authorization/RecordScope.cs` (own/team/unit/company/all), field-level (sensitive fields).
- Permission keys start with module key (`crm.companies.read`). Permission cache 30 s (ADR-0048).
- Platform endpoints `/api/platform`: roles in `PlatformAccessRules` (ADR-0028). Support membership ≠ active member.
- License: module entitlement phases Active → Grace → ReadOnly (`src/Modulix.Core/Modules/ModuleLicense.cs`,
  `src/Modulix.Infrastructure/Modules/ModuleLicense.cs`, ADR-0028). Dependencies between modules: `IModule.Dependencies` (ADR-0051).

## Tests and commands
- Framework: xUnit 2.9 (+ `Microsoft.AspNetCore.Mvc.Testing` for integration). 14 test projects under `tests/`.
- Build: `dotnet build` (CI uses Release). Quiet form: `dotnet build --nologo -v q -clp:"ErrorsOnly;Summary"`.
- No database needed: `tests/Modulix.ArchitectureTests` (fast, rule gate), `Modulix.Core.Tests`, `Modulix.Web.Tests`,
  `Modulix.Modules.<Crm|Contracts|Orders|Support|Marketing|Logistics|Warehouse|Fleet|Hr>.Tests`.
- Needs SQL Server + Mailpit + S3 (compose): `tests/Modulix.IntegrationTests` (CI runs 6 duration-balanced shards via `scripts/ci-test-shard.sh` + `scripts/ci-test-timings.tsv`).
- `tests/Modulix.E2ETests`: project exists, **no test files** (empty).
- Targeted run: `dotnet test <proj> --nologo -v q --filter "FullyQualifiedName~<Class>"`.
- CI: `.github/workflows/ci.yml` (gate job `build-and-test`, do not rename), `migration-compat.yml`, `ef-migration.yml`, `docker-image.yml`.
- Migrations: `dotnet ef migrations add <Name> --project src/Modulix.Infrastructure --startup-project src/Modulix.Api`;
  apply with `dotnet run --project src/Modulix.Api -- migrate` (never `dotnet ef database update`).

## Language (i18n)
- JSON dictionaries embedded in Core: `src/Modulix.Core/Localization/Texts/{tr,en,az}.json` (~1 MB each), `TextCatalog`, ADR-0034.
  Turkish is the source language. Web side helpers in `src/Modulix.Web/Services/*Text.cs`; API `/api/i18n/{lang}`.
- Gate: `tests/Modulix.ArchitectureTests/LocalizationRulesTests.cs` (dictionaries consistent, every key exists in tr).
- No `.resx` files.
- Remaining screens are still being migrated to the dictionaries (ADR-0034).

## Docs worth knowing (read only the relevant part)
- `docs/adr/` (~60 ADRs; e.g. 0028 tenant status/license, 0044 module contracts, 0046 module vertical slices, 0051 dependencies).
- `docs/yol-haritasi.md`, `docs/oncelikli-isler.md`, `docs/envanter.md`.

## Not found / not detected
- No MVC/Razor Pages, no `.resx`, no E2E tests, no real AI model provider.
- No `.claude/settings.json` (only `.claude/launch.json` with two API run configs).
