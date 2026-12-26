using Modulix.Api.Account;
using Modulix.Api.Localization;
using Modulix.Api.Tenancy;
using Modulix.Api.Users;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Customization;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Shared.Access;

namespace Modulix.Api.Access;

public static class AccessEndpoints
{
    public static IEndpointRouteBuilder MapAccessEndpoints(this IEndpointRouteBuilder app)
    {
        var tenant = app.MapGroup("/api/tenant")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("Tenant");
        tenant.MapGet("/modules", GetModulesAsync);
        tenant.MapGet("/access", GetMyAccessAsync);
        tenant.MapGet("/features", GetFeaturesAsync);

        app.MapTenantAccessKeyEndpoints();
        app.MapAiProposalEndpoints();

        var roles = app.MapGroup("/api/roles")
            .RequireAuthorization()
            .WithTags("Roles");

        // Kullanıcı yöneticisi de rol listesini görür: kullanıcıya rol atarken seçer.
        roles.MapGet("/", ListRolesAsync)
            .RequireAnyPermission(CoreModule.Permissions.ManageRoles, CoreModule.Permissions.ManageUsers);
        roles.MapGet("/permissions", ListAssignablePermissionsAsync).RequirePermission(CoreModule.Permissions.ManageRoles);
        roles.MapGet("/templates", ListTemplatesAsync).RequirePermission(CoreModule.Permissions.ManageRoles);
        roles.MapGet("/scope-types", ListScopeTypesAsync).RequirePermission(CoreModule.Permissions.ManageRoles);
        roles.MapGet("/{roleId:guid}/members", ListMembersAsync)
            .RequireAnyPermission(CoreModule.Permissions.ManageRoles, CoreModule.Permissions.ManageUsers);
        roles.MapGet("/{roleId:guid}/menu", GetRoleMenuAsync).RequirePermission(CoreModule.Permissions.ManageRoles);
        roles.MapPut("/{roleId:guid}/menu", SaveRoleMenuAsync).RequirePermission(CoreModule.Permissions.ManageRoles);
        roles.MapPost("/", CreateRoleAsync).RequirePermission(CoreModule.Permissions.ManageRoles);
        roles.MapPut("/{roleId:guid}", UpdateRoleAsync).RequirePermission(CoreModule.Permissions.ManageRoles);
        roles.MapDelete("/{roleId:guid}", DeleteRoleAsync).RequirePermission(CoreModule.Permissions.ManageRoles);

        // Rol atamak kullanıcı yönetimidir: rolleri tanımlamak (core.roles.manage) ayrı bir yetkidir.
        var memberships = app.MapGroup("/api/memberships/{membershipId:guid}/roles")
            .RequireAuthorization()
            .RequirePermission(CoreModule.Permissions.ManageUsers)
            .WithTags("Roles");
        memberships.MapGet("/", GetMembershipRolesAsync);
        memberships.MapPut("/", SetMembershipRolesAsync);

        return app;
    }

    private static async Task<IResult> GetModulesAsync(ModuleCatalog catalog, ICurrentAccess access, CancellationToken ct)
    {
        var modules = new List<ModuleDto>();
        foreach (var module in catalog.Modules)
        {
            modules.Add(new ModuleDto(module.Key, module.DisplayName, await access.IsModuleEnabledAsync(module.Key, ct)));
        }

        return Results.Ok(modules);
    }

