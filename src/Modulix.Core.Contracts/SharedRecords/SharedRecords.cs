using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Contracts.SharedRecords;

// Ortak kayıtlar (ADR-0006): firma (Taraf) ve kişi çekirdekte tek kayıttır. Modüller kendi bilgilerini bu kayda bağlı
// uzantı entity'lerinde tutar ve ortak kayda navigation ile bağlanır (ör. CRM firması → Party). Tablolar çekirdekte,
// "core" şemasında yapılandırılır; uzantının deposu ortak alanları navigation üzerinden okur ve yazar, ikisi aynı işlemde
// kaydedilir.

/// <summary>Ortak kayıt türlerinin anahtarları (kayıt boru hattındaki EntityKey).</summary>
public static class SharedEntities
{
    public const string Party = "core.party";
    public const string Person = "core.person";

    /// <summary>Firmanın bir ilişki rolündeki durumu (ADR-0029 K9): firma + rol başına en çok bir kayıt.</summary>
    public const string PartyRelationship = "core.partyrelationship";

    /// <summary>Yer defteri (ADR-0045 K1): depo, fabrika, liman, sınır kapısı gibi taşıma ve işletme yerleri; Core ortak kaydıdır.</summary>
    public const string Place = "core.place";

    public static IReadOnlyList<string> All { get; } = [Party, Person, PartyRelationship, Place];
}

/// <summary>Ortak kayıtların ortak alanları. TenantId kaydederken aktif tenant'tan atanır.</summary>
public abstract class SharedEntity : ITenantEntity, ICompanyShared
{
    protected SharedEntity()
    {
        Id = Guid.CreateVersion7();
        CreatedAt = DateTimeOffset.UtcNow;
        UpdatedAt = CreatedAt;
        Version = 1;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Her değişiklikte artar; başka bir modülün araya giren değişikliği eşzamanlılık hatası verir.</summary>
    public long Version { get; private set; }

    /// <summary>Kayıt değiştiyse çağrılır (değişikliği hangi modülün yaptığından bağımsız).</summary>
    public void Touch()
    {
        UpdatedAt = DateTimeOffset.UtcNow;
        Version++;
    }
}

public enum PartyKind
{
    /// <summary>Tüzel kişi (şirket, kurum); vergi numarası 10 hanedir.</summary>
    Organization = 1,

    /// <summary>Gerçek kişi (şahıs firması); vergi numarası yerine T.C. kimlik numarası.</summary>
    Individual = 2,
}

/// <summary>
/// Taraf: müşteri, tedarikçi, taşıyıcı... Rol ayrı bir alan değildir, modül uzantısının varlığından anlaşılır.
/// Vergi numarası tenant içinde tekildir ve kesin eşleşmedir: aynı numarayla açılan uzantı mevcut tarafa bağlanır.
/// </summary>
public sealed class Party : SharedEntity
{
    public const int NameMaxLength = 200;
    public const int TaxOfficeMaxLength = 100;
    public const int TaxNumberMaxLength = 20;
    public const int PhoneMaxLength = 30;
    public const int EmailMaxLength = 254;
    public const int WebsiteMaxLength = 200;
    public const int CityMaxLength = 100;
    public const int AddressMaxLength = 500;

    /// <summary>İlişki rolü, müşteri sektörü ve hizmet ihtiyacı sütunlarının uzunluğu (en çok 20 kod × 51 karakter).</summary>
    public const int CodeListMaxLength = 1020;

    public PartyKind Kind { get; set; } = PartyKind.Organization;

    /// <summary>Ünvan.</summary>
    public string Name { get; set; } = string.Empty;

    public string? TaxOffice { get; set; }

    /// <summary>Vergi numarası veya T.C. kimlik numarası.</summary>
    public string? TaxNumber { get; set; }

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Website { get; set; }

    public string? City { get; set; }

    public string? Address { get; set; }

    /// <summary>Ticari ilişki rolleri (katalog kodları, virgülle; ADR-0029 K9). Bir taraf aynı anda müşteri ve tedarikçi olabilir.</summary>
    public string? RelationshipRoles { get; set; }

    /// <summary>Kod sütununun uzunluğu (sektör kataloğu kodu, ADR-0043).</summary>
    public const int IndustryCodeMaxLength = 50;

    /// <summary>
    /// Firmanın sektörü: sektör kataloğundaki (<c>platform.Industries</c>, ADR-0043) tek bir kod. Ortak firma kaydında durur;
    /// bütün modüller aynı değeri kullanır. Müşteri sektörü (<see cref="CustomerSectors"/>) farklıdır: o, faaliyet ağacından çoklu seçimdir.
    /// </summary>
    public string? IndustryCode { get; set; }

    /// <summary>Sektör kataloğundaki kaydı (adı sorguda okumak için); kayıt deposu gerektiğinde <c>Include</c> eder.</summary>
    public Sectors.Industry? Industry { get; set; }

    /// <summary>Tarafın (müşteri olarak) sektörü: faaliyet ağacından düğüm kodları, virgülle.</summary>
    public string? CustomerSectors { get; set; }

