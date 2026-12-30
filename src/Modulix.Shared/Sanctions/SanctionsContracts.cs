namespace Modulix.Shared.Sanctions;

/// <summary>Eşleşme durumları (<see cref="SanctionsMatchDto.Status"/>).</summary>
public static class SanctionsMatchStatuses
{
    public const string Pending = "pending";
    public const string Confirmed = "confirmed";
    public const string FalsePositive = "falsePositive";

    /// <summary>Bekleyen kayıt listeden çıktı.</summary>
    public const string Delisted = "delisted";

    /// <summary>Taraf artık eşleşmiyor ya da silindi.</summary>
    public const string Obsolete = "obsolete";

    /// <summary>Yalnız liste süzgecinde: bekleyen dışındaki bütün eşleşmeler (karar verilen ve kapanan).</summary>
    public const string Decided = "decided";

    public static readonly IReadOnlyList<string> All = [Pending, Confirmed, FalsePositive, Delisted, Obsolete];

    /// <summary>İnceleyenin verebileceği kararlar.</summary>
    public static readonly IReadOnlyList<string> Decisions = [Pending, Confirmed, FalsePositive];
}

/// <summary>Bir kaynağın liste durumu. <see cref="VersionId"/> boşsa liste henüz yüklenmemiştir.</summary>
public sealed record SanctionsListStatusDto(
    string Source,
    bool Enabled,
    Guid? VersionId,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? FetchedAt,
    int EntryCount,
    DateTimeOffset? LastAttemptAt,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode);

/// <summary>Eşleşme listesi satırı. <see cref="PartyKind"/>: organization ya da individual; taraf silinmişse boş.</summary>
public sealed record SanctionsMatchDto(
    Guid Id,
    Guid PartyId,
    string PartyName,
    string Source,
    string EntryKey,
    string EntryName,
    string MatchKind,
    double Score,
    string Status,
    DateTimeOffset DetectedAt,
    DateTimeOffset UpdatedAt,
    long Version,
    string? PartyKind = null);

/// <summary>Eşleşme listesi sayfası.</summary>
public sealed record SanctionsMatchPageDto(IReadOnlyList<SanctionsMatchDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Liste kaydındaki kimlik bilgisi.</summary>
public sealed record SanctionsIdentifierDto(string Type, string Value);

/// <summary>Liste kaydının eşleşme anındaki özeti.</summary>
public sealed record SanctionsEntryDto(
    string Kind,
    string PrimaryName,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<SanctionsIdentifierDto> Identifiers,
    string? Program);

/// <summary>Karar geçmişi satırı; eski kararlar silinmez.</summary>
public sealed record SanctionsDecisionDto(
    string Decision,
    string Reason,
    Guid DecidedByUserId,
    string DecidedByName,
    DateTimeOffset DecidedAt,
    Guid ListVersionId);

/// <summary>Eşleşme ayrıntısı ve karar geçmişi.</summary>
public sealed record SanctionsMatchDetailDto(
    SanctionsMatchDto Match,
    string SubjectName,
    string? SubjectTaxNumber,
    SanctionsEntryDto Entry,
    Guid ListVersionId,
    DateTimeOffset ListFetchedAt,
    IReadOnlyList<SanctionsDecisionDto> Decisions);

/// <summary>Karar isteği. <see cref="Version"/> görülen eşleşme sürümüdür; eskiyse istek reddedilir.</summary>
public sealed record SanctionsDecisionRequest(string Decision, string Reason, long Version);

/// <summary>Serbest ad taraması isteği. <see cref="Kind"/>: person, organization, vessel ya da boş.</summary>
public sealed record SanctionsScreenRequest(string Name, string? Kind, string? TaxNumber, string? Imo);

/// <summary>Serbest taramadaki olası eşleşme.</summary>
public sealed record SanctionsHitDto(
    string Source,
    string EntryKey,
    string Kind,
    string PrimaryName,
    string MatchedName,
    string MatchKind,
    double Score,
    string? Program);

/// <summary>Taramada kullanılan liste sürümü.</summary>
public sealed record SanctionsListVersionDto(string Source, Guid VersionId, DateTimeOffset FetchedAt);

/// <summary>Serbest tarama yanıtı. <see cref="Status"/>: clear, possibleMatch ya da unavailable (liste yok; "temiz" sayılmaz).</summary>
public sealed record SanctionsScreenResponse(
    string Status,
    IReadOnlyList<SanctionsHitDto> Hits,
    IReadOnlyList<SanctionsListVersionDto> ListVersions);