    /// <summary>
    /// Açık modüllerin kapatılabilir bölümleri ve firmadaki durumları (ADR-0062). Okuma her üyeye açıktır (ayarlar gibi); yazma
    /// <c>core.settings.manage</c> ister ve <c>/api/settings</c> üzerinden geçer. Firmanın sektör profili kapalı bölümün kayıt türlerine
    /// alan ya da değer eklemişse sayısı uyarı için döner.
    /// </summary>
    private static async Task<IResult> GetFeaturesAsync(
        ModuleCatalog catalog,
        ICurrentAccess access,
        IFeatureAccess features,
        ISectorProfileService profileService,
        SectorProfileCatalog profiles,
        CancellationToken ct)
    {
        var closed = await features.ClosedFeaturesAsync(ct);

        // Lisanssız bölüm firma ekranında gösterilmez ve açılamaz (ADR-0062 dilim 2); firmanın kayıtlı tercihi korunur.
        var unlicensed = await features.UnlicensedFeaturesAsync(ct);
        var applied = profiles.Find((await profileService.GetAsync(ct)).ProfileKey);
        var result = new List<ModuleFeatureDto>();
        foreach (var (moduleKey, feature) in catalog.Features)
        {
            if (unlicensed.Contains(feature.Key) || !await access.IsModuleEnabledAsync(moduleKey, ct))
            {
                continue;
            }

            var count = applied is null
                ? 0
                : applied.Fields.Count(f => feature.EntityKeys.Contains(f.EntityKey))
                    + applied.ListValues.Count(v => catalog.ChoiceLists.Any(l => l.List.Key == v.ListKey && feature.EntityKeys.Contains(l.List.EntityKey)));
            result.Add(new ModuleFeatureDto(
                feature.Key, moduleKey, feature.DisplayName, feature.Description, feature.DependsOn, closed.Contains(feature.Key),
                count > 0 ? applied!.Name : null, count));
        }

        return Results.Ok(result);
    }

    private static async Task<IResult> GetMyAccessAsync(
        ModuleCatalog catalog,
        ICurrentAccess access,
        IRoleService roles,
        ITenantContextAccessor tenant,
        IMembershipDirectory directory,
        ICompanyContextAccessor company,
        IModuleLicense license,
        IRoleMenuLayouts menus,
        IFeatureAccess features,
        TimeProvider time,
        CancellationToken ct)
    {
        var enabled = new List<string>();
        foreach (var module in catalog.Modules)
        {
            if (await access.IsModuleEnabledAsync(module.Key, ct))
            {
                enabled.Add(module.Key);
            }
        }

        var closedFeatures = await features.ClosedFeaturesAsync(ct);
        var permissions = (await access.GetPermissionsAsync(ct)).Order(StringComparer.Ordinal).ToList();
        var myRoles = await roles.GetMembershipRolesAsync(tenant.Current!.MembershipId, ct) ?? [];
        // Yönetici yalnızca doğrudan atamayla olunur; menü ise departman ve ekipten gelenler dahil etkin rollerle kurulur.
        var isAdministrator = myRoles.Any(r => r.IsSystem);
        var effectiveRoleIds = await roles.GetEffectiveRoleIdsAsync(tenant.Current!.MembershipId, ct);

        // Erişilebilir işletici şirketler ve aktif olanı (ADR-0008): şirket seçici ve kapsam göstergesi bunu kullanır.
        var companyAccess = await directory.GetAccessibleCompaniesAsync(tenant.Current!.MembershipId, ct);
        var companies = companyAccess.Companies.Select(c => new OperatingCompanyDto(c.Id, c.Name, c.IsDefault)).ToList();

        return Results.Ok(new MyAccessResponse(
            enabled,
            permissions,
            isAdministrator,
            (Shared.Access.RecordScope)await access.GetScopeAsync(ct),
            companies,
            company.Current?.ActiveCompanyId,
            await LicenseWarningsAsync(catalog, license, tenant.Current!.TenantId, time.GetUtcNow(), ct),
            isAdministrator ? MissingDependencies(catalog, enabled) : [])
        {
            // Kapalı bölümler (ADR-0062): menü ve ekranlar gizler; sunucu kapalı bölümün izinlerini zaten geçersiz sayar.
            ClosedFeatures = [.. closedFeatures.Order(StringComparer.Ordinal)],
            ClosedEntities = [.. catalog.Features.Where(f => closedFeatures.Contains(f.Feature.Key)).SelectMany(f => f.Feature.EntityKeys).Distinct().Order(StringComparer.Ordinal)],
            // Yönetici menüyü her zaman tam görür: düzen satırı gönderilmez.
            RoleIds = effectiveRoleIds,
            MenuLayout = isAdministrator
                ? []
                : [.. (await menus.GetForRolesAsync(effectiveRoleIds, ct)).Select(r => new RoleMenuRowDto(r.RoleId, r.ItemKey, r.Order, r.Hidden))],
        });
    }

