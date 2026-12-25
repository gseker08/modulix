using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Modulix.Api.Auth;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Core.Settings;
using Modulix.Infrastructure.Identity;

namespace Modulix.Api.Mcp;

/// <summary>
/// Dış yapay zekâ asistanı bağlayıcısı (MCP, ADR-0047 Ek A): <c>/api/mcp</c>, durumsuz Streamable HTTP. Kimlik doğrulama kişisel erişim
/// anahtarıdır (<see cref="AccessKeyAuthentication"/>); SDK'nın kendi oturum ve kimlik doğrulaması kullanılmaz. Bütün koşullar
/// <see cref="McpAccessRequirement"/> ile her istekte sunucuda denetlenir. <c>Mcp:Enabled=false</c> ise uç hiç eşlenmez (404).
/// </summary>
public static class McpEndpoints
{
    public const string RateLimitPolicy = "mcp";
    public const string AuthorizationPolicy = "mcp";
    public const string Route = AccessKeyAuthentication.PathPrefix;

    public static IServiceCollection AddModulixMcp(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddMcpServer()
            .WithHttpTransport(options => options.Stateless = true)
            .WithTools<ModulixMcpTools>()
            .WithTools<McpRecordTools>()
            .WithTools<McpProposalTools>()
            // Öneri aracı yalnız öneri kapsamlı anahtara listelenir. Bu yetki denetimi değildir: doğrudan çağrıyı servis reddeder.
            .WithRequestFilters(filters => filters.AddListToolsFilter(next => async (context, cancellationToken) =>
            {
                var result = await next(context, cancellationToken);
                if (context.User?.FindFirstValue(ModulixClaimTypes.AccessKeyScope) != AccessKeyAuthentication.ProposeScope)
                {
                    result.Tools = [.. result.Tools.Where(t => t.Name != McpProposalTools.ProposeFollowUpName)];
                }

                return result;
            }));

        services.AddSingleton<IAuthorizationHandler, McpAccessHandler>();
        services.AddAuthorizationBuilder().AddPolicy(AuthorizationPolicy, policy => policy
            .AddAuthenticationSchemes(AccessKeyAuthentication.Scheme)
            .RequireAuthenticatedUser()
            .AddRequirements(new McpAccessRequirement()));

        // Geçerli istekler anahtar başına, anonim ve geçersiz anahtarlı istekler IP başına ayrı bölümlenir.
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            int permits = Modulix.Core.Hosting.RateLimits.PerNode(configuration, "Mcp:RateLimitPerMinute", 60);
            options.AddPolicy(RateLimitPolicy, context =>
            {
                string? keyId = context.User.FindFirstValue(ModulixClaimTypes.AccessKeyId);
                string partition = keyId is { Length: > 0 } ? $"mcp-key|{keyId}" : $"mcp-ip|{context.Connection.RemoteIpAddress}";
                return RateLimitPartition.GetFixedWindowLimiter(
                    partition,
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            });
        });

        return services;
    }

    public static IEndpointRouteBuilder MapModulixMcp(this IEndpointRouteBuilder app)
    {
        var configuration = app.ServiceProvider.GetRequiredService<IConfiguration>();
        if (!configuration.GetValue("Mcp:Enabled", true))
        {
            return app;
        }

        app.MapMcp(Route)
            .RequireAuthorization(AuthorizationPolicy)
            .RequireRateLimiting(RateLimitPolicy)
            .WithTags("MCP bağlayıcısı");
        return app;
    }
}

/// <summary>MCP ucuna erişim koşulları (<see cref="McpAccessHandler"/> denetler).</summary>
public sealed class McpAccessRequirement : IAuthorizationRequirement;

