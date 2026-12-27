using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>Beyanname durumu kategorisine bağlı kurallar (K14, K18): kod durumun adına değil kategorisine bakar.</summary>
internal static class DeclarationRules
{
    /// <summary>Durum anahtarının kategorisi (tenant'ın listesine göre; pasif durumlar dahil).</summary>
    public static async Task<string?> CategoryAsync(WarehouseStoreContext context, string statusKey, CancellationToken cancellationToken)
    {
        var list = await context.ChoiceLists.GetAsync(WarehouseModule.Lists.DeclarationStatus, cancellationToken);
        return list.Find(statusKey)?.Category;
    }

    public static async Task<bool> IsCancelledAsync(WarehouseStoreContext context, CustomsDeclaration declaration, CancellationToken cancellationToken) =>
        await CategoryAsync(context, declaration.StatusKey, cancellationToken) == WarehouseModule.DeclarationStatusCategories.Cancelled;
}

/// <summary>
/// Beyanname başlığı (K6). Tescil numarası tenant içinde benzersizdir (büyük/küçük harf farkı yok sayılır); biçim ve uzunluk kuralı
/// rejim profilindedir (K7, sonraki adım), burada yalnızca harf, rakam ve <c>- _ . /</c> denetlenir. İthalatçı "ithalatçı / malik",
/// müşavir "gümrük müşaviri" ilişki rolüne sahip olmalıdır (taraf seçilirken ya da değiştirilirken denetlenir). Satırı olan beyanname
/// silinemez.
/// <para>Kayıt kapsamı kişi bazlıdır (ADR-0083): sorumlu (<c>ownerId</c>) kapsamı boru hattının verdiği sahip kümesiyle süzülür. Tescil no ve dış
/// referans tekilliği ile "satırı olan silinemez" kuralı kapsamsızdır. Beyanname paylaşılamaz.</para>
/// </summary>
internal sealed partial class CustomsDeclarationRecordStore(WarehouseStoreContext context)
    : WarehouseRecordStore<CustomsDeclaration>(context), IRecordWriteGuard
{
    public override string EntityKey => WarehouseModule.Entities.CustomsDeclaration;

    public override string? OwnerField => Field.OwnerName;

    public override bool SupportsSharing => false;

    public override Task<bool> IsInOwnerScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        Task.FromResult(Guid.TryParse(record.Values[Field.OwnerName]?.GetValue<string>(), out var owner) && owners.Contains(owner));

    protected override IQueryable<CustomsDeclaration> ScopeToOwners(IQueryable<CustomsDeclaration> source, IReadOnlySet<Guid> owners) =>
        WarehouseOwnerScope.Restrict(source, owners);

    /// <summary>Kayda bağlı dosya ve not yazımı: okunabilen ama güncelleme kapsamı dışındaki beyannameye yazılamaz (ADR-0040).</summary>
    public async Task<ServerMessage?> WriteDeniedAsync(Guid id, CancellationToken cancellationToken) =>
        await Context.Data.Set<CustomsDeclaration>().AsNoTracking().AnyAsync(d => d.Id == id, cancellationToken)
            && !await WarehouseOwnerScope.CanUpdateAsync(Context, id, cancellationToken)
            ? ServerMessages.Record.PermissionDenied
            : null;

    // "ownerId": "me" isteği yapan kullanıcıdır. "open": taslak kategorisindeki beyannameler (kayıt devri); durum anahtarları firmanın listesindendir.
    protected override bool IsContextFilter(string name) => name is Field.OwnerName or "open";

    protected override async Task<IQueryable<CustomsDeclaration>?> ApplyContextFilterAsync(
        IQueryable<CustomsDeclaration> source, string name, string value, CancellationToken cancellationToken)
    {
        if (name == Field.OwnerName)
        {
            Guid? owner = string.Equals(value, "me", StringComparison.OrdinalIgnoreCase) ? Context.CurrentUserId : FilterValue.Id(value);
            return owner is { } ownerId ? source.Where(d => d.OwnerId == ownerId) : null;
        }

        if (FilterValue.Bool(value) is not { } open)
        {
            return null;
        }

        var list = await Context.ChoiceLists.GetAsync(WarehouseModule.Lists.DeclarationStatus, cancellationToken);
        var drafts = list.KeysIn(WarehouseModule.DeclarationStatusCategories.Draft).ToList();
        return open ? source.Where(d => drafts.Contains(d.StatusKey)) : source.Where(d => !drafts.Contains(d.StatusKey));
    }

    protected override string ReadPermission => WarehouseModule.Permissions.DeclarationsRead;

    protected override string WritePermission => WarehouseModule.Permissions.DeclarationsWrite;

    protected override IReadOnlyList<RecordField<CustomsDeclaration>> Fields { get; } =
    [
        Field.Text<CustomsDeclaration>("registrationNo", CustomsDeclaration.RegistrationNoMaxLength, d => d.RegistrationNo, (d, v) => d.RegistrationNo = v!, required: true, upperCase: true),
        Field.Date<CustomsDeclaration>("registrationDate", d => d.RegistrationDate, (d, v) => d.RegistrationDate = v!.Value, required: true),
        Field.Text<CustomsDeclaration>("customsOffice", CustomsDeclaration.OfficeMaxLength, d => d.CustomsOffice, (d, v) => d.CustomsOffice = v),
        Field.ListChoice<CustomsDeclaration>("regimeKey", WarehouseModule.Lists.CustomsRegime, d => d.RegimeKey, (d, v) => d.RegimeKey = v ?? string.Empty),
        Field.ListChoice<CustomsDeclaration>("statusKey", WarehouseModule.Lists.DeclarationStatus, d => d.StatusKey, (d, v) => d.StatusKey = v ?? string.Empty),
        Field.PartyRef<CustomsDeclaration>("importerPartyId", WarehouseMessages.NotFound.Importer, d => d.ImporterPartyId, (d, v) => d.ImporterPartyId = v!.Value, required: true),
        Field.PartyRef<CustomsDeclaration>("brokerPartyId", WarehouseMessages.NotFound.Broker, d => d.BrokerPartyId, (d, v) => d.BrokerPartyId = v),
        Field.Text<CustomsDeclaration>("externalReference", CustomsDeclaration.ExternalReferenceMaxLength, d => d.ExternalReference, (d, v) => d.ExternalReference = v),
        Field.Text<CustomsDeclaration>("description", CustomsDeclaration.DescriptionMaxLength, d => d.Description, (d, v) => d.Description = v),
        Field.Owner<CustomsDeclaration>(d => d.OwnerId, (d, v) => d.OwnerId = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<CustomsDeclaration>> Filters { get; } = new Dictionary<string, RecordFilter<CustomsDeclaration>>
    {
        // Firma silme/birleştirme koruması bu iki süzgeçle kullanım sayar (SharedRecordReferences).
        ["importerPartyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(d => d.ImporterPartyId == id) : null,
        ["brokerPartyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(d => d.BrokerPartyId == id) : null,
        ["statusKey"] = (q, v) => ChoiceValueKeys.IsValid(v) ? q.Where(d => d.StatusKey == v) : null,
        ["regimeKey"] = (q, v) => ChoiceValueKeys.IsValid(v) ? q.Where(d => d.RegimeKey == v) : null,
        // Tescil tarihi aralığı (yyyy-AA-gg, uçlar dahil).
        ["registeredFrom"] = (q, v) => ParseDay(v) is { } day ? q.Where(d => d.RegistrationDate >= day) : null,
        // Müşteri zaman çizelgesi sayfalaması (ADR-0053): bu andan önce oluşturulanlar.
        ["createdBefore"] = (q, v) => FilterValue.Time(v) is { } time ? q.Where(d => d.CreatedAt < time) : null,
        ["registeredTo"] = (q, v) => ParseDay(v) is { } day ? q.Where(d => d.RegistrationDate <= day) : null,
    };

    protected override IOrderedQueryable<CustomsDeclaration> Order(IQueryable<CustomsDeclaration> source) =>
        source.OrderByDescending(d => d.RegistrationDate).ThenBy(d => d.RegistrationNo);

    // Liste başlıklarına göre sıralama. Taraflar firma adına göre sıralanmaz: firma görünürlüğü (CRM kapsamı) sıralamayla dolanılmasın.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        WithDescending("registrationNo", "registrationDate", "customsOffice", "regimeKey", "statusKey", "createdAt");

    protected override IOrderedQueryable<CustomsDeclaration> Order(IQueryable<CustomsDeclaration> source, string? sort)
    {
        var desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "registrationNo" => By(source, d => d.RegistrationNo, desc),
            "registrationDate" => By(source, d => d.RegistrationDate, desc).ThenBy(d => d.RegistrationNo),
            "customsOffice" => ByNullsLast(source, d => d.CustomsOffice, desc).ThenBy(d => d.RegistrationNo),
            "regimeKey" => By(source, d => d.RegimeKey, desc).ThenBy(d => d.RegistrationNo),
            "statusKey" => By(source, d => d.StatusKey, desc).ThenBy(d => d.RegistrationNo),
            "createdAt" => By(source, d => d.CreatedAt, desc).ThenBy(d => d.RegistrationNo),
            _ => Order(source),
        };
    }

    // Firma adıyla arama yok: firma görünürlüğü (CRM kapsamı) bu ekrandan dolanılmasın; firma süzgeçleri seçim kutusuyla yapılır.
    protected override IQueryable<CustomsDeclaration> Search(IQueryable<CustomsDeclaration> source, string term) =>
        source.Where(d => d.RegistrationNo.Contains(term)
            || (d.ExternalReference != null && d.ExternalReference.Contains(term))
            || (d.CustomsOffice != null && d.CustomsOffice.Contains(term)));

    protected override async Task AppliedAsync(CustomsDeclaration entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();

        if (!RegistrationNoPattern().IsMatch(entity.RegistrationNo))
        {
            errors.Add(new RecordFieldError("registrationNo", WarehouseMessages.Declaration.RegistrationNoPattern));
        }
        else if (await Context.Data.Set<CustomsDeclaration>().AsNoTracking()
            .AnyAsync(d => d.RegistrationNo == entity.RegistrationNo && d.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("registrationNo", WarehouseMessages.Declaration.RegistrationNoTaken));
        }

        if (entity.ExternalReference is { } reference
            && await Context.Data.Set<CustomsDeclaration>().AsNoTracking()
                .AnyAsync(d => d.ExternalReference == reference && d.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("externalReference", WarehouseMessages.Declaration.ExternalReferenceTaken));
        }

        if (entity.BrokerPartyId == entity.ImporterPartyId)
        {
            errors.Add(new RecordFieldError("brokerPartyId", WarehouseMessages.Party.SameParty));
        }

        var stored = isNew
            ? null
            : await Context.Data.Set<CustomsDeclaration>().AsNoTracking().Where(d => d.Id == entity.Id)
                .Select(d => new { d.ImporterPartyId, d.BrokerPartyId, d.RegistrationNo, d.RegimeKey }).SingleOrDefaultAsync(cancellationToken);

        // Rejim bir profile bağlıysa tescil no profilin kuralına göre denetlenir (K7, K16). Yalnızca numara ya da rejim değiştiğinde çalışır: sonradan
        // sıkılaşan kural, eski bir beyannamenin başka alanlarının düzenlenmesini engellemez. Uyarı düzeyi kaydı engellemez (arayüz gösterir).
        if (errors.All(e => e.Field != "registrationNo") && (stored is null || stored.RegistrationNo != entity.RegistrationNo || stored.RegimeKey != entity.RegimeKey))
        {
            var check = await new RegistrationNoCheck(Context).CheckAsync(entity.RegimeKey, entity.RegistrationNo, cancellationToken);
            if (check.HasRule && check.Violations.Count > 0 && check.Enforcement == nameof(Modulix.Modules.Warehouse.Contracts.Customs.RuleEnforcement.Block))
            {
                errors.Add(new RecordFieldError("registrationNo", WarehouseMessages.Declaration.RegistrationNoRule(string.Join(" ", check.Violations), check.ProfileName, check.VersionNumber)));
            }
        }

        // Rol, taraf ilk seçildiğinde ya da değiştirildiğinde denetlenir; firmadan rol sonradan kalksa da eski beyanname bozulmaz.
        if (errors.Count == 0)
        {
            if (stored is null || stored.ImporterPartyId != entity.ImporterPartyId)
            {
                await CheckRoleAsync(entity.ImporterPartyId, WarehouseModule.RelationshipRoles.Importer, "importerPartyId",
                    WarehouseMessages.Party.ImporterRole, errors, cancellationToken);
            }

            if (entity.BrokerPartyId is { } broker && (stored is null || stored.BrokerPartyId != broker))
            {
                await CheckRoleAsync(broker, WarehouseModule.RelationshipRoles.Broker, "brokerPartyId",
                    WarehouseMessages.Party.BrokerRole, errors, cancellationToken);
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task BeforeDeleteAsync(CustomsDeclaration entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<CustomsDeclarationLine>().AsNoTracking().AnyAsync(l => l.DeclarationId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(WarehouseMessages.Declaration.HasLines);
        }
    }

    private async Task CheckRoleAsync(Guid partyId, string role, string field, ServerMessage message, List<RecordFieldError> errors, CancellationToken cancellationToken)
    {
        var stored = await Context.Data.Set<Party>().AsNoTracking()
            .Where(p => p.Id == partyId).Select(p => p.RelationshipRoles).SingleOrDefaultAsync(cancellationToken);
        if (!(stored ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(role))
        {
            errors.Add(new RecordFieldError(field, message));
        }
    }

    private static DateOnly? ParseDay(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9\-_./]*$")]
    private static partial Regex RegistrationNoPattern();
}
