# Modulix – Architecture Rules (binding for agents)

Only rules that exist in code/tests today. Full wording: `CLAUDE.md` (wins on conflict). The test named
after each rule is the gate; if a change breaks it, fix the change, never the rule list (exception: lists
marked "only shrinks" may be shortened).

## Tenancy and data (L4 territory)
1. Single shared DB. Business entity implements `ITenantEntity` + `ICompanyShared` or `ICompanyScoped`;
   table schema = module key. Gate: `TableInventoryTests` (integration).
2. Every new tenant table: `TenantIsolationSql.AddTable` in the migration (RLS). Gate: `TenantIsolationTests` (integration).
3. Tenant comes from the session, re-validated per request. Never from header/query/body.
4. Uniqueness includes `TenantId` (e.g. `UNIQUE(TenantId, TaxNo)`). Raw SQL must filter by tenant.
5. Tenant data must stay fully exportable/deletable by `TenantId` (`tenant-export` / `tenant-delete`).
6. Migrations: one chain, backward compatible, zero downtime (`migration-compat.yml` runs previous
   version's integration tests on the new schema). Never `dotnet ef database update`.
7. Writes go through the record pipeline (permission, scope, sensitive field, custom field, audit, outbox).
   No direct `DbContext` writes from endpoints. Data change + event in the same transaction (outbox).
8. Modules never touch another module's tables. Gate: `ModuleDataAccessRulesTests`.

## Module boundaries
9. Project references are fixed: `ProjectReferenceRulesTests.AllowedReferences`. Modules reference only
   `Core.Contracts`, `Core.Hosting`, `Shared` and other modules' `*.Contracts` projects
   (this matches the test; CLAUDE.md's short line omits Core.Hosting/Shared). `Web` → `Shared` only.
10. New cross-module contract goes to the owning module's `*.Contracts` project, not `Core.Contracts`
    (`CoreContractsNamespaceRulesTests`, `ModuleContractsRulesTests`, ADR-0044).
11. Using another module's contracts requires `IModule.Dependencies` (`ModuleDependencyRulesTests`, ADR-0051).
    Caller still handles "provider off". Entitlement writers use `ModuleDependencyRules.EnsureRequiredSatisfied`.
12. One `IModule` per module, registered in `ModulixModules.Create()`; `Program.cs` has no module lines
    (`HostProgramRulesTests`, `ModuleRegistrationTests`).
13. `Modulix.Api/<Module>/` folders: references to Core internals/Infrastructure/other Api folders are frozen in
    `ApiModuleFolderRulesTests.PendingCleanup` (only shrinks). New module endpoints live in the module project.
14. Core has no sector-specific logic; no `if sector == "..."`. Sector behaviour = metadata (sector profiles).
    Automation neutrality: `AutomationNeutralityRulesTests`.

## Endpoints, auth, license
15. Module endpoints via `IModuleEndpoints`; every `Map*` ends with `.RequirePermission(...)` or
    `.PermissionCheckedInService()` (`ModuleEndpointRulesTests`). Public endpoints via `IModulePublicEndpoints`
    under `/api/public`, listed in `WithoutPermission` with reason, rate limit in module (`RateLimitRulesTests`).
16. Permission keys start with the module key. Authorization is server-side and query-level; hiding in UI is not authorization.
    Record scope rules: `RecordScopeRulesTests`. Access cache bulk writes: `AccessCacheBulkWriteRulesTests`.
17. Platform write endpoints must be in `PlatformAccessRules` (ADR-0028).
18. Operational tenant = `TenantStatusRules.Operational`; never `Status == TenantStatus.Active` in queries.
19. Support membership is not an active member: member counts/owner pickers/notifications use `Status == Active`.
20. License read-only phase: POST/PUT/DELETE under `RequireModule` return 403; non-writing POST ends with `/preview`.
    Background/public paths use `IModuleLicense.AllowsAsync`/`IsWritableAsync`.
21. Module jobs: `IModuleJob` via `IModule.Jobs`; no own `BackgroundService`, job does not call `SaveChanges`. Work under a job owner's authority only via `IOwnerAuthorityScopes` + `ModuleJobDefinition.AllowsOwnerAuthority` (ADR-0072); never from endpoints/UI.
22. Event subscribers follow `EventSubscriberRulesTests`.
23. Admin/important writes and every AI action are written to the audit log.
24. Email via `IEmailQueue.Enqueue`; user input in HTML via `WebUtility.HtmlEncode`.
25. No secrets in code or repo. No new NuGet package without approval; CI blocks high/critical vulns.
    DB-specific code only in `Infrastructure`; modules/Web get no SQL Server package (`PackageReferenceRulesTests`, ADR-0001).

## UI (Blazor)
26. Form layout from metadata (`IModule.Forms`, `LayoutForm`, ADR-0021); forms are tabbed; no hard-coded field layout.
27. Design tokens only (`--mx-*`), Manrope, no screen-specific CSS, no underlines; one primary button per screen.
28. Submit primary buttons carry `aria-busy` (`ButtonBusyRulesTests`; no exception list, any violation fails).
29. Destructive actions need confirmation (`ConfirmAction` / `RowMenuDelete` / `ConfirmBox`).
30. Loading/empty/feedback: `LoadingState`, `EmptyState`, `ToastService`.
31. UI text: "Müşteri adayı", never "Lead". Every text key exists in `tr.json` and stays consistent across
    `tr/en/az` (`LocalizationRulesTests`).
32. Razor compatibility with SDK 10.0.100 (`RazorCompatibilityRulesTests`).

## Code style and delivery
33. `.editorconfig`: file-scoped namespace, primary constructors, explicit types (no `var`), Allman, 4 spaces.
    Nullable on, warnings are errors. Comments, commit messages, user-facing text in Turkish.
34. Each feature ships with four tests: happy path, validation/error, tenant isolation, permission.
35. If a documented behaviour changes, update `README.md`.

## Target / not yet (NOT binding for agents)
- `Modulix.AI`: only the provider-less skeleton exists (gateway, usage ledger, quota; ADR-0047 slice 1). No real provider, tool contract, endpoint or caller.
- E2E tests (`tests/Modulix.E2ETests` is empty).
- Personal saved list views (grid template "slice 2"); all grids migrated to the `Companies.razor` template.
- `ApiModuleFolderRulesTests.PendingCleanup` list reaching zero.
- Full TR/EN/AZ migration of remaining UI texts (ADR-0034 ongoing).
- Roadmap sectors not yet built (next: Accounting, then HR payroll), 10-sector target.
