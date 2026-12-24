namespace Modulix.Modules.Crm.Domain;

/// <summary>
/// Aktivitenin harici takvimdeki olayıyla teknik eşlemesi (bağlantı başına). Bağlantıya ve aktiviteye yabancı anahtar yoktur (yumuşak başvuru):
/// silinen aktivitenin bağı, olayı sağlayıcıdan silinene kadar durmalıdır. Kayıt boru hattına girmez; yalnız eşitleme işi yazar.
/// </summary>
public sealed class CalendarEventLink : CrmEntity
{
    public const int ExternalEventIdMaxLength = 512;
    public const int ContentHashLength = 64;

    public Guid ConnectionId { get; internal set; }

    public Guid ActivityId { get; internal set; }

    public string ExternalEventId { get; internal set; } = string.Empty;

    /// <summary>Olayın bulunduğu takvim; null ise birincil takvim, dolu ise Modulix takvimi (olay kullanıcınındır).</summary>
    public string? ExternalCalendarId { get; internal set; }

    /// <summary>Son yazılan olay içeriğinin SHA-256 özeti.</summary>
    public string ContentHash { get; internal set; } = string.Empty;

    public DateTimeOffset PushedAt { get; internal set; }

    /// <summary>Olayın sağlayıcıdaki son bilinen değişiklik damgası (sağlayıcının saati): aynı damgalı olay yeniden okunmaz.</summary>
    public DateTimeOffset? ExternalUpdatedAt { get; internal set; }

    /// <summary>Olay takvimde silindiyse dolu: aktivitenin takvim alanları değişmedikçe olay yeniden yazılmaz.</summary>
    public DateTimeOffset? DetachedAt { get; internal set; }

    /// <summary>
    /// Takvimle son uzlaşılan eşitlenen alanların sağlayıcıdan bağımsız özeti: aynı özetli olayda takvim tarafı değişmemiştir.
    /// </summary>
    public string? SyncedFieldsHash { get; internal set; }
}
