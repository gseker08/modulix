namespace Modulix.Shared.Audit;

// Denetim kaydı (Y5) sözleşmeleri: /api/audit. Hepsi core.audit.read ister; kayıtlar yalnızca okunur.

public enum AuditOperation
{
    Created = 1,
    Updated = 2,
    Deleted = 3,
    Exported = 4,
    SignedIn = 5,
    SignInFailed = 6,
    LockedOut = 7,
    PasswordReset = 8,
    InvitationAccepted = 9,
    PasswordChanged = 10,
    PasswordResetRequested = 11,
    SessionsClosed = 12,
    TwoFactorEnabled = 13,
    TwoFactorDisabled = 14,
    RecoveryCodesRegenerated = 15,
    SignedInWithRecoveryCode = 16,
    TwoFactorReset = 17,
    AccessKeyCreated = 20,
    AccessKeyRevoked = 21,
    AiToolCalled = 22,
    Viewed = 23,
    UploadRejected = 24,
}

public enum AuditSource
{
    Api = 1,
    BackgroundJob = 2,
    Import = 3,
    AiTool = 4,
}

/// <summary>
/// Değişen alan; değerler gösterime hazırdır. Değerler gizliyse ikisi de boştur; <see cref="Hidden"/> alanın hassas olduğunu
/// ve okurun onu göremediğini söyler (Y8b).
/// </summary>
public sealed record AuditFieldChangeDto(string Field, string Label, string? Old, string? New, bool Hidden = false);

/// <summary>
/// Denetim kaydının bir satırı. <see cref="ValuesHidden"/>: okurun bu kayıt türünü görüntüleme izni yok; değişen
/// alanların adları görünür, değerleri ve kaydın adı gizlidir. <see cref="Subscription"/>: değişikliği yapan olay
/// aboneliği (kaynak arka plan işi).
/// </summary>
public sealed record AuditEntryDto(
    Guid Id,
    DateTimeOffset OccurredAt,
    Guid UserId,
    string UserName,
    string EntityKey,
    string EntityName,
    Guid RecordId,
    string? RecordTitle,
    AuditOperation Action,
    AuditSource Source,
    bool ValuesHidden,
    IReadOnlyList<AuditFieldChangeDto> Changes,
    string? Subscription = null);

public sealed record AuditPageResponse(IReadOnlyList<AuditEntryDto> Items, int Page, int PageSize, int TotalCount);

public sealed record AuditActorDto(Guid UserId, string Name);

public sealed record AuditEntityTypeDto(string Key, string Name);

/// <summary>Filtre seçenekleri: kayıtta geçen kişiler ve kayıt türleri.</summary>
public sealed record AuditFiltersResponse(IReadOnlyList<AuditActorDto> Users, IReadOnlyList<AuditEntityTypeDto> EntityTypes);

/// <summary>
/// Denetim ayarları ekranının salt okunur bilgisi (ADR-0075, <c>GET /api/audit/settings</c>): saklama süresi, en yeni arşiv ve okuma
/// denetimi açılabilecek kayıt türleri. Ayar değerleri <c>/api/settings</c>'ten okunur ve yazılır.
/// </summary>
public sealed record AuditSettingsResponse(
    int HotMonths, string? LastArchivePeriod, DateTimeOffset? LastArchivedAt, IReadOnlyList<AuditSettingsModuleDto> Modules);

public sealed record AuditSettingsModuleDto(string Key, string Name, IReadOnlyList<AuditSettingsTypeDto> Types);

public sealed record AuditSettingsTypeDto(string Key, string Name, int SensitiveFieldCount);

public static class AuditText
{
    /// <summary>Değeri gizli alanlarda gösterilen metin.</summary>
    public const string Hidden = "gizli";

    public static string Of(AuditOperation action) => action switch
    {
        AuditOperation.Created => "Oluşturdu",
        AuditOperation.Updated => "Değiştirdi",
        AuditOperation.Deleted => "Sildi",
        AuditOperation.Exported => "Dışa aktardı",
        AuditOperation.SignedIn => "Giriş yaptı",
        AuditOperation.SignInFailed => "Giriş başarısız",
        AuditOperation.LockedOut => "Hesap kilitlendi",
        AuditOperation.PasswordReset => "Şifresini sıfırladı",
        AuditOperation.InvitationAccepted => "Daveti kabul etti",
        AuditOperation.PasswordChanged => "Şifresini değiştirdi",
        AuditOperation.PasswordResetRequested => "Şifre sıfırlama bağlantısı istedi",
        AuditOperation.SessionsClosed => "Oturum kapattı",
        AuditOperation.TwoFactorEnabled => "İki adımlı doğrulamayı açtı",
        AuditOperation.TwoFactorDisabled => "İki adımlı doğrulamayı kapattı",
        AuditOperation.RecoveryCodesRegenerated => "Kurtarma kodlarını yeniledi",
        AuditOperation.SignedInWithRecoveryCode => "Kurtarma koduyla giriş yaptı",
        AuditOperation.TwoFactorReset => "İki adımlı doğrulaması sıfırlandı",
        AuditOperation.AccessKeyCreated => "Erişim anahtarı oluşturdu",
        AuditOperation.AccessKeyRevoked => "Erişim anahtarını iptal etti",
        AuditOperation.AiToolCalled => "Yapay zekâ aracı çağırdı",
        AuditOperation.Viewed => "Görüntüledi",
        AuditOperation.UploadRejected => "Dosyayı reddetti",
        _ => action.ToString(),
    };

    public static string Of(AuditSource source) => source switch
    {
        AuditSource.Api => "Arayüz",
        AuditSource.BackgroundJob => "Arka plan işi",
        AuditSource.Import => "İçe aktarma",
        AuditSource.AiTool => "AI",
        _ => source.ToString(),
    };

    /// <summary>Kaynak ve varsa değişikliği yapan abonelik (ör. "Arka plan işi · core.assignment-email").</summary>
    public static string Of(AuditSource source, string? subscription) =>
        subscription is null ? Of(source) : $"{Of(source)} · {subscription}";
}

/// <summary>
/// Arşivlenmiş denetim kaydı dönemi (ADR-0052 dilim 3): eski aylar ekranda aranmaz, <c>/api/audit/archives/{id}/download</c> ile gzip'li
/// JSON Lines dosyası olarak indirilir. <see cref="PeriodStart"/> ilk bölümde boştur; <see cref="PeriodEnd"/> hariçtir.
/// <see cref="Period"/> okunabilir dönemdir (ör. "2026-01").
/// </summary>
public sealed record AuditArchiveDto(
    Guid Id,
    DateTimeOffset? PeriodStart,
    DateTimeOffset PeriodEnd,
    string Period,
    long RowCount,
    long SizeBytes,
    string Sha256,
    DateTimeOffset ArchivedAt);
