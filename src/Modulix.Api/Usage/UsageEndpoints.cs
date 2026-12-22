using Modulix.Api.Access;
using Modulix.Api.Localization;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Shared.Usage;

namespace Modulix.Api.Usage;

/// <summary>
/// Firmanın salt okunur kullanım ve plan bilgisi: /api/usage. Üç uç da <c>core.settings.manage</c> ister; tenant oturumdan gelir,
/// uçlar parametre almaz.
/// </summary>
public static class UsageEndpoints
{
    public static IEndpointRouteBuilder MapUsageEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/usage")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("Usage");

        group.MapGet("/summary", async (ITenantUsage usage, CancellationToken ct) =>
        {
            TenantUsageSummary summary = await usage.GetSummaryAsync(ct);
            UsagePlanDto? plan = summary.Plan is { } p ? new UsagePlanDto(p.Name, p.StartsAt, p.ValidUntil) : null;
            return Results.Ok(new TenantUsageSummaryDto(plan, summary.ModuleCount,
                [.. summary.Metrics.Select(m => new UsageMetricDto(m.Key, m.Value, m.Limit, (UsageLevelDto)UsageRules.LevelOf(m.Value, m.Limit)))]));
        })
            .RequirePermission(CoreModule.Permissions.ManageSettings);

        group.MapGet("/modules", async (
            ITenantUsage usage, ModuleCatalog catalog, IRequestLanguage language, ITextCatalog texts, TimeProvider time, CancellationToken ct) =>
        {
            var bundle = await MetadataLabels.BundleAsync(language, texts, ct);
            DateTimeOffset now = time.GetUtcNow();
            return Results.Ok((await usage.GetModulesAsync(ct)).Select(m => ToDto(m, catalog, bundle, now)).ToList());
        })
            .RequirePermission(CoreModule.Permissions.ManageSettings);

        group.MapGet("/records", async (
            ITenantUsage usage, ModuleCatalog catalog, IRequestLanguage language, ITextCatalog texts, CancellationToken ct) =>
        {
            var bundle = await MetadataLabels.BundleAsync(language, texts, ct);
            return Results.Ok((await usage.GetRecordsAsync(ct))
                .Select(r => new UsageRecordCountDto(r.EntityKey, r.Label, ModuleName(catalog, r.ModuleKey, bundle), r.Count))
                .ToList());
        })
            .RequirePermission(CoreModule.Permissions.ManageSettings);

        return app;
    }

    private static UsageModuleDto ToDto(
        UsageModule module, ModuleCatalog catalog, IReadOnlyDictionary<string, string> bundle, DateTimeOffset now)
    {
        var (status, daysLeft) = UsageRules.ModuleStatusOf(module.Phase, module.ValidUntil, now, AccessEndpoints.LicenseWarningDays);
        UsageModuleSourceDto source = module.Source switch
        {
            EntitlementSource.Plan => UsageModuleSourceDto.Plan,
            EntitlementSource.Trial => UsageModuleSourceDto.Trial,
            _ => UsageModuleSourceDto.Additional,
        };
        return new UsageModuleDto(
            module.ModuleKey, ModuleName(catalog, module.ModuleKey, bundle), (UsageModuleStatusDto)status, daysLeft,
            module.ValidUntil, module.GraceEndsAt, source);
    }

    private static string ModuleName(ModuleCatalog catalog, string key, IReadOnlyDictionary<string, string> bundle) =>
        catalog.Find(key) is { } module ? MetadataLabels.Module(module, bundle) : key;
}
