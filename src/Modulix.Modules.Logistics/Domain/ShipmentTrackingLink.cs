namespace Modulix.Modules.Logistics.Domain;

/// <summary>
/// Sevkiyatın müşteri takip bağlantısı: herkese açık takip sayfasına giden gizli belirteç. Belirtecin kendisi saklanmaz, yalnız SHA-256
/// özeti tutulur. Bir sevkiyatın aynı anda tek etkin bağlantısı olur; iptal edilen bağlantı tekrar açılmaz, yenisi üretilir.
/// </summary>
public sealed class ShipmentTrackingLink : LogisticsEntity
{
    public const int TokenHashLength = 64;
    public const int NotifyEmailMaxLength = 254;
    public const int NotifiedStatusMaxLength = 32;

    public Guid ShipmentId { get; internal set; }

    /// <summary>Belirtecin SHA-256 özeti (küçük harf hex, 64 karakter).</summary>
    public string TokenHash { get; internal set; } = string.Empty;

    /// <summary>Bağlantıyı üreten kullanıcı; sistem üretimiyse boş.</summary>
    public Guid? CreatedBy { get; internal set; }

    public DateTimeOffset? RevokedAt { get; internal set; }

    public Guid? RevokedBy { get; internal set; }

    /// <summary>Müşteri takip e-postası adresi; boşsa e-posta bildirimi yoktur.</summary>
    public string? NotifyEmail { get; internal set; }

    /// <summary>Durum bildirimi bağlantısıysa bildirilen durum; ana bağlantıda boştur.</summary>
    public string? NotifiedStatus { get; internal set; }

    /// <summary>Ana (müşteriye paylaşılan) bağlantı mı; durum bildirimi bağlantısı değil.</summary>
    public bool IsMain => NotifiedStatus is null;

    public bool IsRevoked => RevokedAt is not null;

    public static ShipmentTrackingLink Issue(Guid shipmentId, string tokenHash, Guid? createdBy, DateTimeOffset now, string? notifyEmail = null)
    {
        return new ShipmentTrackingLink
        {
            ShipmentId = shipmentId,
            TokenHash = tokenHash,
            CreatedBy = createdBy,
            NotifyEmail = notifyEmail,
            CreatedAt = now,
        };
    }

    /// <summary>Belirli bir durum bildirimi için bağlantı üretir (sistem üretimi).</summary>
    public static ShipmentTrackingLink IssueNotice(Guid shipmentId, string tokenHash, string notifiedStatus, DateTimeOffset now)
    {
        return new ShipmentTrackingLink
        {
            ShipmentId = shipmentId,
            TokenHash = tokenHash,
            NotifiedStatus = notifiedStatus,
            CreatedAt = now,
        };
    }

    /// <summary>Takip e-postası adresini değiştirir; boş değer bildirimi kapatır.</summary>
    public void SetNotifyEmail(string? email)
    {
        NotifyEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        Touch();
    }

    /// <summary>Bağlantıyı iptal eder; zaten iptalse ilk iptal korunur.</summary>
    public void Revoke(Guid? by, DateTimeOffset now)
    {
        if (RevokedAt is not null)
        {
            return;
        }

        RevokedAt = now;
        RevokedBy = by;
        Touch();
    }
}