    /// <summary>Tarafın aldığı/ihtiyaç duyduğu hizmetler: faaliyet ağacından düğüm kodları, virgülle. Rolden bağımsızdır.</summary>
    public string? ServiceNeeds { get; set; }

    /// <summary>Yazışma dili (<see cref="Localization.CorrespondenceLanguages"/>); boşsa tenant varsayılanı. Kişinin dili yoksa firmanınki kullanılır.</summary>
    public string? PreferredLanguage { get; set; }
}

public enum PartyRelationshipStatus
{
    /// <summary>Aday: ilişki henüz başlamadı (teklif, görüşme aşaması).</summary>
    Prospect = 1,

    /// <summary>Aktif: ilişki sürüyor.</summary>
    Active = 2,

    /// <summary>Askıda: geçici olarak durduruldu.</summary>
    Suspended = 3,

    /// <summary>Sona erdi.</summary>
    Ended = 4,
}

/// <summary>
/// Firmanın bir ilişki rolündeki durumu (ADR-0029 K9): ör. "Acme, tedarikçi rolünde aktif, 01.03.2026'dan beri". Rol firmanın
/// <c>RelationshipRoles</c> listesindeki kodla aynıdır; durum, o rolün ticari ilişkisinin nerede olduğunu söyler. Firma silinince
/// kayıtları da silinir. Ticari koşul (vade, limit...) bu kayıtta yoktur.
/// </summary>
public sealed class PartyRelationship : SharedEntity
{
    public const int RoleCodeMaxLength = 50;
    public const int NotesMaxLength = 1000;

    /// <summary>İlişkinin tarafı; aynı tenant'ta olmak zorundadır.</summary>
    public Guid PartyId { get; set; }

    /// <summary>İlişki rolü kataloğundaki kod (ör. <c>tedarikci</c>).</summary>
    public string RoleCode { get; set; } = string.Empty;

    public PartyRelationshipStatus Status { get; set; } = PartyRelationshipStatus.Prospect;

    public DateOnly? StartDate { get; set; }

    public DateOnly? EndDate { get; set; }

    public string? Notes { get; set; }
}

/// <summary>
/// Kişi: müşteri yetkilisi, çalışan, sürücü... Kullanıcı olabilir de olmayabilir de (üyelik bağı sonraki adımda).
/// <see cref="PartyId"/> boşsa kişi firmanın kendi personeli veya bağımsızdır.
/// </summary>
public sealed class Person : SharedEntity
{
    public const int NameMaxLength = 100;
    public const int TitleMaxLength = 100;
    public const int EmailMaxLength = Party.EmailMaxLength;
    public const int PhoneMaxLength = Party.PhoneMaxLength;

    public string FirstName { get; set; } = string.Empty;

    public string LastName { get; set; } = string.Empty;

    public string? Email { get; set; }

    public string? Phone { get; set; }

    /// <summary>Unvan / görev (ör. "Satın alma müdürü").</summary>
    public string? Title { get; set; }

    /// <summary>Çalıştığı taraf; aynı tenant'ta olmak zorundadır.</summary>
    public Guid? PartyId { get; set; }

