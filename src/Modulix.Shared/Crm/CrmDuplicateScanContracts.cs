namespace Modulix.Shared.Crm;

// Toplu mükerrer taraması uçlarının (/api/crm/duplicate-scans, /duplicate-dismissals) sözleşmeleri (ADR-0013 eki).
// Tarama kayıt değiştirmez; sonuçta yalnızca kayıt kimlikleri saklanır, adlar okurken çağıranın kapsamıyla çözülür.

/// <summary>Tarama başlatma isteği: <paramref name="EntityType"/> company, contact ya da lead.</summary>
public sealed record RunDuplicateScanRequest(string EntityType);

/// <summary>
/// Tarama özeti. <paramref name="Status"/>: Running, Completed, Partial (kısmi), Failed. <paramref name="GroupCount"/> çağıranın görebildiği grup sayısıdır
/// (kapsam dışı kayıtlar ve "mükerrer değil" işaretli çiftler düşer). <paramref name="PartialReasons"/> kısmi sonucun kararlı nedenleridir
/// (block-too-large, comparison-limit, group-members-limit, group-limit, time-limit, record-limit, field-hidden, contact-points-unavailable).
/// </summary>
public sealed record DuplicateScanDto(
    Guid Id, string EntityType, string Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, int ReadCount, int GroupCount,
    bool IsPartial, IReadOnlyList<string> PartialReasons, IReadOnlyList<string> RuleNames, bool StartedByMe);

/// <summary>Gruptaki kayıt: kimlik ve görünen ad (çağıran göremiyorsa grupta yer almaz).</summary>
public sealed record DuplicateScanMemberDto(Guid Id, string Name);

/// <summary>
/// Mükerrer grubu. <paramref name="Position"/> taramadaki sabit sıradır ("mükerrer değil" ucunda kullanılır). <paramref name="Strength"/>: Exact (kesin) ya da
/// Possible (olası). Birleştirme, mevcut birleştirme önizlemesinden (<c>.../{targetId}/merge/preview</c>) kayıt başına yapılır.
/// </summary>
public sealed record DuplicateScanGroupDto(int Position, string Strength, IReadOnlyList<string> RuleNames, IReadOnlyList<DuplicateScanMemberDto> Members);

/// <summary>Tarama ayrıntısı: özet ve çağıranın görebildiği grupların sayfası.</summary>
public sealed record DuplicateScanDetailDto(DuplicateScanDto Scan, IReadOnlyList<DuplicateScanGroupDto> Groups, int Page, int PageSize, int TotalGroups);

/// <summary>Gruptaki çiftlerin "mükerrer değil" işaretlendiği sonuç: yeni yazılan çift sayısı.</summary>
public sealed record DuplicateDismissResultDto(int Dismissed);

/// <summary>"Mükerrer değil" işareti: çift (kimlik sırası sunucuda sabittir) ve görünen adlar.</summary>
public sealed record DuplicateDismissalDto(
    Guid Id, string EntityType, Guid LowId, string LowName, Guid HighId, string HighName, DateTimeOffset DismissedAt);
