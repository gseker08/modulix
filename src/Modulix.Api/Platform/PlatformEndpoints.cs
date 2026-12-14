using System.Security.Claims;
using Modulix.Api.Customization;
using Modulix.Api.Localization;
using Modulix.Api.Tenancy;
using Modulix.Api.Users;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Customization;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Platform;
using Modulix.Infrastructure.Users;
using Modulix.Shared.Access;
using Modulix.Shared.Platform;
using Modulix.Shared.Users;

namespace Modulix.Api.Platform;

/// <summary>
/// Platform yönetimi (Y4): /api/platform. Yalnızca platform yöneticisine açıktır; bayrak her istekte veritabanından
/// okunur. Aktif tenant gerekmez ve platform yöneticisi firma verisini görmez (kurallar <see cref="IPlatformAdministration"/>'da).
/// </summary>
public static class PlatformEndpoints
{
    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder app)
    {
        var platform = app.MapGroup("/api/platform")
            .RequireAuthorization()
            .AddEndpointFilter<RequirePlatformAdministratorFilter>()
            .WithTags("Platform");

        platform.MapGet("/modules", ListModules);
        platform.MapGet("/tenants", ListTenantsAsync);
        platform.MapGet("/tenants/{tenantId:guid}", GetTenantAsync);
        platform.MapGet("/tenants/{tenantId:guid}/members", ListMembersAsync);
        platform.MapPost("/tenants", CreateTenantAsync);
        platform.MapPut("/tenants/{tenantId:guid}", (Guid tenantId, RenameTenantRequest request, ClaimsPrincipal user, IPlatformAdministration admin, CancellationToken ct) =>
            Run(() => admin.RenameTenantAsync(tenantId, request.Name, UserId(user), ct)));
        // Durum geçişleri (ADR-0028): gerekçe platform denetim kaydına yazılır; askıya alma ve kapatmada zorunludur.
        // Gövde isteğe bağlıdır (gövdesiz çağrı da geçerli); bu yüzden elle okunur: boş gövdeli POST'u bağlayıcı 404 yapar.
        platform.MapPost("/tenants/{tenantId:guid}/close", (Guid tenantId, HttpRequest http, ClaimsPrincipal user, IPlatformAdministration admin, CancellationToken ct) =>
            Transition(http, reason => admin.CloseTenantAsync(tenantId, reason ?? string.Empty, UserId(user), ct), ct));
        platform.MapPost("/tenants/{tenantId:guid}/reopen", (Guid tenantId, HttpRequest http, ClaimsPrincipal user, IPlatformAdministration admin, CancellationToken ct) =>
            Transition(http, reason => admin.ReopenTenantAsync(tenantId, UserId(user), ct, reason), ct));
        platform.MapPost("/tenants/{tenantId:guid}/suspend", (Guid tenantId, HttpRequest http, ClaimsPrincipal user, IPlatformAdministration admin, CancellationToken ct) =>
            Transition(http, reason => admin.SuspendTenantAsync(tenantId, reason ?? string.Empty, UserId(user), ct), ct));
        platform.MapPost("/tenants/{tenantId:guid}/activate", (Guid tenantId, HttpRequest http, ClaimsPrincipal user, IPlatformAdministration admin, CancellationToken ct) =>
            Transition(http, reason => admin.ActivateTenantAsync(tenantId, UserId(user), ct, reason), ct));
        platform.MapPost("/tenants/{tenantId:guid}/administrators", InviteAdministratorAsync);
        platform.MapPut("/tenants/{tenantId:guid}/modules/{moduleKey}", (Guid tenantId, string moduleKey, SetTenantModuleRequest request, ClaimsPrincipal user, IPlatformAdministration admin, CancellationToken ct) =>
            Run(() => admin.SetModuleAsync(tenantId, moduleKey, request.Enabled, UserId(user), ct, ToTerms(request), request.Reason)));

        // Kayıt görünürlük tavanı (ADR-0030): firmanın rolleri bir kayıt türünde tavandan geniş kapsam alamaz. Yalnızca platform yazar.
        platform.MapGet("/tenants/{tenantId:guid}/scope-limits", async (Guid tenantId, IPlatformAdministration admin, CancellationToken ct) =>
        {
            try
            {
                var result = await admin.GetScopeLimitsAsync(tenantId, ct);
                return Results.Ok(new TenantScopeLimitsResponse(
                    [.. result.Limits.Select(ToDto)],
                    [.. result.Types.Select(t => new ScopeLimitTypeDto(t.EntityKey, t.ModuleKey, t.Label))]));
            }
            catch (Exception ex) when (ToProblem(ex) is { } problem)
            {
                return problem;
            }
        });
        platform.MapPut("/tenants/{tenantId:guid}/scope-limits", async (
            Guid tenantId, SetScopeLimitsRequest request, ClaimsPrincipal user, IPlatformAdministration admin, CancellationToken ct) =>
        {
            try
            {
                var change = await admin.SetScopeLimitsAsync(
                    tenantId,
                    [.. (request.Limits ?? []).Select(l => new PlatformScopeLimit(l.EntityKey, (Core.Contracts.Authorization.RecordScope)l.MaxScope, l.AppliesToAdministrators))],
                    request.Reason, UserId(user), ct);
                return Results.Ok(new SetScopeLimitsResponse([.. change.Limits.Select(ToDto)], change.AffectedRoleCount));
            }
            catch (Exception ex) when (ToProblem(ex) is { } problem)
            {
                return problem;
            }
        });
        // Kaydetmeden önce etki önizlemesi: yazmaz; yolu "/preview" ile biter, bu yüzden salt okunur lisansta da çalışır.
        platform.MapPost("/tenants/{tenantId:guid}/scope-limits/preview", async (
            Guid tenantId, SetScopeLimitsRequest request, IPlatformAdministration admin, CancellationToken ct) =>
        {
            try
            {
                var preview = await admin.PreviewScopeLimitsAsync(
                    tenantId,
                    [.. (request.Limits ?? []).Select(l => new PlatformScopeLimit(l.EntityKey, (Core.Contracts.Authorization.RecordScope)l.MaxScope, l.AppliesToAdministrators))],
                    ct);
                return Results.Ok(new ScopeLimitsPreviewResponse(
                    [.. preview.Types.Select(t => new ScopeImpactDto(
                        t.EntityKey, t.AffectedRoles, t.NewlyRestrictedMembers, t.ReleasedMembers, t.NewlyRestrictedAdministrators, t.ReleasedAdministrators))],
                    preview.AffectedRoleCount, preview.NewlyRestrictedMemberCount, preview.ReleasedMemberCount,
                    preview.NewlyRestrictedAdministratorCount, preview.ReleasedAdministratorCount));
            }
            catch (Exception ex) when (ToProblem(ex) is { } problem)
            {
                return problem;
            }
        });
        platform.MapGet("/audit", ListAuditAsync);
        platform.MapGet("/overview", GetOverviewAsync);
        platform.MapGet("/expirations", ListExpirationsAsync);
        platform.MapGet("/catalog", GetCatalogAsync);
        // Bağımlılığı eksik firmalar (ADR-0051): yalnızca rapor, hak değiştirmez.
        platform.MapGet("/dependency-gaps", async (IPlatformAdministration admin, CancellationToken ct) =>
            (await admin.ListDependencyGapsAsync(ct)).Select(g => new PlatformDependencyGapDto(
                g.TenantId, g.TenantName, g.TenantSlug, (TenantState)g.TenantStatus, [.. g.Missing.Select(ToDto)])).ToList());

        // Sektör profilleri (Y9c): platform yöneticisi profilin kapalı modüllerini de açar.
        platform.MapGet("/profiles", (SectorProfileCatalog profiles) => SectorProfileEndpoints.ToDto(profiles));
        platform.MapGet("/tenants/{tenantId:guid}/profile/{key}", async (Guid tenantId, string key, IPlatformAdministration admin, ModuleCatalog modules, IRequestLanguage language, ITextCatalog texts, CancellationToken ct) =>
        {
            try
            {
                return await admin.PreviewProfileAsync(tenantId, key, ct) is { } plan
                    ? Results.Ok(SectorProfileEndpoints.ToDto(plan, modules, texts.Bundle(await language.GetAsync(ct))))
                    : SectorProfileEndpoints.NotFound();
            }
            catch (Exception ex) when (ToProblem(ex) is { } problem)
            {
                return problem;
            }
        });
        platform.MapPost("/tenants/{tenantId:guid}/profile/{key}", async (Guid tenantId, string key, ClaimsPrincipal user, IPlatformAdministration admin, ModuleCatalog modules, IRequestLanguage language, ITextCatalog texts, CancellationToken ct) =>
        {
            try
            {
                return await admin.ApplyProfileAsync(tenantId, key, UserId(user), ct) is { } plan
                    ? Results.Ok(SectorProfileEndpoints.ToDto(plan, modules, texts.Bundle(await language.GetAsync(ct))))
                    : SectorProfileEndpoints.NotFound();
            }
            catch (Exception ex) when (ToProblem(ex) is { } problem)
            {
                return problem;
            }
        });

        // Y7b: hesap düzeyinde; kişinin hangi firmalarda olduğu fark etmez. İşlem kişinin firmalarının denetim kaydına yazılır.
        platform.MapPost("/users/reset-two-factor", async (
                ResetTwoFactorRequest request, ClaimsPrincipal user, HttpContext http, TwoFactorAccounts twoFactor, CancellationToken ct) =>
        {
            try
            {
                return await twoFactor.ResetAsync(request.Email, UserId(user), Auth.AuthEndpoints.Client(http), ct)
                    ? Results.NoContent()
                    : LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.Platform.AccountNotFound);
            }
            catch (Exception ex) when (ToProblem(ex) is { } problem)
            {
                return problem;
            }
        });

        return app;
    }

    // Kaynak, bitiş veya not verilmediyse koşul verilmemiş sayılır (mevcut koşullar korunur).
    private static EntitlementTerms? ToTerms(SetTenantModuleRequest request) =>
        request.Source is null && request.ValidUntil is null && string.IsNullOrWhiteSpace(request.Note)
            ? null
            : new EntitlementTerms(
                request.Source is { } source ? (EntitlementSource)source : EntitlementSource.Manual, request.ValidUntil, request.Note);

    private static async Task<PlatformOverviewResponse> GetOverviewAsync(IPlatformAdministration admin, CancellationToken ct)
    {
        var overview = await admin.GetOverviewAsync(ct);
        return new PlatformOverviewResponse(
            [.. Enum.GetValues<TenantStatus>().Select(s => new TenantStateCountDto((TenantState)s, overview.TenantCounts.GetValueOrDefault(s)))],
            overview.ExpiredEntitlements, overview.ReadOnlyEntitlements, overview.ExpiringIn30Days, overview.ExpiringIn60Days, overview.ExpiringIn90Days);
    }

    private static async Task<List<PlatformExpirationDto>> ListExpirationsAsync(int? days, IPlatformAdministration admin, CancellationToken ct) =>
        [.. (await admin.ListExpirationsAsync(days ?? 90, ct)).Select(e => new PlatformExpirationDto(
            e.TenantId, e.TenantName, e.TenantSlug, (TenantState)e.TenantStatus, e.ModuleKey, (LicenseSource)e.Source, e.ValidUntil, e.Note,
            (Shared.Access.LicensePhase)e.Phase, e.GraceEndsAt))];

    private static async Task<IResult> ListAuditAsync(
        Guid? tenantId, string? action, int? page, int? pageSize, IPlatformAdministration admin, CancellationToken ct)
    {
        var result = await admin.ListAuditAsync(new PlatformAuditQuery(tenantId, action, page ?? 1, pageSize ?? 25), ct);
        return Results.Ok(new PlatformAuditPageResponse(
            [.. result.Items.Select(i => new PlatformAuditItemDto(
                i.Id, i.OccurredAt, i.ActorUserId, i.ActorName, i.Action, i.TargetTenantId, i.TargetTenantName, i.Reason, i.Details))],
            result.Page, result.PageSize, result.TotalCount));
    }

    private static async Task<PlatformModulesResponse> ListModules(
        ModuleCatalog catalog, IRequestLanguage language, ITextCatalog texts, CancellationToken ct)
    {
        var bundle = await MetadataLabels.BundleAsync(language, texts, ct);
        var modules = catalog.Modules
            .Where(m => !ModuleCatalog.IsAlwaysEnabled(m.Key))
            .Select(m => new PlatformModuleDto(
                m.Key,
                MetadataLabels.Module(m, bundle),
                m.RoleTemplates.Select(t => MetadataLabels.Template(t, bundle)).ToList(),
                Dependencies(m, catalog, bundle)))
            .ToList();

        var readOnly = catalog.TemplatesFor(catalog.Modules.Select(m => m.Key).ToHashSet(StringComparer.Ordinal))
            .Single(t => t.Key == ModuleCatalog.ReadOnlyTemplateKey);
        return new PlatformModulesResponse(modules, MetadataLabels.Template(readOnly, bundle, withPermissions: false));
    }

    /// <summary>Modül kataloğu (Y4b): kayıtlı modüller, izinleri, hazır rolleri ve kaç firmada açık oldukları.</summary>
    private static async Task<List<CatalogModuleDto>> GetCatalogAsync(
        ModuleCatalog catalog, IPlatformAdministration admin, IRequestLanguage language, ITextCatalog texts, CancellationToken ct)
    {
        var usage = (await admin.GetModuleUsageAsync(ct)).ToDictionary(u => u.ModuleKey, u => u.EnabledTenantCount);
        var bundle = await MetadataLabels.BundleAsync(language, texts, ct);
        return catalog.Modules
            .Select(m => new CatalogModuleDto(
                m.Key,
                MetadataLabels.Module(m, bundle),
                ModuleCatalog.IsAlwaysEnabled(m.Key),
                usage.TryGetValue(m.Key, out var count) ? count : null,
                m.Permissions.Select(p => MetadataLabels.Permission(p, m, bundle)).ToList(),
                m.RoleTemplates.Select(t => MetadataLabels.Template(t, bundle)).ToList(),
                Dependencies(m, catalog, bundle)))
            .ToList();
    }

    // Kurulu olmayan (katalogda bulunmayan) sağlayıcı gösterilmez; kural da onu saymaz (ModuleDependencyRules).
    private static List<ModuleDependencyDto> Dependencies(IModule module, ModuleCatalog catalog, IReadOnlyDictionary<string, string> bundle) =>
        [.. module.Dependencies
            .Select(d => (Dependency: d, Provider: catalog.Find(d.ModuleKey)))
            .Where(d => d.Provider is not null)
            .Select(d => new ModuleDependencyDto(
                d.Dependency.ModuleKey, MetadataLabels.Module(d.Provider!, bundle), d.Dependency.Kind == ModuleDependencyKind.Required, d.Dependency.Reason))];

    private static async Task<IResult> ListTenantsAsync(
        string? search, TenantState? status, string? sort, int? page, int? pageSize, IPlatformAdministration admin, CancellationToken ct)
    {
        // Başlığa göre sıralama (ADR-0036): yalnızca bilinen anahtarlar kabul edilir.
        if (!string.IsNullOrEmpty(sort) && !PlatformTenantQuery.SortKeys.Contains(sort))
        {
            return LocalizedProblems.ValidationProblem("sort", ServerMessages.Validation.InvalidSort, StatusCodes.Status422UnprocessableEntity);
        }

        var result = await admin.ListTenantsAsync(new PlatformTenantQuery(search, (TenantStatus?)status, page ?? 1, pageSize ?? 25, string.IsNullOrEmpty(sort) ? null : sort), ct);
        return Results.Ok(new PlatformTenantPageResponse(result.Items.Select(ToDto).ToList(), result.Page, result.PageSize, result.TotalCount));
    }

    private static async Task<IResult> GetTenantAsync(Guid tenantId, IPlatformAdministration admin, CancellationToken ct) =>
        await admin.GetTenantAsync(tenantId, ct) is { } detail ? Results.Ok(ToDto(detail)) : TenantNotFound();

    private static async Task<IResult> ListMembersAsync(Guid tenantId, IPlatformAdministration admin, CancellationToken ct)
    {
        var list = await admin.ListMembersAsync(tenantId, ct);
        return list is null
            ? TenantNotFound()
            : Results.Ok(new PlatformTenantMembersDto(
                list.Items.Select(m => new PlatformTenantMemberDto(
                    m.MembershipId, m.DisplayName, m.Email, m.Phone, (UserStatus)m.Status, m.Roles, m.IsAdministrator, m.LastSignInAt)).ToList(),
                list.Total,
                list.Truncated));
    }

    private static async Task<IResult> CreateTenantAsync(
        CreateTenantRequest request, ClaimsPrincipal user, HttpContext http, IPlatformAdministration admin, CancellationToken ct)
    {
        try
        {
            var result = await admin.CreateTenantAsync(
                new TenantCreation(
                    request.Name,
                    request.Slug,
                    request.Modules ?? [],
                    request.RoleTemplates ?? [],
                    request.AdministratorEmail,
                    request.AdministratorName,
                    PublicUrl.Resolve(http),
                    string.IsNullOrWhiteSpace(request.Profile) ? null : request.Profile,
                    request.Trial),
                UserId(user),
                ct);
            return Results.Created($"/api/platform/tenants/{result.Tenant.Tenant.Id}", new CreateTenantResponse(ToDto(result.Tenant), result.ExistingAccount));
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static async Task<IResult> InviteAdministratorAsync(
        Guid tenantId, InviteTenantAdministratorRequest request, ClaimsPrincipal user, HttpContext http, IPlatformAdministration admin, CancellationToken ct)
    {
        try
        {
            var result = await admin.InviteAdministratorAsync(tenantId, request.Email, request.DisplayName, PublicUrl.Resolve(http), UserId(user), ct);
            var invited = result.User;
            return Results.Ok(new InviteTenantAdministratorResponse(
                new TenantAdministratorDto(invited.MembershipId, invited.DisplayName, invited.Email, (UserStatus)invited.Status),
                result.ExistingAccount));
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static async Task<IResult> Transition(HttpRequest http, Func<string?, Task> action, CancellationToken cancellationToken)
    {
        string? reason = null;
        // Uzunluk bilinmeyebilir (parçalı gönderim); yalnızca açıkça boş olan ve JSON olmayan gövde okunmaz.
        if (http.ContentLength != 0 && http.HasJsonContentType())
        {
            try
            {
                reason = (await http.ReadFromJsonAsync<TenantReasonRequest>(cancellationToken))?.Reason;
            }
            catch (System.Text.Json.JsonException)
            {
                return LocalizedProblems.Problem(StatusCodes.Status400BadRequest, HostMessages.Platform.BodyInvalid);
            }
        }

        return await Run(() => action(reason));
    }

    internal static async Task<IResult> Run(Func<Task> action)
    {
        try
        {
            await action();
            return Results.NoContent();
        }
        catch (Exception ex) when (ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    // Kullanıcı yönetimiyle aynı eşleme; "bulunamadı" burada firmadır.
    internal static IResult? ToProblem(Exception exception) => exception switch
    {
        UserAdministrationException { Error: UserAdministrationError.NotFound } ex =>
            Results.Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message),
        _ => UserEndpoints.ToProblem(exception),
    };

    private static ScopeLimitDto ToDto(PlatformScopeLimit limit) => new(limit.EntityKey, (Shared.Access.RecordScope)limit.MaxScope, limit.AppliesToAdministrators);

    private static PlatformTenantDto ToDto(PlatformTenant tenant) => new(
        tenant.Id,
        tenant.Name,
        tenant.Slug,
        (TenantState)tenant.Status,
        tenant.CreatedAt,
        tenant.ActiveMemberCount,
        tenant.AdministratorCount,
        tenant.EnabledModules,
        tenant.ProfileKey,
        tenant.ProfileAppliedAt,
        [.. (tenant.MissingDependencies ?? []).Select(ToDto)]);

    private static MissingDependencyDto ToDto(MissingDependency missing) =>
        new(missing.ModuleKey, missing.DependencyKey, missing.Kind == ModuleDependencyKind.Required, missing.Reason);

    private static PlatformTenantDetailResponse ToDto(PlatformTenantDetail detail) => new(
        ToDto(detail.Tenant),
        detail.Administrators.Select(a => new TenantAdministratorDto(a.MembershipId, a.DisplayName, a.Email, (UserStatus)a.Status)).ToList(),
        [.. (detail.Entitlements ?? []).Select(e => new TenantEntitlementDto(e.ModuleKey, e.IsEnabled, (LicenseSource)e.Source, e.ValidUntil, e.Note))]);

    private static IResult TenantNotFound() =>
        LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.Organization.TenantCompanyNotFound);

    internal static Guid UserId(ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? throw new InvalidOperationException("Oturumda kullanıcı yok."));
}

/// <summary>
/// Yeni kapsamda tenant bağlamını kurar (<see cref="HttpTenantContextAccessor"/>). Kapsam açıkken yazılan loglar tenant
/// kimliğini taşır (<see cref="Observability.TenantLogScope"/>; arka plan işçileri ve oturumsuz uçlar).
/// </summary>
public sealed class TenantScopeFactory(IServiceScopeFactory scopes) : ITenantScopeFactory
{
    public AsyncServiceScope Create(TenantContext tenant)
    {
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = tenant;
        scope.ServiceProvider.GetRequiredService<Observability.TenantLogScope>().Begin(tenant);
        return scope;
    }
}
