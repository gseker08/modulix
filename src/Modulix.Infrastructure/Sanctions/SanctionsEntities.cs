using Modulix.Core.Contracts.Sanctions;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Sanctions;

namespace Modulix.Infrastructure.Sanctions;

/// <summary>Bir kaynağın liste durumu (platform.SanctionsSources). Liste herkese açık veridir: tenant'sız, RLS dışı.</summary>
public sealed class SanctionsSourceState
{
    public const int SourceMaxLength = 16;
    public const int ErrorCodeMaxLength = 64;

    public string Source { get; set; } = string.Empty;

    /// <summary>Boşsa liste henüz yüklenmemiştir.</summary>
    public Guid? CurrentVersionId { get; set; }

    public DateTimeOffset? LastAttemptAt { get; set; }

    public DateTimeOffset? LastSuccessAt { get; set; }

    public string? LastErrorCode { get; set; }
}

/// <summary>Alınan liste sürümü (platform.SanctionsListVersions). Kayıtlar sürüm başına kopyalanmaz.</summary>
public sealed class SanctionsListVersion
{
    public Guid Id { get; set; }

    public string Source { get; set; } = string.Empty;

    public string ContentSha256 { get; set; } = string.Empty;

    public DateTimeOffset? PublishedAt { get; set; }

    public DateTimeOffset FetchedAt { get; set; }

    public int EntryCount { get; set; }
}

/// <summary>Liste kaydının güncel hali (platform.SanctionsListEntries); kaynak içinde <see cref="ExternalKey"/> tekildir.</summary>
public sealed class SanctionsListEntry
{
    public const int ExternalKeyMaxLength = 200;
    public const int NameMaxLength = 1000;
    public const int ProgramMaxLength = 500;

    public Guid Id { get; set; }

    public string Source { get; set; } = string.Empty;

    public string ExternalKey { get; set; } = string.Empty;

    public SanctionsEntryKind Kind { get; set; }

    public string PrimaryName { get; set; } = string.Empty;

    public string AliasesJson { get; set; } = "[]";

    public string IdentifiersJson { get; set; } = "[]";

    public string? Program { get; set; }

    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Kaydın son değiştiği sürüm.</summary>
    public Guid ChangedVersionId { get; set; }

    /// <summary>Doluysa kayıt listeden çıkmıştır.</summary>
    public Guid? RemovedVersionId { get; set; }
}

/// <summary>Tarafın son tarandığı ad, vergi no ve liste damgası (core.SanctionsScreeningStates).</summary>
public sealed class SanctionsScreeningState : ITenantEntity, ICompanyShared
{
    public const int ListStampMaxLength = 200;

    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid PartyId { get; set; }

    public string ScreenedName { get; set; } = string.Empty;

    public string? ScreenedTaxNumber { get; set; }

    public string ListStamp { get; set; } = string.Empty;

    public DateTimeOffset ScreenedAt { get; set; }
}

/// <summary>
/// Olası eşleşme (core.SanctionsMatches): taraf, kaynak ve liste kaydı başına tek satır. Tarafa yabancı anahtar yoktur: taraf silinse de
/// inceleme geçmişi kalır.
/// </summary>
public sealed class SanctionsMatch : ITenantEntity, ICompanyShared
{
    public const int FingerprintLength = 64;

    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid PartyId { get; set; }

    public string Source { get; set; } = string.Empty;

    public string EntryKey { get; set; } = string.Empty;

    public string EntryName { get; set; } = string.Empty;

    public SanctionsMatchKind MatchKind { get; set; }

    public double Score { get; set; }

    public SanctionsMatchState Status { get; set; }

    public string SubjectName { get; set; } = string.Empty;

    public string? SubjectTaxNumber { get; set; }

    public string SubjectFingerprint { get; set; } = string.Empty;

    public string EntrySnapshotJson { get; set; } = string.Empty;

    public string EntryFingerprint { get; set; } = string.Empty;

    public Guid ListVersionId { get; set; }

    public DateTimeOffset DetectedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Eşzamanlılık sürümü: karar, gördüğü sürümle verilir.</summary>
    public long Version { get; set; }
}

/// <summary>Karar geçmişi (core.SanctionsDecisions); yalnız eklenir.</summary>
public sealed class SanctionsDecision : ITenantEntity, ICompanyShared
{
    public const int ReasonMaxLength = 1000;

    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid MatchId { get; set; }

    public SanctionsMatchState Decision { get; set; }

    public string Reason { get; set; } = string.Empty;

    public Guid DecidedByUserId { get; set; }

    public DateTimeOffset DecidedAt { get; set; }

    public Guid ListVersionId { get; set; }

    public string EntrySnapshotJson { get; set; } = string.Empty;
}

/// <summary>Liste kaydının eşleşme ve karar anındaki özeti (JSON olarak saklanır).</summary>
public sealed record SanctionsEntrySnapshot(
    string Kind, string PrimaryName, IReadOnlyList<string> Aliases, IReadOnlyList<SanctionsIdentifierSnapshot> Identifiers, string? Program);

public sealed record SanctionsIdentifierSnapshot(string Type, string Value);