    /// <summary>Uyarı penceresi: bitişe bu kadar gün kala yönetici uyarılır; bitmiş haklar (ek süre, salt okunur) her zaman listelenir.</summary>
    internal const int LicenseWarningDays = 30;

    private static async Task<List<ModuleLicenseDto>> LicenseWarningsAsync(
        ModuleCatalog catalog, IModuleLicense license, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var warnings = new List<ModuleLicenseDto>();
        var licenses = await license.GetAsync(tenantId, ct);
        foreach (var module in catalog.Modules)
        {
            if (licenses.TryGetValue(module.Key, out var info) && info is { ValidUntil: { } until, GraceEndsAt: { } graceEnds }
                && (info.Phase != EntitlementPhase.Active || until <= now.AddDays(LicenseWarningDays)))
            {
                warnings.Add(new ModuleLicenseDto(module.Key, module.DisplayName, (LicensePhase)info.Phase, until, graceEnds));
            }
        }

        return warnings;
    }

    // ADR-0051: yalnızca bilgi; hak platformdadır. Kural tek yerdedir (ModuleDependencyRules).
    private static List<TenantMissingDependencyDto> MissingDependencies(ModuleCatalog catalog, IReadOnlyList<string> enabled) =>
        [.. ModuleDependencyRules.Missing(catalog, enabled).Select(m => new TenantMissingDependencyDto(
            m.ModuleKey,
            catalog.Find(m.ModuleKey)?.DisplayName ?? m.ModuleKey,
            m.DependencyKey,
            catalog.Find(m.DependencyKey)?.DisplayName ?? m.DependencyKey,
            m.Kind == ModuleDependencyKind.Required,
            m.Reason))];

    private static async Task<IResult> ListRolesAsync(IRoleService roles, CancellationToken ct) =>
        Results.Ok((await roles.ListAsync(ct)).Select(ToDto).ToList());

    private static async Task<IResult> ListAssignablePermissionsAsync(
        ModuleCatalog catalog, ICurrentAccess access, IRequestLanguage language, ITextCatalog texts, CancellationToken ct) =>
        Results.Ok(await AssignablePermissionsAsync(catalog, access, language, texts, ct));

    /// <summary>Rollere atanabilecek izinler: yalnızca tenant için açık modüllerinkiler.</summary>
    internal static async Task<List<PermissionDto>> AssignablePermissionsAsync(
        ModuleCatalog catalog, ICurrentAccess access, IRequestLanguage language, ITextCatalog texts, CancellationToken ct)
    {
        var bundle = await MetadataLabels.BundleAsync(language, texts, ct);
        var permissions = new List<PermissionDto>();
        foreach (var module in catalog.Modules)
        {
            if (await access.IsModuleEnabledAsync(module.Key, ct))
            {
                permissions.AddRange(module.Permissions.Select(p => MetadataLabels.Permission(p, module, bundle)));
            }
        }

        return permissions;
    }

    /// <summary>Kapsamı ayarlanabilen kayıt türleri ve platform tavanları (ADR-0030 K9); rol ekranı seçenekleri buna göre kapatır.</summary>
    private static async Task<IResult> ListScopeTypesAsync(
        IRoleService roles, IRequestLanguage language, ITextCatalog texts, CancellationToken ct)
    {
        var bundle = await MetadataLabels.BundleAsync(language, texts, ct);
        return Results.Ok((await roles.GetScopeTypesAsync(ct))
            .Select(t => new RoleScopeTypeDto(t.EntityKey, t.ModuleKey, MetadataLabels.Entity(t.EntityKey, t.Label, bundle), (Shared.Access.RecordScope?)t.MaxScope))
            .ToList());
    }

    /// <summary>Hazır roller (ADR-0005): açık modüllerin şablonları ve "Salt okur".</summary>
    private static async Task<IResult> ListTemplatesAsync(
        ModuleCatalog catalog, IModuleEntitlements entitlements, ITenantContextAccessor tenant, IRequestLanguage language, ITextCatalog texts,
        CancellationToken ct)
    {
        var enabled = await entitlements.GetEnabledAsync(tenant.Current!.TenantId, ct);
        var bundle = await MetadataLabels.BundleAsync(language, texts, ct);
        return Results.Ok(catalog.TemplatesFor(enabled)
            .Select(t => MetadataLabels.Template(t, bundle) with { Scope = (Shared.Access.RecordScope)t.Scope })
            .ToList());
    }

