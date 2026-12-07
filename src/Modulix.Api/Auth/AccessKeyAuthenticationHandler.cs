using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Modulix.Api.Tenancy;
using Modulix.Infrastructure.Identity;

namespace Modulix.Api.Auth;

/// <summary>Kişisel erişim anahtarı şemasının adları (ADR-0047 Ek A). Şema yalnızca <c>/api/mcp</c> yolunda seçilir.</summary>
public static class AccessKeyAuthentication
{
    /// <summary>Anahtarla kimlik doğrulama şemasının adı.</summary>
    public const string Scheme = "AccessKey";

    /// <summary>Yola göre şema seçen yönlendirme şeması: <c>/api/mcp</c> anahtarla, geri kalan her şey çerezle doğrulanır.</summary>
    public const string Selector = "Modulix";

    /// <summary>Anahtarla doğrulanan yol; çerez bu yolda geçmez, anahtar başka yolda geçmez.</summary>
    public const string PathPrefix = "/api/mcp";

    /// <summary>Anahtarın tek kapsamı: yalnızca okuma.</summary>
    public const string ReadScope = "mcp.read";
}

/// <summary>
/// <c>Authorization: Bearer mxk_…</c> başlığındaki kişisel erişim anahtarını doğrular. Başlık yoksa ya da biçim bozuksa sonuç yoktur;
/// geçersiz, süresi dolmuş ya da iptal edilmiş anahtar başarısızdır. Ham anahtar hiçbir günlüğe yazılmaz. Tenant ve kullanıcı iddiaları
/// anahtar kaydından gelir; istek başına tenant ve üyelik yine <see cref="TenantContextMiddleware"/> ile doğrulanır.
/// </summary>
public sealed class AccessKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    PersonalAccessKeys keys)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    private const string BearerPrefix = "Bearer ";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(header) || !header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        string rawKey = header[BearerPrefix.Length..].Trim();
        if (!PersonalAccessKeys.LooksValid(rawKey))
        {
            return AuthenticateResult.NoResult();
        }

        ActiveAccessKey? key = await keys.FindActiveAsync(rawKey, Context.RequestAborted);
        if (key is null)
        {
            return AuthenticateResult.Fail("Erişim anahtarı geçersiz.");
        }

        // Son kullanım yazımı isteği durdurmaz; hata yalnızca uyarı olarak günlüğe düşer (anahtar değeri yazılmaz).
        try
        {
            await keys.TouchAsync(key.Id, Context.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Erişim anahtarının son kullanım zamanı yazılamadı ({AccessKeyId}).", key.Id);
        }

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, key.UserId.ToString()),
            new Claim(ModulixClaimTypes.TenantId, key.TenantId.ToString()),
            new Claim(ModulixClaimTypes.AccessKeyId, key.Id.ToString()),
            new Claim(ModulixClaimTypes.AccessKeyScope, key.Scope),
        ], AccessKeyAuthentication.Scheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), AccessKeyAuthentication.Scheme));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }
}
