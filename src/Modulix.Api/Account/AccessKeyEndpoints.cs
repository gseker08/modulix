using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Modulix.Api.Auth;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Audit;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Account;

namespace Modulix.Api.Account;

/// <summary>
/// Kişisel erişim anahtarı uçları (ADR-0047 Ek A): /api/account/access-keys. Oturumlu ve aktif firma ister; kişi yalnızca kendi
/// anahtarını üretir, listeler ve iptal eder. Üretim yalnızca firma ayarı açıksa ve üyelik etkinse (destek değil) yapılır.
/// Denetim kaydına anahtarın kimliği ve adı yazılır; ham anahtar ve özeti asla yazılmaz.
/// </summary>
public static class AccessKeyEndpoints
{
    public static RouteGroupBuilder MapAccessKeyEndpoints(this RouteGroupBuilder account)
    {
        RouteGroupBuilder keys = account.MapGroup("/access-keys").AddEndpointFilter<RequireTenantFilter>();
        keys.MapGet("/", ListAsync);
        keys.MapGet("/status", StatusAsync);
        keys.MapPost("/", CreateAsync);
        keys.MapDelete("/{id:guid}", RevokeAsync);
        return account;
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal principal, UserManager<ModulixUser> users, ITenantContextAccessor tenant, PersonalAccessKeys keys, CancellationToken ct)
    {
        if (!Guid.TryParse(users.GetUserId(principal), out Guid userId) || tenant.Current is not { } current)
        {
            return Results.Unauthorized();
        }

        IReadOnlyList<AccessKeyInfo> list = await keys.ListAsync(userId, current.TenantId, ct);
        return Results.Ok(list.Select(k => new AccessKeyDto(k.Id, k.Name, k.Hint, k.CreatedAt, k.ExpiresAt, k.LastUsedAt, k.Revoked, k.Scope)).ToList());
    }

    // Salt okunur durum: destek üyeliği de okuyabilir. Firma yalnızca oturumdaki tenant bağlamından gelir.
    private static async Task<IResult> StatusAsync(HttpContext http, ITenantContextAccessor tenant, ITenantSettingReader settings, CancellationToken ct)
    {
        if (tenant.Current is null)
        {
            return Results.Unauthorized();
        }

        bool enabled = await settings.GetValueAsync(CoreModule.SettingKeys.AiConnectorEnabled, ct) == CoreModule.SettingValues.Yes;

        bool proposals = enabled
            && await settings.GetValueAsync(CoreModule.SettingKeys.AiProposalsEnabled, ct) == CoreModule.SettingValues.Yes;

        string mcpUrl;
        try
        {
            mcpUrl = PublicUrl.Resolve(http) + AccessKeyAuthentication.PathPrefix;
        }
        catch (InvalidOperationException)
        {
            // Genel adres yapılandırılmamış: 500 yerine boş adres döner, arayüz uyarı gösterir.
            mcpUrl = string.Empty;
        }

        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new AccessKeyStatusDto(enabled, mcpUrl, PersonalAccessKeys.MaxActivePerUser, proposals));
    }

    private static async Task<IResult> CreateAsync(
        CreateAccessKeyRequest request, ClaimsPrincipal principal, HttpContext http, UserManager<ModulixUser> users, ITenantContextAccessor tenant,
        IMembershipDirectory memberships, ITenantSettingReader settings, PersonalAccessKeys keys, AccountAudit audit, CancellationToken ct)
    {
        if (await users.GetUserAsync(principal) is not { } user || tenant.Current is not { } current)
        {
            return Results.Unauthorized();
        }

        // Destek üyeliği anahtar üretemez (ADR-0028 destek erişimi "etkin üye" değildir).
        MembershipSummary? membership = await memberships.FindActiveAsync(user.Id, current.TenantId, ct);
        if (membership is null || membership.IsSupport)
        {
            return LocalizedProblems.Problem(StatusCodes.Status403Forbidden, HostMessages.Account.AccessKeySupport);
        }

        if (await settings.GetValueAsync(CoreModule.SettingKeys.AiConnectorEnabled, ct) != CoreModule.SettingValues.Yes)
        {
            return LocalizedProblems.Problem(StatusCodes.Status409Conflict, HostMessages.Account.AccessKeyConnectorDisabled);
        }

        // Kapsam yalnız üretimde seçilir; mevcut anahtar sonradan yükseltilmez.
        string scope = request.Scope ?? AccessKeyScopeNames.Read;
        if (scope is not (AccessKeyScopeNames.Read or AccessKeyScopeNames.Propose))
        {
            return LocalizedProblems.Problem(StatusCodes.Status422UnprocessableEntity, HostMessages.Account.AccessKeyInvalidScope);
        }

        if (scope == AccessKeyScopeNames.Propose
            && await settings.GetValueAsync(CoreModule.SettingKeys.AiProposalsEnabled, ct) != CoreModule.SettingValues.Yes)
        {
            return LocalizedProblems.Problem(StatusCodes.Status409Conflict, HostMessages.Account.AccessKeyProposalsDisabled);
        }

        IssuedAccessKey issued;
        try
        {
            issued = await keys.IssueAsync(user.Id, current.TenantId, request.Name, request.Days, scope, ct);
        }
        catch (AccessKeyException ex)
        {
            return ex.Error switch
            {
                AccessKeyError.LimitReached => LocalizedProblems.Problem(StatusCodes.Status409Conflict, HostMessages.Account.AccessKeyLimit),
                AccessKeyError.InvalidDuration => LocalizedProblems.Problem(StatusCodes.Status422UnprocessableEntity, HostMessages.Account.AccessKeyInvalidDays),
                _ => LocalizedProblems.Problem(StatusCodes.Status422UnprocessableEntity, HostMessages.Account.AccessKeyInvalidName),
            };
        }

        await audit.RecordAsync(user, AuditAction.AccessKeyCreated, [current.TenantId], AuthEndpoints.Client(http), ct,
            details: new JsonObject { ["accessKeyId"] = issued.Key.Id, ["name"] = issued.Key.Name, ["days"] = request.Days, ["scope"] = scope });

        // Bildirim e-postası ham anahtarı içermez; hata anahtarı bozmaz.
        await AccessKeyMails.Create(http).SendCreatedAsync(user, issued.Key.Name, issued.Key.ExpiresAt, issued.Key.Scope, ct);

        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new CreateAccessKeyResponse(issued.Key.Id, issued.RawKey, issued.Key.ExpiresAt));
    }

    private static async Task<IResult> RevokeAsync(
        Guid id, ClaimsPrincipal principal, HttpContext http, UserManager<ModulixUser> users, ITenantContextAccessor tenant, PersonalAccessKeys keys,
        AccountAudit audit, CancellationToken ct)
    {
        if (await users.GetUserAsync(principal) is not { } user || tenant.Current is not { } current)
        {
            return Results.Unauthorized();
        }

        if (!await keys.RevokeAsync(id, user.Id, current.TenantId, ct))
        {
            return LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.Account.AccessKeyNotFound);
        }

        await audit.RecordAsync(user, AuditAction.AccessKeyRevoked, [current.TenantId], AuthEndpoints.Client(http), ct,
            details: new JsonObject { ["accessKeyId"] = id });
        return Results.NoContent();
    }
}
