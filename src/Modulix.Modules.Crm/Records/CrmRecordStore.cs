using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// CRM kayıt depolarının ortak kalıbı; yeni bir sektör modülü de aynısını izler. Alt sınıf yalnızca
/// anahtarı, izinleri, alan listesini, filtreleri, sıralamayı ve aramayı verir. Kaydetmez: boru hattı kaydı,
/// audit'i ve olayı tek seferde yazar. Tenant filtresi ve RLS <see cref="IModuleData"/> üzerinden uygulanır.
/// Ortak kaydın uzantısı olan entity (ADR-0006, ör. firma → taraf) ortak kaydı <see cref="Load"/> ile yükler, yeni kayıtta
/// <see cref="PrepareNewAsync"/> ile bağlar ve <see cref="SharedOf"/> ile verir; ortak alanlar navigation üzerinden yazılır.
/// </summary>
internal abstract class CrmRecordStore<TEntity>(CrmStoreContext context) : IRecordStore, IParentScopedRecordStore
    where TEntity : CrmEntity, new()
{
    /// <summary>Sorumlu alanının adı; oluştururken boş bırakılırsa isteği yapan kullanıcı atanır.</summary>
    protected const string OwnerField = OwnedRecordType.OwnerField;

    private static readonly IReadOnlyDictionary<string, RecordFilter<TEntity>> NoFilters = new Dictionary<string, RecordFilter<TEntity>>();
    private static readonly IReadOnlyDictionary<string, AsyncRecordFilter<TEntity>> NoAsyncFilters =
        new Dictionary<string, AsyncRecordFilter<TEntity>>();

    private Dictionary<string, RecordField<TEntity>>? fieldsByName;

    public abstract string EntityKey { get; }

    public virtual Task<IReadOnlySet<string>> SystemManagedFieldsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());

    /// <summary>Lisans kontrolü modül düzeyindedir: CRM tenant için açıksa tüm CRM kayıtları kullanılabilir.</summary>
    public string FeatureKey => EntityKey;

    protected abstract string ReadPermission { get; }

    protected abstract string WritePermission { get; }

    protected abstract IReadOnlyList<RecordField<TEntity>> Fields { get; }

    /// <summary>Listede kullanılabilen filtreler (sorgu parametresi adı → filtre).</summary>
    protected virtual IReadOnlyDictionary<string, RecordFilter<TEntity>> Filters => NoFilters;

    /// <summary>Veri okuyan filtreler (ör. seçim listesinin kategorisine göre); adları <see cref="Filters"/>'takilerle çakışmaz.</summary>
    protected virtual IReadOnlyDictionary<string, AsyncRecordFilter<TEntity>> AsyncFilters => NoAsyncFilters;

    private IModuleData Data => context.Data;

    /// <summary>Kayıt depolarının servisleri.</summary>
    protected CrmStoreContext Context => context;

    /// <summary>Adıyla alan (ör. bağlama kararında değeri okumak için).</summary>
    protected RecordField<TEntity> FieldNamed(string name) => FieldsByName[name];

    private Dictionary<string, RecordField<TEntity>> FieldsByName =>
        fieldsByName ??= Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);

    /// <summary>Birleştirme izni (ADR-0013); yalnızca birleştirilebilen depolar verir, diğerlerinde yazma izni geçerlidir.</summary>
    protected virtual string? MergePermission => null;

    public string? PermissionFor(RecordOperation operation) => operation switch
    {
        RecordOperation.Read => ReadPermission,
        RecordOperation.Merge => MergePermission ?? WritePermission,
        _ => WritePermission,
    };

    /// <summary>Kaydın şu andaki (kaydedilmemiş değişiklikleri dahil) hali ve sürümü; birleştirme sonucu için.</summary>
    protected RecordData Snapshot(TEntity entity) => ToData(entity);

    /// <summary>Kaydın sürümü eşit değilse <see cref="RecordConflictException"/> (birleştirmede ekranın gördüğü sürüm).</summary>
    protected void EnsureRecordVersion(TEntity entity, long expected) => EnsureVersion(entity, expected);

    /// <summary>Kayıt türünün alanları (birleştirmede alan farkı için).</summary>
    protected IReadOnlyList<RecordField<TEntity>> AllFields => Fields;

    /// <summary>Sorumlusu olan kayıtlarda veri kapsamı (Y8) sorumlu alanına göre uygulanır.</summary>
    string? IRecordStore.OwnerField => IsOwned ? OwnerField : null;

    bool IRecordStore.UsesOwnerScope => UsesScope;

    /// <summary>Veri kapsamı uygulanır mı? Varsayılan: kayıt sorumlu alanı taşıyorsa; başka kayıta bağlı kapsamı olan depo true yapar.</summary>
    protected virtual bool UsesScope => IsOwned;

    string IRecordStore.ScopeEntityKey => ScopeEntityKey;

    /// <summary>Kapsamın çözüleceği kayıt türü (ADR-0030). Görünürlüğü ana kaydına bağlı alt kayıt deposu ana türünü verir.</summary>
    protected virtual string ScopeEntityKey => EntityKey;

    Task<bool> IRecordStore.IsInOwnerScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        IsInScopeAsync(record, owners, cancellationToken);

    /// <summary>İşleme duyarlı kapsam kuralı; varsayılan işlemden bağımsız <see cref="IsInScopeAsync"/>.</summary>
    public virtual Task<bool> IsInOwnerScopeAsync(
        RecordData record, IReadOnlySet<Guid> owners, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        IsInScopeAsync(record, owners, cancellationToken);

    /// <summary>Tür paylaşılabilir mi (ADR-0069)?</summary>
    public virtual bool SupportsSharing => true;

    /// <summary>Kayıt veri kapsamında mı? Varsayılan: sorumlu alanı kapsamdaki kullanıcılardan biri.</summary>
    protected virtual Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        Task.FromResult(record.Values.TryGetPropertyValue(OwnerField, out var node)
            && node is JsonValue value
            && value.TryGetValue<string>(out var text)
            && Guid.TryParse(text, out var owner)
            && owners.Contains(owner));

    // Paylaşılan kayıt süzgeci: ana türde kimlik, alt kayıtta ParentIdOf'un karşılığı olan ana kimlik sütunu (SharedParentFilter).
    private Expression<Func<TEntity, bool>>? SharedFilter(List<Guid> shared) =>
        EntityKey == ScopeEntityKey ? e => shared.Contains(e.Id) : SharedParentFilter(shared);

    /// <summary>
    /// Alt kayıt deposu: kaydın ana kayıt kimliği paylaşılan kimliklerde mi (ör. <c>l => ids.Contains(l.OpportunityId)</c>)? Null ise depo
    /// paylaşımı tanımaz. <see cref="ParentIdOf"/> ile birlikte geçersiz kılınır (ADR-0069).
    /// </summary>
    protected virtual Expression<Func<TEntity, bool>>? SharedParentFilter(List<Guid> sharedParentIds) => null;

    /// <summary>
    /// Listede sahip kapsamına paylaşılanları ekler (ADR-0069). <paramref name="source"/> süzülmüş tüm satırlar, <paramref name="scoped"/>
    /// sahip kapsamındakilerdir. Varsayılan: ikisinin birleşimi; alt sorgu kayıt başına tek satır verir, tekrar ve sayfalama bozulmaz.
    /// Birden çok ana kayda bağlı depo (<see cref="IMultiParentScopedRecordStore"/>) geçersiz kılar.
    /// </summary>
    protected virtual IQueryable<TEntity> ScopeWithShares(
        IQueryable<TEntity> source, IQueryable<TEntity> scoped, IReadOnlySet<Guid> owners, List<Guid> sharedIds)
    {
        if (SharedFilter(sharedIds) is not { } sharedFilter)
        {
            return scoped;
        }

        var inScope = scoped.Select(e => e.Id);
        var sharedRows = source.Where(sharedFilter).Select(e => e.Id);
        return source.Where(e => inScope.Contains(e.Id) || sharedRows.Contains(e.Id));
    }

    /// <summary>Alt kayıt deposu: kaydın ana kaydının kimliği (ADR-0069); bilinmiyorsa null.</summary>
    protected virtual Guid? ParentIdOf(RecordData record) => null;

    Guid? IParentScopedRecordStore.ParentIdOf(RecordData record) => EntityKey == ScopeEntityKey ? null : ParentIdOf(record);

    /// <summary>Listeye veri kapsamını uygular (sorguda; sayfalama ve toplam doğru kalır).</summary>
    protected virtual IQueryable<TEntity> ScopeToOwners(IQueryable<TEntity> source, IReadOnlySet<Guid> owners) =>
        source.Where(OwnedBy(owners));

    private static bool IsOwned => typeof(IOwnedEntity).IsAssignableFrom(typeof(TEntity));

    /// <summary>Tüm CRM kayıtlarına özel alan eklenebilir (Y9a); değerler <see cref="CrmEntity.CustomFields"/>'ta saklanır.</summary>
    public bool SupportsCustomFields => true;

    public virtual IReadOnlyList<RecordFieldError> Validate(RecordOperation operation, JsonObject values)
    {
        var errors = new List<RecordFieldError>();

        foreach (var (name, node) in values)
        {
            if (name == RecordFields.Custom)
            {
                // Boru hattı tanımlara göre doğrulamış ve birleştirmiştir.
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
            errors.AddRange(Fields
                .Where(f => f.Required && !values.ContainsKey(f.Name))
                .Select(f => new RecordFieldError(f.Name, ServerMessages.Validation.Required)));
        }

        return errors;
    }

    public async Task<RecordData?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var entity = await (await RestrictAsync(Load(Data.Set<TEntity>().AsNoTracking()), cancellationToken)).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        return entity is null ? null : await ToReadDataAsync([entity], cancellationToken) is [var data] ? data : null;
    }

    public async Task<RecordPage> QueryAsync(RecordQuery query, CancellationToken cancellationToken)
    {
        var (queryFilters, sort) = SplitSort(query.Filters);
        var source = await ApplyFiltersAsync(
            await RestrictAsync(Load(Data.Set<TEntity>().AsNoTracking()), cancellationToken), queryFilters, cancellationToken);
        if (query.Owners is { } owners && UsesScope)
        {
            var scoped = await ScopeToOwnersAsync(source, owners, cancellationToken);

            // Kayıt paylaşımı (ADR-0069): "sahip kapsamında VEYA paylaşılmış". Ana sahipli türde kimlik kendisidir; alt kayıtta
            // SharedIds paylaşılan ANA kayıtların kimlikleridir (SharedParentFilter).
            if (query.SharedIds is { Count: > 0 } sharedIds)
            {
                scoped = ScopeWithShares(source, scoped, owners, sharedIds.ToList());
            }

            source = scoped;
        }
        if (query.Search is { } term)
        {
            source = await SearchAsync(source, term, cancellationToken);
        }

        foreach (var (key, value) in query.CustomFilters ?? new Dictionary<string, string>())
        {
            // Anahtar tanımdan gelir (harf, rakam, alt çizgi); yol yine de tırnaklı yazılır.
            var path = $"$.\"{key}\"";
            source = source.Where(e => JsonFunctions.Value(e.CustomFields, path) == value);
        }

        var total = await source.CountAsync(cancellationToken);
        var items = await Order(source, sort)
            .ThenBy(e => e.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        return new RecordPage(await ToReadDataAsync(items, cancellationToken), query.Page, query.PageSize, total);
    }

    /// <summary>Asenkron kapsam uygulamasÄ±; varsayÄ±lan <see cref="ScopeToOwners"/>. Ek izne baÄlÄ± gÃ¶rÃ¼nÃ¼rlÃ¼k (Ã¶r. atanmamÄ±Å Lead) iÃ§in geÃ§ersiz kÄ±lÄ±nÄ±r.</summary>
    protected virtual Task<IQueryable<TEntity>> ScopeToOwnersAsync(IQueryable<TEntity> source, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        Task.FromResult(ScopeToOwners(source, owners));

    // e => owners.Contains(e.OwnerId): kapsam sorguda uygulanır, sayfalama ve toplam doğru kalır. Sorumlusu boş kayıt eşleşmez.
    private static Expression<Func<TEntity, bool>> OwnedBy(IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(id => (Guid?)id).ToList();
        var entity = Expression.Parameter(typeof(TEntity), "e");
        var owner = Expression.Property(entity, nameof(IOwnedEntity.OwnerId));
        var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(Guid?)], Expression.Constant(ids), owner);
        return Expression.Lambda<Func<TEntity, bool>>(contains, entity);
    }

    public async Task<RecordData> CreateAsync(JsonObject values, CancellationToken cancellationToken)
    {
        var entity = new TEntity();
        (values, var linked) = await PrepareNewAsync(entity, values, cancellationToken);
        var sharedBefore = linked ? SharedState(entity) : null;
        await ApplyAsync(entity, values, isNew: true, cancellationToken);
        if (linked && SharedChanged(entity, sharedBefore))
        {
            SharedOf(entity)!.Touch();
        }

        if (DefaultsOwnerToCurrentUser && FieldsByName.TryGetValue(OwnerField, out var owner) && owner.Read(entity) is null)
        {
            owner.Write(entity, context.CurrentUserId);
        }

        // Verilmeyen (veya boş gönderilen) zorunlu liste alanı listenin varsayılanını alır: tanımın varsayılanı etkinse o,
        // değilse ilk etkin değer (ör. ilk aşama).
        foreach (var field in Fields.Where(f => f.ChoiceListKey is not null && !f.Nullable && (!values.ContainsKey(f.Name) || f.IsOmitted(values[f.Name]))))
        {
            var list = await context.ChoiceLists.GetAsync(field.ChoiceListKey!, cancellationToken);
            field.Write(entity, list.DefaultValue?.Key);
        }

        OnCreated(entity);
        await CreatedAsync(entity, cancellationToken);
        Data.Set<TEntity>().Add(entity);
        return ToData(entity);
    }

    public async Task<RecordData?> UpdateAsync(Guid id, JsonObject values, long? expectedVersion, CancellationToken cancellationToken)
    {
        var entity = await Load(Data.Set<TEntity>()).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null || await IsDetailHiddenAsync(entity, cancellationToken))
        {
            return null;
        }

        EnsureVersion(entity, expectedVersion);
        await LoadDerivedAsync([entity], cancellationToken);
        var sharedBefore = SharedState(entity);
        var before = OwnValues(entity, sharedBefore);
        await ApplyAsync(entity, values, isNew: false, cancellationToken);

        // Ortak alanların değişikliği ortak kaydın, diğerleri uzantının sürümünü artırır; kaydın sürümü ikisinden oluşur.
        if (!JsonNode.DeepEquals(before, OwnValues(entity, sharedBefore)))
        {
            entity.Touch();
        }

        if (SharedChanged(entity, sharedBefore))
        {
            SharedOf(entity)!.Touch();
        }

        return ToData(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, long? expectedVersion, CancellationToken cancellationToken)
    {
        var entity = await Load(Data.Set<TEntity>()).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null || await IsDetailHiddenAsync(entity, cancellationToken))
        {
            return false;
        }

        EnsureVersion(entity, expectedVersion);
        await LoadDerivedAsync([entity], cancellationToken);
        await BeforeDeleteAsync(entity, cancellationToken);
        Data.Set<TEntity>().Remove(entity);
        return true;
    }

    /// <summary>Varsayılanlar (sorumlu, liste değerleri) atandıktan sonra, kayıt eklenmeden hemen önce.</summary>
    protected virtual void OnCreated(TEntity entity)
    {
    }

    /// <summary><see cref="OnCreated"/>'in ardından, kayıt eklenmeden hemen önce; beklemeli iş içindir (ör. ortak seriden belge numarası almak).</summary>
    protected virtual Task CreatedAsync(TEntity entity, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Sorumlusu verilmeyen yeni kayıt, kaydı oluşturana atanır. Atanmamış kayıt havuzu olan türler (Lead) kapatır.</summary>
    protected virtual bool DefaultsOwnerToCurrentUser => true;

    /// <summary>Kayıt silinmeden önce (ör. kayda ait alt kayıtları kaldırmak için).</summary>
    protected virtual Task BeforeDeleteAsync(TEntity entity, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Tabloda tutulmayan türetilmiş alanları (ör. alt tablodan üretilen özet) doldurur; okumada ve güncellemede değişiklik
    /// öncesi hal alınmadan önce çağrılır, böylece denetim farkının eski değeri doğru olur.
    /// </summary>
    protected virtual Task LoadDerivedAsync(IReadOnlyList<TEntity> items, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Entity'yle birlikte yüklenecekler (ör. ortak kayıt: <c>Include(c =&gt; c.Party)</c>).</summary>
    protected virtual IQueryable<TEntity> Load(IQueryable<TEntity> source) => source;

    /// <summary>
    /// Yeni kaydı alanlar yazılmadan önce hazırlar (ör. ortak kayda bağlar). <c>Linked</c>: mevcut bir ortak kayda
    /// bağlandı; o zaman değişen ortak alanlar ortak kaydın sürümünü artırır. Veriye bağlı kural geçmezse
    /// <see cref="RecordValidationException"/>.
    /// </summary>
    protected virtual Task<(JsonObject Values, bool Linked)> PrepareNewAsync(TEntity entity, JsonObject values, CancellationToken cancellationToken) =>
        Task.FromResult((values, false));

    /// <summary>Alanlar yazıldıktan sonra (ör. ortak kaydı eşitlemek için); oluşturma ve güncellemede çağrılır.</summary>
    protected virtual Task AppliedAsync(TEntity entity, JsonObject values, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Entity'nin uzantısı olduğu ortak kayıt; yoksa null.</summary>
    protected virtual SharedEntity? SharedOf(TEntity entity) => null;

    /// <summary>Ortak kaydın alanları (değişip değişmediğini anlamak için); ortak kaydı olmayanda null.</summary>
    protected virtual JsonObject? SharedState(TEntity entity) => null;

    private bool SharedChanged(TEntity entity, JsonObject? before) =>
        before is not null && !JsonNode.DeepEquals(before, SharedState(entity));

    // Kaydın ortak kayda ait olmayan alanları.
    private JsonObject OwnValues(TEntity entity, JsonObject? shared)
    {
        var values = ToData(entity).Values;
        foreach (var (name, _) in shared ?? [])
        {
            values.Remove(name);
        }

        return values;
    }

    /// <summary>
    /// Kaydın sürümü: ortak kaydın uzantısında iki sürümden oluşur (yeni kayıtta 1), böylece başka bir modülün ortak kayıtta
    /// yaptığı değişiklik de eski sürümle gelen güncellemeyi 409 ile durdurur. Her değişiklikte artar.
    /// </summary>
    private long RecordVersion(TEntity entity) =>
        SharedOf(entity) is { } shared ? entity.Version + shared.Version - 1 : entity.Version;

    /// <summary>İş akışı kapısı açık mı? Durum gibi alanlar yalnızca kapı açıkken yazılır (varsayılan: Lead kapısı).</summary>
    protected virtual bool GateOpen => context.LeadGate.IsOpen;

    /// <summary>
    /// Çağıranın ayrıntısını göremeyeceği kayıtların kimlikleri (ör. özel aktivite). Bu kayıtlar okumada <see cref="Mask"/> ile
    /// daraltılır; güncelleme ve silmede "bulunamadı" gibi yanıtlanır, aramada eşleşmez.
    /// </summary>
    protected virtual Task<IReadOnlySet<Guid>> HiddenDetailsAsync(IReadOnlyList<TEntity> items, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());

    /// <summary>Ayrıntısı gizlenen kaydın çağırana gösterilen daraltılmış hali (ör. yalnızca meşguliyet).</summary>
    protected virtual RecordData Mask(TEntity entity, RecordData full) => full;

    /// <summary>Kapsamdan bağımsız, her okumada uygulanan kısıt (ör. gizli ayrıntıya bağlı alt kayıtların hiç görünmemesi).</summary>
    protected virtual Task<IQueryable<TEntity>> RestrictAsync(IQueryable<TEntity> source, CancellationToken cancellationToken) =>
        Task.FromResult(source);

    /// <summary>Arama; gizli ayrıntıları eşleştirmemek için alt sınıf asenkron geçersiz kılabilir.</summary>
    protected virtual Task<IQueryable<TEntity>> SearchAsync(IQueryable<TEntity> source, string term, CancellationToken cancellationToken) =>
        Task.FromResult(Search(source, term));

    private async Task<bool> IsDetailHiddenAsync(TEntity entity, CancellationToken cancellationToken) =>
        (await HiddenDetailsAsync([entity], cancellationToken)).Contains(entity.Id);

    private async Task<List<RecordData>> ToReadDataAsync(IReadOnlyList<TEntity> items, CancellationToken cancellationToken)
    {
        await LoadDerivedAsync(items, cancellationToken);
        var hidden = await HiddenDetailsAsync(items, cancellationToken);
        return [.. items.Select(e => hidden.Contains(e.Id) ? Mask(e, ToData(e)) : ToData(e))];
    }

    /// <summary>Liste sırası. Eşit kayıtlar kimliğe göre sıralanır; sayfalar kararlı kalır.</summary>
    protected abstract IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source);

    /// <summary>Liste süzgeçleriyle gelen <c>sort</c> anahtarını kabul eden depolar anahtar listesini verir (ör. <c>name</c>, <c>-name</c>); diğerleri için "sort" bilinmeyen süzgeçtir.</summary>
    protected virtual IReadOnlyCollection<string>? SortKeys => null;

    /// <summary>İstenen sıralama (yalnızca <see cref="SortKeys"/> içindeki anahtarlar gelir); varsayılan sıra için null.</summary>
    protected virtual IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source, string? sort) => Order(source);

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
            var filtered = Filters.TryGetValue(name, out var filter)
                ? filter(source, value, context)
                : AsyncFilters.TryGetValue(name, out var asyncFilter)
                    ? await asyncFilter(source, value, context, cancellationToken)
                    : null;
            if (filter is null && !AsyncFilters.ContainsKey(name))
            {
                errors.Add(new RecordFieldError(name, ServerMessages.Validation.UnknownFilter));
            }
            else if (filtered is not null)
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

    private RecordData ToData(TEntity entity)
    {
        var values = new JsonObject();
        foreach (var field in Fields.Where(f => !f.WriteOnly))
        {
            values[field.Name] = field.Read(entity);
        }

        values[RecordFields.Custom] = entity.CustomFields is null ? new JsonObject() : JsonNode.Parse(entity.CustomFields);
        return new RecordData(EntityKey, entity.Id, RecordVersion(entity), values);
    }

    /// <summary>
    /// Yalnızca verilen alanları yazar (kısmi güncelleme). Değerler <see cref="Validate"/>'ten geçmiştir. Liste alanının
    /// değeri firmanın listesinde olmalıdır; pasif değer yalnızca kayıtta zaten varsa kalabilir.
    /// </summary>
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
            if (field.IsOmitted(node))
            {
                continue;
            }

            // Durum gibi alanlar yalnızca iş akışı kapısı açıkken yazılır; genel uçlardan gelen değer yok sayılır.
            // Sorumlu gibi "güncellemede kapılı" alan, kullanıcı devrinde (ADR-0004, neden: transfer) de değişebilir.
            var transfer = context.CommandReason == EventReasons.Transfer;
            if ((field.SystemOnly || (field.GatedOnUpdate && !isNew && !transfer)) && !GateOpen)
            {
                continue;
            }

            var value = field.Parse(node).Value;

            if (field.CreateOnly)
            {
                // Oluştururken PrepareNewAsync kullanır; sonra değiştirilemez (boş değer verilmemiş sayılır).
                if (!isNew && value is not null && !JsonNode.DeepEquals(field.Read(entity), JsonValue.Create(value.ToString())))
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

        await AppliedAsync(entity, values, cancellationToken);
    }

    private void EnsureVersion(TEntity entity, long? expectedVersion)
    {
        if (expectedVersion is { } expected && expected != RecordVersion(entity))
        {
            throw new RecordConflictException(ServerMessages.Record.ConcurrencyVersion(expected, RecordVersion(entity)));
        }
    }
}
