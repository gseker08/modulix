namespace Modulix.Core.Contracts.Ai;

/// <summary>Model çağrısının sonucu (ADR-0047 dilim 1).</summary>
public enum AiResultCode
{
    Ok = 1,

    /// <summary>Firmanın "Yapay zekâ özellikleri açık" ayarı (core.ai.enabled) kapalı.</summary>
    Disabled = 2,

    /// <summary>Yapay zekâ modülü kapalı ya da salt okunur.</summary>
    NotLicensed = 3,

    /// <summary>Kimlik bu işi yapamaz (tenant bağlamı yok, salt okunur istek, destek üyeliği, izin).</summary>
    Forbidden = 4,

    QuotaExceeded = 5,

    /// <summary>Model sağlayıcısı yapılandırılmamış.</summary>
    NotConfigured = 6,

    Timeout = 7,
    ProviderError = 8,

    /// <summary>Firmanın kota sayacı başka çağrılarca meşgul (kilit zaman aşımı); hiçbir şey yazılmadı, yeniden denenebilir.</summary>
    Busy = 9,
}

/// <summary>
/// Model isteği. Tenant ve kullanıcı alanı yoktur: ikisi de oturumdan okunur. <paramref name="Purpose"/> kodda sabit, kısa bir anahtardır
/// (ör. "crm.lead-summary"; küçük harf, rakam, nokta, tire; en çok <see cref="PurposeMaxLength"/>) ve deftere yazılır. <paramref name="Instructions"/>
/// koddan gelen talimat, <paramref name="Input"/> ise modele veri olarak verilen içeriktir (ADR-0047 Kural 4). İkisi de saklanmaz.
/// </summary>
public sealed record AiRequest(string Purpose, string Instructions, string Input, int MaxOutputTokens = AiRequest.DefaultOutputTokens)
{
    public const int PurposeMaxLength = 64;
    public const int DefaultOutputTokens = 1000;
    public const int OutputTokensLimit = 4000;
}

/// <summary>Sonuç; <see cref="Text"/> yalnızca <see cref="AiResultCode.Ok"/> iken doludur.</summary>
public sealed record AiResponse(AiResultCode Code, string? Text = null, int InputTokens = 0, int OutputTokens = 0)
{
    public bool IsSuccess => Code == AiResultCode.Ok;
}

/// <summary>
/// Modüllerin modele giden tek yolu (ADR-0047). Lisans, üyelik, izin, firma ayarı ve kota denetlenir; her çağrı kullanım defterine ve denetim
/// kaydına yazılır. Lisans, yetki ve firma ayarı retleri yalnızca denetime yazılır. Çağıranın bekleyen veritabanı değişikliği ya da açık işlemi olmamalıdır.
/// </summary>
public interface IAiGateway
{
    Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken);
}
