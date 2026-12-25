using System.Security.Claims;
using System.Text.Json.Nodes;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Records;

namespace Modulix.Api.Mcp;

/// <summary>
/// MCP araç çağrılarının ortak denetim yazımı. Her çağrı bir <see cref="AuditAction.AiToolCalled"/> satırı yazar; başarısız çağrılar da
/// (sonuç = hata kodu). Arama metni, süzgeç adı/değeri, kayıt kimliği ve yanıt asla yazılmaz. Yazılamazsa çağrı başarısız olur.
/// </summary>
internal static class McpAudit
{
    public const string Ok = "ok";

    /// <summary>Bilinmeyen (beyan edilmemiş ya da var olmayan) kayıt türü.</summary>
    public const string UnknownType = "unknown-type";

    /// <summary>Geçersiz araç argümanı (sayfa, kimlik, uzunluk sınırı).</summary>
    public const string InvalidArgument = "invalid-argument";

    /// <summary>Öneri bırakma ret sonuçları: firma ayarı kapalı, yetki yok, bekleyen öneri sınırı dolu.</summary>
    public const string Disabled = "disabled";

    public const string Forbidden = "forbidden";

    public const string LimitReached = "limit-reached";

    /// <summary>Boru hattı hatasının denetim sonucu: <see cref="RecordErrorCode"/> adı.</summary>
    public static string ResultOf(RecordError error) => error.Code.ToString();

    public static async Task WriteAsync(
        HttpContext http, string tool, string? entityKey, string result, int? count, CancellationToken cancellationToken)
    {
        IServiceProvider services = http.RequestServices;
        var tenant = services.GetRequiredService<ITenantContextAccessor>().Current
            ?? throw new InvalidOperationException("Tenant bağlamı yok.");

        var details = new JsonObject
        {
            ["tool"] = tool,
            ["entity"] = entityKey,
            ["accessKeyId"] = http.User.FindFirstValue(ModulixClaimTypes.AccessKeyId),
            ["result"] = result,
            ["count"] = count,
        };
        services.GetRequiredService<IAuditWriter>().Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            CoreModule.AuditedEntityKeys.Account,
            tenant.UserId,
            AuditAction.AiToolCalled,
            RecordDiff.Compute(null, details),
            ExecutionSource.AiTool,
            System.Diagnostics.Activity.Current?.TraceId.ToString()));
        await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);
    }
}
