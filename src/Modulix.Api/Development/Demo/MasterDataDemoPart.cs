using System.Text.Json.Nodes;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Api.Development.Demo;

/// <summary>Demo ana verisindeki firma. <see cref="Roles"/> ilişki rolü kodlarıdır (musteri, tedarikci, tasiyici …).</summary>
public sealed record DemoCompany(
    string Name, string City, string TaxOffice, string TaxNumber, string Phone, string Email, string Website, string Address,
    string Industry, string Status, string? Source, string? Tags, string OwnerKey, IReadOnlyList<DemoPerson> People);

public sealed record DemoPerson(string FirstName, string LastName, string Title, string Email, string Phone);

/// <summary>
/// Ortak ana veri (Firma, Kişi): bir kez girilir, bütün modüller kullanır. CRM açıksa kayıtlar CRM firma/kişi kayıtları olarak
/// (ortak taraf kaydıyla birlikte), değilse doğrudan ortak taraf ve kişi olarak oluşturulur. Diğer bölümler bu firmalara
/// <see cref="DemoMasterData"/> adlarıyla ulaşır (<c>context.Api.RequireRecordAsync("core.party", ad)</c>).
/// </summary>
public sealed class MasterDataDemoPart : IDemoSeedPart
{
    private const string PartyKey = "core.party";
    private const string CrmCompany = "crm.company";
    private const string CrmContact = "crm.contact";

    public string Name => "Ortak ana veri (firmalar, kişiler)";

    public string? ModuleKey => null;

    public int Order => 10;

    public bool AppliesTo(DemoSeedContext context) => true;

