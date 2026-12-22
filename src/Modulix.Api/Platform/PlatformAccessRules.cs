using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Platform;

namespace Modulix.Api.Platform;

/// <summary>
/// Platform hesapları için ayarlar (ADR-0028 Dilim 5). <see cref="RequireTwoFactor"/>: platform uç noktaları iki adımlı doğrulaması
/// açık olmayan hesaba kapalıdır (varsayılan açık; yalnızca yerel geliştirme ve testlerde kapatılır).
/// </summary>
public sealed class PlatformOptions
{
    public const string SectionName = "Platform";

    public bool RequireTwoFactor { get; set; } = true;
}

/// <summary>
/// Platform uç noktalarının rol tablosu (ADR-0028 Dilim 5): hangi uç hangi rollerden birini ister. <b>Okuma (GET) her platform
/// rolüne açıktır; tabloda olmayan bir yazma ucu yalnızca Owner'a açıktır</b> (varsayılan ret), bu yüzden yeni bir yazma ucu eklenince
/// tabloya yazılmalıdır; <c>PlatformRolesTests</c> bunu denetler.
/// </summary>
public static class PlatformAccessRules
{
    private const PlatformRole Ops = PlatformRole.Operations;
    private const PlatformRole Fin = PlatformRole.Finance;
    private const PlatformRole Sup = PlatformRole.Support;

    private static readonly Dictionary<string, PlatformRole> Writes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["POST /api/platform/tenants"] = Ops,
        ["PUT /api/platform/tenants/{tenantId}"] = Ops,
        ["POST /api/platform/tenants/{tenantId}/close"] = Ops,
        ["POST /api/platform/tenants/{tenantId}/reopen"] = Ops,
        ["POST /api/platform/tenants/{tenantId}/suspend"] = Ops,
        ["POST /api/platform/tenants/{tenantId}/activate"] = Ops,
        ["POST /api/platform/tenants/{tenantId}/administrators"] = Ops,
        ["POST /api/platform/tenants/{tenantId}/profile/{key}"] = Ops,
        ["PUT /api/platform/tenants/{tenantId}/scope-limits"] = Ops, // kayıt görünürlük tavanı (ADR-0030)
        ["POST /api/platform/tenants/{tenantId}/scope-limits/preview"] = Ops, // yazmaz; uygulayacak rolle aynı
        ["PUT /api/platform/tenants/{tenantId}/modules/{moduleKey}"] = Ops | Fin,
        ["POST /api/platform/users/reset-two-factor"] = Sup | Ops,
        ["POST /api/platform/events/deliveries/retry"] = Sup | Ops,
        ["POST /api/platform/events/deliveries/skip"] = Sup | Ops,
        // Sektör ve faaliyet kataloğu (ADR-0029): ürün standardı katalog; Operasyon yönetir.
        ["POST /api/platform/sectors/nodes"] = Ops,
        ["PUT /api/platform/sectors/nodes/{id}"] = Ops,
        ["PUT /api/platform/sectors/nodes/{id}/active"] = Ops,
        ["PUT /api/platform/sectors/nodes/{id}/capabilities"] = Ops,
        ["POST /api/platform/sectors/capabilities"] = Ops,
        ["PUT /api/platform/sectors/capabilities/{code}/dependencies"] = Ops,
        ["POST /api/platform/sectors/starter-packages/{code}/install"] = Ops, // yalnızca ekler (Dilim D)
        ["POST /api/platform/sectors/starter-packages/{code}/retire"] = Ops, // pasife alır, silmez (Dilim G)
        ["POST /api/platform/sectors/relationship-roles"] = Ops, // firma ilişki rolü kataloğu (Dilim E)
        ["PUT /api/platform/sectors/relationship-roles/{code}/active"] = Ops,
        ["POST /api/platform/sectors/industries"] = Ops, // sektör kataloğu (ADR-0043)
        ["PUT /api/platform/sectors/industries/{code}/active"] = Ops,
        // GTİP kataloğu (ADR-0032 K9): ürün standardı katalog; Operasyon yönetir.
        ["POST /api/platform/gtip/versions"] = Ops,
        ["POST /api/platform/gtip/versions/preview"] = Ops,
        ["DELETE /api/platform/gtip/versions/{id}"] = Ops,
        // Rejim profili (ADR-0032 K16): taslak, yayın, pasife alma; Operasyon yönetir.
        ["POST /api/platform/regime-profiles"] = Ops,
        ["PUT /api/platform/regime-profiles/{id}/draft"] = Ops,
        ["DELETE /api/platform/regime-profiles/{id}/draft"] = Ops,
        ["POST /api/platform/regime-profiles/{id}/publish"] = Ops,
        ["PUT /api/platform/regime-profiles/{id}/active"] = Ops,
        // Kural paketleri (ürün standardı alan kuralları): taslak, yayın ve geri alma; Operasyon yönetir.
        ["POST /api/platform/rule-packages"] = Ops,
        ["PUT /api/platform/rule-packages/{id}/draft"] = Ops,
        ["DELETE /api/platform/rule-packages/{id}/draft"] = Ops,
        ["POST /api/platform/rule-packages/{id}/publish"] = Ops,
        ["POST /api/platform/rule-packages/{id}/rollback"] = Ops,
        // Destek erişimi (Y1.3): Destek ve Operasyon açar ve kapatır; Finans açamaz.
        ["POST /api/platform/tenants/{tenantId}/support-access"] = Sup | Ops,
        ["POST /api/platform/support-access/{grantId}/revoke"] = Sup | Ops,
        ["POST /api/platform/plans"] = Fin,
        ["PUT /api/platform/plans/{planId}"] = Fin,
        ["PUT /api/platform/tenants/{tenantId}/plan"] = Fin,
        // Modül bölümü lisansı (ADR-0062 dilim 2): plan lisansı plan uçlarıyla (Finans); firma istisnası modül hakkı gibi Operasyon ya da Finans.
        ["PUT /api/platform/tenants/{tenantId}/features/{featureKey}"] = Ops | Fin,
        ["POST /api/platform/tenants/{tenantId}/features/{featureKey}/revoke"] = Ops | Fin,
        ["PUT /api/platform/tenants/{tenantId}/limits/{limitKey}"] = Fin,
        ["POST /api/platform/tenants/{tenantId}/limits/{limitKey}/revoke"] = Fin,
        // Ödeme kayıtları (Dilim 7c): Finans yönetir.
        ["POST /api/platform/tenants/{tenantId}/billing"] = Fin,
        ["POST /api/platform/billing/{id}/paid"] = Fin,
        ["POST /api/platform/billing/{id}/cancel"] = Fin,
        // Sistem duyuruları (ADR-0073): taslak, yayın, geri çekme; Operasyon yönetir.
        ["POST /api/platform/system-announcements"] = Ops,
        ["PUT /api/platform/system-announcements/{id}"] = Ops,
        ["DELETE /api/platform/system-announcements/{id}"] = Ops,
        ["POST /api/platform/system-announcements/{id}/publish"] = Ops,
        ["POST /api/platform/system-announcements/{id}/withdraw"] = Ops,
        ["POST /api/platform/team"] = PlatformRole.Owner,
        ["PUT /api/platform/team/{userId}"] = PlatformRole.Owner,
    };

    /// <summary>Platform ekibini listelemek de Owner'a özeldir (kişi ve rol bilgisi).</summary>
    private static readonly HashSet<string> OwnerReads = new(StringComparer.OrdinalIgnoreCase) { "GET /api/platform/team" };

    /// <summary>Tabloda tanımlı yazma uçları (test için).</summary>
    public static IReadOnlyCollection<string> DefinedWrites => Writes.Keys;

    /// <summary>Uç için en az birinin gerektiği roller (hepsi Owner'ı da kabul eder).</summary>
    public static PlatformRole RequiredFor(string method, string? routePattern)
    {
        var key = Key(method, routePattern);
        if (Writes.TryGetValue(key, out var roles))
        {
            return roles;
        }

        if (OwnerReads.Contains(key))
        {
            return PlatformRole.Owner;
        }

        // Okuma her platform rolüne açıktır; tabloda olmayan yazma yalnızca Owner'a.
        return HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)
            ? PlatformRole.Support | PlatformRole.Operations | PlatformRole.Finance
            : PlatformRole.Owner;
    }

    /// <summary>
    /// "POST /api/platform/tenants/{tenantId}/close" biçimi: yol kısıtları (<c>:guid</c>) ve sondaki "/" atılır (boş yollu grup uçları
    /// "/api/platform/team/" olarak gelir).
    /// </summary>
    public static string Key(string method, string? routePattern) =>
        $"{method.ToUpperInvariant()} {Regex.Replace((routePattern ?? string.Empty).TrimEnd('/'), @"\{(\w+):[^}]+\}", "{$1}")}";
}

