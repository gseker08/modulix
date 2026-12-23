namespace Modulix.Modules.Crm.Contracts.Duplicates;

/// <summary>İçe aktarma satırı için mükerrer sorgusu: kayıt türü anahtarı (ör. crm.company) ve satırın alan değerleri.</summary>
public sealed record CrmDuplicateQuery(string EntityKey, IReadOnlyDictionary<string, string?> Values);

/// <summary>Bir kuralın isabeti: kural adı ve eşleşen kaydın adı (yalnızca çağıranın kapsamındaki kayıtlar için; değilse boş).</summary>
public sealed record CrmDuplicateMatch(string RuleName, string? VisibleName);

/// <summary>
/// Sonuç. <see cref="Applicable"/> yanlışsa (ayar kapalı, yayınlı kural yok, tür tanınmıyor ya da modül kapalı) çağıran kendi eski denetimini uygular.
/// <see cref="Error"/> doluysa denetim yapılamamıştır (çağıran satırı durdurmaz). <see cref="Unavailable"/>: sağlayan modül bu tenant için kapalı.
/// </summary>
public sealed record CrmDuplicateCheckResult(
    bool Applicable, IReadOnlyList<CrmDuplicateMatch> Matches, string? Error = null, bool Unavailable = false)
{
    public static CrmDuplicateCheckResult NotApplicable { get; } = new(false, []);
}

/// <summary>
/// Yayınlı mükerrer kurallarını başka modüllere (ör. içe aktarma) açan sözleşme (ADR-0013 eki, ADR-0044). Sorgu çağıranın kimliği ve kapsamıyla,
/// kayıt boru hattından çalışır; çağıranın göremediği kaydın varlığı sezdirilmez. Sağlayan modül yoksa çağıran servisi alamaz ve eski davranışa döner.
/// </summary>
public interface ICrmDuplicateCheck
{
    /// <summary>Türde bu denetim devreye giriyor mu (ayar açık ve yayınlı kural var)? Satır başına çağrılmadan önce bir kez sorulur.</summary>
    Task<bool> IsApplicableAsync(string entityKey, CancellationToken cancellationToken);

    /// <summary>Tek satırı yayınlı kurallara göre arar.</summary>
    Task<CrmDuplicateCheckResult> CheckImportRowAsync(CrmDuplicateQuery query, CancellationToken cancellationToken);
}
