namespace Modulix.Modules.Crm.Domain;

/// <summary>BCC iletisinin işlenme durumu.</summary>
public enum EmailBccStatus
{
    /// <summary>En az bir firma ya da kişiye bağlandı.</summary>
    Matched = 0,

    /// <summary>Hiçbir firma ya da kişiyle eşleşmedi; yalnız sahibi görür, süresi dolunca silinir.</summary>
    Unmatched = 1,

    /// <summary>Eşleşmeyen ileti sahibi tarafından elle bir firma ya da kişiye atandı.</summary>
    Assigned = 2,
}

/// <summary>Gönderen doğrulama durumu: yalnızca kutunun MTA'sının Authentication-Results başlığına dayanır.</summary>
public enum EmailBccAuthState
{
    /// <summary>Başlık yoktu ya da kesin bir sonuç içermiyordu; doğrulandığı iddia edilmez.</summary>
    Unverified = 0,

    /// <summary>Kutunun MTA'sı DMARC ya da (DKIM veya SPF) geçti dedi.</summary>
    Passed = 1,
}

/// <summary>
/// Kullanıcının BCC adresi: e-posta eşitleme kutusuna giden "önek+jeton@alanadı" adresinin gizli jetonu. Jetonun kendisi saklanmaz, yalnız
/// SHA-256 özeti ve görünür son dört karakteri tutulur. Kullanıcı başına tek etkin adres olur; iptal edilen adres tekrar açılmaz, yenisi üretilir.
/// <see cref="MembershipId"/> modülden <c>platform.Memberships</c>'e yabancı anahtar kurulamadığı için (Core iç türü) yalnızca değer olarak tutulur.
/// </summary>
public sealed class EmailBccAddress : CrmEntity
{
    public const int TokenHashLength = 64;
    public const int TokenHintLength = 8;

    public Guid UserId { get; internal set; }

    public Guid MembershipId { get; internal set; }

    /// <summary>Jetonun SHA-256 özeti (onaltılık, 64 karakter).</summary>
    public string TokenHash { get; internal set; } = string.Empty;

    /// <summary>Kullanıcıya adresi ayırt ettiren son karakterler.</summary>
    public string TokenHint { get; internal set; } = string.Empty;

    public DateTimeOffset? ExpiresAt { get; internal set; }

    public DateTimeOffset? RevokedAt { get; internal set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);

    public static EmailBccAddress Issue(Guid userId, Guid membershipId, string tokenHash, string tokenHint, DateTimeOffset? expiresAt) =>
        new() { UserId = userId, MembershipId = membershipId, TokenHash = tokenHash, TokenHint = tokenHint, ExpiresAt = expiresAt };

    /// <summary>Adresi iptal eder; zaten iptalse ilk iptal korunur.</summary>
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

/// <summary>
/// BCC ile gelen ileti (yalnız düz metin). Yalnız <see cref="UserId"/> sahibi görür (yönetici bile başkasınınkini görmez). Eşleşmeyen ileti
/// <see cref="ExpiresAt"/> ile saklanır ve süresi dolunca temizlenir; eşleşenin süresi yoktur.
/// </summary>
public sealed class EmailBccMessage : CrmEntity
{
    public const int MessageIdMaxLength = 512;
    public const int SubjectMaxLength = 300;
    public const int FromMaxLength = 320;
    public const int BodyMaxLength = 20000;
    public const int RecipientsMaxLength = 4000;
    public const int StatusMaxLength = 16;

    /// <summary>Eşleşmeyen iletinin saklanma süresi (gün).</summary>
    public const int UnmatchedKeepDays = 30;

    public Guid UserId { get; internal set; }

    public string MessageId { get; internal set; } = string.Empty;

    public string Subject { get; internal set; } = string.Empty;

    public string FromAddress { get; internal set; } = string.Empty;

    public string BodyText { get; internal set; } = string.Empty;

    public DateTimeOffset ReceivedAt { get; internal set; }

    /// <summary>Dış alıcı adreslerinin (küçük harf) JSON dizisi.</summary>
    public string RecipientsJson { get; internal set; } = "[]";

    public EmailBccStatus Status { get; internal set; }

    public DateTimeOffset? ExpiresAt { get; internal set; }

    public EmailBccAuthState AuthState { get; internal set; }

    /// <summary>Eşleşme durumuna göre saklama sonu: yalnız eşleşmeyende alınma anı + 30 gün.</summary>
    public static DateTimeOffset? ExpiryFor(EmailBccStatus status, DateTimeOffset receivedAt) =>
        status == EmailBccStatus.Unmatched ? receivedAt.AddDays(UnmatchedKeepDays) : null;
}

/// <summary>
/// BCC iletisinin bağlandığı firma ya da kişi. <see cref="CompanyId"/> ve <see cref="ContactId"/> yumuşak başvurudur (yabancı anahtar yok):
/// firma/kişi birleştirme ve silme akışları bu tabloya takılmaz; bağlar yalnızca sahibin okuyabildiği kayıtlar için yazılır.
/// </summary>
public sealed class EmailBccLink : CrmEntity
{
    public Guid MessageId { get; internal set; }

    public Guid? CompanyId { get; internal set; }

    public Guid? ContactId { get; internal set; }

    public static EmailBccLink For(Guid messageId, Guid? companyId, Guid? contactId) =>
        new() { MessageId = messageId, CompanyId = companyId, ContactId = contactId };
}
