using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Muhasebe kayıt depolarının ortak kalıbı (diğer modüllerdeki kayıt deposuyla aynı sözleşme). Alt sınıf yalnızca anahtarı, izinleri, alan
/// listesini, filtreleri, sıralamayı ve aramayı verir. Kaydetmez: boru hattı kaydı, audit'i ve olayı tek seferde yazar. Kayıtlar şirket
/// kapsamlıdır (<see cref="IRecordStore.CompanyField"/>, ADR-0008): liste erişilebilir şirketlerle süzülür, şirket oluştururken belirlenir ve
/// sonra değişmez (boru hattı denetler). Tenant filtresi ve RLS <see cref="IModuleData"/> üzerinden uygulanır.
/// </summary>
internal abstract class AccountingRecordStore<TEntity>(AccountingStoreContext context) : IRecordStore
    where TEntity : AccountingEntity, new()
{
    protected const string OwnerField = OwnedRecordType.OwnerField;

    protected const string CompanyField = "companyId";

    private static readonly IReadOnlyDictionary<string, RecordFilter<TEntity>> NoFilters = new Dictionary<string, RecordFilter<TEntity>>();

    private Dictionary<string, RecordField<TEntity>>? fieldsByName;

    public abstract string EntityKey { get; }

    /// <summary>Lisans ve bölüm (ADR-0062) kontrolü kayıt türü anahtarıyla yapılır.</summary>
    public string FeatureKey => EntityKey;

    string? IRecordStore.CompanyField => CompanyField;

    protected abstract string ReadPermission { get; }

    protected abstract string WritePermission { get; }

    protected abstract IReadOnlyList<RecordField<TEntity>> Fields { get; }

    protected virtual IReadOnlyDictionary<string, RecordFilter<TEntity>> Filters => NoFilters;

    protected AccountingStoreContext Context => context;

    private IModuleData Data => context.Data;

    protected Dictionary<string, RecordField<TEntity>> FieldsByName => fieldsByName ??= Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);

    public string? PermissionFor(RecordOperation operation) => operation == RecordOperation.Read ? ReadPermission : WritePermission;

    /// <summary>
    /// Kapı açıkken güncelleme eylemin izniyle yapılır (ör. faturayı kesen, fatura yazma iznine sahip olmak zorunda değildir). Oluşturmada yalnız
    /// iş akışının fiş oluşturma kapsamında (yevmiye fişi için) eylemin izni geçerlidir.
    /// </summary>
    public IReadOnlyList<string>? AnyPermissionFor(RecordOperation operation) =>
        context.Gate.Permissions is { } permissions
        && (operation == RecordOperation.Update
            || (operation == RecordOperation.Create && context.Gate.JournalCreation is not null && EntityKey == AccountingModule.Entities.JournalEntry))
            ? permissions
            : null;

    string? IRecordStore.OwnerField => HasOwner ? OwnerField : null;

    /// <summary>Kayıt sorumlu (kullanıcı) taşıyor mu? Taşıyorsa veri kapsamı (kendi/takım/birim) sorumluya göre uygulanır.</summary>
    protected virtual bool HasOwner => false;

    Task<bool> IRecordStore.IsInOwnerScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        Task.FromResult(record.Values.TryGetPropertyValue(OwnerField, out JsonNode? node)
            && node is JsonValue value
            && value.TryGetValue(out string? text)
            && Guid.TryParse(text, out Guid owner)
            && owners.Contains(owner));

    /// <summary>Tüm muhasebe kayıtlarına özel alan eklenebilir (Y9a).</summary>
    public bool SupportsCustomFields => true;

    public virtual IReadOnlyList<RecordFieldError> Validate(RecordOperation operation, JsonObject values)
    {
        List<RecordFieldError> errors = [];
        foreach ((string name, JsonNode? node) in values)
        {
            if (name == RecordFields.Custom)
            {
                continue;
            }

            if (!FieldsByName.TryGetValue(name, out RecordField<TEntity>? field))
            {
                errors.Add(new RecordFieldError(name, ServerMessages.Validation.UnknownField));
            }
            else if (!field.IsOmitted(node) && field.Parse(node).Error is { } error)
            {
                errors.Add(new RecordFieldError(name, error));
            }
        }

        if (operation == RecordOperation.Create)
        {
            errors.AddRange(Fields.Where(f => f.Required && !values.ContainsKey(f.Name)).Select(f => new RecordFieldError(f.Name, ServerMessages.Validation.Required)));
        }

        return errors;
    }

    public async Task<RecordData?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        TEntity? entity = await Load(Restrict(Data.Set<TEntity>().AsNoTracking())).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return null;
        }

        await DecorateAsync([entity], cancellationToken);
        return ToData(entity);
    }

    public async Task<RecordPage> QueryAsync(RecordQuery query, CancellationToken cancellationToken)
    {
        (IReadOnlyDictionary<string, string>? filters, string? sort) = SplitSort(query.Filters);
        IQueryable<TEntity> source = ApplyFilters(Restrict(Data.Set<TEntity>().AsNoTracking()), filters);

        // Şirket kapsamı (ADR-0008): yalnızca erişilebilir şirketlerin kayıtları; null = süzgeç yok (bütün şirketler ya da arka plan).
        if (query.Companies is { } companies)
        {
            List<Guid> ids = [.. companies];
            source = source.Where(e => ids.Contains(e.CompanyId));
        }

        if (query.Owners is { } owners && HasOwner)
        {
            source = ScopeToOwners(source, owners);
        }

        if (query.Search is { } term)
        {
            source = Search(source, term);
        }

        foreach ((string key, string value) in query.CustomFilters ?? new Dictionary<string, string>())
        {
            string path = $"$.\"{key}\"";
            source = source.Where(e => JsonFunctions.Value(e.CustomFields, path) == value);
        }

        int total = await source.CountAsync(cancellationToken);
        List<TEntity> items = await Load(Order(source, sort).ThenBy(e => e.Id)).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        await DecorateAsync(items, cancellationToken);
        List<RecordData> records = [.. items.Select(ToData)];
        await ExtendPageAsync(records, cancellationToken);
        return new RecordPage(records, query.Page, query.PageSize, total);
    }

    public async Task<RecordData> CreateAsync(JsonObject values, CancellationToken cancellationToken)
    {
        TEntity entity = new() { CreatedBy = context.CurrentUserId, UpdatedBy = context.CurrentUserId };
        await ApplyAsync(entity, values, isNew: true, cancellationToken);

        // Şirketsiz muhasebe kaydı olmaz: boru hattı şirket bağlamı yoksa (ör. şirketi olmayan tenant) değeri doldurmaz.
        if (entity.CompanyId == Guid.Empty)
        {
            throw new RecordValidationException([new RecordFieldError(CompanyField, ServerMessages.Record.CompanyRequired)]);
        }

        Data.Set<TEntity>().Add(entity);
        await DecorateAsync([entity], cancellationToken);
        return ToData(entity);
    }

    public async Task<RecordData?> UpdateAsync(Guid id, JsonObject values, long? expectedVersion, CancellationToken cancellationToken)
    {
        await BeforeLoadForUpdateAsync(id, values, cancellationToken);
        TEntity? entity = await Load(Restrict(Data.Set<TEntity>())).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return null;
        }

        EnsureVersion(entity, expectedVersion);
        JsonObject before = ToData(entity).Values;
        await ApplyAsync(entity, values, isNew: false, cancellationToken);
        if (!JsonNode.DeepEquals(before, ToData(entity).Values))
        {
            entity.UpdatedBy = context.CurrentUserId;
            entity.Touch();
        }

        await DecorateAsync([entity], cancellationToken);
        return ToData(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, long? expectedVersion, CancellationToken cancellationToken)
    {
        TEntity? entity = await Load(Restrict(Data.Set<TEntity>())).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return false;
        }

        EnsureVersion(entity, expectedVersion);
        await BeforeDeleteAsync(entity, cancellationToken);
        Data.Set<TEntity>().Remove(entity);
        return true;
    }

    /// <summary>Okunan kayıtlara saklanmayan görüntü bilgisini ekler (ör. carinin firma ünvanı); toplu çalışır.</summary>
    protected virtual Task DecorateAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Yalnızca listede gösterilen, türetilmiş değerleri sayfanın kayıtlarına ekler (toplu çalışır). Tekil okuma ve yazmada çağrılmaz:
    /// bu değerler denetim kaydına ve olay içeriğine girmez.
    /// </summary>
    protected virtual Task ExtendPageAsync(IReadOnlyList<RecordData> records, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Kayıt silinmeden önce (silme kuralını denetlemek için).</summary>
    protected virtual Task BeforeDeleteAsync(TEntity entity, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Güncellenecek kayıt izlenerek yüklenmeden önce, güncellemenin işlemi içinde (ör. işlem kilidi almak için).</summary>
    protected virtual Task BeforeLoadForUpdateAsync(Guid id, JsonObject values, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Alanlar yazılmadan önce (ör. kilitli kaydı reddetmek için); yalnızca güncellemede çağrılır.</summary>
    protected virtual void BeforeUpdate(TEntity entity, JsonObject values)
    {
    }

    /// <summary>Alanlar yazıldıktan sonra (çapraz alan kuralları, benzersizlik, hesaplar); oluşturma ve güncellemede çağrılır.</summary>
    protected virtual Task AppliedAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Her okumada ve yazmada uygulanan kısıt (ör. aynı tablodaki fatura türü).</summary>
    protected virtual IQueryable<TEntity> Restrict(IQueryable<TEntity> source) => source;

    /// <summary>Kayıtla birlikte yüklenen alt kayıtlar (ör. fatura kalemleri).</summary>
    protected virtual IQueryable<TEntity> Load(IQueryable<TEntity> source) => source;

    /// <summary>Listeye veri kapsamını uygular (sorguda; sayfalama ve toplam doğru kalır).</summary>
    protected virtual IQueryable<TEntity> ScopeToOwners(IQueryable<TEntity> source, IReadOnlySet<Guid> owners) => source;

    /// <summary>Liste sırası. Eşit kayıtlar kimliğe göre sıralanır; sayfalar kararlı kalır.</summary>
    protected abstract IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source);

    /// <summary>Liste süzgeçleriyle gelen <c>sort</c> anahtarını kabul eden depolar anahtar listesini verir; diğerleri için "sort" bilinmeyen süzgeçtir.</summary>
    protected virtual IReadOnlyCollection<string>? SortKeys => null;

    /// <summary>İstenen sıralama (yalnızca <see cref="SortKeys"/> içindeki anahtarlar gelir); varsayılan sıra için null.</summary>
    protected virtual IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source, string? sort) => Order(source);

    /// <summary>Her anahtarın artan ve azalan (başına <c>-</c>) halini verir.</summary>
    protected static IReadOnlyCollection<string> WithDescending(params string[] keys) => [.. keys, .. keys.Select(k => "-" + k)];

    /// <summary>Anahtara göre artan ya da azalan sıralar.</summary>
    protected static IOrderedQueryable<TEntity> By<TKey>(IQueryable<TEntity> source, Expression<Func<TEntity, TKey>> key, bool descending) =>
        descending ? source.OrderByDescending(key) : source.OrderBy(key);

    protected abstract IQueryable<TEntity> Search(IQueryable<TEntity> source, string term);

    private (IReadOnlyDictionary<string, string>? Filters, string? Sort) SplitSort(IReadOnlyDictionary<string, string>? filters)
    {
        if (filters is null || SortKeys is not { } keys || !filters.TryGetValue("sort", out string? sort))
        {
            return (filters, null);
        }

        if (!keys.Contains(sort, StringComparer.Ordinal))
        {
            throw new RecordValidationException([new RecordFieldError("sort", ServerMessages.Validation.InvalidSort)]);
        }

        return (filters.Where(f => f.Key != "sort").ToDictionary(f => f.Key, f => f.Value), sort);
    }

    private IQueryable<TEntity> ApplyFilters(IQueryable<TEntity> source, IReadOnlyDictionary<string, string>? filters)
    {
        if (filters is null)
        {
            return source;
        }

        List<RecordFieldError> errors = [];
        foreach ((string name, string value) in filters)
        {
            if (!Filters.TryGetValue(name, out RecordFilter<TEntity>? filter))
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

        return errors.Count > 0 ? throw new RecordValidationException(errors) : source;
    }

    protected RecordData ToData(TEntity entity)
    {
        JsonObject values = [];
        foreach (RecordField<TEntity> field in Fields)
        {
            values[field.Name] = field.Read(entity);
        }

        values[RecordFields.Custom] = entity.CustomFields is null ? new JsonObject() : JsonNode.Parse(entity.CustomFields);
        return new RecordData(EntityKey, entity.Id, entity.Version, values);
    }

    /// <summary>Yalnızca verilen alanları yazar (kısmi güncelleme). Değerler <see cref="Validate"/>'ten geçmiştir.</summary>
    private async Task ApplyAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (!isNew)
        {
            BeforeUpdate(entity, values);
        }

        List<RecordFieldError> errors = [];
        foreach ((string name, JsonNode? node) in values)
        {
            if (name == RecordFields.Custom)
            {
                entity.CustomFields = node is JsonObject { Count: > 0 } custom ? custom.ToJsonString() : null;
                continue;
            }

            RecordField<TEntity> field = FieldsByName[name];
            if (field.IsOmitted(node) || field.SystemOnly)
            {
                continue;
            }

            object? value = field.Parse(node).Value;
            if (field.CreateOnly && !isNew)
            {
                if (value is not null && !JsonNode.DeepEquals(field.Read(entity), JsonValue.Create(value.ToString())))
                {
                    errors.Add(new RecordFieldError(name, ServerMessages.Validation.CreateOnly));
                }

                continue;
            }

            if (field.Exists is { } exists && value is Guid id && !await exists(context, id, cancellationToken))
            {
                // Başka tenant'ın kaydı da "bulunamadı" sayılır; varlığı belli edilmez.
                errors.Add(new RecordFieldError(name, field.NotFoundMessage ?? ServerMessages.Record.NotFound));
                continue;
            }

            field.Write(entity, value);
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        await AppliedAsync(entity, values, isNew, cancellationToken);
    }

    private static void EnsureVersion(TEntity entity, long? expectedVersion)
    {
        if (expectedVersion is { } expected && expected != entity.Version)
        {
            throw new RecordConflictException(ServerMessages.Record.ConcurrencyVersion(expected, entity.Version));
        }
    }
}
