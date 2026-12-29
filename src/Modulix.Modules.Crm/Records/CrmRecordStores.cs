using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Segmentation;

namespace Modulix.Modules.Crm.Records;

// Kayıt türleri: "crm.company", "crm.contact", "crm.opportunity", "crm.activity".
// Alan ve filtre adları API'de ve audit kaydında görünen teknik kimliklerdir; değiştirmeyin.
// Sorumlu filtresi "ownerId=me" isteği yapan kullanıcıyı seçer.
// Firma ve kişi ortak kaydın uzantısıdır (ADR-0006): ad, vergi no, iletişim gibi alanlar API'de aynı adlarla durur ama
// ortak kayda (Party, Person) yazılır; aynı kaydı diğer modüller de kullanır.

internal sealed partial class CompanyRecordStore(CrmStoreContext context, CustomerClassWriteSlot? classSlot = null)
    : CrmRecordStore<Company>(context), IMergeableRecordStore
{
    /// <summary>Taraftaki alanlar. Mevcut tarafa bağlanırken boş gönderilenler taraftaki değeri silmez.</summary>
    private static readonly string[] PartyFields = ["name", "kind", "taxOffice", "taxNumber", "phone", "email", "website", "city", "address", "industry", "preferredLanguage"];

    public override string EntityKey => CrmModule.Entities.Company;

    protected override string ReadPermission => CrmModule.Permissions.CompaniesRead;

    protected override string WritePermission => CrmModule.Permissions.CompaniesWrite;

    // Otomatik yöntemde müşteri sınıfını kural belirler: form düzeni zorunlu kılsa da kullanıcıdan istenmez, iş boş yazabilir.
    public override async Task<IReadOnlySet<string>> SystemManagedFieldsAsync(CancellationToken cancellationToken) =>
        (await SegmentationReader.ReadAsync(Context.Data, cancellationToken)).Automatic
            ? new HashSet<string>(StringComparer.Ordinal) { "customerClass" }
            : await base.SystemManagedFieldsAsync(cancellationToken);

    protected override IReadOnlyList<RecordField<Company>> Fields { get; } =
    [
        Field.SharedId<Company>("partyId", c => c.PartyId),
        Field.Text<Company>("name", Party.NameMaxLength, c => c.Party.Name, (c, v) => c.Party.Name = v!, required: true),
        Field.Kind<Company>("kind", c => c.Party.Kind, (c, v) => c.Party.Kind = v),
        Field.Text<Company>("taxOffice", Party.TaxOfficeMaxLength, c => c.Party.TaxOffice, (c, v) => { if (v is not null) c.Party.TaxOffice = v; }),
        Field.Text<Company>("taxNumber", Party.TaxNumberMaxLength, c => c.Party.TaxNumber, (c, v) => c.Party.TaxNumber = v),
        Field.Text<Company>("phone", Party.PhoneMaxLength, c => c.Party.Phone, (c, v) => c.Party.Phone = v),
        Field.Email<Company>("email", Party.EmailMaxLength, c => c.Party.Email, (c, v) => c.Party.Email = v),
        Field.Text<Company>("website", Party.WebsiteMaxLength, c => c.Party.Website, (c, v) => c.Party.Website = v),
        Field.Text<Company>("city", Party.CityMaxLength, c => c.Party.City, (c, v) => c.Party.City = v),
        Field.Text<Company>("address", Party.AddressMaxLength, c => c.Party.Address, (c, v) => c.Party.Address = v),
        // Yazışma dili (ADR-0034 §6): dış alıcıya giden içerik ve açık sayfalar bu dilde; boşsa tenant varsayılanı.
        Field.OptionalChoice<Company>("preferredLanguage", CorrespondenceLanguages.Codes, c => c.Party.PreferredLanguage, (c, v) => c.Party.PreferredLanguage = v),
        // Sektör (ADR-0043) ortak firma kaydındadır (Party.IndustryCode) ve sektör kataloğundan bir koddur. Yazarken kod ya da etkin sektör adı
        // verilebilir (içe aktarma, Lead dönüşümü); kayda her zaman kod yazılır. "industryName" katalogdaki adı verir; "legacyIndustry" katalog
        // öncesi serbest metindir (eşleşmeyen eski değer korunur, sektör seçilince temizlenir).
        Field.Text<Company>("industry", Company.IndustryMaxLength, c => c.Party.IndustryCode, (c, v) => c.Party.IndustryCode = v),
        Field.ReadOnly<Company>("industryName", c => c.Party.Industry?.Name),
        Field.ReadOnly<Company>("legacyIndustry", c => c.Industry),
        Field.ListChoice<Company>("status", CrmModule.Lists.CompanyStatus, c => c.Status, (c, v) => c.Status = v!),
        Field.ListChoice<Company>("source", CrmModule.Lists.CompanySource, c => c.Source, (c, v) => c.Source = v, required: false),
        // Müşteri sınıfı segmentasyon politikasındaki etkin sınıflardan biridir (AppliedAsync). Elle yönteminde boş gönderilince temizlenir;
        // otomatik yöntemde alanı yalnız sınıflandırma işi değiştirir.
        Field.Text<Company>("customerClass", ChoiceValueKeys.MaxLength, c => c.CustomerClass, (c, v) => c.CustomerClass = v),
        Field.ListChoice<Company>("customerGroup", CrmModule.Lists.CustomerGroup, c => c.CustomerGroup, (c, v) => c.CustomerGroup = v, required: false),
        Field.ListChoice<Company>("salesChannel", CrmModule.Lists.SalesChannel, c => c.SalesChannel, (c, v) => c.SalesChannel = v, required: false),
        Field.ListChoice<Company>("sizeBand", CrmModule.Lists.CompanySize, c => c.SizeBand, (c, v) => c.SizeBand = v, required: false),
        Field.Text<Company>("tags", Company.TagsMaxLength, c => c.Tags, (c, v) => c.Tags = v),
        Field.Owner<Company>(OwnerField, c => c.OwnerId, (c, v) => c.OwnerId = v),
        Field.Text<Company>("notes", Company.NotesMaxLength, c => c.Notes, (c, v) => c.Notes = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Company>> Filters { get; } = new Dictionary<string, RecordFilter<Company>>
    {
        // Oluşturulma anı aralığı (ana sayfa dönem karşılaştırması): alt sınır dahil, üst sınır hariç.
        ["createdSince"] = (q, v, _) => FilterValue.Time(v) is { } time ? q.Where(c => c.CreatedAt >= time) : null,
        ["createdBefore"] = (q, v, _) => FilterValue.Time(v) is { } time ? q.Where(c => c.CreatedAt < time) : null,
        [OwnerField] = (q, v, ctx) => FilterValue.User(v, ctx) is { } owner ? q.Where(c => c.OwnerId == owner) : null,
        ["partyId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(c => c.PartyId == id) : null,
        ["partyIds"] = (q, v, _) => FilterValue.Ids(v) is { } ids ? q.Where(c => ids.Contains(c.PartyId)) : null,
        // Ada göre tam eşleşme (içe aktarmada firma bağlantısı ve aynı ad uyarısı); benzerlik mükerrer önerisindedir.
        ["name"] = (q, v, _) => v.Trim() is { Length: > 0 and <= Party.NameMaxLength } name ? q.Where(c => c.Party.Name == name) : null,
        // Kesin eşleşme (mükerrer önerisi): vergi numarası. İletişim eşleşmesi yalnızca paylaşılmayan (santral/ortak adres olmayan) noktalarla.
        ["taxNumber"] = (q, v, _) => v.Trim() is { Length: > 0 and <= Party.TaxNumberMaxLength } number ? q.Where(c => c.Party.TaxNumber == number) : null,
        ["contactValue"] = (q, v, ctx) => ContactNormalization.IdentityValue(v) is { } value
            ? q.Where(c => ctx.Data.Set<ContactPoint>().Any(p => p.CompanyId == c.Id && p.IsActive && !p.IsShared && p.NormalizedValue == value))
            : null,
        // Şehir hem eski şehir alanında hem aktif adreslerde aranır (ADR-0012).
        ["city"] = (q, v, ctx) => q.Where(c => c.Party.City == v || ctx.Data.Set<Address>().Any(a => a.CompanyId == c.Id && a.IsActive && a.City == v)),
        ["kind"] = (q, v, _) => Enum.TryParse<PartyKind>(v, ignoreCase: false, out var kind) && Enum.IsDefined(kind) && !char.IsDigit(v[0])
            ? q.Where(c => c.Party.Kind == kind)
            : null,
        // Kod listesi alanları (ADR-0029 Dilim E): "a,b" biçiminde saklanır; tam kod eşleşir (kısmi eşleşme olmaz).
        ["relationshipRole"] = (q, v, _) => CodeListFilter.Code(v) is { } code ? q.Where(c => ("," + c.Party.RelationshipRoles + ",").Contains("," + code + ",")) : null,
        ["customerSector"] = (q, v, _) => CodeListFilter.Code(v) is { } code ? q.Where(c => ("," + c.Party.CustomerSectors + ",").Contains("," + code + ",")) : null,
        // Firma sektörü (ADR-0043): sektör kataloğu kodu, tam eşleşme.
        ["industry"] = (q, v, _) => CodeListFilter.Code(v) is { } code ? q.Where(c => c.Party.IndustryCode == code) : null,
        ["serviceNeed"] = (q, v, _) => CodeListFilter.Code(v) is { } code ? q.Where(c => ("," + c.Party.ServiceNeeds + ",").Contains("," + code + ",")) : null,
    };

    protected override IReadOnlyDictionary<string, AsyncRecordFilter<Company>> AsyncFilters { get; } =
        new Dictionary<string, AsyncRecordFilter<Company>>
        {
            ["status"] = async (q, v, ctx, ct) =>
                await FilterValue.ChoiceAsync(v, CrmModule.Lists.CompanyStatus, ctx, ct) is { } status ? q.Where(c => c.Status == status) : null,
            ["customerClass"] = async (q, v, ctx, ct) =>
                (await SegmentationReader.ReadAsync(ctx.Data, ct)).FindClass(v) is { } found ? q.Where(c => c.CustomerClass == found.Key) : null,
            ["customerGroup"] = async (q, v, ctx, ct) =>
                await FilterValue.ChoiceAsync(v, CrmModule.Lists.CustomerGroup, ctx, ct) is { } group ? q.Where(c => c.CustomerGroup == group) : null,
            ["salesChannel"] = async (q, v, ctx, ct) =>
                await FilterValue.ChoiceAsync(v, CrmModule.Lists.SalesChannel, ctx, ct) is { } channel ? q.Where(c => c.SalesChannel == channel) : null,
            ["sizeBand"] = async (q, v, ctx, ct) =>
                await FilterValue.ChoiceAsync(v, CrmModule.Lists.CompanySize, ctx, ct) is { } size ? q.Where(c => c.SizeBand == size) : null,
        };

    protected override IQueryable<Company> Load(IQueryable<Company> source) => source.Include(c => c.Party).ThenInclude(p => p.Industry);

    protected override IOrderedQueryable<Company> Order(IQueryable<Company> source) => source.OrderBy(c => c.Party.Name);

    // Liste başlıklarına göre sıralama (sort=name, sort=-name ...). Sorumlu adı üyelik tablosunda olduğundan sorumluya göre sıralama yoktur.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        ["name", "-name", "status", "-status", "city", "-city", "phone", "-phone", "industry", "-industry", "taxNumber", "-taxNumber",
            "customerGroup", "-customerGroup", "customerClass", "-customerClass", "salesChannel", "-salesChannel", "createdAt", "-createdAt"];

    protected override IOrderedQueryable<Company> Order(IQueryable<Company> source, string? sort) => sort switch
    {
        "-name" => source.OrderByDescending(c => c.Party.Name),
        "status" => source.OrderBy(c => c.Status).ThenBy(c => c.Party.Name),
        "-status" => source.OrderByDescending(c => c.Status).ThenBy(c => c.Party.Name),
        "city" => source.OrderBy(c => c.Party.City == null).ThenBy(c => c.Party.City).ThenBy(c => c.Party.Name),
        "-city" => source.OrderBy(c => c.Party.City == null).ThenByDescending(c => c.Party.City).ThenBy(c => c.Party.Name),
        "phone" => source.OrderBy(c => c.Party.Phone == null).ThenBy(c => c.Party.Phone).ThenBy(c => c.Party.Name),
        "-phone" => source.OrderBy(c => c.Party.Phone == null).ThenByDescending(c => c.Party.Phone).ThenBy(c => c.Party.Name),
        // Sektör adına göre (katalog); katalog öncesi serbest metin yalnızca kod yokken sıraya girer.
        "industry" => source.OrderBy(c => (c.Party.Industry!.Name ?? c.Industry) == null).ThenBy(c => c.Party.Industry!.Name ?? c.Industry).ThenBy(c => c.Party.Name),
        "-industry" => source.OrderBy(c => (c.Party.Industry!.Name ?? c.Industry) == null).ThenByDescending(c => c.Party.Industry!.Name ?? c.Industry).ThenBy(c => c.Party.Name),
        // Seçim listesi alanları saklanan anahtara göre sıralanır.
        // Sınıf anahtarları oluşturma sırasıyla üretilir: anahtara göre sıralama tanım sırasını verir.
        "customerClass" => source.OrderBy(c => c.CustomerClass == null).ThenBy(c => c.CustomerClass).ThenBy(c => c.Party.Name),
        "-customerClass" => source.OrderBy(c => c.CustomerClass == null).ThenByDescending(c => c.CustomerClass).ThenBy(c => c.Party.Name),
        "customerGroup" => source.OrderBy(c => c.CustomerGroup == null).ThenBy(c => c.CustomerGroup).ThenBy(c => c.Party.Name),
        "-customerGroup" => source.OrderBy(c => c.CustomerGroup == null).ThenByDescending(c => c.CustomerGroup).ThenBy(c => c.Party.Name),
        "salesChannel" => source.OrderBy(c => c.SalesChannel == null).ThenBy(c => c.SalesChannel).ThenBy(c => c.Party.Name),
        "-salesChannel" => source.OrderBy(c => c.SalesChannel == null).ThenByDescending(c => c.SalesChannel).ThenBy(c => c.Party.Name),
        "taxNumber" => source.OrderBy(c => c.Party.TaxNumber == null).ThenBy(c => c.Party.TaxNumber).ThenBy(c => c.Party.Name),
        "-taxNumber" => source.OrderBy(c => c.Party.TaxNumber == null).ThenByDescending(c => c.Party.TaxNumber).ThenBy(c => c.Party.Name),
        "createdAt" => source.OrderBy(c => c.CreatedAt).ThenBy(c => c.Party.Name),
        "-createdAt" => source.OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Party.Name),
        _ => Order(source),
    };

    // Ad, vergi no, şehir ve etiketin yanında tüm iletişim noktalarında (ikinci telefon, lokasyon e-postası...) ve adreslerde aranır;
    // telefon ve adres normalleştirilmiş değerle eşleşir (ADR-0012).
    protected override IQueryable<Company> Search(IQueryable<Company> source, string term)
    {
        var folded = ContactNormalization.FoldText(term);
        var lower = term.Trim().ToLowerInvariant();
        var phone = ContactNormalization.NormalizePhone(term);
        var points = Context.Data.Set<ContactPoint>();
        var addresses = Context.Data.Set<Address>();
        return source.Where(c => c.Party.Name.Contains(term)
            || (c.Party.TaxNumber != null && c.Party.TaxNumber.Contains(term))
            || (c.Party.City != null && c.Party.City.Contains(term))
            || (c.Tags != null && c.Tags.Contains(term))
            || points.Any(p => p.CompanyId == c.Id && (p.NormalizedValue.Contains(lower) || (phone != null && p.NormalizedValue == phone)))
            || (folded != "" && addresses.Any(a => a.CompanyId == c.Id && a.NormalizedText.Contains(folded))));
    }

    /// <summary>
    /// Yeni firma bir tarafa bağlanır: "partyId" verildiyse o tarafa, aynı vergi numaralı taraf varsa ona (vergi
    /// numarası kesin eşleşmedir, ör. Lojistik'te açılmış müşteri CRM'e eklenir), yoksa yeni tarafa. Tarafın zaten bir
    /// CRM firması varsa doğrulama hatası. Mevcut tarafa bağlanırken boş gönderilen taraf alanları değeri silmez.
    /// </summary>
    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(Company entity, JsonObject values, CancellationToken cancellationToken)
    {
        var parties = Context.Data.Set<Party>();
        var (field, party) = FieldNamed("partyId").Parse(values["partyId"]).Value is Guid partyId
            ? ("partyId", await parties.SingleOrDefaultAsync(p => p.Id == partyId, cancellationToken)
                ?? throw new RecordValidationException([new RecordFieldError("partyId", CrmMessages.Lookup.CompanyNotFound)]))
            : FieldNamed("taxNumber").Parse(values["taxNumber"]).Value is string taxNumber
                ? ("taxNumber", await parties.SingleOrDefaultAsync(p => p.TaxNumber == taxNumber, cancellationToken))
                : ("taxNumber", null);

        if (party is null)
        {
            entity.AttachParty(new Party());
            return (values, false);
        }

        if (await Context.Data.Set<Company>().AnyAsync(c => c.PartyId == party.Id, cancellationToken))
        {
            // Mevcut firma kapsam dışında olabilir (ADR-0026 K9): ileti kaydın adını, sahibini ya da kimliğini içermez.
            throw new RecordValidationException([new RecordFieldError(field, await WithReferralHintAsync(field == "partyId", cancellationToken))
            {
                Code = RecordFieldErrorCodes.Duplicate,
            }]);
        }

        entity.AttachParty(party);
        var kept = values.DeepClone().AsObject();
        foreach (var name in PartyFields.Where(n => kept.TryGetPropertyValue(n, out var node) && FieldNamed(n).Parse(node).Value is null))
        {
            kept.Remove(name);
        }

        return (kept, true);
    }

    /// <summary>
    /// Kapsam dışı ortak kayıtları gizleyen rollerde çakışma iletisine, kaydı göremeyen kişiyi yetkiliye yönlendiren bir cümle
    /// eklenir (ADR-0026 K9). Kaydın görünür olup olmadığına bakılmaz: ileti ikisinde de aynıdır, böylece kapsam dışı kayıt
    /// ile kapsam içi kayıt ayırt edilemez.
    /// </summary>
    private async Task<ServerMessage> WithReferralHintAsync(bool sameParty, CancellationToken cancellationToken) =>
        await Context.Access.GetOwnersAsync(EntityKey, RecordScopeOperation.Read, cancellationToken) is not null
        && await Context.Access.HidesOutOfScopeSharedRecordsAsync(cancellationToken)
            ? sameParty ? CrmMessages.Company.AlreadyInCrmReferral : CrmMessages.Company.TaxNumberTakenReferral
            : sameParty ? CrmMessages.Company.AlreadyInCrm : CrmMessages.Company.TaxNumberTaken;

    /// <summary>Vergi numarası taraflar arasında tekildir; başka bir tarafın numarası verilirse alan hatası (409 değil).</summary>
    protected override async Task AppliedAsync(Company entity, JsonObject values, CancellationToken cancellationToken)
    {
        await ResolveIndustryAsync(entity, values, cancellationToken);
        await ResolveCustomerClassAsync(entity, values, cancellationToken);
        await EnsureTaxNumberFormatAsync(entity, cancellationToken);
        if (entity.Party.TaxNumber is { } number
            && await Context.Data.Set<Party>().AnyAsync(p => p.TaxNumber == number && p.Id != entity.PartyId, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError(
                "taxNumber", await WithReferralHintAsync(sameParty: false, cancellationToken))]);
        }

        // Eski telefon/e-posta/şehir/adres alanları yapılandırılmış ana kayıtlara yansır (ADR-0012).
        await LegacyContactSync.FromCompanyAsync(Context.Data, entity, cancellationToken);
    }

    // Yeni yazılan sınıf etkin olmalıdır; pasif sınıf yalnızca kayıtta zaten varsa kalabilir. Otomatik yöntemde boş değer "verilmedi"
    // sayılır (saklanan kalır), saklanandan farklı değer reddedilir.
    private async Task ResolveCustomerClassAsync(Company entity, JsonObject values, CancellationToken cancellationToken)
    {
        if (!values.ContainsKey("customerClass"))
        {
            return;
        }

        var state = await SegmentationReader.ReadAsync(Context.Data, cancellationToken);
        var locked = state.Automatic && classSlot?.IsJob != true;
        var written = entity.CustomerClass;
        if (written is null && !locked)
        {
            return;
        }

        var stored = await Context.Data.Set<Company>().AsNoTracking().Where(c => c.Id == entity.Id).Select(c => c.CustomerClass).SingleOrDefaultAsync(cancellationToken);
        if (locked)
        {
            if (written is not null && !string.Equals(written.Trim(), stored, StringComparison.OrdinalIgnoreCase))
            {
                throw new RecordValidationException([new RecordFieldError("customerClass", CrmMessages.Segmentation.ClassAutomatic)]);
            }

            entity.CustomerClass = stored;
            return;
        }

        var found = state.FindClass(written!);
        if (found is null || (!found.Active && stored != found.Key))
        {
            throw new RecordValidationException([new RecordFieldError(
                "customerClass", found is null ? ServerMessages.Validation.NotInList : ServerMessages.Validation.Retired)]);
        }

        entity.CustomerClass = found.Key;
    }

    /// <summary>
    /// Sektör alanı kataloğa göre çözülür (ADR-0043): gelen değer kod ya da etkin sektör adı olabilir; kayda kod yazılır ve ad
    /// navigasyonu doldurulur (yanıt güncel adı taşır). Katalogda olmayan değer alan hatasıdır; pasife alınmış sektör yalnızca
    /// kayıtta zaten varsa kalabilir. Sektör seçilince katalog öncesi serbest metin temizlenir.
    /// </summary>
    private async Task ResolveIndustryAsync(Company entity, JsonObject values, CancellationToken cancellationToken)
    {
        if (!values.TryGetPropertyValue("industry", out var node) || FieldNamed("industry").IsOmitted(node))
        {
            return;
        }

        if (entity.Party.IndustryCode is not { } written)
        {
            // Sektör temizlendi: yanıt eski adı taşımasın.
            entity.Party.Industry = null;
            return;
        }

        var stored = await Context.Data.Set<Party>().AsNoTracking().Where(p => p.Id == entity.PartyId).Select(p => p.IndustryCode).SingleOrDefaultAsync(cancellationToken);
        if (await IndustryResolution.ResolveAsync(Context, written, stored, cancellationToken) is not { } industry)
        {
            return;
        }

        entity.Party.IndustryCode = industry.Code;
        entity.Party.Industry = industry;
        entity.Industry = null;
    }

    /// <summary>
    /// Tüzel kişide vergi numarası 10, gerçek kişide T.C. kimlik numarası 11 hanelidir (ADR-0006). Yalnızca numara ya da tür
    /// değiştiğinde denetlenir: eskiden girilmiş serbest biçimli numara, başka alan düzenlenirken hata vermez.
    /// </summary>
    private async Task EnsureTaxNumberFormatAsync(Company entity, CancellationToken cancellationToken)
    {
        if (entity.Party.TaxNumber is not { } number)
        {
            return;
        }

        var stored = await Context.Data.Set<Party>().AsNoTracking()
            .Where(p => p.Id == entity.PartyId).Select(p => new { p.TaxNumber, p.Kind }).SingleOrDefaultAsync(cancellationToken);
        if (stored is not null && stored.TaxNumber == number && stored.Kind == entity.Party.Kind)
        {
            return;
        }

        var length = entity.Party.Kind == PartyKind.Individual ? 11 : 10;
        if (number.Length != length || !number.All(char.IsAsciiDigit))
        {
            throw new RecordValidationException([new RecordFieldError("taxNumber",
                entity.Party.Kind == PartyKind.Individual ? CrmMessages.Company.NationalIdLength : CrmMessages.Company.TaxNumberLength)]);
        }
    }

    /// <summary>
    /// Firma silinirken kendi adresleri ve iletişim noktaları gider; lokasyonu veya firma ilişkisi olan firma silinmez (ADR-0012),
    /// önce onlar kaldırılır.
    /// </summary>
    protected override async Task BeforeDeleteAsync(Company entity, CancellationToken cancellationToken)
    {
        var data = Context.Data;
        if (await data.Set<Location>().AnyAsync(l => l.CompanyId == entity.Id, cancellationToken)
            || await data.Set<CompanyRelation>().AnyAsync(r => r.ParentCompanyId == entity.Id || r.ChildCompanyId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Company.HasDirectory);
        }

        data.Set<Address>().RemoveRange(await data.Set<Address>().Where(a => a.CompanyId == entity.Id).ToListAsync(cancellationToken));
        data.Set<ContactPoint>().RemoveRange(await data.Set<ContactPoint>().Where(p => p.CompanyId == entity.Id).ToListAsync(cancellationToken));
    }

    protected override SharedEntity SharedOf(Company entity) => entity.Party;

    protected override JsonObject SharedState(Company entity) => new()
    {
        ["name"] = entity.Party.Name, ["kind"] = entity.Party.Kind.ToString(), ["taxOffice"] = entity.Party.TaxOffice, ["taxNumber"] = entity.Party.TaxNumber, ["phone"] = entity.Party.Phone,
        ["email"] = entity.Party.Email, ["website"] = entity.Party.Website, ["city"] = entity.Party.City, ["address"] = entity.Party.Address,
        ["industry"] = entity.Party.IndustryCode, ["preferredLanguage"] = entity.Party.PreferredLanguage,
    };
}

