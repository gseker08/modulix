namespace Modulix.Core.Email;

/// <summary>
/// Gelen posta kutusu görünümü. Parola hiçbir görünümde yoktur (yalnızca <see cref="HasPassword"/>). <see cref="State"/>: Draft, Active, Disabled, Error.
/// <see cref="NeedsTest"/>: kayıtlı bilgilerin parmak izi sınananla uyuşmuyor ya da son sınama başarısız.
/// </summary>
public sealed record InboundMailboxView(
    Guid Id, string Name, string Address, string ImapHost, int ImapPort, string Security, string UserName, bool HasPassword,
    string TargetKey, string? TargetOptions, Guid ResponsibleMembershipId, string State, DateTimeOffset? TestedAt, bool TestOk, bool NeedsTest,
    int ConsecutiveFailures, DateTimeOffset? LastSyncAt, string? LastErrorKind, long ProcessedCount, long SkippedCount, long Version,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Ekleme ve güncelleme girdisi. Güncellemede <see cref="Password"/> boşsa mevcut parola korunur; eklemede zorunludur.</summary>
public sealed record InboundMailboxInput(
    string? Name, string? Address, string? ImapHost, int? ImapPort, string? Security, string? UserName, string? Password,
    string? TargetKey, string? TargetOptions, Guid? ResponsibleMembershipId);

/// <summary>Sınama sonucu; <see cref="Error"/> yalnızca sınıflandırılmış, çevrilmiş iletidir (ham sunucu iletisi yoktur).</summary>
public sealed record InboundMailboxTestResult(bool Ok, string? Error);

/// <summary>Posta kutusuna bağlanabilecek hedef (şimdilik kayıtlı hedef yoktur).</summary>
public sealed record InboundMailboxTargetView(string Key, string Label);

/// <summary>
/// Firmanın gelen posta kutularının yönetimi. Tenant yalnızca oturumdan gelir; her sorgu tenant kimliğiyle süzülür. Okuma
/// <c>core.email.read</c>, yazma <c>core.email.manage</c> ister (uç noktada); yazma ayrıca etkin üyelik ister. Parola hiçbir yerde dönmez.
/// </summary>
public interface IInboundMailboxAdministration
{
    Task<IReadOnlyList<InboundMailboxView>> ListAsync(CancellationToken cancellationToken);

    /// <returns>Kutu bu firmada yoksa null.</returns>
    Task<InboundMailboxView?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<InboundMailboxView> CreateAsync(InboundMailboxInput input, CancellationToken cancellationToken);

    /// <summary>Bağlantı bilgisi ya da parola değişirse etkin kutuyu devre dışı bırakır ve sınama sonucunu geçersiz kılar.</summary>
    /// <returns>Kutu bu firmada yoksa null.</returns>
    Task<InboundMailboxView?> UpdateAsync(Guid id, InboundMailboxInput input, long expectedVersion, CancellationToken cancellationToken);

    /// <returns>Kutu bu firmada yoksa false.</returns>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Kayıtlı bilgilerle sınar. Hız sınırı aşılırsa <see cref="EmailRateLimitException"/>.</summary>
    /// <returns>Kutu bu firmada yoksa null.</returns>
    Task<InboundMailboxTestResult?> TestAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Kayıtlı bilgilerle başarılı sınama yoksa <see cref="EmailAdminConflictException"/>.</summary>
    Task<InboundMailboxView?> EnableAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);

    Task<InboundMailboxView?> DisableAsync(Guid id, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>Seçilebilir hedefler; hedef portu gelene kadar boştur.</summary>
    Task<IReadOnlyList<InboundMailboxTargetView>> TargetsAsync(CancellationToken cancellationToken);
}
