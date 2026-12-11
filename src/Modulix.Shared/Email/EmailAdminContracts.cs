namespace Modulix.Shared.Email;

/// <summary>Firmanın gönderen adı ve yanıt adresi. <c>Version</c> ayar hiç yazılmadıysa 0'dır.</summary>
public sealed record EmailSettingsDto(string? FromName, string? ReplyTo, long Version, DateTimeOffset? UpdatedAt);

public sealed record SaveEmailSettingsRequest(string? FromName, string? ReplyTo, long Version);

/// <summary>Gönderim kaydı; e-posta gövdesi bilerek yoktur. <c>Status</c>: Pending, Sent, Failed.</summary>
public sealed record EmailMessageDto(
    Guid Id, string ToAddress, string? ToName, string Subject, string Status, int AttemptCount, int ManualRetryCount, string? LastError,
    DateTimeOffset CreatedAt, DateTimeOffset? SentAt, string? Reference, bool CanRetry);

public sealed record EmailSummaryDto(int SentLast24Hours, int Pending, int Failed);