/// <summary>
/// Platform uç noktalarının ortak süzgeci: oturum açmış bir platform hesabı, (açıksa) iki adımlı doğrulama ve uç için gereken rol.
/// Bayrak, rol ve doğrulama durumu her istekte veritabanından okunur; değişiklik bir sonraki istekte geçerli olur.
/// </summary>
public sealed class RequirePlatformAdministratorFilter(IPlatformAdministration platform, IOptions<PlatformOptions> options) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        PlatformAccess? access = Guid.TryParse(http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)
            ? await platform.GetAccessAsync(userId, http.RequestAborted)
            : null;
        if (access is null)
        {
            return Forbidden(HostMessages.Platform.AdminOnly);
        }

        if (options.Value.RequireTwoFactor && !access.TwoFactorEnabled)
        {
            return LocalizedProblems.Problem(
                StatusCodes.Status403Forbidden,
                HostMessages.Platform.TwoFactorTitle,
                HostMessages.Platform.TwoFactorDetail,
                new Dictionary<string, object?> { ["code"] = "two-factor-required" });
        }

        var pattern = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        var required = PlatformAccessRules.RequiredFor(http.Request.Method, pattern);
        return PlatformRoles.Allows(access.Roles, required)
            ? await next(context)
            : Forbidden(HostMessages.Platform.RoleRequired(string.Join(", ", RoleNames(required))));
    }

    private static IEnumerable<string> RoleNames(PlatformRole required) =>
        PlatformRoles.Split(required | PlatformRole.Owner).Select(PlatformRoles.NameOf);

    private static IResult Forbidden(ServerMessage detail) =>
        LocalizedProblems.Problem(StatusCodes.Status403Forbidden, ServerMessages.Record.PermissionDenied, detail);
}
