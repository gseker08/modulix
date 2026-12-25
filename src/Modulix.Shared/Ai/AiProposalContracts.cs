namespace Modulix.Shared.Ai;

/// <summary>Önerinin bir alanı: önceki ve yazılacak değer.</summary>
public sealed record AiProposalChangeDto(string Field, string? Before, string? After);

/// <summary>
/// Yapay zekâ önerisi (ADR-0047 dilim 4). <see cref="Status"/>: Pending, Applying, Applied, AppliedPartially, Failed, Rejected, Expired ya da Unknown (sonuç belirsiz).
/// <see cref="Version"/> onay ve ret isteğinde geri gönderilir.
/// </summary>
public sealed record AiProposalDto(
    Guid Id, string ActionKey, string TargetEntityKey, Guid TargetRecordId, IReadOnlyList<AiProposalChangeDto> Changes, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? DecidedAt, string? ResultEntityKey, Guid? ResultRecordId, string? Note,
    string Version);

/// <summary>Onay ya da ret: kişinin gördüğü öneri sürümü.</summary>
public sealed record AiProposalDecisionRequest(string Version);
