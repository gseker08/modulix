using Modulix.Core.Contracts.Customization;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Core.Sectors;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Records;

/// <summary>
/// Ortak kayıtların depoları (ADR-0006): "core.party" ve "core.person". Okuma ve yazma izni, ortak kaydı kullanan
/// modüllerin bildirdiği izinlerden biridir (<see cref="ModuleCatalog.SharedAccessTo"/>). Ortak kayıt, modüllerin
/// bildirdiği bir alan ona başvuruyorsa silinemez (<see cref="ModuleCatalog.SharedReferencesTo"/>).
/// Modül uzantıları (ör. CRM firması) ortak alanları kendi depolarından, navigation üzerinden yazar.
/// </summary>
internal abstract class SharedRecordStore<TEntity>(ModulixDbContext db, ModuleCatalog catalog, IServiceProvider services) : IRecordStore
    where TEntity : SharedEntity, new()
{
    private Dictionary<string, SharedField<TEntity>>? fieldsByName;

    /// <summary>Türeyen depoların isteğe bağlı servisleri çözdüğü sağlayıcı.</summary>
    protected IServiceProvider Services => services;

    public abstract string EntityKey { get; }

    /// <summary>Çekirdeğin kayıt türü: her tenant için açıktır, erişimi izinler belirler.</summary>
    public string FeatureKey => EntityKey;

    protected abstract IReadOnlyList<SharedField<TEntity>> Fields { get; }

    /// <summary>Listede kullanılabilen filtreler; değer geçersizse null döner.</summary>
    protected abstract IReadOnlyDictionary<string, Func<IQueryable<TEntity>, string, IQueryable<TEntity>?>> Filters { get; }

    protected DbSet<TEntity> Set => db.Set<TEntity>();

    protected ModulixDbContext Db => db;

    private Dictionary<string, SharedField<TEntity>> FieldsByName =>
        fieldsByName ??= Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);

    public IReadOnlyList<string> AnyPermissionFor(RecordOperation operation)
    {
        var access = catalog.SharedAccessTo(EntityKey);
        return operation == RecordOperation.Read
            ? [.. access.Select(a => a.ReadPermission).Distinct(StringComparer.Ordinal)]
            : [.. access.Select(a => a.WritePermission).OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    public IReadOnlyList<RecordFieldError> Validate(RecordOperation operation, JsonObject values)
    {
        var errors = new List<RecordFieldError>();
        foreach (var (name, node) in values)
        {
            if (!FieldsByName.TryGetValue(name, out var field))
            {
                errors.Add(new RecordFieldError(name, ServerMessages.Validation.UnknownField));
            }
            else if (field.Parse(node).Error is { } error)
            {
                errors.Add(new RecordFieldError(name, error));
            }
        }

        if (operation == RecordOperation.Create)
        {
            errors.AddRange(Fields
                .Where(f => f.Required && !values.ContainsKey(f.Name))
                .Select(f => new RecordFieldError(f.Name, ServerMessages.Validation.Required)));
        }

        return errors;
    }

    public async Task<RecordData?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var entity = await (await VisibleAsync(Set.AsNoTracking(), cancellationToken)).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        return entity is null ? null : (await RedactAsync([ToData(entity)], cancellationToken))[0];
    }

    public async Task<RecordPage> QueryAsync(RecordQuery query, CancellationToken cancellationToken)
    {
        // Kapsam dışı kayıtları gizleyen rollerde (ADR-0026 K8) bu kayıtlar liste, sayım, arama ve süzgeçten önce elenir.
        IQueryable<TEntity> source = await VisibleAsync(Set.AsNoTracking(), cancellationToken);
        var errors = new List<RecordFieldError>();
        foreach (var (name, value) in query.Filters ?? new Dictionary<string, string>())
        {
            if (!Filters.TryGetValue(name, out var filter))
            {
                errors.Add(new RecordFieldError(name, ServerMessages.Validation.UnknownFilter));
            }
            else if (filter(source, value) is { } filtered)
            {
                source = filtered;
            }
            else
            {
                errors.Add(new RecordFieldError(name, ServerMessages.Validation.InvalidFilterValue));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        if (query.Search is { } term)
        {
            source = Search(source, term);
        }

        var total = await source.CountAsync(cancellationToken);
        var items = await Order(source)
            .ThenBy(e => e.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        return new RecordPage(await RedactAsync([.. items.Select(ToData)], cancellationToken), query.Page, query.PageSize, total);
    }

    public async Task<RecordData> CreateAsync(JsonObject values, CancellationToken cancellationToken)
    {
        var entity = new TEntity();
        await ApplyAsync(entity, values, cancellationToken);
        Set.Add(entity);
        return ToData(entity);
    }

    public async Task<RecordData?> UpdateAsync(Guid id, JsonObject values, long? expectedVersion, CancellationToken cancellationToken)
    {
        var entity = await (await VisibleAsync(Set, cancellationToken)).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null || await IsRestrictedAsync(id, cancellationToken))
        {
            return null;
        }

        EnsureVersion(entity, expectedVersion);
        var before = ToData(entity).Values;
        await ApplyAsync(entity, values, cancellationToken);
        if (!JsonNode.DeepEquals(before, ToData(entity).Values))
        {
            entity.Touch();
        }

        return ToData(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, long? expectedVersion, CancellationToken cancellationToken)
    {
        var entity = await (await VisibleAsync(Set, cancellationToken)).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null || await IsRestrictedAsync(id, cancellationToken))
        {
            return false;
        }

        EnsureVersion(entity, expectedVersion);
        if (await UsagesAsync(id, cancellationToken) is { Count: > 0 } usages)
        {
            throw new RecordConflictException(
                "Bu kayıt kullanıldığı için silinemez: " + string.Join(", ", usages.Select(u => $"{u.Count} {u.Label}")) + ".");
        }

        Set.Remove(entity);
        return true;
    }

    /// <summary>Kaydın modüllerde nerede kullanıldığı: bildirilmiş her referans alanı için kayıt sayısı (sıfırlar hariç).</summary>
    private async Task<List<(string Label, int Count)>> UsagesAsync(Guid id, CancellationToken cancellationToken)
    {
        // Kayıt deposu listesi bu depoyu da içerdiği için yapıcıda değil, burada alınır.
        var stores = services.GetRequiredService<IRecordStoreRegistry>();
        var usages = new List<(string Label, int Count)>();
        foreach (var reference in catalog.SharedReferencesTo(EntityKey))
        {
            if (!reference.BlocksDelete || stores.Find(reference.EntityKey) is not { } store)
            {
                continue;
            }

            var filters = new Dictionary<string, string> { [reference.Field] = id.ToString() };
            var page = await store.QueryAsync(new RecordQuery(reference.EntityKey, PageSize: 1, Filters: filters), cancellationToken);
            if (page.TotalCount > 0)
            {
                usages.Add((reference.Label, page.TotalCount));
            }
        }

        return usages;
    }

    protected abstract IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source);

    protected abstract IQueryable<TEntity> Search(IQueryable<TEntity> source, string term);

    /// <summary>Alanlar yazıldıktan sonra veriye bağlı kurallar (ör. tekil vergi numarası); geçmezse <see cref="RecordValidationException"/>.</summary>
    protected virtual Task CheckAsync(TEntity entity, CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task ApplyAsync(TEntity entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        foreach (var (name, node) in values)
        {
            var field = FieldsByName[name];
            var value = field.Parse(node).Value;
            if (field.Exists is { } exists && value is Guid id && !await exists(db, id, cancellationToken))
            {
                // Başka tenant'ın kaydı da "bulunamadı" sayılır; varlığı belli edilmez.
                errors.Add(new RecordFieldError(name, field.NotFoundMessage ?? "Kayıt bulunamadı."));
                continue;
            }

            field.Write(entity, value);
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        await CheckAsync(entity, cancellationToken);
    }

    /// <summary>Kapsam kısıtlı kayıtta asgari kimlik olarak kalan alanlar (seçim için); geri kalanı boşaltılır (ADR-0010).</summary>
    protected abstract IReadOnlySet<string> IdentityFields { get; }

    private async Task<bool> IsRestrictedAsync(Guid id, CancellationToken cancellationToken) =>
        (await RestrictedAsync([id], cancellationToken)).Contains(id);

    /// <summary>
    /// Çağıranın rolleri kapsam dışı ortak kayıtları gizliyorsa (ADR-0026 K8) o kayıtları sorgudan eler; her modülün bildirdiği
    /// gizli kümeler birlikte uygulanır. Gizleme yoksa sorgu değişmez. Gizli kayıt yok sayılır: tekil okuma, güncelleme ve
    /// silme "bulunamadı" döner, kimlik ve ad belli edilmez.
    /// </summary>
    protected async Task<IQueryable<TEntity>> VisibleAsync(IQueryable<TEntity> source, CancellationToken cancellationToken)
    {
        foreach (var visibility in services.GetServices<ISharedRecordVisibility>())
        {
            if (await visibility.HiddenAsync(EntityKey, cancellationToken) is { } hidden)
            {
                source = source.Where(e => !hidden.Contains(e.Id));
            }
        }

        return source;
    }

    /// <summary>Çağıranın rolleri kapsam dışı ortak kayıtları gizliyor mu (herhangi bir modül gizli küme bildiriyor mu)?</summary>
    protected async Task<bool> HidesOutOfScopeAsync(CancellationToken cancellationToken)
    {
        foreach (var visibility in services.GetServices<ISharedRecordVisibility>())
        {
            if (await visibility.HiddenAsync(EntityKey, cancellationToken) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<IReadOnlySet<Guid>> RestrictedAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var restricted = new HashSet<Guid>();
        if (ids.Count == 0)
        {
            return restricted;
        }

        foreach (var visibility in services.GetServices<ISharedRecordVisibility>())
        {
            restricted.UnionWith(await visibility.RestrictedAsync(EntityKey, ids, cancellationToken));
        }

        return restricted;
    }

    private async Task<IReadOnlyList<RecordData>> RedactAsync(IReadOnlyList<RecordData> items, CancellationToken cancellationToken)
    {
        var restricted = await RestrictedAsync([.. items.Select(i => i.Id)], cancellationToken);
        if (restricted.Count == 0)
        {
            return items;
        }

        return [.. items.Select(item =>
        {
            if (!restricted.Contains(item.Id))
            {
                return item;
            }

            var values = new JsonObject();
            foreach (var (name, node) in item.Values)
            {
                values[name] = IdentityFields.Contains(name) ? node?.DeepClone() : null;
            }

            return item with { Values = values };
        })];
    }

    private RecordData ToData(TEntity entity)
    {
        var values = new JsonObject();
        foreach (var field in Fields)
        {
            values[field.Name] = field.Read(entity);
        }

        return new RecordData(EntityKey, entity.Id, entity.Version, values);
    }

    private static void EnsureVersion(TEntity entity, long? expectedVersion)
    {
        if (expectedVersion is { } expected && expected != entity.Version)
        {
            throw new RecordConflictException(
                $"Kayıt siz düzenlerken değişti (beklenen sürüm {expected}, güncel sürüm {entity.Version}). Güncel halini alıp tekrar deneyin.");
        }
    }
}

/// <summary>Taraf (firma): müşteri, tedarikçi, taşıyıcı... Vergi numarası tenant içinde tekildir.</summary>
internal sealed class PartyRecordStore(ModulixDbContext db, ModuleCatalog catalog, IServiceProvider services)
    : SharedRecordStore<Party>(db, catalog, services)
{
    public override string EntityKey => SharedEntities.Party;

    protected override IReadOnlySet<string> IdentityFields { get; } = new HashSet<string> { "kind", "name", "taxNumber" };

    protected override IReadOnlyList<SharedField<Party>> Fields { get; } =
    [
        SharedField.Kind<Party>("kind", p => p.Kind, (p, v) => p.Kind = v),
        SharedField.Text<Party>("name", Party.NameMaxLength, p => p.Name, (p, v) => p.Name = v!, required: true),
        SharedField.Text<Party>("taxOffice", Party.TaxOfficeMaxLength, p => p.TaxOffice, (p, v) => p.TaxOffice = v),
        SharedField.Text<Party>("taxNumber", Party.TaxNumberMaxLength, p => p.TaxNumber, (p, v) => p.TaxNumber = v),
        SharedField.Text<Party>("phone", Party.PhoneMaxLength, p => p.Phone, (p, v) => p.Phone = v),
        SharedField.Email<Party>("email", Party.EmailMaxLength, p => p.Email, (p, v) => p.Email = v),
        SharedField.Text<Party>("website", Party.WebsiteMaxLength, p => p.Website, (p, v) => p.Website = v),
        SharedField.Text<Party>("city", Party.CityMaxLength, p => p.City, (p, v) => p.City = v),
        SharedField.Text<Party>("address", Party.AddressMaxLength, p => p.Address, (p, v) => p.Address = v),
        SharedField.Text<Party>("industryCode", Party.IndustryCodeMaxLength, p => p.IndustryCode, (p, v) => p.IndustryCode = v),
        SharedField.CodeList<Party>("relationshipRoles", p => p.RelationshipRoles, (p, v) => p.RelationshipRoles = v),
        SharedField.CodeList<Party>("customerSectors", p => p.CustomerSectors, (p, v) => p.CustomerSectors = v),
        SharedField.CodeList<Party>("serviceNeeds", p => p.ServiceNeeds, (p, v) => p.ServiceNeeds = v),
        SharedField.Language<Party>("preferredLanguage", p => p.PreferredLanguage, (p, v) => p.PreferredLanguage = v),
    ];

    /// <summary>"taxNumber": aynı numaralı taraf (oluşturmadan önce mevcut kaydı bulmak için).</summary>
    protected override IReadOnlyDictionary<string, Func<IQueryable<Party>, string, IQueryable<Party>?>> Filters { get; } =
        new Dictionary<string, Func<IQueryable<Party>, string, IQueryable<Party>?>>
        {
            ["taxNumber"] = (q, v) => v.Trim() is { Length: > 0 and <= Party.TaxNumberMaxLength } number ? q.Where(p => p.TaxNumber == number) : null,
            // "relationshipRole": o ilişki rolüne sahip taraflar (rol kodları virgülle saklanır; ör. ithalatçı seçimi).
            ["relationshipRole"] = (q, v) => v.Trim() is { Length: > 0 } role && ActivityTreeRules.IsValidCode(role)
                ? q.Where(p => p.RelationshipRoles != null && ("," + p.RelationshipRoles + ",").Contains("," + role + ","))
                : null,
        };

    protected override IOrderedQueryable<Party> Order(IQueryable<Party> source) => source.OrderBy(p => p.Name);

    protected override IQueryable<Party> Search(IQueryable<Party> source, string term) =>
        source.Where(p => p.Name.Contains(term)
            || (p.TaxNumber != null && p.TaxNumber.Contains(term))
            || (p.Email != null && p.Email.Contains(term))
            || (p.Phone != null && p.Phone.Contains(term))
            || (p.City != null && p.City.Contains(term)));

    protected override async Task CheckAsync(Party entity, CancellationToken cancellationToken)
    {
        // İlişki rolü ve faaliyet kodları katalogda bulunmalı (pasife alınmış kod kayıtta kalabilir, yeni bilinmeyen kod girilemez).
        var unknown = new List<RecordFieldError>();
        var roles = PartyRelationshipRules.Split(entity.RelationshipRoles);
        if (roles.Count > 0)
        {
            var known = await Db.RelationshipRoles.AsNoTracking().Where(r => roles.Contains(r.Code)).Select(r => r.Code).ToListAsync(cancellationToken);
            AddUnknown(unknown, "relationshipRoles", roles, known, ServerMessages.Shared.RoleUnknown);
        }

        // Sektör (ADR-0043) sektör kataloğundan bir kod olmalı; pasife alınmış kod yalnızca kayıtta zaten varsa kalabilir.
        if (entity.IndustryCode is { } industryCode)
        {
            var industry = await Db.Industries.AsNoTracking().Where(i => i.Code == industryCode).Select(i => new { i.IsActive }).SingleOrDefaultAsync(cancellationToken);
            var unchanged = industry is not null
                && await Set.AsNoTracking().AnyAsync(p => p.Id == entity.Id && p.IndustryCode == industryCode, cancellationToken);
            if (industry is null)
            {
                unknown.Add(new RecordFieldError("industryCode", ServerMessages.Shared.IndustryUnknown));
            }
            else if (!industry.IsActive && !unchanged)
            {
                unknown.Add(new RecordFieldError("industryCode", ServerMessages.Shared.IndustryRetired));
            }
        }

        foreach (var (field, stored) in new[] { ("customerSectors", entity.CustomerSectors), ("serviceNeeds", entity.ServiceNeeds) })
        {
            var codes = PartyRelationshipRules.Split(stored);
            if (codes.Count > 0)
            {
                var nodes = await Db.ActivityNodes.AsNoTracking().Where(n => codes.Contains(n.Code)).Select(n => new { n.Code, n.Kind }).ToListAsync(cancellationToken);
                AddUnknown(unknown, field, codes, nodes.Select(n => n.Code).ToList(), ServerMessages.Shared.ActivityUnknown);

                // Hizmet ihtiyacı alınan/verilen bir hizmettir: sektör ya da grup değil, yalnızca faaliyet düğümü seçilir.
                // Müşteri sektörü her düzeyden olabilir (geniş "Lojistik" de, dar bir faaliyet de).
                var notActivities = field == "serviceNeeds" ? nodes.Where(n => n.Kind != ActivityNodeKind.Activity).Select(n => n.Code).Order().ToList() : [];
                if (notActivities.Count > 0)
                {
                    unknown.Add(new RecordFieldError(field, ServerMessages.Shared.NeedNotActivity(string.Join(", ", notActivities))));
                }
            }
        }

        if (unknown.Count > 0)
        {
            throw new RecordValidationException(unknown);
        }

        if (entity.TaxNumber is { } number
            && await Set.AnyAsync(p => p.TaxNumber == number && p.Id != entity.Id, cancellationToken))
        {
            // Kayıt kapsam dışında olabilir (ADR-0026 K9): ileti kaydın kimliğini, adını ya da sahibini içermez ve kayıt görünse de
            // görünmese de aynıdır; kapsam dışı kayıtları gizleyen rollerde yetkiliye başvuru yönlendirmesi eklenir.
            throw new RecordValidationException([new RecordFieldError("taxNumber", await TaxNumberTakenMessageAsync(cancellationToken))]);
        }
    }

    private static void AddUnknown(List<RecordFieldError> errors, string field, IReadOnlyList<string> wanted, IReadOnlyCollection<string> known, Func<string, ServerMessage> message)
    {
        var missing = wanted.Except(known, StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            errors.Add(new RecordFieldError(field, message(string.Join(", ", missing))));
        }
    }

    internal const string TaxNumberTaken ="Bu vergi numarasıyla kayıtlı bir firma var.";

    /// <summary>Gizleme açıksa kaydı göremeyen kişiye ne yapacağını söyler; kaydın görünür olup olmadığı belli edilmez.</summary>
    private async Task<string> TaxNumberTakenMessageAsync(CancellationToken cancellationToken) =>
        await HidesOutOfScopeAsync(cancellationToken)
            ? TaxNumberTaken + " Kaydı göremiyorsanız yetkili (merkez) kullanıcıya başvurun."
            : TaxNumberTaken;
}

/// <summary>Kişi: müşteri yetkilisi, çalışan, sürücü...</summary>
internal sealed class PersonRecordStore(ModulixDbContext db, ModuleCatalog catalog, IServiceProvider services)
    : SharedRecordStore<Person>(db, catalog, services), IReferenceMover
{
    /// <summary>Kişinin çalıştığı taraf başka bir tarafa birleştirilince kişiler yeni tarafa bağlanır (ADR-0013).</summary>
    public async Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        var people = await Referencing(field, fromId).ToListAsync(cancellationToken);
        foreach (var person in people)
        {
            person.PartyId = toId;
            person.Touch();
        }

        return people.Count;
    }

    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    // Kapsam gizlemesi (VisibleAsync) uygulanmaz: tenant'ın bütün kişileri taşınır.
    private IQueryable<Person> Referencing(string field, Guid partyId) =>
        field == "partyId" ? Set.Where(p => p.PartyId == partyId) : throw new NotSupportedException($"core.person.{field} taşınamaz.");

    public override string EntityKey => SharedEntities.Person;

    protected override IReadOnlySet<string> IdentityFields { get; } = new HashSet<string> { "firstName", "lastName" };

    protected override IReadOnlyList<SharedField<Person>> Fields { get; } =
    [
        SharedField.Text<Person>("firstName", Person.NameMaxLength, p => p.FirstName, (p, v) => p.FirstName = v!, required: true),
        SharedField.Text<Person>("lastName", Person.NameMaxLength, p => p.LastName, (p, v) => p.LastName = v!, required: true),
        SharedField.Email<Person>("email", Person.EmailMaxLength, p => p.Email, (p, v) => p.Email = v),
        SharedField.Text<Person>("phone", Person.PhoneMaxLength, p => p.Phone, (p, v) => p.Phone = v),
        SharedField.Text<Person>("title", Person.TitleMaxLength, p => p.Title, (p, v) => p.Title = v),
        SharedField.PartyReference<Person>("partyId", p => p.PartyId, (p, v) => p.PartyId = v),
        SharedField.Language<Person>("preferredLanguage", p => p.PreferredLanguage, (p, v) => p.PreferredLanguage = v),
    ];

    protected override IReadOnlyDictionary<string, Func<IQueryable<Person>, string, IQueryable<Person>?>> Filters { get; } =
        new Dictionary<string, Func<IQueryable<Person>, string, IQueryable<Person>?>>
        {
            ["partyId"] = (q, v) => Guid.TryParse(v, out var id) && id != Guid.Empty ? q.Where(p => p.PartyId == id) : null,
            ["email"] = (q, v) => v.Trim() is { Length: > 0 and <= Person.EmailMaxLength } email ? q.Where(p => p.Email == email) : null,
        };

    protected override IOrderedQueryable<Person> Order(IQueryable<Person> source) =>
        source.OrderBy(p => p.LastName).ThenBy(p => p.FirstName);

    protected override IQueryable<Person> Search(IQueryable<Person> source, string term) =>
        source.Where(p => p.FirstName.Contains(term)
            || p.LastName.Contains(term)
            || (p.Email != null && p.Email.Contains(term))
            || (p.Phone != null && p.Phone.Contains(term)));
}

/// <summary>
/// Firmanın ilişki rolündeki durumu (ADR-0029 K9): firma + rol başına tek kayıt. Firma ve rol kayıt açılırken verilir, sonra
/// değişmez; durum, tarihler ve not güncellenir. Kapsam dışı firmanın kayıtları firmayla aynı kurala uyar (CRM görünürlüğü).
/// </summary>
internal sealed class PartyRelationshipRecordStore(ModulixDbContext db, ModuleCatalog catalog, IServiceProvider services)
    : SharedRecordStore<PartyRelationship>(db, catalog, services)
{
    public override string EntityKey => SharedEntities.PartyRelationship;

    protected override IReadOnlySet<string> IdentityFields { get; } = new HashSet<string> { "partyId", "roleCode" };

    protected override IReadOnlyList<SharedField<PartyRelationship>> Fields { get; } =
    [
        SharedField.PartyReference<PartyRelationship>("partyId", r => r.PartyId, (r, v) => r.PartyId = v ?? Guid.Empty, required: true),
        SharedField.Text<PartyRelationship>("roleCode", PartyRelationship.RoleCodeMaxLength, r => r.RoleCode, (r, v) => r.RoleCode = v!, required: true),
        SharedField.Status<PartyRelationship>("status", r => r.Status, (r, v) => r.Status = v),
        SharedField.Date<PartyRelationship>("startDate", r => r.StartDate, (r, v) => r.StartDate = v),
        SharedField.Date<PartyRelationship>("endDate", r => r.EndDate, (r, v) => r.EndDate = v),
        SharedField.Text<PartyRelationship>("notes", PartyRelationship.NotesMaxLength, r => r.Notes, (r, v) => r.Notes = v),
    ];

    protected override IReadOnlyDictionary<string, Func<IQueryable<PartyRelationship>, string, IQueryable<PartyRelationship>?>> Filters { get; } =
        new Dictionary<string, Func<IQueryable<PartyRelationship>, string, IQueryable<PartyRelationship>?>>
        {
            ["partyId"] = (q, v) => Guid.TryParse(v, out var id) && id != Guid.Empty ? q.Where(r => r.PartyId == id) : null,
            ["roleCode"] = (q, v) => v.Trim() is { Length: > 0 and <= PartyRelationship.RoleCodeMaxLength } code ? q.Where(r => r.RoleCode == code) : null,
            ["status"] = (q, v) => Enum.TryParse<PartyRelationshipStatus>(v, ignoreCase: false, out var status) && Enum.IsDefined(status) && !char.IsDigit(v[0])
                ? q.Where(r => r.Status == status)
                : null,
        };

    protected override IOrderedQueryable<PartyRelationship> Order(IQueryable<PartyRelationship> source) => source.OrderBy(r => r.RoleCode);

    protected override IQueryable<PartyRelationship> Search(IQueryable<PartyRelationship> source, string term) =>
        source.Where(r => r.RoleCode.Contains(term) || (r.Notes != null && r.Notes.Contains(term)));

    protected override async Task CheckAsync(PartyRelationship entity, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        var entry = Db.Entry(entity);
        if (entry.State != EntityState.Added
            && (entry.Property(r => r.PartyId).IsModified || entry.Property(r => r.RoleCode).IsModified))
        {
            errors.Add(new RecordFieldError(entry.Property(r => r.PartyId).IsModified ? "partyId" : "roleCode", ServerMessages.Shared.RelationshipImmutable));
        }
        else if (!await Db.RelationshipRoles.AsNoTracking().AnyAsync(r => r.Code == entity.RoleCode, cancellationToken))
        {
            errors.Add(new RecordFieldError("roleCode", ServerMessages.Shared.RoleUnknown(entity.RoleCode)));
        }
        else if (await Set.AnyAsync(r => r.PartyId == entity.PartyId && r.RoleCode == entity.RoleCode && r.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("roleCode", ServerMessages.Shared.RelationshipExists));
        }

        if (entity.StartDate is { } start && entity.EndDate is { } end && end < start)
        {
            errors.Add(new RecordFieldError("endDate", ServerMessages.Shared.EndBeforeStartDate));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }
}

/// <summary>Ortak kayıt alanı: JSON'daki teknik adı, doğrulaması ve entity'ye nasıl okunup yazıldığı.</summary>
internal sealed class SharedField<TEntity>(
    string name,
    bool required,
    Func<JsonNode, (object? Value, ServerMessage? Error)> parse,
    Func<TEntity, JsonNode?> read,
    Action<TEntity, object?> write)
{
    public string Name => name;

    /// <summary>Oluştururken verilmesi zorunlu; boş bırakılamaz.</summary>
    public bool Required => required;

    /// <summary>Bağlı kayıt alanıysa, aktif tenant'ta var olup olmadığını denetler.</summary>
    public Func<ModulixDbContext, Guid, CancellationToken, Task<bool>>? Exists { get; init; }

    public string? NotFoundMessage { get; init; }

    public (object? Value, ServerMessage? Error) Parse(JsonNode? node)
    {
        // Boş metin de boş değer sayılır.
        if (node is null || (node.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(node.GetValue<string>())))
        {
            return required ? (null, ServerMessages.Validation.Required) : (null, null);
        }

        return parse(node);
    }

    public JsonNode? Read(TEntity entity) => read(entity);

    public void Write(TEntity entity, object? value) => write(entity, value);
}

/// <summary>Alan türleri; biçimler CRM kayıt alanlarıyla aynıdır.</summary>
internal static class SharedField
{
    public static SharedField<T> Text<T>(string name, int maxLength, Func<T, string?> get, Action<T, string?> set, bool required = false) =>
        new(name, required, node => ParseText(node, maxLength), e => get(e), (e, v) => set(e, (string?)v));

    /// <summary>Kod listesi (JSON metin dizisi): tekrarsız, sıralı, tek sütunda virgülle saklanır (<see cref="PartyRelationshipRules"/>).</summary>
    public static SharedField<T> CodeList<T>(string name, Func<T, string?> get, Action<T, string?> set) =>
        new(name, required: false,
            node =>
            {
                if (node is not JsonArray array || array.Any(i => i is not JsonValue v || v.GetValueKind() != JsonValueKind.String))
                {
                    return (null, ServerMessages.Validation.TextList);
                }

                var (codes, error) = PartyRelationshipRules.Normalize(array.Select(i => i!.GetValue<string>()));
                return error is null ? (PartyRelationshipRules.Join(codes), null) : (null, error);
            },
            e => new JsonArray([.. PartyRelationshipRules.Split(get(e)).Select(c => (JsonNode?)JsonValue.Create(c))]),
            (e, v) => set(e, (string?)v));

    /// <summary>Tarih (yyyy-AA-gg); boş değer tarihi temizler.</summary>
    public static SharedField<T> Date<T>(string name, Func<T, DateOnly?> get, Action<T, DateOnly?> set) =>
        new(name, required: false,
            node => node.GetValueKind() == JsonValueKind.String
                    && DateOnly.TryParseExact(node.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? (date, null)
                : (null, ServerMessages.Validation.DateFormat),
            e => get(e) is { } value ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
            (e, v) => set(e, (DateOnly?)v));

    /// <summary>İlişki durumu: <see cref="PartyRelationshipStatus"/> adı; boşsa "Prospect".</summary>
    public static SharedField<T> Status<T>(string name, Func<T, PartyRelationshipStatus> get, Action<T, PartyRelationshipStatus> set) =>
        new(name, required: false, node =>
                node.GetValueKind() == JsonValueKind.String
                && Enum.TryParse<PartyRelationshipStatus>(node.GetValue<string>(), ignoreCase: false, out var status)
                && Enum.IsDefined(status)
                && !char.IsDigit(node.GetValue<string>()[0])
                    ? (status, null)
                    : (null, "Prospect, Active, Suspended veya Ended olmalıdır."),
            e => get(e).ToString(),
            (e, v) => set(e, v is PartyRelationshipStatus status ? status : PartyRelationshipStatus.Prospect));

    /// <summary>Metin; kırpıldıktan sonra büyük harfe çevrilir (ör. ISO ülke kodu).</summary>
    public static SharedField<T> UpperText<T>(string name, int maxLength, Func<T, string?> get, Action<T, string?> set, bool required = false) =>
        new(name, required,
            node =>
            {
                var text = ParseText(node, maxLength);
                return text.Error is null && text.Value is string value ? (value.ToUpperInvariant(), null) : text;
            },
            e => get(e), (e, v) => set(e, (string?)v));

    /// <summary>Ondalık sayı (JSON sayı); boş değer temizler. Aralık dışı değer hata verir.</summary>
    public static SharedField<T> Decimal<T>(string name, Func<T, decimal?> get, Action<T, decimal?> set, decimal min, decimal max) =>
        new(name, required: false,
            node =>
            {
                if (node.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<decimal>(out var number))
                {
                    return (null, ServerMessages.Validation.Number);
                }

                return number < min || number > max
                    ? (null, ServerMessages.Validation.Range(min.ToString(CultureInfo.InvariantCulture), max.ToString(CultureInfo.InvariantCulture)))
                    : (number, null);
            },
            e => get(e) is { } value ? JsonValue.Create(value) : null,
            (e, v) => set(e, (decimal?)v));

    /// <summary>Evet/hayır alanı; boş değer <paramref name="whenEmpty"/> olur.</summary>
    public static SharedField<T> Flag<T>(string name, Func<T, bool> get, Action<T, bool> set, bool whenEmpty = false) =>
        new(name, required: false,
            node => node.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? (node.GetValue<bool>(), null) : (null, ServerMessages.Validation.YesNo),
            e => get(e),
            (e, v) => set(e, v is bool flag ? flag : whenEmpty));

    public static SharedField<T> Email<T>(string name, int maxLength, Func<T, string?> get, Action<T, string?> set) =>
        new(name, required: false, node =>
            {
                var text = ParseText(node, maxLength);
                return text.Error is null && text.Value is string value && !IsEmail(value) ? (null, ServerMessages.Validation.Email) : text;
            },
            e => get(e),
            (e, v) => set(e, (string?)v));

    /// <summary>Taraf türü: "Organization" (tüzel) veya "Individual" (gerçek kişi); boşsa tüzel.</summary>
    public static SharedField<T> Kind<T>(string name, Func<T, PartyKind> get, Action<T, PartyKind> set) =>
        new(name, required: false, node =>
                node.GetValueKind() == JsonValueKind.String
                && Enum.TryParse<PartyKind>(node.GetValue<string>(), ignoreCase: false, out var kind)
                && Enum.IsDefined(kind)
                && !char.IsDigit(node.GetValue<string>()[0])
                    ? (kind, null)
                    : (null, "Organization veya Individual olmalıdır."),
            e => get(e).ToString(),
            (e, v) => set(e, v is PartyKind kind ? kind : PartyKind.Organization));

    /// <summary>Yazışma dili (<see cref="CorrespondenceLanguages"/>): desteklenen dil kodu; boş değer temizler (tenant varsayılanı kullanılır).</summary>
    public static SharedField<T> Language<T>(string name, Func<T, string?> get, Action<T, string?> set) =>
        new(name, required: false,
            node =>
            {
                var text = ParseText(node, 20);
                if (text.Error is not null || text.Value is not string { Length: > 0 } value)
                {
                    return (null, text.Error);
                }

                return CorrespondenceLanguages.Normalize(value) is { } code ? (code, null) : (null, ServerMessages.Validation.InvalidChoice);
            },
            e => get(e),
            (e, v) => set(e, (string?)v));

    /// <summary>Aynı tenant'taki bir taraf.</summary>
    public static SharedField<T> PartyReference<T>(string name, Func<T, Guid?> get, Action<T, Guid?> set, bool required = false) =>
        new(name, required, ParseId, e => get(e)?.ToString(), (e, v) => set(e, (Guid?)v))
        {
            Exists = (db, id, ct) => db.Set<Party>().AnyAsync(p => p.Id == id, ct),
            NotFoundMessage = "Firma bulunamadı.",
        };

    private static (object? Value, ServerMessage? Error) ParseId(JsonNode node) =>
        node.GetValueKind() == JsonValueKind.String && Guid.TryParse(node.GetValue<string>(), CultureInfo.InvariantCulture, out var id) && id != Guid.Empty
            ? (id, null)
            : (null, ServerMessages.Validation.RecordId);

    private static (object? Value, ServerMessage? Error) ParseText(JsonNode node, int maxLength)
    {
        if (node.GetValueKind() != JsonValueKind.String)
        {
            return (null, ServerMessages.Validation.Text);
        }

        var text = node.GetValue<string>().Trim();
        return text.Length > maxLength ? (null, ServerMessages.Validation.MaxLength(maxLength)) : (text, null);
    }

    private static bool IsEmail(string value)
    {
        var at = value.IndexOf('@');
        return at > 0 && at == value.LastIndexOf('@') && at < value.Length - 1 && !value.Any(char.IsWhiteSpace);
    }
}

/// <summary>
/// Yer defteri (ADR-0045 K1): depo, fabrika, liman, sınır kapısı... Ad ülke içinde tekildir (<c>NormalizedName</c> + ülke); ülke ISO 3166-1 alfa-2
/// olmalıdır; koordinat ikisi birlikte verilir ya da hiçbiri (enlem -90..90, boylam -180..180); tür <c>core.place-kind</c> listesinden seçilir
/// (pasif tür yalnızca kaydın mevcut değeriyse korunur). Kullanımdaki yer silinemez (referansı bildiren modüller <c>SharedRecordReferences</c> ile
/// bildirir); pasife alınır (<c>isActive</c>).
/// </summary>
internal sealed class PlaceRecordStore(ModulixDbContext db, ModuleCatalog catalog, IServiceProvider services)
    : SharedRecordStore<Place>(db, catalog, services)
{
    private const string CountryMessage = "Geçerli bir ülke kodu girin (ISO 3166-1 alfa-2, ör. TR, DE).";

    public override string EntityKey => SharedEntities.Place;

    protected override IReadOnlySet<string> IdentityFields { get; } = new HashSet<string> { "name", "countryCode", "city" };

    protected override IReadOnlyList<SharedField<Place>> Fields { get; } =
    [
        SharedField.Text<Place>("name", Place.NameMaxLength, p => p.Name, (p, v) => p.Name = v!, required: true),
        SharedField.Text<Place>("kindKey", Place.KindKeyMaxLength, p => p.KindKey, (p, v) => p.KindKey = v ?? string.Empty),
        SharedField.UpperText<Place>("countryCode", Place.CountryLength, p => p.CountryCode, (p, v) => p.CountryCode = v!, required: true),
        SharedField.Text<Place>("city", Place.CityMaxLength, p => p.City, (p, v) => p.City = v),
        SharedField.Text<Place>("district", Place.CityMaxLength, p => p.District, (p, v) => p.District = v),
        SharedField.Text<Place>("addressLine", Place.AddressMaxLength, p => p.AddressLine, (p, v) => p.AddressLine = v),
        SharedField.Text<Place>("postalCode", Place.PostalCodeMaxLength, p => p.PostalCode, (p, v) => p.PostalCode = v),
        SharedField.Decimal<Place>("latitude", p => p.Latitude, (p, v) => p.Latitude = v, -90m, 90m),
        SharedField.Decimal<Place>("longitude", p => p.Longitude, (p, v) => p.Longitude = v, -180m, 180m),
        SharedField.Flag<Place>("isActive", p => p.IsActive, (p, v) => p.IsActive = v, whenEmpty: true),
    ];

    protected override IReadOnlyDictionary<string, Func<IQueryable<Place>, string, IQueryable<Place>?>> Filters { get; } =
        new Dictionary<string, Func<IQueryable<Place>, string, IQueryable<Place>?>>
        {
            ["countryCode"] = (q, v) => v.ToUpperInvariant() is { Length: Place.CountryLength } code && IsoCountryCodes.IsValid(code) ? q.Where(p => p.CountryCode == code) : null,
            ["kindKey"] = (q, v) => v.Trim() is { Length: > 0 and <= Place.KindKeyMaxLength } key ? q.Where(p => p.KindKey == key) : null,
            ["city"] = (q, v) => v.Trim() is { Length: > 0 and <= Place.CityMaxLength } city ? q.Where(p => p.City == city) : null,
            ["isActive"] = (q, v) => v switch { "true" => q.Where(p => p.IsActive), "false" => q.Where(p => !p.IsActive), _ => null },
        };

    protected override IOrderedQueryable<Place> Order(IQueryable<Place> source) =>
        source.OrderBy(p => p.Name).ThenBy(p => p.CountryCode);

    protected override IQueryable<Place> Search(IQueryable<Place> source, string term)
    {
        var normalized = PlaceRules.NormalizeName(term);
        return source.Where(p => p.Name.Contains(term)
            || (normalized.Length > 0 && p.NormalizedName.Contains(normalized))
            || (p.City != null && p.City.Contains(term))
            || (p.AddressLine != null && p.AddressLine.Contains(term)));
    }

    protected override async Task CheckAsync(Place place, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();

        place.NormalizedName = PlaceRules.NormalizeName(place.Name);
        if (place.NormalizedName.Length == 0)
        {
            errors.Add(new RecordFieldError("name", ServerMessages.Validation.Required));
        }

        if (!IsoCountryCodes.IsValid(place.CountryCode))
        {
            errors.Add(new RecordFieldError("countryCode", CountryMessage));
        }

        if (place.Latitude.HasValue != place.Longitude.HasValue)
        {
            errors.Add(new RecordFieldError(place.Latitude.HasValue ? "longitude" : "latitude", ServerMessages.Shared.LatLongTogether));
        }

        if (string.IsNullOrWhiteSpace(place.KindKey))
        {
            place.KindKey = Place.DefaultKind;
        }

        var choice = (await Services.GetRequiredService<IChoiceLists>().GetAsync(Place.KindList, cancellationToken)).Find(place.KindKey);
        // Mevcut kayıtta pasife alınmış türün korunmasına izin verilir; yeni kayıtta (henüz izlenmiyor) izin yoktur.
        var entry = Db.Entry(place);
        var unchanged = entry.State is EntityState.Unchanged or EntityState.Modified && choice is not null
            && string.Equals(entry.Property(p => p.KindKey).OriginalValue, choice.Key, StringComparison.OrdinalIgnoreCase);
        if (choice is null || (!choice.Active && !unchanged))
        {
            errors.Add(new RecordFieldError("kindKey", choice is null ? "Listede olmayan değer." : "Bu değer artık kullanılmıyor."));
        }
        else
        {
            place.KindKey = choice.Key;
        }

        if (errors.Count == 0
            && await Set.AnyAsync(p => p.Id != place.Id && p.NormalizedName == place.NormalizedName && p.CountryCode == place.CountryCode, cancellationToken))
        {
            errors.Add(new RecordFieldError("name", ServerMessages.Shared.PlaceExists));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }
}