internal sealed partial class ContactRecordStore(CrmStoreContext context) : CrmRecordStore<Contact>(context), IMergeableRecordStore
{

    public override string EntityKey => CrmModule.Entities.Contact;

    protected override string ReadPermission => CrmModule.Permissions.ContactsRead;

    protected override string WritePermission => CrmModule.Permissions.ContactsWrite;

    protected override IReadOnlyList<RecordField<Contact>> Fields { get; } =
    [
        Field.SharedId<Contact>("personId", c => c.PersonId),
        Field.Text<Contact>("firstName", Person.NameMaxLength, c => c.Person.FirstName, (c, v) => c.Person.FirstName = v!, required: true),
        Field.Text<Contact>("lastName", Person.NameMaxLength, c => c.Person.LastName, (c, v) => c.Person.LastName = v!, required: true),
        Field.Reference<Contact, Company>("companyId", CrmMessages.Lookup.CompanyNotFound, c => c.CompanyId, (c, v) => c.CompanyId = v),
        Field.Text<Contact>("title", Person.TitleMaxLength, c => c.Person.Title, (c, v) => c.Person.Title = v),
        Field.Email<Contact>("email", Person.EmailMaxLength, c => c.Person.Email, (c, v) => c.Person.Email = v),
        Field.Text<Contact>("phone", Person.PhoneMaxLength, c => c.Person.Phone, (c, v) => c.Person.Phone = v),
        // Yazışma dili; boşsa firmanın dili, o da yoksa tenant varsayılanı (ADR-0034 §6).
        Field.OptionalChoice<Contact>("preferredLanguage", CorrespondenceLanguages.Codes, c => c.Person.PreferredLanguage, (c, v) => c.Person.PreferredLanguage = v),
        Field.Owner<Contact>(OwnerField, c => c.OwnerId, (c, v) => c.OwnerId = v),
        Field.Text<Contact>("notes", Company.NotesMaxLength, c => c.Notes, (c, v) => c.Notes = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Contact>> Filters { get; } = new Dictionary<string, RecordFilter<Contact>>
    {
        // Oluşturulma anı aralığı (ana sayfa dönem karşılaştırması): alt sınır dahil, üst sınır hariç.
        ["createdSince"] = (q, v, _) => FilterValue.Time(v) is { } time ? q.Where(c => c.CreatedAt >= time) : null,
        ["createdBefore"] = (q, v, _) => FilterValue.Time(v) is { } time ? q.Where(c => c.CreatedAt < time) : null,
        ["companyId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(c => c.CompanyId == id) : null,
        ["personId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(c => c.PersonId == id) : null,
        ["personIds"] = (q, v, _) => FilterValue.Ids(v) is { } ids ? q.Where(c => ids.Contains(c.PersonId)) : null,
        // Lookup bağımlılığı (ADR-0016): birincil firması ya da aktif ilişkisi bu firma olan kişiler.
        ["relatedCompanyId"] = (q, v, ctx) => FilterValue.Id(v) is { } id
            ? q.Where(c => c.CompanyId == id || ctx.Data.Set<CompanyContact>().Any(l => l.ContactId == c.Id && l.CompanyId == id && l.IsActive))
            : null,
        [OwnerField] = (q, v, ctx) => FilterValue.User(v, ctx) is { } owner ? q.Where(c => c.OwnerId == owner) : null,
        ["withoutCompany"] = (q, v, _) => FilterValue.Bool(v) is { } flag ? q.Where(c => (c.CompanyId == null) == flag) : null,
        // Mükerrer önerisi: paylaşılmayan aktif iletişim noktasında aynı e-posta/telefon.
        ["contactValue"] = (q, v, ctx) => ContactNormalization.IdentityValue(v) is { } value
            ? q.Where(c => ctx.Data.Set<ContactPoint>().Any(p => p.ContactId == c.Id && p.IsActive && !p.IsShared && p.NormalizedValue == value))
            : null,
        // Aktif ilişkisinde bu ilişki rolü olan kişiler (ADR-0011).
        ["role"] = (q, v, ctx) => CrmModule.RelationshipRoles.Contains(v)
            ? q.Where(c => ctx.Data.Set<CompanyContact>().Any(l => l.ContactId == c.Id && l.IsActive && l.Roles != null && l.Roles.Contains(v)))
            : null,
    };

    /// <summary>
    /// Kişi görünürlüğü (ADR-0010): firmaya bağlı kişi firmanın sorumlusuna göre, firmasız kişi kendi sorumlusuna göre
    /// kapsamdadır. Tüm kayıtlar kapsamında (<c>owners</c> null) herkes görünür; bu ifade yalnızca kısıtlı kapsam içindir.
    /// </summary>
    internal static Expression<Func<Contact, bool>> VisibleTo(IModuleData data, IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(id => (Guid?)id).ToList();
        var companies = data.Set<Company>();
        var links = data.Set<CompanyContact>();
        return c => links.Any(l => l.ContactId == c.Id && l.IsActive)
            ? links.Any(l => l.ContactId == c.Id && l.IsActive && companies.Any(co => co.Id == l.CompanyId && ids.Contains(co.OwnerId)))
            : ids.Contains(c.OwnerId);
    }

    protected override IQueryable<Contact> ScopeToOwners(IQueryable<Contact> source, IReadOnlySet<Guid> owners) =>
        source.Where(VisibleTo(Context.Data, owners));

    protected override async Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        // Kayıttaki ilişkiler (kayıtlı hal): bağlı firmalardan biri kapsamdaysa görünür.
        if (await Context.Data.Set<Contact>().AsNoTracking().Where(c => c.Id == record.Id).Where(VisibleTo(Context.Data, owners))
                .AnyAsync(cancellationToken))
        {
            return true;
        }

        // Henüz kaydedilmemiş yazma (oluşturma/güncelleme sonrası denetim): birincil firma ya da sorumlu.
        if (record.Values["companyId"] is JsonValue company && company.TryGetValue<string>(out var text) && Guid.TryParse(text, out var companyId))
        {
            var owner = await Context.Data.Set<Company>().AsNoTracking()
                .Where(c => c.Id == companyId).Select(c => c.OwnerId).SingleOrDefaultAsync(cancellationToken);
            return owner is { } ownerId && owners.Contains(ownerId);
        }

        return await base.IsInScopeAsync(record, owners, cancellationToken);
    }

    protected override IQueryable<Contact> Load(IQueryable<Contact> source) => source.Include(c => c.Person);

    protected override IOrderedQueryable<Contact> Order(IQueryable<Contact> source) =>
        source.OrderBy(c => c.Person.LastName).ThenBy(c => c.Person.FirstName);

    // Liste başlıklarına göre sıralama (sort=name, sort=-title ...). Firma adı ilişki üzerinden olduğundan firmaya göre sıralama yoktur.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        ["name", "-name", "title", "-title", "phone", "-phone", "email", "-email"];

    protected override IOrderedQueryable<Contact> Order(IQueryable<Contact> source, string? sort) => sort switch
    {
        "-name" => source.OrderByDescending(c => c.Person.LastName).ThenByDescending(c => c.Person.FirstName),
        "title" => source.OrderBy(c => c.Person.Title == null).ThenBy(c => c.Person.Title).ThenBy(c => c.Person.LastName).ThenBy(c => c.Person.FirstName),
        "-title" => source.OrderBy(c => c.Person.Title == null).ThenByDescending(c => c.Person.Title).ThenBy(c => c.Person.LastName).ThenBy(c => c.Person.FirstName),
        "phone" => source.OrderBy(c => c.Person.Phone == null).ThenBy(c => c.Person.Phone).ThenBy(c => c.Person.LastName).ThenBy(c => c.Person.FirstName),
        "-phone" => source.OrderBy(c => c.Person.Phone == null).ThenByDescending(c => c.Person.Phone).ThenBy(c => c.Person.LastName).ThenBy(c => c.Person.FirstName),
        "email" => source.OrderBy(c => c.Person.Email == null).ThenBy(c => c.Person.Email).ThenBy(c => c.Person.LastName).ThenBy(c => c.Person.FirstName),
        "-email" => source.OrderBy(c => c.Person.Email == null).ThenByDescending(c => c.Person.Email).ThenBy(c => c.Person.LastName).ThenBy(c => c.Person.FirstName),
        _ => Order(source),
    };

    // Ad, soyad ve tüm iletişim noktalarında (ikinci e-posta, ilişkiye özel telefon...) aranır; telefon normalleştirilmiş değerle eşleşir.
    protected override IQueryable<Contact> Search(IQueryable<Contact> source, string term)
    {
        var lower = term.Trim().ToLowerInvariant();
        var phone = ContactNormalization.NormalizePhone(term);
        var points = Context.Data.Set<ContactPoint>();
        return source.Where(c => c.Person.FirstName.Contains(term)
            || c.Person.LastName.Contains(term)
            || (c.Person.Email != null && c.Person.Email.Contains(term))
            || points.Any(p => p.ContactId == c.Id && (p.NormalizedValue.Contains(lower) || (phone != null && p.NormalizedValue == phone))));
    }

    /// <summary>
    /// Yeni kişi "personId" verildiyse o ortak kişiye bağlanır (kişinin zaten bir CRM kişisi varsa doğrulama hatası), yoksa
    /// yeni ortak kişi açılır. E-posta kesin eşleşme sayılmaz; aynı adresli iki kişi olabilir.
    /// </summary>
    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(Contact entity, JsonObject values, CancellationToken cancellationToken)
    {
        if (FieldNamed("personId").Parse(values["personId"]).Value is not Guid personId)
        {
            entity.AttachPerson(new Person());
            return (values, false);
        }

        var person = await Context.Data.Set<Person>().SingleOrDefaultAsync(p => p.Id == personId, cancellationToken)
            ?? throw new RecordValidationException([new RecordFieldError("personId", CrmMessages.Lookup.ContactNotFound)]);
        if (await Context.Data.Set<Contact>().AnyAsync(c => c.PersonId == person.Id, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("personId", CrmMessages.Contact.AlreadyInCrm)]);
        }

        entity.AttachPerson(person);
        return (values, true);
    }

    /// <summary>Kişinin çalıştığı taraf, CRM'deki firmasının tarafıdır; firma verildiğinde (veya kaldırıldığında) eşitlenir.</summary>
    protected override async Task AppliedAsync(Contact entity, JsonObject values, CancellationToken cancellationToken)
    {
        // Eski telefon/e-posta alanları kişinin genel ana noktalarına yansır (ADR-0012).
        await LegacyContactSync.FromContactAsync(Context.Data, entity, cancellationToken);

        // Eski istemciler sorumluyu göndermez (boş); kişi sorumlusuz kalıp kapsamdan düşmesin diye mevcut sorumlu korunur.
        if (entity.OwnerId is null)
        {
            entity.OwnerId = await Context.Data.Set<Contact>().AsNoTracking()
                .Where(c => c.Id == entity.Id).Select(c => c.OwnerId).SingleOrDefaultAsync(cancellationToken);
        }

        if (!values.ContainsKey("companyId"))
        {
            return;
        }

        await EnsureCompanyAccessAsync(entity, cancellationToken);
        await SyncLinksAsync(entity, cancellationToken);
        entity.Person.PartyId = entity.CompanyId is { } companyId
            ? await Context.Data.Set<Company>().Where(c => c.Id == companyId).Select(c => (Guid?)c.PartyId).SingleOrDefaultAsync(cancellationToken)
            : null;
    }

    /// <summary>
    /// Eski API'nin tek firma alanı ilişkilere çevrilir (ADR-0011): önceki birincil firmayla ilişki sonlanır, yeni firmayla
    /// aktif ilişki yoksa açılır; <c>CompanyId</c> yeniden birincil firmaya (en eski aktif ilişki) eşitlenir. Alan değişmediyse
    /// hiçbir şey yapılmaz, böylece ekranın tüm kaydı yeniden göndermesi çok firmalı kişinin ilişkilerini bozmaz.
    /// </summary>
    private async Task SyncLinksAsync(Contact entity, CancellationToken cancellationToken)
    {
        var previous = await Context.Data.Set<Contact>().AsNoTracking()
            .Where(c => c.Id == entity.Id).Select(c => c.CompanyId).SingleOrDefaultAsync(cancellationToken);
        var desired = entity.CompanyId;
        if (previous == desired)
        {
            return;
        }

        var links = Context.Data.Set<CompanyContact>();
        var ended = new List<Guid>();
        if (previous is { } oldCompany)
        {
            foreach (var link in await links.Where(l => l.ContactId == entity.Id && l.CompanyId == oldCompany && l.IsActive).ToListAsync(cancellationToken))
            {
                link.EndDate = CompanyLinks.Today;
                link.IsActive = false;
                link.IsPrimary = false;
                link.Touch();
                ended.Add(link.Id);
            }
        }

        var extra = new List<(Guid, DateOnly, DateTimeOffset)>();
        if (desired is { } newCompany && !await links.AnyAsync(l => l.ContactId == entity.Id && l.CompanyId == newCompany && l.IsActive, cancellationToken))
        {
            var added = new CompanyContact
            {
                CompanyId = newCompany, ContactId = entity.Id, Contact = entity, JobTitle = entity.Person.Title, StartDate = CompanyLinks.Today,
            };
            links.Add(added);
            extra.Add((newCompany, added.StartDate, added.CreatedAt));
        }
        else if (desired is { } existing)
        {
            // Zaten aktif ilişkisi olan firma: mevcut ilişki korunur ve sıralamada onun başlangıcı geçerlidir.
            var start = await links.Where(l => l.ContactId == entity.Id && l.CompanyId == existing && l.IsActive)
                .Select(l => new { l.StartDate, l.CreatedAt }).FirstAsync(cancellationToken);
            extra.Add((existing, start.StartDate, start.CreatedAt));
        }

        entity.CompanyId = await CompanyLinks.PrimaryCompanyAsync(Context.Data, entity.Id, ended, extra, cancellationToken);
    }

    protected override async Task BeforeDeleteAsync(Contact entity, CancellationToken cancellationToken)
    {
        // Kişi silinince ilişkileri de gider (kişiyi silmek bilinçli bir işlemdir; geçmişi korumak için ilişki sonlandırılır).
        Context.Data.Set<ContactPoint>().RemoveRange(
            await Context.Data.Set<ContactPoint>().Where(p => p.ContactId == entity.Id).ToListAsync(cancellationToken));
        Context.Data.Set<CompanyContact>().RemoveRange(
            await Context.Data.Set<CompanyContact>().Where(l => l.ContactId == entity.Id).ToListAsync(cancellationToken));
    }

    /// <summary>
    /// Kişiyi bir firmaya bağlamak için firmayı görme yetkisi gerekir (ADR-0010): firma okuma izni ve firmanın veri kapsamı.
    /// Erişilemeyen firma, var olmayan firmayla aynı cevabı alır. Firma değişmediyse (ör. ekran kaydı yeniden gönderirken)
    /// denetlenmez.
    /// </summary>
    private async Task EnsureCompanyAccessAsync(Contact entity, CancellationToken cancellationToken)
    {
        if (entity.CompanyId is not { } companyId)
        {
            return;
        }

        var stored = await Context.Data.Set<Contact>().AsNoTracking()
            .Where(c => c.Id == entity.Id).Select(c => c.CompanyId).SingleOrDefaultAsync(cancellationToken);
        if (stored == companyId)
        {
            return;
        }

        var owner = await Context.Data.Set<Company>().AsNoTracking()
            .Where(c => c.Id == companyId).Select(c => c.OwnerId).SingleOrDefaultAsync(cancellationToken);
        var scope = await Context.Access.GetOwnersAsync(CrmModule.Entities.Company, RecordScopeOperation.Read, cancellationToken);
        var visible = await Context.Access.CanAsync(CrmModule.Entities.Company, RecordOperation.Read, cancellationToken)
            && (scope is null || (owner is { } ownerId && scope.Contains(ownerId))
                || (await Context.Access.GetSharedIdsAsync(CrmModule.Entities.Company, RecordScopeOperation.Read, cancellationToken)).Contains(companyId));
        if (!visible)
        {
            throw new RecordValidationException([new RecordFieldError("companyId", CrmMessages.Lookup.CompanyNotFound)]);
        }
    }

    protected override SharedEntity SharedOf(Contact entity) => entity.Person;

    protected override JsonObject SharedState(Contact entity) => new()
    {
        ["firstName"] = entity.Person.FirstName, ["lastName"] = entity.Person.LastName, ["title"] = entity.Person.Title,
        ["email"] = entity.Person.Email, ["phone"] = entity.Person.Phone, ["partyId"] = entity.Person.PartyId?.ToString(),
        ["preferredLanguage"] = entity.Person.PreferredLanguage,
    };
}
