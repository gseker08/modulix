namespace Modulix.Core.Contracts.Records;

/// <summary>
/// Okuma denetimi (ADR-0075): kullanıcıya tek bir kayıt verildiğinde, firma o türde okuma denetimini açtıysa <c>Viewed</c> satırı yazar.
/// Yalnız kaydı kullanıcıya veren uçlar (ve yapay zekâ asistanının kayıt getirme aracı) çağırır; kayıt boru hattının okuması çağırmaz.
/// Aynı üye, kayıt ve kaynak için 15 dakikada bir satır yazılır. Yazılamazsa hata günlüğe düşer ve okuma başarılı kalır.
/// </summary>
public interface IRecordViewAudit
{
    /// <param name="entityKey">Gösterilen kaydın türü.</param>
    /// <param name="recordId">Gösterilen kayıt.</param>
    /// <param name="source">Okumanın kaynağı (arayüz ya da yapay zekâ aracı).</param>
    Task RecordAsync(string entityKey, Guid recordId, ExecutionSource source, CancellationToken cancellationToken = default);
}
