using System.Text.RegularExpressions;
using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Email;

/// <summary>İş kuralı ihlali (400); ileti kullanıcıya gösterilir.</summary>
public sealed class EmailAdminValidationException(ServerMessage message, string? field = null) : Exception(message.Text)
{
    public string? Field { get; } = field;

    public ServerMessage Localized { get; } = message;
}

/// <summary>Eşzamanlı değişiklik ya da yeniden denenemeyen e-posta (409).</summary>
public sealed class EmailAdminConflictException(ServerMessage message) : Exception(message.Text)
{
    public ServerMessage Localized { get; } = message;
}

/// <summary>Etkin üyelik gerektiren yazma (403): destek erişimi ve salt okunur anahtar yazamaz.</summary>
public sealed class EmailAdminForbiddenException(ServerMessage message) : Exception(message.Text)
{
    public ServerMessage Localized { get; } = message;
}

/// <summary>Sınama hız sınırı aşıldı (429).</summary>
public sealed class EmailRateLimitException(ServerMessage message) : Exception(message.Text)
{
    public ServerMessage Localized { get; } = message;
}

public static class EmailAdminRules
{
    /// <summary>Bir e-posta için elle yeniden gönderme sınırı.</summary>
    public const int MaxManualRetries = 3;

    public const int MaxPageSize = 100;

    public const int DefaultPageSize = 25;

    public const int SearchMaxLength = 100;

    /// <summary>
    /// Kuyruktaki ham hata metnini firma kullanıcısına gösterilecek genel kategoriye indirir (sunucu adı, iç adres ve özel durum
    /// ayrıntısı sızmaz). Veritabanındaki ham metin değişmez; yalnızca platform yöneticisi görür. Hata yoksa null.
    /// </summary>
    public static EmailPublicError? PublicError(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!raw.StartsWith("PermanentEmailFailureException", StringComparison.Ordinal))
        {
            return new EmailPublicError(EmailAdminMessages.ErrorTemporary, null);
        }

        // SMTP kodu "(550)" biçimindedir; yalnızca ilk 3 haneli parantezli sayı alınır.
        Match match = SmtpCode.Match(raw);
        return new EmailPublicError(EmailAdminMessages.ErrorRejected, match.Success ? match.Groups[1].Value : null);
    }

    private static readonly Regex SmtpCode = new(@"\((\d{3})\)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));
}

/// <summary>Firma görünümündeki genel hata: yerelleştirilecek ileti ve varsa SMTP kodu (ek olarak " (550)" yazılır).</summary>
public sealed record EmailPublicError(ServerMessage Message, string? Code);

/// <summary>Firmanın giden e-posta kimliği. <see cref="Version"/> ayar hiç yazılmadıysa 0'dır.</summary>
public sealed record EmailSettingsView(string? FromName, string? ReplyTo, long Version, DateTimeOffset? UpdatedAt);

/// <summary>
/// Firma SMTP ayarı görünümü. Parola hiçbir görünümde yoktur (yalnızca <see cref="HasPassword"/>). <see cref="State"/>: None, Ok ya da Error.
/// <see cref="NeedsTest"/>: kayıtlı bilgilerin parmak izi sınananla uyuşmuyor ya da son sınama başarısız. <see cref="Version"/> ayar hiç yazılmadıysa 0'dır.
/// </summary>
public sealed record SmtpSettingsView(
    string? Host, int? Port, string? Security, string? FromAddress, string? UserName, bool HasPassword, bool Enabled, string State,
    DateTimeOffset? TestedAt, bool TestOk, bool NeedsTest, int ConsecutiveFailures, long Version);

/// <summary>Kaydetme ve sınama girdisi. Parola boşsa mevcut korunur; <see cref="ClearPassword"/> parolayı siler.</summary>
public sealed record SmtpSettingsInput(string? Host, int? Port, string? Security, string? FromAddress, string? UserName, string? Password, bool ClearPassword);

/// <summary>Sınama sonucu. <see cref="SavedMatches"/>: gövdedeki bilgiler kayıtlıyla aynıysa sonuç kayda işlenmiştir (etkinleştirme için gerekli).</summary>
public sealed record SmtpTestResult(bool Ok, string? SentTo, string? Error, bool SavedMatches);

/// <summary>Gönderim kaydı; gövde (HTML/metin) bilerek yoktur. <see cref="Status"/>: Pending, Sent ya da Failed.</summary>
public sealed record EmailMessageView(
    Guid Id, string ToAddress, string? ToName, string Subject, string Status, int AttemptCount, int ManualRetryCount, string? LastError,
    DateTimeOffset CreatedAt, DateTimeOffset? SentAt, string? Reference, bool CanRetry);

public sealed record EmailMessagePage(IReadOnlyList<EmailMessageView> Items, int Page, int PageSize, int TotalCount);

public sealed record EmailSummaryView(int SentLast24Hours, int Pending, int Failed);

/// <summary>
/// Firmanın e-posta yönetimi (ADR-0067 d1). Tenant yalnızca oturumdan gelir; kuyruk ve ayar tabloları RLS dışı olduğu için her sorgu
/// tenant kimliğiyle açıkça süzülür ve tenant'ı olmayan (platform) satırlar asla dönmez. Okuma <c>core.email.read</c>, yazma
/// <c>core.email.manage</c> ister (uç noktada); yazma ayrıca etkin üyelik ister. Gönderim gövdesi hiçbir yerde dönmez.
/// </summary>
public interface ITenantEmailAdministration
{
    Task<EmailSettingsView> GetSettingsAsync(CancellationToken cancellationToken);

    Task<EmailSettingsView> SaveSettingsAsync(string? fromName, string? replyTo, long expectedVersion, CancellationToken cancellationToken);

    /// <param name="view">all | pending | failed (bilinmeyen değer "all" sayılır).</param>
    /// <param name="sort">created | -created (varsayılan) | status | -status | attempts | -attempts.</param>
    Task<EmailMessagePage> ListAsync(string? view, string? search, string? sort, int page, int pageSize, CancellationToken cancellationToken);

    Task<EmailSummaryView> SummaryAsync(CancellationToken cancellationToken);

    /// <returns>E-posta bu firmada yoksa null.</returns>
    Task<EmailMessageView?> RetryAsync(Guid id, CancellationToken cancellationToken);

    Task<SmtpSettingsView> GetSmtpAsync(CancellationToken cancellationToken);

    /// <summary>Kendi sunucu bilgilerini kaydeder; etkin durumu değiştirmez, ancak bilgi ya da parola değişirse etkinliği kapatır ve sınamayı sıfırlar.</summary>
    Task<SmtpSettingsView> SaveSmtpAsync(SmtpSettingsInput input, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Kaydetmeden sınar; sınama e-postası yalnızca çağıranın hesap adresine gider. Hız sınırı aşılırsa <see cref="EmailRateLimitException"/>.</summary>
    Task<SmtpTestResult> TestSmtpAsync(SmtpSettingsInput input, CancellationToken cancellationToken);

    /// <summary>Kayıtlı bilgiler başarıyla sınanmadıysa <see cref="EmailAdminConflictException"/>.</summary>
    Task<SmtpSettingsView> EnableSmtpAsync(long expectedVersion, CancellationToken cancellationToken);

    Task<SmtpSettingsView> DisableSmtpAsync(long expectedVersion, CancellationToken cancellationToken);
}
