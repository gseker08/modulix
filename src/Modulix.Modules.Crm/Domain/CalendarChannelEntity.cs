namespace Modulix.Modules.Crm.Domain;

/// <summary>
/// Sağlayıcıdan anlık bildirim aboneliği (Google <c>events.watch</c> kanalı ya da Microsoft Graph aboneliği); bağlantı ve takvim başına bir
/// satır. Teknik kayıttır, boru hattına girmez. Sır yalnız özet olarak saklanır. Kurulamayan abonelikte <see cref="ExternalResourceId"/> ve
/// <see cref="SecretHash"/> boştur; satır yeniden deneme zamanını taşır.
/// </summary>
public sealed class CalendarChannel : CrmEntity
{
    public const int ChannelIdMaxLength = 64;
    public const int ExternalResourceIdMaxLength = 512;
    public const int SecretHashLength = 64;

    public Guid ConnectionId { get; internal set; }

    /// <summary>İzlenen takvim; null ise birincil takvim.</summary>
    public string? CalendarId { get; internal set; }

    /// <summary>Kanalın bizim ürettiğimiz kimliği (Google bildirimi bununla bulunur).</summary>
    public string ChannelId { get; internal set; } = string.Empty;

    /// <summary>Google <c>resourceId</c> ya da Graph abonelik kimliği (Graph bildirimi bununla bulunur).</summary>
    public string? ExternalResourceId { get; internal set; }

    public string? SecretHash { get; internal set; }

    public DateTimeOffset ExpiresAt { get; internal set; }
}
