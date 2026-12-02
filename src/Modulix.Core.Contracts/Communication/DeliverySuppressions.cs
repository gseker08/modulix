namespace Modulix.Core.Contracts.Communication;

/// <summary>
/// Sağlayıcıdan gelen kalıcı teslim olayının engele çevrilmesi (ADR-0060, dilim b): geri dönen ileti (kalıcı), şikâyet ve geçersiz adres. Engelin sahibi çekirdektir;
/// modüller engel tablosuna yazmaz, bu sözleşmeyle bildirir. Kaynak "provider" olarak kaydedilir; aynı kanal, adres ve nedenle aktif engel varsa yenisi açılmaz
/// (tekrarlı bildirim güvenlidir). Tenant bağlamı gerekir.
/// </summary>
public interface IDeliverySuppressions
{
    /// <param name="reason">Yalnızca <see cref="SuppressionReason.HardBounce"/>, <see cref="SuppressionReason.Complaint"/> ve <see cref="SuppressionReason.InvalidAddress"/>; diğerleri reddedilir.</param>
    /// <returns>Engel yazıldı (ya da zaten vardı) ise true; neden izinli değil ya da adres geçersizse false.</returns>
    Task<bool> RecordAsync(CommunicationChannel channel, string address, SuppressionReason reason, string? note, CancellationToken cancellationToken);
}