    /// <summary>Firmaların hepsi varsa dolu sayılır; eksik firma varsa bölüm çalışır ve yalnızca eksikleri ekler.</summary>
    public async Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        foreach (DemoCompany company in DemoMasterData.For(context.Tenant.Slug))
        {
            if (!await ExistsAsync(context, company, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        bool crm = context.HasModule("crm");
        foreach (DemoCompany company in DemoMasterData.For(context.Tenant.Slug))
        {
            if (await ExistsAsync(context, company, cancellationToken))
            {
                continue;
            }

            if (crm)
            {
                await CreateCrmAsync(context, company, cancellationToken);
            }
            else
            {
                await CreateSharedAsync(context, company, cancellationToken);
            }
        }
    }

    private static async Task<bool> ExistsAsync(DemoSeedContext context, DemoCompany company, CancellationToken ct)
    {
        JsonNode? page = await context.Api.GetAsync($"/api/records/{PartyKey}?pageSize=20&search={Uri.EscapeDataString(company.Name)}", ct);
        return page?["items"]?.AsArray().Any(item => item?["values"]?["name"]?.GetValue<string>() == company.Name) == true;
    }

    private static async Task CreateCrmAsync(DemoSeedContext context, DemoCompany company, CancellationToken ct)
    {
        Guid ownerId = context.UserOrAdmin(company.OwnerKey).UserId;
        JsonObject values = PartyValues(company);
        values["industry"] = company.Industry;
        values["status"] = company.Status;
        values["ownerId"] = ownerId.ToString();
        if (company.Source is not null)
        {
            values["source"] = company.Source;
        }

        if (company.Tags is not null)
        {
            values["tags"] = company.Tags;
        }

        Guid companyId = await context.Api.CreateRecordAsync(CrmCompany, values, ct);
        foreach (DemoPerson person in company.People)
        {
            JsonObject contact = PersonValues(person);
            contact["companyId"] = companyId.ToString();
            contact["ownerId"] = ownerId.ToString();
            await context.Api.CreateRecordAsync(CrmContact, contact, ct);
        }
    }

    /// <summary>
    /// CRM kapalı tenant'ta firma oluşturan bir uç yoktur (diğer modüller ortak firmayı yalnızca okur, ADR-0006); gerçekte bu
    /// firmalar CRM açıkken ya da içe aktarmayla gelir. Örnek veri bu durumda ortak kayıtları tenant kapsamında doğrudan yazar.
    /// </summary>
    private static async Task CreateSharedAsync(DemoSeedContext context, DemoCompany company, CancellationToken ct)
    {
        using IServiceScope scope = context.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current =
            new TenantContext(context.Tenant.Id, context.Users[0].UserId, context.Users[0].MembershipId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();

        Party party = new()
        {
            Kind = PartyKind.Organization,
            Name = company.Name,
            TaxOffice = company.TaxOffice,
            TaxNumber = company.TaxNumber,
            Phone = company.Phone,
            Email = company.Email,
            Website = company.Website,
            City = company.City,
            Address = company.Address,
            IndustryCode = company.Industry,
            RelationshipRoles = string.Join(',', DemoMasterData.RolesOf(company)),
        };
        db.Add(party);
        foreach (string role in DemoMasterData.RolesOf(company))
        {
            db.Add(new PartyRelationship
            {
                PartyId = party.Id,
                RoleCode = role,
                Status = Enum.Parse<PartyRelationshipStatus>(DemoMasterData.RelationshipStatusOf(company)),
                StartDate = context.Today.AddMonths(-(6 + company.Name.Length % 30)),
                Notes = DemoMasterData.RelationshipNote(company, role),
            });
        }

        foreach (DemoPerson person in company.People)
        {
            db.Add(new Person
            {
                FirstName = person.FirstName,
                LastName = person.LastName,
                Title = person.Title,
                Email = person.Email,
                Phone = person.Phone,
                PartyId = party.Id,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private static JsonObject PartyValues(DemoCompany company) => new()
    {
        ["name"] = company.Name,
        ["kind"] = "Organization",
        ["taxOffice"] = company.TaxOffice,
        ["taxNumber"] = company.TaxNumber,
        ["phone"] = company.Phone,
        ["email"] = company.Email,
        ["website"] = company.Website,
        ["city"] = company.City,
        ["address"] = company.Address,
    };

    private static JsonObject PersonValues(DemoPerson person) => new()
    {
        ["firstName"] = person.FirstName,
        ["lastName"] = person.LastName,
        ["title"] = person.Title,
        ["email"] = person.Email,
        ["phone"] = person.Phone,
    };
}

/// <summary>
/// Demo firmalarının ana verisi. Firma adları, vergi numaraları (sağlama basamağı geçerli), adresler ve kişiler uydurmadır;
/// e-posta ve web adresleri ayrılmış <c>.demo</c>/<c>.example</c> alanlarındadır, telefonlar 555 aralığındadır.
/// </summary>
public static class DemoMasterData
{
    // Acme Lojistik'in müşterileri, adayları ve tedarikçileri. Diğer bölümler bu adlara başvurur.
    public const string AnkaGida = "Anka Gıda A.Ş.";
    public const string DeltaYapi = "Delta Yapı Ltd. Şti.";
    public const string EgeTekstil = "Ege Tekstil Sanayi A.Ş.";
    public const string MarmaraOtomotiv = "Marmara Otomotiv Yan Sanayi A.Ş.";
    public const string BosforKimya = "Bosfor Kimya Ticaret A.Ş.";
    public const string AnadoluElektronik = "Anadolu Elektronik Dağıtım A.Ş.";
    public const string ToroslarTarim = "Toroslar Tarım Ürünleri Ltd. Şti.";
    public const string KuzeyMobilya = "Kuzey Mobilya Sanayi Ltd. Şti.";
    public const string SahinGumruk = "Şahin Gümrük Müşavirliği Ltd. Şti.";
    public const string YildizNakliyat = "Yıldız Nakliyat Ltd. Şti.";
    public const string PetroYakit = "Petro Yakıt Dağıtım A.Ş.";
    public const string GuvenSigorta = "Güven Sigorta Aracılık Hizmetleri A.Ş.";

    // Beta Taşımacılık'ın müşterileri ve iş ortakları.
    public const string KaradenizFindik = "Karadeniz Fındık İhracat A.Ş.";
    public const string IcAnadoluCelik = "İç Anadolu Çelik Sanayi A.Ş.";
    public const string TrakyaCam = "Trakya Cam Ürünleri Ltd. Şti.";
    public const string AkdenizNarenciye = "Akdeniz Narenciye Paketleme Ltd. Şti.";
    public const string DoguNakliyat = "Doğu Nakliyat ve Lojistik Ltd. Şti.";

    /// <summary>Beta kendi müşterilerine ek olarak Acme listesindeki firmaları da alır (ada göre tekil), böylece bütün bölümler çalışır.</summary>
    public static IReadOnlyList<DemoCompany> For(string tenantSlug) => tenantSlug switch
    {
        "acme" => Acme,
        "boyss" => BoyssDemoData.Companies,
        _ => BetaAll,
    };


    /// <summary>Firmanın ilişki rolü kodları (platformun ilişki rolü kataloğundan).</summary>
    public static string[] RolesOf(DemoCompany company) => company.Name switch
    {
        _ when BoyssDemoData.Roles.TryGetValue(company.Name, out string[]? roles) => roles,
        SahinGumruk => ["gumruk-musaviri"],
        YildizNakliyat or DoguNakliyat => ["alt-yuklenici", "tasiyici"],
        PetroYakit or GuvenSigorta => ["tedarikci"],
        BosforKimya => ["ithalatci-malik", "musteri"],
        _ => ["musteri"],
    };

    /// <summary>İlişkinin durumu: aday firma "Prospect", pasif firma "Ended", diğerleri "Active".</summary>
    public static string RelationshipStatusOf(DemoCompany company) => company.Status switch
    {
        "Prospect" => "Prospect",
        "Inactive" => "Ended",
        _ => "Active",
    };

    public static string RelationshipNote(DemoCompany company, string roleCode) => roleCode switch
    {
        _ when BoyssDemoData.Roles.ContainsKey(company.Name) => BoyssDemoData.RelationshipNote(roleCode),
        "musteri" => "Taşıma ve depolama hizmeti alan müşteri.",
        "ithalatci-malik" => "Gümrüklü antrepodaki eşyanın maliki (ithalatçı).",
        "tasiyici" => "Yoğun dönemde sefer verilen anlaşmalı taşıyıcı.",
        "alt-yuklenici" => "Çerçeve sözleşmeyle çalışan alt yüklenici.",
        "gumruk-musaviri" => "Antrepo beyannamelerini yürüten gümrük müşaviri.",
        "tedarikci" => "Hizmet ve sarf malzemesi tedarikçisi.",
        _ => "İş ortağı.",
    };

    public static readonly IReadOnlyList<DemoCompany> Acme =
    [
        new(AnkaGida, "İstanbul", "Tuzla", "4477127820", "0216 555 01 01", "info@ankagida.demo", "https://ankagida.example",
            "Aydınlı Mah. Sanayi Cad. No: 14, Tuzla", "gida-icecek", "Customer", "Referral", "öncelikli, soğuk zincir", "ayse",
            [
                new("Selin", "Aydın", "Satın Alma Müdürü", "selin.aydin@ankagida.demo", "0532 555 01 11"),
                new("Okan", "Tuncer", "Lojistik Şefi", "okan.tuncer@ankagida.demo", "0532 555 01 12"),
            ]),
        new(DeltaYapi, "Ankara", "Ostim", "2619730697", "0312 555 02 02", "bilgi@deltayapi.demo", "https://deltayapi.example",
            "Ostim OSB 1203. Sok. No: 8, Yenimahalle", "insaat", "Prospect", "Event", "şantiye", "can",
            [
                new("Kerem", "Polat", "Proje Müdürü", "kerem.polat@deltayapi.demo", "0533 555 02 11"),
            ]),
        new(EgeTekstil, "İzmir", "Çiğli", "5239384995", "0232 555 03 03", "info@egetekstil.demo", "https://egetekstil.example",
            "Atatürk OSB 10006 Sok. No: 22, Çiğli", "tekstil-hazir-giyim", "Customer", "Referral", "ihracat", "can",
            [
                new("Derya", "Koç", "Dış Ticaret Müdürü", "derya.koc@egetekstil.demo", "0535 555 03 11"),
                new("Emre", "Güneş", "Sevkiyat Sorumlusu", "emre.gunes@egetekstil.demo", "0535 555 03 12"),
            ]),
        new(MarmaraOtomotiv, "Bursa", "Nilüfer", "7989355721", "0224 555 04 04", "iletisim@marmaraotomotiv.demo", "https://marmaraotomotiv.example",
            "Nilüfer OSB Mavi Cad. No: 5, Nilüfer", "otomotiv", "Customer", "Event", "öncelikli, JIT", "ayse",
            [
                new("Tolga", "Erdem", "Tedarik Zinciri Müdürü", "tolga.erdem@marmaraotomotiv.demo", "0536 555 04 11"),
                new("Gizem", "Aksoy", "Planlama Uzmanı", "gizem.aksoy@marmaraotomotiv.demo", "0536 555 04 12"),
            ]),
        new(BosforKimya, "Kocaeli", "Gebze", "1518471569", "0262 555 05 05", "info@bosforkimya.demo", "https://bosforkimya.example",
            "GEBKİM OSB Kimya Cad. No: 31, Dilovası", "kimya-plastik-kaucuk", "Customer", "Referral", "ADR, antrepo", "can",
            [
                new("Murat", "Şen", "Operasyon Müdürü", "murat.sen@bosforkimya.demo", "0537 555 05 11"),
            ]),
        new(AnadoluElektronik, "İstanbul", "Ümraniye", "1777778687", "0216 555 06 06", "satis@anadoluelektronik.demo", "https://anadoluelektronik.example",
            "Dudullu OSB 2. Cad. No: 17, Ümraniye", "elektrik-elektronik", "Prospect", "Event", "e-ticaret", "can",
            [
                new("Buse", "Kara", "Depo ve Dağıtım Müdürü", "buse.kara@anadoluelektronik.demo", "0538 555 06 11"),
            ]),
        new(ToroslarTarim, "Mersin", "Toroslar", "9818365538", "0324 555 07 07", "info@toroslartarim.demo", "https://toroslartarim.example",
            "Halkent Mah. Hal Cad. No: 3, Toroslar", "tarim-hayvancilik", "Prospect", "Referral", "sezonluk", "can",
            [
                new("Hasan", "Yıldırım", "Genel Müdür", "hasan.yildirim@toroslartarim.demo", "0539 555 07 11"),
            ]),
        new(KuzeyMobilya, "Kayseri", "Melikgazi", "6753989224", "0352 555 08 08", "bilgi@kuzeymobilya.demo", "https://kuzeymobilya.example",
            "Kayseri OSB 14. Cad. No: 9, Melikgazi", "mobilya-orman-urunleri", "Inactive", null, null, "ayse",
            [
                new("Nihan", "Özer", "Satın Alma Sorumlusu", "nihan.ozer@kuzeymobilya.demo", "0541 555 08 11"),
            ]),
        new(SahinGumruk, "İstanbul", "Beyoğlu", "2010713646", "0212 555 09 09", "ofis@sahingumruk.demo", "https://sahingumruk.example",
            "Kemankeş Cad. No: 45 Kat: 3, Karaköy", "profesyonel-hizmetler", "Customer", "Referral", "iş ortağı", "ayse",
            [
                new("Cemal", "Şahin", "Gümrük Müşaviri", "cemal.sahin@sahingumruk.demo", "0542 555 09 11"),
            ]),
        new(YildizNakliyat, "Adana", "Seyhan", "4926554866", "0322 555 10 10", "operasyon@yildiznakliyat.demo", "https://yildiznakliyat.example",
            "Yeşiloba Mah. Nakliyeciler Sitesi B Blok No: 12, Seyhan", "lojistik-tasimacilik", "Customer", null, "taşıyıcı", "ayse",
            [
                new("Serkan", "Yıldız", "Firma Sahibi", "serkan.yildiz@yildiznakliyat.demo", "0543 555 10 11"),
            ]),
        new(PetroYakit, "Kocaeli", "Körfez", "7257638630", "0262 555 11 11", "kurumsal@petroyakit.demo", "https://petroyakit.example",
            "Körfez Sanayi Bölgesi Rafineri Yolu No: 2, Körfez", "enerji", "Customer", null, "tedarikçi", "deniz",
            [
                new("Aylin", "Bulut", "Kurumsal Satış Temsilcisi", "aylin.bulut@petroyakit.demo", "0544 555 11 11"),
            ]),
        new(GuvenSigorta, "İstanbul", "Şişli", "1622758693", "0212 555 12 12", "kurumsal@guvensigorta.demo", "https://guvensigorta.example",
            "Büyükdere Cad. No: 120 Kat: 7, Esentepe", "finans-sigorta", "Customer", null, "tedarikçi", "deniz",
            [
                new("Pınar", "Tekin", "Kurumsal Müşteri Yöneticisi", "pinar.tekin@guvensigorta.demo", "0545 555 12 11"),
            ]),
    ];

    public static readonly IReadOnlyList<DemoCompany> Beta =
    [
        new(KaradenizFindik, "Giresun", "Giresun", "6448549736", "0454 555 21 21", "ihracat@karadenizfindik.demo", "https://karadenizfindik.example",
            "Teyyaredüzü Mah. Fındık Cad. No: 6, Merkez", "gida-icecek", "Customer", null, null, "mehmet",
            [
                new("Yusuf", "Bayrak", "İhracat Müdürü", "yusuf.bayrak@karadenizfindik.demo", "0546 555 21 11"),
            ]),
        new(IcAnadoluCelik, "Konya", "Selçuk", "3305304193", "0332 555 22 22", "sevkiyat@icanadolucelik.demo", "https://icanadolucelik.example",
            "Konya OSB Büyük Kayacık Mah. 101. Cad. No: 4, Selçuklu", "metal-makine", "Customer", null, null, "mehmet",
            [
                new("Fatih", "Demirci", "Sevkiyat Şefi", "fatih.demirci@icanadolucelik.demo", "0547 555 22 11"),
            ]),
        new(TrakyaCam, "Kırklareli", "Lüleburgaz", "1402606623", "0288 555 23 23", "lojistik@trakyacam.demo", "https://trakyacam.example",
            "Lüleburgaz OSB 3. Sok. No: 11, Lüleburgaz", "insaat", "Customer", null, null, "hakan",
            [
                new("Ebru", "Kılıç", "Lojistik Uzmanı", "ebru.kilic@trakyacam.demo", "0548 555 23 11"),
            ]),
        new(AkdenizNarenciye, "Antalya", "Kumluca", "1922851420", "0242 555 24 24", "info@akdeniznarenciye.demo", "https://akdeniznarenciye.example",
            "Hal Kompleksi C Blok No: 18, Kumluca", "tarim-hayvancilik", "Prospect", null, null, "hakan",
            [
                new("Ozan", "Çakır", "Paketleme Tesisi Müdürü", "ozan.cakir@akdeniznarenciye.demo", "0549 555 24 11"),
            ]),
        new(DoguNakliyat, "Erzurum", "Kazımkarabekir", "5656235104", "0442 555 25 25", "operasyon@dogunakliyat.demo", "https://dogunakliyat.example",
            "Nakliyeciler Sitesi A Blok No: 7, Yakutiye", "lojistik-tasimacilik", "Customer", null, null, "mehmet",
            [
                new("Sinan", "Aras", "Operasyon Sorumlusu", "sinan.aras@dogunakliyat.demo", "0551 555 25 11"),
            ]),
    ];

    private static readonly IReadOnlyList<DemoCompany> BetaAll = [.. Beta.Concat(Acme.Where(a => Beta.All(b => b.Name != a.Name)))];
}
