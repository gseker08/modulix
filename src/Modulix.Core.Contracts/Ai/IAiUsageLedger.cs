namespace Modulix.Core.Contracts.Ai;

/// <summary>Defter satırının durumu.</summary>
public enum AiCallStatus
{
    /// <summary>Kota ayrıldı, sonuç henüz yazılmadı (ya da süreç yarıda kaldı); kotadan sayılır.</summary>
    Pending = 1,

    Ok = 2,
    Timeout = 3,
    ProviderError = 4,

    /// <summary>Çağıran vazgeçti.</summary>
    Cancelled = 5,
}

/// <summary>Kota ayırma isteği; <paramref name="ReservedTokens"/> sonuç yazılana kadar, zaman aşımı ve iptalde sonrasında da kotadan sayılır.</summary>
public sealed record AiUsageReservation(string Purpose, string Model, int ReservedTokens);

public sealed record AiUsageResult(AiCallStatus Status, int InputTokens, int OutputTokens, int DurationMs);

/// <summary>Kota kilidi süresinde alınamadı; hiçbir satır yazılmadı.</summary>
public sealed class AiUsageBusyException(Exception innerException) : Exception("Yapay zekâ kota kilidi alınamadı.", innerException);

/// <summary>
/// Kullanım defterinin kalıcılık portu (ADR-0047 Kural 6 ve 8). Aktif tenant ve üyelik oturumdan okunur. İstem, yanıt ya da sağlayıcı hata
/// metni bu porta verilmez.
/// </summary>
public interface IAiUsageLedger
{
    /// <summary>
    /// Firma kotasında yer varsa bekleyen satırı yazar ve kimliğini döndürür; yoksa <c>null</c>. Kendi işlemini açar: çağıranın bekleyen
    /// değişikliği ya da açık işlemi varsa <see cref="InvalidOperationException"/>, kota kilidi alınamazsa <see cref="AiUsageBusyException"/>.
    /// </summary>
    Task<Guid?> TryReserveAsync(AiUsageReservation reservation, CancellationToken cancellationToken);

    /// <summary>Sonucu ve denetim kaydını tek işlemde yazar. Satır bekleyen durumda değilse <see cref="InvalidOperationException"/>.</summary>
    Task CompleteAsync(Guid usageId, AiUsageResult result, CancellationToken cancellationToken);

    /// <summary>
    /// Kota ayrılmadan reddedilen çağrıyı metinsiz denetime yazar; defter satırı yazılmaz, kota etkilenmez. Hata fırlatmaz: tenant bağlamı
    /// yoksa, çağıranın bekleyen değişikliği ya da açık işlemi varsa ve yazım başarısız olursa kayıt oluşmaz.
    /// </summary>
    Task AuditRefusedAsync(string purpose, string model, AiResultCode code, CancellationToken cancellationToken);
}
