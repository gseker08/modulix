using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>
/// Depo kayıt depolarının ortak kalıbı (diğer modüllerdeki kayıt deposu ile aynı sözleşme). Alt sınıf yalnızca anahtarı, izinleri,
/// alan listesini, filtreleri, sıralamayı ve aramayı verir. Kaydetmez: boru hattı kaydı, audit'i ve olayı tek seferde yazar.
/// Tenant filtresi ve RLS <see cref="IModuleData"/> üzerinden uygulanır.
/// </summary>
internal abstract class WarehouseRecordStore<TEntity>(WarehouseStoreContext context) : IRecordStore
    where TEntity : WarehouseEntity, new()
{
    private static readonly IReadOnlyDictionary<string, RecordFilter<TEntity>> NoFilters = new Dictionary<string, RecordFilter<TEntity>>();

    private Dictionary<string, RecordField<TEntity>>? fieldsByName;

    public abstract string EntityKey { get; }

    /// <summary>Lisans kontrolü modül düzeyindedir: modül tenant için açıksa tüm kayıtları kullanılabilir.</summary>
    public string FeatureKey => EntityKey;

    // Veri kapsamı (ADR-0083) yalnız beyanname ve satırında açılır; diğer türlerde varsayılanlar etkisizdir (kayıt sözleşmesinin varsayılanları).

    public virtual string? OwnerField => null;

    public virtual bool UsesOwnerScope => OwnerField is not null;

    public virtual string ScopeEntityKey => EntityKey;

    public virtual bool SupportsSharing => true;

    public virtual Task<bool> IsInOwnerScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    /// <summary>
    /// Listeye sorumlu kapsamını uygular. Yalnız boru hattının doldurduğu <see cref="RecordQuery.Owners"/> ile çağrılır; kapsamı deponun kendisi
    /// sormaz (firma silme ve birleştirme koruması kapsam dışı kayıtları da saymalıdır).
    /// </summary>
    protected virtual IQueryable<TEntity> ScopeToOwners(IQueryable<TEntity> source, IReadOnlySet<Guid> owners) => source;

    /// <summary>Oluşturulan kayıt yazılmadan önce (üst kaydın yazma kapsamı gibi denetimler).</summary>
    protected virtual Task EnsureCanCreateAsync(TEntity entity, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Bağlama ya da eşzamansız veriye ihtiyaç duyan süzgeç adı mı?</summary>
    protected virtual bool IsContextFilter(string name) => false;

    /// <summary><see cref="IsContextFilter"/> süzgecini uygular; değer geçersizse null.</summary>
    protected virtual Task<IQueryable<TEntity>?> ApplyContextFilterAsync(
        IQueryable<TEntity> source, string name, string value, CancellationToken cancellationToken) => Task.FromResult<IQueryable<TEntity>?>(null);

    protected abstract string ReadPermission { get; }

    protected abstract string WritePermission { get; }

    protected abstract IReadOnlyList<RecordField<TEntity>> Fields { get; }

    protected virtual IReadOnlyDictionary<string, RecordFilter<TEntity>> Filters => NoFilters;

    protected WarehouseStoreContext Context => context;

    /// <summary>
    /// Doluysa kayıt oluşturulduktan sonra <b>değiştirilemez ve silinemez</b>: güncelleme ve silme bu iletiyle çakışma (409) döner. Yalnızca eklenen kayıtlar
    /// (stok hareket defteri, ADR-0032 K13) ve türetilmiş kayıtlar (bakiye) kullanır.
    /// </summary>
    protected virtual ServerMessage? ImmutableMessage => null;

    /// <summary>Doluysa bu kayıt türü genel uçtan oluşturulamaz (yalnızca okunur; örn. bakiye defterden türetilir).</summary>
    protected virtual ServerMessage? CreateBlockedMessage => null;

    private IModuleData Data => context.Data;

    private Dictionary<string, RecordField<TEntity>> FieldsByName => fieldsByName ??= Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);

    public string? PermissionFor(RecordOperation operation) => operation == RecordOperation.Read ? ReadPermission : WritePermission;

    /// <summary>Tüm depo kayıtlarına özel alan eklenebilir (Y9a).</summary>
    public bool SupportsCustomFields => true;

    public virtual IReadOnlyList<RecordFieldError> Validate(RecordOperation operation, JsonObject values)
    {
        var errors = new List<RecordFieldError>();
        foreach (var (name, node) in values)
        {
            if (name == RecordFields.Custom)
            {
                continue;
            }

            if (!FieldsByName.TryGetValue(name, out var field))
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
        var entity = await Data.Set<TEntity>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        return entity is null ? null : ToData(entity);
    }

    public async Task<RecordPage> QueryAsync(RecordQuery query, CancellationToken cancellationToken)
    {
        var (queryFilters, sort) = SplitSort(query.Filters);
        var source = await ApplyFiltersAsync(Data.Set<TEntity>().AsNoTracking(), queryFilters, cancellationToken);
        if (query.Owners is { } owners)
        {
            source = ScopeToOwners(source, owners);
        }

        if (query.Search is { } term)
        {
            source = Search(source, term);
        }

        foreach (var (key, value) in query.CustomFilters ?? new Dictionary<string, string>())
        {
            var path = $"$.\"{key}\"";
            source = source.Where(e => JsonFunctions.Value(e.CustomFields, path) == value);
        }

        var total = await source.CountAsync(cancellationToken);
        var items = await Order(source, sort).ThenBy(e => e.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        return new RecordPage([.. items.Select(ToData)], query.Page, query.PageSize, total);
    }

    public async Task<RecordData> CreateAsync(JsonObject values, CancellationToken cancellationToken)
    {
        if (CreateBlockedMessage is { } blocked)
        {
            throw new RecordConflictException(blocked);
        }

        var entity = new TEntity();

        // Verilmeyen zorunlu liste alanı, listenin varsayılan (yoksa ilk etkin) değerini alır; kategoriye bağlı kurallar bunu görür.
        foreach (var field in Fields.Where(f => f.ChoiceListKey is not null && !f.Nullable && (!values.ContainsKey(f.Name) || f.IsOmitted(values[f.Name]))))
        {
            var list = await context.ChoiceLists.GetAsync(field.ChoiceListKey!, cancellationToken);
            field.Write(entity, list.DefaultValue?.Key);
        }

        await ApplyAsync(entity, values, isNew: true, cancellationToken);
        if (FieldsByName.TryGetValue(Field.OwnerName, out var owner) && owner.Read(entity) is null)
        {
            owner.Write(entity, await context.DefaultOwnerAsync(cancellationToken));
        }

        Data.Set<TEntity>().Add(entity);
        await AddedAsync(entity, cancellationToken);
        return ToData(entity);
    }

    public async Task<RecordData?> UpdateAsync(Guid id, JsonObject values, long? expectedVersion, CancellationToken cancellationToken)
    {
        if (ImmutableMessage is { } immutable)
        {
            throw new RecordConflictException(immutable);
        }

        var entity = await Data.Set<TEntity>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return null;
        }

        EnsureVersion(entity, expectedVersion);
        var before = ToData(entity).Values;
        await ApplyAsync(entity, values, isNew: false, cancellationToken);
        if (!JsonNode.DeepEquals(before, ToData(entity).Values))
        {
            entity.Touch();
        }

        return ToData(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, long? expectedVersion, CancellationToken cancellationToken)
    {
        if (ImmutableMessage is { } immutable)
        {
            throw new RecordConflictException(immutable);
        }

        var entity = await Data.Set<TEntity>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return false;
        }

        EnsureVersion(entity, expectedVersion);
        await BeforeDeleteAsync(entity, cancellationToken);
        Data.Set<TEntity>().Remove(entity);
        return true;
    }

    /// <summary>Kayıt silinmeden önce (bağlı kayıtları denetlemek ya da kaldırmak için).</summary>
    protected virtual Task BeforeDeleteAsync(TEntity entity, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Alanlar yazıldıktan sonra (çapraz alan kuralları, benzersizlik); oluşturma ve güncellemede çağrılır.</summary>
    protected virtual Task AppliedAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Yeni kayıt eklenmek üzere hazırlandıktan sonra, boru hattının oluşturma işlemi içinde (kayıtla birlikte yayınlanacak iş olayı için).</summary>
    protected virtual Task AddedAsync(TEntity entity, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Liste sırası. Eşit kayıtlar kimliğe göre sıralanır; sayfalar kararlı kalır.</summary>
    protected abstract IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source);

    /// <summary>Liste süzgeçleriyle gelen <c>sort</c> anahtarını kabul eden depolar anahtar listesini verir (ör. <c>code</c>, <c>-code</c>); diğerleri için "sort" bilinmeyen süzgeçtir.</summary>
    protected virtual IReadOnlyCollection<string>? SortKeys => null;

    /// <summary>İstenen sıralama (yalnızca <see cref="SortKeys"/> içindeki anahtarlar gelir); varsayılan sıra için null.</summary>
    protected virtual IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source, string? sort) => Order(source);

    /// <summary>Her anahtarın artan ve azalan (başına <c>-</c>) halini verir.</summary>
    protected static IReadOnlyCollection<string> WithDescending(params string[] keys) => [.. keys, .. keys.Select(k => "-" + k)];

    /// <summary>Anahtara göre artan ya da azalan sıralar.</summary>
    protected static IOrderedQueryable<TEntity> By<TKey>(IQueryable<TEntity> source, Expression<Func<TEntity, TKey>> key, bool descending) =>
        descending ? source.OrderByDescending(key) : source.OrderBy(key);

    /// <summary>Anahtara göre sıralar; boş değerler yön ne olursa olsun sonda kalır.</summary>
    protected static IOrderedQueryable<TEntity> ByNullsLast<TKey>(IQueryable<TEntity> source, Expression<Func<TEntity, TKey>> key, bool descending)
    {
        var isNull = Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(key.Body, Expression.Constant(null, key.Body.Type)), key.Parameters);
        var nullsLast = source.OrderBy(isNull);
        return descending ? nullsLast.ThenByDescending(key) : nullsLast.ThenBy(key);
    }

    private (IReadOnlyDictionary<string, string>? Filters, string? Sort) SplitSort(IReadOnlyDictionary<string, string>? filters)
    {
        if (filters is null || SortKeys is not { } keys || !filters.TryGetValue("sort", out var sort))
        {
            return (filters, null);
        }

        if (!keys.Contains(sort, StringComparer.Ordinal))
        {
            throw new RecordValidationException([new RecordFieldError("sort", ServerMessages.Validation.InvalidSort)]);
        }

        return (filters.Where(f => f.Key != "sort").ToDictionary(f => f.Key, f => f.Value), sort);
    }

    protected abstract IQueryable<TEntity> Search(IQueryable<TEntity> source, string term);

    private async Task<IQueryable<TEntity>> ApplyFiltersAsync(
        IQueryable<TEntity> source, IReadOnlyDictionary<string, string>? filters, CancellationToken cancellationToken)
    {
        if (filters is null)
        {
            return source;
        }

        var errors = new List<RecordFieldError>();
        foreach (var (name, value) in filters)
        {
            if (IsContextFilter(name))
            {
                if (await ApplyContextFilterAsync(source, name, value, cancellationToken) is { } applied)
                {
                    source = applied;
                }
                else
                {
                    errors.Add(new RecordFieldError(name, ServerMessages.Validation.InvalidFilterValue));
                }
            }
            else if (!Filters.TryGetValue(name, out var filter))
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
        var values = new JsonObject();
        foreach (var field in Fields)
        {
            values[field.Name] = field.Read(entity);
        }

        values[RecordFields.Custom] = entity.CustomFields is null ? new JsonObject() : JsonNode.Parse(entity.CustomFields);
        return new RecordData(EntityKey, entity.Id, entity.Version, values);
    }

    /// <summary>Yalnızca verilen alanları yazar (kısmi güncelleme). Değerler <see cref="Validate"/>'ten geçmiştir.</summary>
    private async Task ApplyAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        foreach (var (name, node) in values)
        {
            if (name == RecordFields.Custom)
            {
                entity.CustomFields = node is JsonObject { Count: > 0 } custom ? custom.ToJsonString() : null;
                continue;
            }

            var field = FieldsByName[name];
            if (field.IsOmitted(node) || field.SystemOnly)
            {
                continue;
            }

            var value = field.Parse(node).Value;
            if (field.CreateOnly && !isNew)
            {
                if (value is not null && !JsonNode.DeepEquals(field.Read(entity), JsonValue.Create(value.ToString())))
                {
                    errors.Add(new RecordFieldError(name, ServerMessages.Validation.CreateOnly));
                }

                continue;
            }

            // Değişmeyen sorumlu yeniden denetlenmez: sonradan devre dışı kalmış olabilir (oku-değiştir-yaz PUT'u geçerli kalır).
            var sameOwner = !isNew && name == Field.OwnerName && value is Guid current && field.Read(entity)?.GetValue<string>() == current.ToString();
            if (!sameOwner && field.Exists is { } exists && value is Guid id && !await exists(context, id, cancellationToken))
            {
                // Başka tenant'ın kaydı da "bulunamadı" sayılır; varlığı belli edilmez.
                errors.Add(new RecordFieldError(name, field.NotFoundMessage ?? ServerMessages.Record.NotFound));
                continue;
            }

            if (field.ChoiceListKey is { } listKey && value is string key)
            {
                var choice = (await context.ChoiceLists.GetAsync(listKey, cancellationToken)).Find(key);
                var unchanged = !isNew && choice is not null && field.Read(entity)?.GetValue<string>() == choice.Key;
                if (choice is null || (!choice.Active && !unchanged))
                {
                    errors.Add(new RecordFieldError(name, choice is null ? ServerMessages.Validation.NotInList : ServerMessages.Validation.Retired));
                    continue;
                }

                value = choice.Key;
            }

            field.Write(entity, value);
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        // Üst kayıt okunamıyorsa yukarıda "bulunamadı" verildi; okunup güncellenemiyorsa 403. Çapraz kurallardan önce: içerik sızmaz.
        if (isNew)
        {
            await EnsureCanCreateAsync(entity, cancellationToken);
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
