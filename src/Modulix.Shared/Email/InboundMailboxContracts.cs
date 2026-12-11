namespace Modulix.Shared.Email;

/// <summary>
/// Gelen posta kutusu (IMAP). Parola hiçbir yanıtta yoktur, yalnızca <c>HasPassword</c>. <c>Security</c>: Ssl ya da StartTls.
/// <c>State</c>: Draft, Active, Disabled, Error. <c>NeedsTest</c>: kayıtlı bilgilerle geçerli bir sınama yok.
/// </summary>
public sealed record InboundMailboxDto(
    Guid Id, string Name, string Address, string ImapHost, int ImapPort, string Security, string UserName, bool HasPassword,
    string TargetKey, string? TargetOptions, Guid ResponsibleMembershipId, string State, DateTimeOffset? TestedAt, bool TestOk, bool NeedsTest,
    int ConsecutiveFailures, DateTimeOffset? LastSyncAt, string? LastErrorKind, long ProcessedCount, long SkippedCount, long Version,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Ekleme ve güncelleme. <c>Password</c> eklemede zorunlu, güncellemede boşsa mevcut korunur. <c>Version</c> yalnızca güncellemede kullanılır.</summary>
public sealed record SaveInboundMailboxRequest(
    string? Name, string? Address, string? ImapHost, int? ImapPort, string? Security, string? UserName, string? Password,
    string? TargetKey, string? TargetOptions, Guid? ResponsibleMembershipId, long Version);

/// <summary>Sınama sonucu; <c>Error</c> yalnızca sınıflandırılmış, çevrilmiş iletidir.</summary>
public sealed record InboundMailboxTestResultDto(bool Ok, string? Error);

/// <summary>Posta kutusuna seçilebilen hedef.</summary>
public sealed record InboundMailboxTargetDto(string Key, string Label);
