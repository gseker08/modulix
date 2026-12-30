namespace Modulix.Core.Contracts.Sanctions;

/// <summary>Taranan resmi yaptırım listesinin kaynağı (ADR-0085).</summary>
public enum SanctionsSource
{
    Ofac,
    Eu,
    Un,
    Masak,
}

/// <summary>Liste kaydının ya da taranan tarafın türü.</summary>
public enum SanctionsEntryKind
{
    Unknown,
    Person,
    Organization,
    Vessel,
    Aircraft,
}

/// <summary>Tarama sonucu. <see cref="Unavailable"/> "temiz" demek değildir: yüklü liste yoktur, tarama yapılamamıştır.</summary>
public enum SanctionsScreeningStatus
{
    Clear,
    PossibleMatch,
    Unavailable,
}

/// <summary>Olası eşleşmenin dayanağı: ad, takma ad ya da kimlik (vergi no, IMO) tam eşleşmesi.</summary>
public enum SanctionsMatchKind
{
    Name,
    Alias,
    TaxNumber,
    Imo,
}

/// <summary>
/// Serbest tarama isteği (taraf kaydı olmayan ad: gönderici, gemi). <see cref="Name"/> zorunludur ve <see cref="MaxNameLength"/> karakteri aşamaz.
/// </summary>
public sealed record SanctionsScreeningQuery(string Name, SanctionsEntryKind? Kind = null, string? TaxNumber = null, string? Imo = null)
{
    public const int MaxNameLength = 300;

    public const int MaxIdentifierLength = 50;
}

/// <summary>Bir olası eşleşme. <see cref="EntryKey"/> kaynağın liste kaydı anahtarıdır; <see cref="Score"/> 0-1 arasıdır.</summary>
public sealed record SanctionsHit(
    SanctionsSource Source,
    string EntryKey,
    SanctionsEntryKind Kind,
    string PrimaryName,
    string MatchedName,
    SanctionsMatchKind MatchKind,
    double Score,
    string? Program);

/// <summary>Taramada kullanılan liste sürümü.</summary>
public sealed record SanctionsListVersionRef(SanctionsSource Source, Guid VersionId, DateTimeOffset FetchedAt);

/// <summary>Tarama yanıtı; sonuç her zaman kullanılan liste sürümleriyle birlikte döner.</summary>
public sealed record SanctionsScreeningResult(
    SanctionsScreeningStatus Status,
    IReadOnlyList<SanctionsHit> Hits,
    IReadOnlyList<SanctionsListVersionRef> ListVersions);

/// <summary>
/// Modüllerin yaptırım listesine karşı serbest ad taraması (ADR-0085). Durumsuzdur: inceleme kuyruğuna kayıt açmaz, sonucu ve denetim kaydını üretir.
/// Boş ya da aşırı uzun girdi hatadır. Sonuç yalnız uyarıdır; hiçbir işlemi engellemez.
/// </summary>
public interface ISanctionsScreening
{
    Task<SanctionsScreeningResult> ScreenAsync(SanctionsScreeningQuery query, CancellationToken cancellationToken);
}