    /// <summary>"Bu rolde kimler var": rolün üyeleri, ada göre sıralı ve sayfalı.</summary>
    private static async Task<IResult> ListMembersAsync(
        Guid roleId, int? page, IRoleService roles, IUserAdministration users, CancellationToken ct)
    {
        if ((await roles.ListAsync(ct)).All(r => r.Id != roleId))
        {
            return RoleNotFound();
        }

        var result = await users.ListAsync(new UserQuery(null, null, roleId, page ?? 1, 50), ct);
        return Results.Ok(new Shared.Users.UserPageResponse(
            result.Items.Select(UserEndpoints.ToDto).ToList(), result.Page, result.PageSize, result.TotalCount));
    }

    // Rol uç noktaları kullanıcı yönetimiyle aynı hata biçimini kullanır: mesaj başlıktadır, alan hatası alanın altında.
    private static async Task<IResult> CreateRoleAsync(
        SaveRoleRequest request, IRoleService roles, ITenantContextAccessor tenant, CancellationToken ct)
    {
        try
        {
            var role = await roles.CreateAsync(
                request.Name, request.Permissions ?? [], ct, tenant.Current!.MembershipId, ToScope(request.Scope) ?? Core.Contracts.Authorization.RecordScope.All,
                ToLevel(request.AssignLevel), request.HideOutOfScopeShared, ToOverrides(request.ScopeOverrides),
                ToCells(request.OperationScopes));
            return Results.Created($"/api/roles/{role.Id}", ToDto(role));
        }
        catch (Exception ex) when (UserEndpoints.ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static async Task<IResult> UpdateRoleAsync(
        Guid roleId, SaveRoleRequest request, IRoleService roles, ITenantContextAccessor tenant, CancellationToken ct)
    {
        try
        {
            var role = await roles.UpdateAsync(
                roleId, request.Name, request.Permissions ?? [], ct, tenant.Current!.MembershipId, ToScope(request.Scope), ToLevel(request.AssignLevel),
                request.HideOutOfScopeShared, ToOverrides(request.ScopeOverrides), ToCells(request.OperationScopes));
            return role is null ? RoleNotFound() : Results.Ok(ToDto(role));
        }
        catch (Exception ex) when (UserEndpoints.ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static async Task<IResult> GetRoleMenuAsync(Guid roleId, IRoleMenuLayouts menus, CancellationToken ct) =>
        await menus.GetAsync(roleId, ct) is { } items ? Results.Ok(ToMenuDto(roleId, items)) : RoleNotFound();

    private static async Task<IResult> SaveRoleMenuAsync(Guid roleId, SaveRoleMenuRequest request, IRoleMenuLayouts menus, CancellationToken ct)
    {
        try
        {
            var saved = await menus.SaveAsync(
                roleId, [.. (request.Items ?? []).Select(i => new RoleMenuEntry(i.ItemKey, i.Order, i.Hidden))], ct);
            return saved is { } items ? Results.Ok(ToMenuDto(roleId, items)) : RoleNotFound();
        }
        catch (Exception ex) when (UserEndpoints.ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static RoleMenuResponse ToMenuDto(Guid roleId, IReadOnlyList<RoleMenuEntry> items) =>
        new(roleId, [.. items.Select(i => new RoleMenuItemDto(i.ItemKey, i.Order, i.Hidden))]);

    /// <summary>Üyesi olan rol için <c>moveTo</c> gerekir: üyeler o role taşınır (409 yoksa).</summary>
    private static async Task<IResult> DeleteRoleAsync(
        Guid roleId, Guid? moveTo, IRoleService roles, ITenantContextAccessor tenant, CancellationToken ct)
    {
        try
        {
            return await roles.DeleteAsync(roleId, moveTo, ct, tenant.Current!.MembershipId) ? Results.NoContent() : RoleNotFound();
        }
        catch (Exception ex) when (UserEndpoints.ToProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private static async Task<IResult> GetMembershipRolesAsync(Guid membershipId, IRoleService roles, IMembershipScope scope, CancellationToken ct)
    {
        // Kapsam dışı üyelik (başka bayinin kullanıcısı) başka tenant'ınki gibi "bulunamadı" döner (ADR-0026).
        var assigned = await scope.CanManageAsync(membershipId, ct) ? await roles.GetMembershipRolesAsync(membershipId, ct) : null;
        return assigned is null ? MembershipNotFound() : Results.Ok(assigned.Select(ToDto).ToList());
    }

    /// <summary>Yönetici kuralı kullanıcı yönetimindedir: yönetici rolünü yalnızca yönetici verir veya alır.</summary>
    private static Task<IResult> SetMembershipRolesAsync(
        Guid membershipId,
        SetMembershipRolesRequest request,
        IUserAdministration users,
        CancellationToken ct) =>
        UserEndpoints.Run(() => users.SetRolesAsync(membershipId, request.RoleIds ?? [], ct));

    private static RoleDto ToDto(RoleSummary role) =>
        new(role.Id, role.Name, role.Permissions, role.IsSystem, role.MemberCount, (Shared.Access.RecordScope)role.Scope,
            (Shared.Access.RoleAssignLevel)role.AssignLevel, role.UnitCount, role.HideOutOfScopeShared,
            role.ScopeOverrides.ToDictionary(o => o.Key, o => (Shared.Access.RecordScope)o.Value),
            [.. role.OperationScopes.Select(c => new RoleOperationScopeDto(
                c.EntityKey, OperationName(c.Operation), (Shared.Access.RecordScope)c.Scope))],
            role.TeamCount);

    private static string OperationName(Core.Contracts.Authorization.RecordScopeOperation operation) => operation switch
    {
        Core.Contracts.Authorization.RecordScopeOperation.Update => "update",
        Core.Contracts.Authorization.RecordScopeOperation.Delete => "delete",
        Core.Contracts.Authorization.RecordScopeOperation.Assign => "assign",
        _ => operation.ToString().ToLowerInvariant(),
    };

    // Bilinmeyen işlem adı alan hatası (400) olur; tanımsız kapsam RoleService'te alan hatasıdır (operationScopes).
    private static List<RoleOperationScope>? ToCells(IReadOnlyList<RoleOperationScopeDto>? cells) =>
        cells is null
            ? null
            : [.. cells.Select(c => new RoleOperationScope(
                c?.EntityKey ?? string.Empty,
                c?.Operation switch
                {
                    "update" => Core.Contracts.Authorization.RecordScopeOperation.Update,
                    "delete" => Core.Contracts.Authorization.RecordScopeOperation.Delete,
                    "assign" => Core.Contracts.Authorization.RecordScopeOperation.Assign,
                    _ => throw new ArgumentException($"Bilinmeyen işlem: '{c?.Operation}' (update, delete ya da assign olmalı).", "operationScopes"),
                },
                (Core.Contracts.Authorization.RecordScope)c.Scope))];

    // Tanımsız değer RoleService'te alan hatası olur (scopeOverrides).
    private static Dictionary<string, Core.Contracts.Authorization.RecordScope>? ToOverrides(
        IReadOnlyDictionary<string, Shared.Access.RecordScope>? overrides) =>
        overrides?.ToDictionary(o => o.Key, o => (Core.Contracts.Authorization.RecordScope)o.Value);

    // Tanımsız değer Role.SetAssignLevel'da alan hatası olur.
    private static Core.Contracts.Authorization.RoleAssignLevel? ToLevel(Shared.Access.RoleAssignLevel? level) =>
        level is { } value ? (Core.Contracts.Authorization.RoleAssignLevel)value : null;

    // Tanımsız değer Role.SetScope'ta alan hatası olur.
    private static Core.Contracts.Authorization.RecordScope? ToScope(Shared.Access.RecordScope? scope) =>
        scope is { } value ? (Core.Contracts.Authorization.RecordScope)value : null;

    private static IResult RoleNotFound() =>
        LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.User.RoleNotFound);

    // Başka tenant'ın üyeliği de "bulunamadı" döner; varlığı belli edilmez.
    private static IResult MembershipNotFound() =>
        LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.User.MembershipNotFound);
}
