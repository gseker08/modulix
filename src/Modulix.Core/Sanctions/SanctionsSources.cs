using Modulix.Core.Contracts.Sanctions;

namespace Modulix.Core.Sanctions;

/// <summary>
/// Kaynak anahtarları (<c>Sanctions:Sources:&lt;anahtar&gt;:Url</c> ve veritabanı) ve varsayılan resmi adresler.
/// Adresler bu ortamdan erişilemediği için doğrulanmadı; yapılandırmayla değiştirilebilir.
/// </summary>
public static class SanctionsSources
{
    public const string Ofac = "ofac";

    public const string Eu = "eu";

    public const string Un = "un";

    public const string Masak = "masak";

    public const string OfacDefaultUrl = "https://sanctionslistservice.ofac.treas.gov/api/PublicationPreview/exports/SDN.XML";

    /// <summary>AB adresi erişim belirteci ister; belirteç yapılandırmadan gelir, loglanmaz.</summary>
    public const string EuDefaultUrl = "https://webgate.ec.europa.eu/fsd/fsf/public/files/xmlFullSanctionsList_1_1/content";

    public const string UnDefaultUrl = "https://scsanctions.un.org/resources/xml/en/consolidated.xml";

    /// <summary>MASAK'ın kararlı bir dosya adresi yoktur: adres yalnız yapılandırmadan gelir.</summary>
    public const string? MasakDefaultUrl = null;

    public static IReadOnlyList<string> All { get; } = [Ofac, Eu, Un, Masak];

    public static string Key(SanctionsSource source) => source switch
    {
        SanctionsSource.Ofac => Ofac,
        SanctionsSource.Eu => Eu,
        SanctionsSource.Un => Un,
        SanctionsSource.Masak => Masak,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, null),
    };

    public static SanctionsSource Parse(string key) => key switch
    {
        Ofac => SanctionsSource.Ofac,
        Eu => SanctionsSource.Eu,
        Un => SanctionsSource.Un,
        Masak => SanctionsSource.Masak,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };
}
