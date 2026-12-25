using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Modulix.Api.Auth;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Audit;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Account;

namespace Modulix.Api.Account;

/// <summary>
/// Yönetici erişim anahtarı uçları (ADR-0047 Ek A): /api/tenant/access-keys. Firma ayarlarını yöneten kişi (<c>core.settings.manage</c>,
/// bağlayıcı ayarını yöneten aynı izin; bu izin başkasının anahtarını iptal etmeyi de kapsar) firmadaki bütün anahtarları listeler ve iptal eder.
/// Firma yalnızca oturumdaki tenant bağlamından gelir. Destek üyeliği listeleyebilir ama iptal edemez. Ham anahtar ve özeti hiçbir yerde dönmez.
/// </summary>
public static class TenantAccessKeyEndpoints
{
    public static IEndpointRouteBuilder MapTenantAccessKeyEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder keys = app.MapGroup("/api/tenant/access-keys")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("Tenant");
        keys.MapGet("/", ListAsync).RequirePermission(CoreModule.Permissions.ManageSettings);
        keys.MapDelete("/{id:guid}", RevokeAsync).RequirePermission(CoreModule.Permissions.ManageSettings);
        return app;
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal principal, HttpContext http, UserManager<ModulixUser> users, ITenantContextAccessor tenant, PersonalAccessKeys keys, CancellationToken ct)
    {
        if (!Guid.TryParse(users.GetUserId(principal), out Guid userId) || tenant.Current is not { } current)
        {
            return Results.Unauthorized();
        }

        IReadOnlyList<TenantAccessKeyInfo> list = await keys.ListForTenantAsync(current.TenantId, ct);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(list.Select(k => new TenantAccessKeyDto(
            k.Id, k.Name, k.Hint, k.OwnerName, k.OwnerEmail, k.CreatedAt, k.ExpiresAt, k.LastUsedAt, k.Revoked, k.UserId == userId, k.Scope)).ToList());
    }

    private static async Task<IResult> RevokeAsync(
        Guid id, ClaimsPrincipal principal, HttpContext http, UserManager<ModulixUser> users, ITenantContextAccessor tenant,
        IMembershipDirectory memberships, PersonalAccessKeys keys, AccountAudit audit, CancellationToken ct)
    {
        if (await users.GetUserAsync(principal) is not { } user || tenant.Current is not { } current)
        {
            return Results.Unauthorized();
        }

        // Destek üyeliği başkasının anahtarını iptal edemez (ADR-0028).
        MembershipSummary? membership = await memberships.FindActiveAsync(user.Id, current.TenantId, ct);
        if (membership is null || membership.IsSupport)
        {
            return LocalizedProblems.Problem(StatusCodes.Status403Forbidden, HostMessages.Account.AccessKeySupportRevoke);
        }

        if (await keys.RevokeInTenantAsync(id, current.TenantId, ct) is not { } revoked)
        {
            return LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.Account.AccessKeyNotFound);
        }

        // Ham değer ve özet yazılmaz; yalnızca kimlik, ad ve sahip.
        await audit.RecordAsync(user, AuditAction.AccessKeyRevoked, [current.TenantId], AuthEndpoints.Client(http), ct,
            details: new JsonObject { ["accessKeyId"] = id, ["name"] = revoked.Name, ["ownerUserId"] = revoked.UserId, ["byAdmin"] = true });

        // Kendi anahtarını iptal eden yöneticiye bildirim gitmez.
        if (revoked.UserId != user.Id)
        {
            await AccessKeyMails.Create(http).SendRevokedAsync(revoked, user.DisplayName, ct);
        }

        return Results.NoContent();
    }
}

/// <summary>
/// Erişim anahtarı e-postaları: anahtar oluşturuldu (sahibe) ve yönetici iptal etti (sahibe). Ham anahtar ve özeti e-postada asla yer almaz;
/// kuyruğa yazma hatası işlemi bozmaz (günlüğe yazılır).
/// </summary>
public sealed class AccessKeyMails(
    IEmailQueue queue, IRecipientLanguage languages, INotificationRecipients recipients, ModulixDbContext db, ILogger<AccessKeyMails> logger)
{
    /// <summary>İstek kapsamından oluşturur (ayrı servis kaydı gerekmez).</summary>
    public static AccessKeyMails Create(HttpContext http) => ActivatorUtilities.CreateInstance<AccessKeyMails>(http.RequestServices);

    public async Task SendCreatedAsync(ModulixUser owner, string keyName, DateTimeOffset expiresAt, string scope, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(owner.Email))
        {
            return;
        }

        try
        {
            LocalizedTexts t = await languages.ForUserAsync(owner.Id, cancellationToken);
            string expires = expiresAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            bool propose = scope == AccessKeyScopeNames.Propose;
            await EnqueueAsync(t, owner.Email, owner.DisplayName, "email.accessKey.created.subject",
                $"<p>{t.Get("email.common.greeting", WebUtility.HtmlEncode(owner.DisplayName))}</p>"
                + $"<p>{t.Get("email.accessKey.created.body-html", WebUtility.HtmlEncode(keyName), WebUtility.HtmlEncode(expires))}</p>"
                + $"<p>{WebUtility.HtmlEncode(t.Get(propose ? "email.accessKey.created.scope.propose" : "email.accessKey.created.scope.read"))}</p>"
                + $"<p>{WebUtility.HtmlEncode(t.Get(propose ? "email.accessKey.created.hint.propose" : "email.accessKey.created.hint"))}</p>",
                "email.accessKey.created.link", $"core.access-key-created:{owner.Id:N}", cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Erişim anahtarı oluşturma e-postası kuyruğa yazılamadı (kullanıcı {UserId}).", owner.Id);
        }
    }

    public async Task SendRevokedAsync(RevokedAccessKey revoked, string adminName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(revoked.OwnerEmail))
        {
            return;
        }

        try
        {
            LocalizedTexts t = await languages.ForUserAsync(revoked.UserId, cancellationToken);
            string by = string.IsNullOrWhiteSpace(adminName) ? t.Get("email.accessKey.admin") : adminName;
            await EnqueueAsync(t, revoked.OwnerEmail, revoked.OwnerName, "email.accessKey.revoked.subject",
                $"<p>{t.Get("email.common.greeting", WebUtility.HtmlEncode(revoked.OwnerName))}</p>"
                + $"<p>{t.Get("email.accessKey.revoked.body-html", WebUtility.HtmlEncode(revoked.Name), WebUtility.HtmlEncode(by))}</p>"
                + $"<p>{WebUtility.HtmlEncode(t.Get("email.accessKey.revoked.hint"))}</p>",
                "email.accessKey.created.link", $"core.access-key-revoked:{revoked.UserId:N}", cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Erişim anahtarı iptal e-postası kuyruğa yazılamadı (kullanıcı {UserId}).", revoked.UserId);
        }
    }

    private async Task EnqueueAsync(
        LocalizedTexts t, string to, string toName, string subjectKey, string body, string linkTextKey, string reference, CancellationToken cancellationToken)
    {
        string? link = recipients.Link("hesabim");
        string html = link is null
            ? body
            : body + $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">{WebUtility.HtmlEncode(t.Get(linkTextKey))}</a></p>";
        queue.Enqueue(new EmailMessage(to, t.Get(subjectKey), html)
        {
            ToName = toName,
            Reference = reference,
            Language = t.Language,
            AutoGenerated = true,
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
