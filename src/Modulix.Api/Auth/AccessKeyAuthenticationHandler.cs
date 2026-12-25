using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;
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

    /// <summary>Yalnızca okuma kapsamı.</summary>
    public const string ReadScope = Modulix.Infrastructure.Identity.AccessKeyScopes.McpRead;

    /// <summary>Okuma ve öneri bırakma kapsamı (ADR-0047 dilim 4); kayıt yazdırmaz.</summary>
    public const string ProposeScope = Modulix.Infrastructure.Identity.AccessKeyScopes.McpPropose;

    /// <summary>Başarısız anahtar aramasının (özet) ve IP başına sayacın bellekte tutulduğu süre.</summary>
    public static readonly TimeSpan FailureWindow = TimeSpan.FromSeconds(60);

    /// <summary>Aynı IP'nin <see cref="FailureWindow"/> içinde başarısız özet önbelleğine ekleyebileceği giriş sayısı (bellek sınırı; kimseyi kilitlemez).</summary>
    public const int MaxFailuresPerIp = 20;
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
    PersonalAccessKeys keys,
    IMemoryCache cache)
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

        // Yakın zamanda başarısız olmuş özet için veritabanına yeniden gidilmez (ör. iptal edilmiş anahtarla yoklayan istemci).
        // Önbelleğe ham anahtar değil yalnızca SHA-256 özeti konur. IP sayacı kimseyi kilitlemez (vekil arkasında bütün istemciler
        // tek IP görünebilir); yalnızca aynı IP'nin önbelleğe ekleyebileceği giriş sayısını sınırlar ki bellek büyümesin.
        string hash = PersonalAccessKeys.Hash(rawKey);
        string failureKey = "mcp-key-miss|" + hash;
        if (cache.TryGetValue(failureKey, out _))
        {
            return AuthenticateResult.Fail("Erişim anahtarı geçersiz.");
        }

        // Kullanıcı var ve kilitli değilse anahtar etkindir (çerez yolundaki kilit ölçütü; sorgu içinde çözülür).
        ActiveAccessKey? key = await keys.FindActiveAsync(rawKey, Context.RequestAborted);
        if (key is null)
        {
            string ipKey = "mcp-ip-miss|" + Context.Connection.RemoteIpAddress;
            FailureCounter counter = cache.GetOrCreate(ipKey, entry =>
            {
                entry.Size = 1;
                entry.AbsoluteExpirationRelativeToNow = AccessKeyAuthentication.FailureWindow;
                return new FailureCounter();
            })!;
            if (Interlocked.Increment(ref counter.Count) <= AccessKeyAuthentication.MaxFailuresPerIp)
            {
                cache.Set(failureKey, true, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = AccessKeyAuthentication.FailureWindow });
            }

            return AuthenticateResult.Fail("Erişim anahtarı geçersiz.");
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

    private sealed class FailureCounter
    {
        public int Count;
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }
}
