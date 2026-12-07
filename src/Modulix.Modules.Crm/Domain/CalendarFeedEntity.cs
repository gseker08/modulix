namespace Modulix.Modules.Crm.Domain;

/// <summary>
/// Kullanıcının takvim aboneliği bağlantısı: aktivitelerini harici takvim uygulamalarına ICS olarak veren gizli belirteç. Belirtecin kendisi
/// saklanmaz, yalnız SHA-256 özeti tutulur. Kullanıcı başına tek etkin bağlantı olur; iptal edilen bağlantı tekrar açılmaz, yenisi üretilir.
/// </summary>
public sealed class CalendarFeed : CrmEntity
{
    public const int TokenHashLength = 64;

    /// <summary>Bağlantının geçerlilik süresi (gün).</summary>
    public const int ValidDays = 365;

    /// <summary>Bağlantının sahibi: ICS yalnızca bu kullanıcının sorumlu olduğu aktiviteleri içerir.</summary>
    public Guid UserId { get; internal set; }

    /// <summary>Belirtecin SHA-256 özeti (onaltılık, 64 karakter).</summary>
    public string TokenHash { get; internal set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; internal set; }

    public DateTimeOffset? RevokedAt { get; internal set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;

    public void Issue(Guid userId, string tokenHash, DateTimeOffset now)
    {
        UserId = userId;
        TokenHash = tokenHash;
        ExpiresAt = now.AddDays(ValidDays);
    }

    /// <summary>Bağlantıyı iptal eder; zaten iptalse ilk iptal korunur.</summary>
    public void Revoke(DateTimeOffset now)
    {
        if (RevokedAt is not null)
        {
            return;
        }

        RevokedAt = now;
        Touch();
    }
}
