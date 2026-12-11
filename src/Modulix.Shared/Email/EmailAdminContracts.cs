namespace Modulix.Shared.Email;

/// <summary>Firmanın gönderen adı ve yanıt adresi. <c>Version</c> ayar hiç yazılmadıysa 0'dır.</summary>
public sealed record EmailSettingsDto(string? FromName, string? ReplyTo, long Version, DateTimeOffset? UpdatedAt);

public sealed record SaveEmailSettingsRequest(string? FromName, string? ReplyTo, long Version);

/// <summary>Gönderim kaydı; e-posta gövdesi bilerek yoktur. <c>Status</c>: Pending, Sent, Failed.</summary>
public sealed record EmailMessageDto(
    Guid Id, string ToAddress, string? ToName, string Subject, string Status, int AttemptCount, int ManualRetryCount, string? LastError,
    DateTimeOffset CreatedAt, DateTimeOffset? SentAt, string? Reference, bool CanRetry);

public sealed record EmailSummaryDto(int SentLast24Hours, int Pending, int Failed);

/// <summary>Firmanın kendi SMTP sunucusu. Parola hiçbir yanıtta yoktur, yalnızca <c>HasPassword</c>. <c>State</c>: None, Ok, Error.</summary>
public sealed record SmtpSettingsDto(
    string? Host, int? Port, string? Security, string? FromAddress, string? UserName, bool HasPassword, bool Enabled, string State,
    DateTimeOffset? TestedAt, bool TestOk, bool NeedsTest, int ConsecutiveFailures, long Version);

/// <summary><c>Password</c> boşsa kayıtlı parola korunur; <c>ClearPassword</c> parolayı siler. <c>Security</c>: StartTls ya da Ssl.</summary>
public sealed record SaveSmtpRequest(
    string? Host, int? Port, string? Security, string? FromAddress, string? UserName, string? Password, bool ClearPassword, long Version);

public sealed record TestSmtpRequest(
    string? Host, int? Port, string? Security, string? FromAddress, string? UserName, string? Password, bool ClearPassword);

/// <summary><c>SavedMatches</c> false ise gövdedeki bilgiler kayıtlıdan farklıdır: sonuç kayda işlenmez, etkinleştirmek için önce kaydedip yeniden sınayın.</summary>
public sealed record SmtpTestResultDto(bool Ok, string? SentTo, string? Error, bool SavedMatches);

public sealed record VersionRequest(long Version);
