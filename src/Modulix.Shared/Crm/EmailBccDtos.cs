namespace Modulix.Shared.Crm;

/// <summary>Kullanıcının BCC adresi durumu; ham adres yoktur (yalnız son karakterler).</summary>
public sealed record EmailBccAddressStatusDto(bool Enabled, bool MailboxConfigured, bool HasAddress, string? Hint, DateTimeOffset? CreatedAt);

/// <summary>Yeni üretilen BCC adresi; adres yalnızca üretme ve yenileme yanıtında bir kez görünür.</summary>
public sealed record EmailBccAddressIssuedDto(string Address, string Hint, DateTimeOffset CreatedAt);

/// <summary>Eşleşmeyen e-posta özeti: gövde yoktur. <c>AuthState</c>: "Passed" ya da "Unverified".</summary>
public sealed record EmailBccUnmatchedDto(Guid Id, string Subject, string FromAddress, DateTimeOffset ReceivedAt, DateTimeOffset? ExpiresAt, string AuthState);

/// <summary>Eşleşmeyen iletinin atanacağı kayıt: firma ya da kişiden tam biri.</summary>
public sealed record EmailBccAssignRequest(Guid? CompanyId, Guid? ContactId);

/// <summary>Yönetim görünümü: ayar, kutu ve etkin adres sayısı; kişi adresi, jeton ve ileti yoktur.</summary>
public sealed record EmailBccAdminStatusDto(bool Enabled, bool MailboxConfigured, int ActiveAddressCount);