    /// <summary>Yazışma dili (<see cref="Localization.CorrespondenceLanguages"/>); boşsa çalıştığı firmanın dili, o da yoksa tenant varsayılanı.</summary>
    public string? PreferredLanguage { get; set; }
}

/// <summary>
/// Modülün bir ortak kayıt türünü hangi izinleriyle kullandığı (ADR-0006). Ortak kaydı, tenant için açık modüllerden
/// birinde bildirilen okuma iznine sahip olan okur; yazmak için bildirilen yazma izni gerekir (null: bu modül yazmaz).
/// İzinler modülün kendi izinleridir.
/// </summary>
public sealed record SharedRecordAccess(string EntityKey, string ReadPermission, string? WritePermission = null);

/// <summary>
/// Ortak kayda başvuran bir alan (ör. CRM firmasının "partyId"si). Çekirdek, ortak kaydın nerede kullanıldığını bu
/// bildirimlerle sayar (silme, birleştirme): kayıt deposu <see cref="Field"/> adında, kimlik değeri alan bir filtre
/// sunmalıdır. <see cref="Label"/>: kullanım sayısında gösterilen ad (ör. "CRM firması").
/// <see cref="BlocksDelete"/> false ise başvuru ortak kaydın silinmesini engellemez (ör. gönderim günlüğü); yalnızca birleştirmede
/// taşınır ve filtre gerekmez, deposu <see cref="Records.IReferenceMover"/> uygulamalıdır.
/// </summary>
public sealed record SharedRecordReference(string SharedEntityKey, string EntityKey, string Field, string Label, bool BlocksDelete = true);

/// <summary>
/// Ortak kaydın modül uzantısının kayıt kapsamı (ADR-0010). Genel ortak kayıt uçları (<c>core.party</c>, <c>core.person</c>)
/// uzantının kapsam kısıtını dolanamaz: modül, çağıranın uzantısını göremediği ortak kayıtları bildirir; bunlar yalnızca
/// asgari kimlik bilgisiyle (seçim için) verilir, tam profil okunamaz, değiştirilemez ve silinemez. Modül, çağıranın
/// erişimi başka bir modülden geliyorsa (kendi okuma izni yoksa) kısıt bildirmez. Birden fazla modül varsa en kısıtlısı geçerlidir.
/// </summary>
public interface ISharedRecordVisibility
{
    /// <summary>Verilen ortak kayıtlardan, çağıranın bu modüldeki kapsamı nedeniyle tam profilini göremeyecek olanların kimlikleri.</summary>
    Task<IReadOnlySet<Guid>> RestrictedAsync(string sharedEntityKey, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>
    /// Çağıranın rolleri "kapsam dışı ortak kayıtları gizle" diyorsa (ADR-0026 K8), kapsam dışı ortak kayıtların kimlik sorgusu:
    /// bunlar asgari kimlikle bile görünmez (liste, sayım, arama, lookup, tekil okuma ve mükerrer önerisinde yok sayılır).
    /// Gizleme yoksa ya da modül kısıt bildirmiyorsa <c>null</c>. Sorgu, ortak kayıt depolarının sorgusuna alt sorgu olarak
    /// eklenir; bu yüzden aynı veri bağlamından kurulmalıdır (ADR-0020: tek <c>DbContext</c>).
    /// </summary>
    Task<IQueryable<Guid>?> HiddenAsync(string sharedEntityKey, CancellationToken cancellationToken) =>
        Task.FromResult<IQueryable<Guid>?>(null);
}

/// <summary>
/// Yer (ADR-0045 K1): depo, fabrika, liman, sınır kapısı, gümrük gibi taşıma ve işletme yeri. Firmanın adresi değildir (CRM adresi firmaya aittir,
/// ADR-0012); tenant'ın yer defteridir. Ortak kayıt olduğu için bir kez girilir, modüller (Lojistik, Antrepo...) kendi izinleriyle kullanır.
/// Ad ülke içinde tekildir (<see cref="NormalizedName"/>, <see cref="CountryCode"/>); yer silinmez, pasife alınır, kullanımdaki yer silinemez.
/// Koordinat isteğe bağlıdır (ikisi birlikte verilir ya da hiçbiri); koordinat yoksa konum şehir ve ülkeden çözülür.
/// </summary>
public sealed class Place : SharedEntity
{
    public const int NameMaxLength = 200;
    public const int KindKeyMaxLength = 40;
    public const int CountryLength = 2;
    public const int CityMaxLength = 100;
    public const int AddressMaxLength = 250;
    public const int PostalCodeMaxLength = 20;

    /// <summary>Tür listesi (Y9b): <c>core.place-kind</c>; kod türün adına değil kategorisine bakar.</summary>
    public const string KindList = "core.place-kind";

    /// <summary>Tür verilmediğinde kullanılan değer (hazır listede "Diğer").</summary>
    public const string DefaultKind = "Other";

    public string Name { get; set; } = string.Empty;

    /// <summary>Ad tekilliği için küçük harfe ve aksansız biçime çevrilmiş ad (<see cref="PlaceRules.NormalizeName"/>); istemciden gelmez.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    public string KindKey { get; set; } = DefaultKind;

    /// <summary>ISO 3166-1 alfa-2 ülke kodu (büyük harf).</summary>
    public string CountryCode { get; set; } = "TR";

    public string? City { get; set; }

    public string? District { get; set; }

    public string? AddressLine { get; set; }

    public string? PostalCode { get; set; }

    /// <summary>Enlem (-90..90); boylamla birlikte verilir.</summary>
    public decimal? Latitude { get; set; }

    /// <summary>Boylam (-180..180); enlemle birlikte verilir.</summary>
    public decimal? Longitude { get; set; }

    /// <summary>Pasif yer yeni kayıtta seçilemez; eski kayıtlar korunur.</summary>
    public bool IsActive { get; set; } = true;
}

/// <summary>Yer kuralları: ad normalleştirme ve koordinat sınırları (ADR-0045).</summary>
public static class PlaceRules
{
    /// <summary>Ad tekilliği anahtarı: kırpılır, boşluklar tek boşluğa iner, küçük harfe ve Türkçe karakterleri aksansız biçime çevrilir.</summary>
    public static string NormalizeName(string name)
    {
        var folded = new System.Text.StringBuilder(name.Length);
        foreach (var c in name.Trim().Replace('İ', 'I').ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD))
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            folded.Append(c switch { 'ı' => 'i', 'ğ' => 'g', 'ş' => 's', 'ç' => 'c', 'ö' => 'o', 'ü' => 'u', _ => c });
        }

        return string.Join(' ', folded.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static bool IsLatitude(decimal value) => value is >= -90m and <= 90m;

    public static bool IsLongitude(decimal value) => value is >= -180m and <= 180m;
}

/// <summary>Yer türü kategorileri (<c>core.place-kind</c>): kod türün adına değil kategorisine bakar (ADR-0045 K1).</summary>
public static class PlaceKindCategories
{
    public const string Site = "site";
    public const string Port = "port";
    public const string Border = "border";
    public const string Customs = "customs";
    public const string Other = "other";
}