/// <summary>
/// Yetkilendirme aşamasında (tenant bağlamı kurulduktan sonra) her istekte: Origin, tenant bağlamı (pasif üye, kapalı firma ve iki adımlı
/// doğrulama zorunluluğunda yok), destek üyeliği reddi, firma ayarı ve anahtar kapsamı. Başarısızlık 403'tür.
/// </summary>
public sealed class McpAccessHandler : AuthorizationHandler<McpAccessRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, McpAccessRequirement requirement)
    {
        if (context.Resource is not HttpContext http)
        {
            return;
        }

        // (b) Origin başlığı varsa uygulamanın kökeniyle ya da isteğin kendi şema+host'uyla eşleşmeli (CORS açılmaz).
        if (http.Request.Headers.Origin.ToString() is { Length: > 0 } origin && !OriginAllowed(http, origin))
        {
            return;
        }

        // (f) Bilinen kapsamlar: okuma ya da okuma + öneri. Hiçbiri kayıt yazdırmaz.
        if (http.User.FindFirstValue(ModulixClaimTypes.AccessKeyScope) is not (AccessKeyAuthentication.ReadScope or AccessKeyAuthentication.ProposeScope))
        {
            return;
        }

        // (c) Tenant bağlamı yoksa (pasif üye, kapalı firma, iki adımlı doğrulama zorunluluğu) erişim yok.
        var tenant = http.RequestServices.GetRequiredService<ITenantContextAccessor>();
        if (tenant.Current is not { } current)
        {
            return;
        }

        // (d) Destek üyeliği anahtar kullanamaz.
        var directory = http.RequestServices.GetRequiredService<IMembershipDirectory>();
        if (await directory.FindActiveAsync(current.UserId, current.TenantId, http.RequestAborted) is not { IsSupport: false })
        {
            return;
        }

        // (e) Firma bağlayıcıyı kapatırsa mevcut anahtarlar da çalışmaz.
        var settings = http.RequestServices.GetRequiredService<ITenantSettings>();
        if (await settings.GetValueAsync(CoreModule.SettingKeys.AiConnectorEnabled, http.RequestAborted) != CoreModule.SettingValues.Yes)
        {
            return;
        }

        // Son kullanım yazımı isteği durdurmaz; hata yutulur (anahtar değeri yazılmaz).
        if (Guid.TryParse(http.User.FindFirstValue(ModulixClaimTypes.AccessKeyId), out Guid keyId))
        {
            try
            {
                await http.RequestServices.GetRequiredService<PersonalAccessKeys>().TouchAsync(keyId, http.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger<McpAccessHandler>()
                    .LogWarning(ex, "Erişim anahtarının son kullanım zamanı yazılamadı ({AccessKeyId}).", keyId);
            }
        }

        context.Succeed(requirement);
    }

    private static bool OriginAllowed(HttpContext http, string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        string normalized = parsed.GetLeftPart(UriPartial.Authority);
        string own = $"{http.Request.Scheme}://{http.Request.Host}";
        if (string.Equals(normalized, own, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? publicUrl = http.RequestServices.GetRequiredService<IConfiguration>()["App:PublicUrl"];
        return Uri.TryCreate(publicUrl, UriKind.Absolute, out Uri? configured)
            && string.Equals(normalized, configured.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Kimlik aracı (salt okunur). Hiçbir MCP aracı iş kaydı yazmaz (<see cref="McpProposalTools"/> yalnız öneri bırakır); her çağrı denetim kaydına yazılır (girdi ve yanıt metni yazılmaz).</summary>
[McpServerToolType]
public sealed class ModulixMcpTools
{
    [McpServerTool(Name = "whoami", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Anahtarın sahibi kullanıcıyı, bağlı olduğu firmayı ve firmada açık olan modülleri döndürür.")]
    public static async Task<WhoAmIResult> WhoAmI(IHttpContextAccessor accessor, CancellationToken cancellationToken)
    {
        // Araç, isteğin kapsamındaki servisleri kullanır: tenant bağlamı bu kapsamda kuruludur.
        HttpContext http = accessor.HttpContext ?? throw new InvalidOperationException("MCP aracı HTTP isteği dışında çağrıldı.");
        IServiceProvider services = http.RequestServices;
        var tenant = services.GetRequiredService<ITenantContextAccessor>().Current
            ?? throw new InvalidOperationException("Tenant bağlamı yok.");

        var users = services.GetRequiredService<UserManager<ModulixUser>>();
        // Kimlik doğrulama kullanıcıyı denetler; yine de bulunamazsa 500 yerine araç hatası (isError) döner.
        if (await users.FindByIdAsync(tenant.UserId.ToString()) is not { } user
            || await services.GetRequiredService<IMembershipDirectory>().FindActiveAsync(tenant.UserId, tenant.TenantId, cancellationToken) is not { } membership)
        {
            throw new McpException("Kullanıcı ya da üyelik bulunamadı.");
        }

        var catalog = services.GetRequiredService<ModuleCatalog>();
        var access = services.GetRequiredService<ICurrentAccess>();
        var modules = new List<string>();
        foreach (var module in catalog.Modules)
        {
            if (await access.IsModuleEnabledAsync(module.Key, cancellationToken))
            {
                modules.Add(module.Key);
            }
        }

        // Denetim: kim, hangi firma, hangi araç, hangi anahtar, sonuç. Parametre ve yanıt metni yazılmaz. Yazılamazsa çağrı başarısız olur.
        await McpAudit.WriteAsync(http, "whoami", null, McpAudit.Ok, null, cancellationToken);

        return new WhoAmIResult(user.DisplayName, membership.TenantName, [.. modules.Order(StringComparer.Ordinal)]);
    }
}

/// <summary><c>whoami</c> aracının yanıtı.</summary>
public sealed record WhoAmIResult(string User, string Tenant, IReadOnlyList<string> Modules);
