namespace Modulix.Modules.Logistics.Domain;

/// <summary>
/// Sevkiyatın müşteri takip bağlantısı: herkese açık takip sayfasına giden gizli belirteç. Belirtecin kendisi saklanmaz, yalnız SHA-256
/// özeti tutulur. Bir sevkiyatın aynı anda tek etkin bağlantısı olur; iptal edilen bağlantı tekrar açılmaz, yenisi üretilir.
/// </summary>
public sealed class ShipmentTrackingLink : LogisticsEntity
{
    public const int TokenHashLength = 64;

    public Guid ShipmentId { get; internal set; }

    /// <summary>Belirtecin SHA-256 özeti (küçük harf hex, 64 karakter).</summary>
    public string TokenHash { get; internal set; } = string.Empty;

    /// <summary>Bağlantıyı üreten kullanıcı; sistem üretimiyse boş.</summary>
    public Guid? CreatedBy { get; internal set; }

    public DateTimeOffset? RevokedAt { get; internal set; }

    public Guid? RevokedBy { get; internal set; }

    public bool IsRevoked => RevokedAt is not null;

    public static ShipmentTrackingLink Issue(Guid shipmentId, string tokenHash, Guid? createdBy, DateTimeOffset now)
    {
        return new ShipmentTrackingLink
        {
            ShipmentId = shipmentId,
            TokenHash = tokenHash,
            CreatedBy = createdBy,
            CreatedAt = now,
        };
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
