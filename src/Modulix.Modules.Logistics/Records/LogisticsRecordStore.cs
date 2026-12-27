using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Lojistik kayıt depolarının ortak kalıbı (diğer modüllerdeki kayıt deposu ile aynı sözleşme). Alt sınıf yalnızca anahtarı, izinleri,
/// alan listesini, filtreleri, sıralamayı ve aramayı verir. Kaydetmez: boru hattı kaydı, audit'i ve olayı tek seferde yazar.
/// Tenant filtresi ve RLS <see cref="IModuleData"/> üzerinden uygulanır. Şirket kapsamlı kayıtlar (<see cref="LogisticsCompanyEntity"/>) ayrıca şirket
/// kapsamındadır (<see cref="IRecordStore.CompanyField"/>, ADR-0008): liste erişilebilir şirketlerle süzülür, şirket oluştururken belirlenir (durak,
/// kanıt ve masraf bağlı olduğu seferden ya da sevkiyattan devralır, <see cref="InheritCompanyAsync"/>) ve sonra değişmez (boru hattı denetler).
/// Veri kapsamı (<see cref="LogisticsOwnerScope"/>): talep, sevkiyat ve sefer kendi sorumlusuyla, alt kayıtlar üst kaydıyla süzülür
/// (<see cref="OwnerScopeKey"/>). Kademeli etkide (<see cref="LogisticsWorkflowGate.Cascade"/>) kapsam uygulanmaz.
/// </summary>
internal abstract class LogisticsRecordStore<TEntity>(LogisticsStoreContext context) : IRecordStore, IRecordWriteGuard
    where TEntity : LogisticsEntityBase, new()
{
    protected const string CompanyField = LogisticsCompanyScope.CompanyField;

    private static readonly IReadOnlyDictionary<string, RecordFilter<TEntity>> NoFilters = new Dictionary<string, RecordFilter<TEntity>>();

    private Dictionary<string, RecordField<TEntity>>? fieldsByName;

    public abstract string EntityKey { get; }

    /// <summary>Lisans kontrolü modül düzeyindedir: modül tenant için açıksa tüm kayıtları kullanılabilir.</summary>
    public string FeatureKey => EntityKey;

    /// <summary>Şirket kapsamlı türde şirket alanının adı; şirketler arasında ortak türde (sürücü, güzergâh) yok.</summary>
    string? IRecordStore.CompanyField => LogisticsCompanyScope.IsScoped<TEntity>() ? CompanyField : null;

    /// <summary>Veri kapsamının çözüldüğü kayıt türü (alt kayıtta üst tür); <c>null</c> ise tür kapsamsızdır.</summary>
    protected virtual string? OwnerScopeKey => null;

    string? IRecordStore.OwnerField => OwnerScopeKey == EntityKey ? Field.OwnerName : null;

    bool IRecordStore.UsesOwnerScope => OwnerScopeKey is not null && !context.Gate.Cascade;

    string IRecordStore.ScopeEntityKey => OwnerScopeKey ?? EntityKey;

    Task<bool> IRecordStore.IsInOwnerScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        IsInScopeAsync(record, owners, cancellationToken);

    /// <summary>Kayıt (henüz kaydedilmemiş olabilir) kapsamda mı; kapsamlı her tür ezer.</summary>
    protected virtual Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>Listeye kapsamı sorguda uygular (sayfalama ve toplam doğru kalır).</summary>
    protected virtual IQueryable<TEntity> ScopeToOwners(IQueryable<TEntity> source, IReadOnlySet<Guid> owners) => source;

    /// <summary><c>ownerId</c> süzgeci; sorumlusu olmayan türde <c>null</c> (bilinmeyen süzgeç).</summary>
    protected virtual IQueryable<TEntity>? FilterByOwner(IQueryable<TEntity> source, Guid ownerId) => null;

    /// <summary>
    /// Kapsamda okunan kayıt yazılabilir mi (boru hattı depoya işlemi söylemediği için güncelleme, silme ve dosya yazmada depo ayrıca sorar).
    /// Talep, sevkiyat ve seferde yalnız sorumlu üzerinden; alt kayıtta üst kaydın güncelleme kapsamıyla.
    /// </summary>
    protected virtual Task<bool> CanWriteAsync(TEntity entity, CancellationToken cancellationToken) => Task.FromResult(true);

    /// <summary>
    /// Kayıt silme kapsamında mı? Sürücü bağı boru hattının silme kapısını da genişlettiği için sorumlu alanı olan depo yalnız sorumluya, silme
    /// kapsamıyla bakar. Alt kayıtta silme üst kaydın güncellemesidir; varsayılan budur.
    /// </summary>
    protected virtual Task<bool> CanDeleteAsync(TEntity entity, CancellationToken cancellationToken) => CanWriteAsync(entity, cancellationToken);

    /// <summary>Alt kayıt: oluştururken de üst kaydın güncelleme kapsamı denetlenir.</summary>
    protected virtual bool ChecksScopeOnCreate => false;

    /// <summary>
    /// Sürücü bağı boru hattının atama denetimini genişlettiği için (sefer ve sevkiyat) yeni sorumlunun atama kapsamında olduğu ayrıca denetlenir.
    /// </summary>
    protected virtual bool ChecksNewOwner => false;

    /// <summary>Güncellemede sorumludan başka hiçbir değer değişmedi: kilitli durumda da kabul edilir.</summary>
    protected bool OwnerOnlyChange { get; private set; }

    private async Task<bool> MayWriteAsync(TEntity entity, CancellationToken cancellationToken) =>
        context.Gate.Cascade || await CanWriteAsync(entity, cancellationToken);

    private async Task EnsureCanWriteAsync(TEntity entity, CancellationToken cancellationToken)
    {
        if (!await MayWriteAsync(entity, cancellationToken))
        {
            throw new RecordAccessDeniedException(ServerMessages.Record.PermissionDenied);
        }
    }

    async Task<bool> IRecordStore.AllowsRowWriteAsync(Guid id, RecordOperation operation, CancellationToken cancellationToken)
    {
        if (await Data.Set<TEntity>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken) is not { } entity)
        {
            return true;
        }

        // UpdateAsync ve DeleteAsync'teki kuralın aynısı.
        return operation == RecordOperation.Delete
            ? context.Gate.Cascade || await CanDeleteAsync(entity, cancellationToken)
            : await MayWriteAsync(entity, cancellationToken);
    }

    /// <summary>
    /// Kayıt düzeyinde yan yazma kuralı (ADR-0040 K2, ADR-0038 bölüm 24): kayda dosya eklemek ve silmek, tür izninden sonra kaydın kendi kuralına da
    /// uymalıdır. Kural <see cref="FileWriteDeniedAsync"/>'tedir; kayıt bulunamazsa karar okuma denetimine kalır.
    /// </summary>
    public async Task<ServerMessage?> WriteDeniedAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await Data.Set<TEntity>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken) is not { } entity)
        {
            return null;
        }

        // Dosya deposu okuma kapsamı ve tür iznine bakar; güncelleme kapsamı burada denetlenir.
        return await MayWriteAsync(entity, cancellationToken)
            ? await FileWriteDeniedAsync(entity, cancellationToken)
            : ServerMessages.Record.PermissionDenied;
    }

    protected abstract string ReadPermission { get; }

    protected abstract string WritePermission { get; }

    protected abstract IReadOnlyList<RecordField<TEntity>> Fields { get; }

    protected virtual IReadOnlyDictionary<string, RecordFilter<TEntity>> Filters => NoFilters;

    protected LogisticsStoreContext Context => context;

    /// <summary>
    /// Doluysa kayıt oluşturulduktan sonra <b>değiştirilemez ve silinemez</b>: güncelleme ve silme bu iletiyle çakışma (409) döner. Yalnızca eklenen kayıtlar
    /// (stok hareket defteri, ADR-0032 K13) ve türetilmiş kayıtlar (bakiye) kullanır.
    /// </summary>
    protected virtual ServerMessage? ImmutableMessage => null;

    /// <summary>Doluysa bu kayıt türü genel uçtan oluşturulamaz (yalnızca okunur; örn. bakiye defterden türetilir).</summary>
    protected virtual ServerMessage? CreateBlockedMessage => null;

    private IModuleData Data => context.Data;

    private Dictionary<string, RecordField<TEntity>> FieldsByName => fieldsByName ??= Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);

    /// <summary>İş akışı kapısı açıkken yazma izni eylemin iznidir (ör. talep onayı); okuma her zaman kayıt türünün okuma iznidir.</summary>
    public string? PermissionFor(RecordOperation operation) =>
        operation == RecordOperation.Read ? ReadPermission : context.Gate.Permission ?? WritePermission;

    /// <summary>Tüm lojistik kayıtlarına özel alan eklenebilir (Y9a).</summary>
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
        if (entity is null)
        {
            return null;
        }

        await PrepareAsync([entity], cancellationToken);
        return ToData(entity);
    }

    public async Task<RecordPage> QueryAsync(RecordQuery query, CancellationToken cancellationToken)
    {
        var (queryFilters, sort) = SplitSort(query.Filters);
        var source = ApplyFilters(Data.Set<TEntity>().AsNoTracking(), queryFilters);

        // Şirket kapsamı (ADR-0008): yalnızca erişilebilir şirketlerin kayıtları; null = süzgeç yok (bütün şirketler ya da arka plan).
        source = LogisticsCompanyScope.Restrict(source, query.Companies);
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
        await PrepareAsync(items, cancellationToken);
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

        await ApplyAsync(entity, values, before: null, cancellationToken);
        await DefaultOwnerAsync(entity, cancellationToken);

        // Şirketsiz kayıt olmaz: boru hattı şirket bağlamı yoksa (arka plan) değeri doldurmaz; bağlı kayıttan devralınan şirket değeri üstten ezer.
        if (entity is LogisticsCompanyEntity scoped)
        {
            await InheritCompanyAsync(entity, cancellationToken);
            if (scoped.CompanyId == Guid.Empty)
            {
                throw new RecordValidationException([new RecordFieldError(CompanyField, ServerMessages.Record.CompanyRequired)]);
            }
        }

        Data.Set<TEntity>().Add(entity);
        await PrepareAsync([entity], cancellationToken);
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

        await EnsureCanWriteAsync(entity, cancellationToken);
        EnsureVersion(entity, expectedVersion);
        await PrepareAsync([entity], cancellationToken);
        var before = ToData(entity).Values;
        await ApplyAsync(entity, values, before, cancellationToken);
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

        if (!context.Gate.Cascade && !await CanDeleteAsync(entity, cancellationToken))
        {
            throw new RecordAccessDeniedException(ServerMessages.Record.PermissionDenied);
        }

        EnsureVersion(entity, expectedVersion);
        await BeforeDeleteAsync(entity, cancellationToken);
        Data.Set<TEntity>().Remove(entity);
        return true;
    }

    /// <summary>
    /// Bu kayda dosya eklenemez/silinemezse nedeni (403). Varsayılan: kural yok (tür güncelleme izni yeter). Kaydı yalnızca belirli durumda
    /// değiştirilebilen ya da değişmeyen depolar (ör. onaylanmış masraf, teslim kanıtı) aynı kuralı burada da verir; yoksa dosya kaydın kuralını atlatır.
    /// </summary>
    protected virtual Task<ServerMessage?> FileWriteDeniedAsync(TEntity entity, CancellationToken cancellationToken) => Task.FromResult<ServerMessage?>(null);

    /// <summary>
    /// Kayıtlar dışarı verilmeden önce, hesaplanan alanların ihtiyaç duyduğu bağlı veriyi toplu yükler (ör. masrafın seferi iptal edildi mi). Liste
    /// sayfası için tek sorgu atılır; varsayılan bir şey yapmaz.
    /// </summary>
    protected virtual Task PrepareAsync(IReadOnlyCollection<TEntity> entities, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Şirketi bağlı olduğu kayıttan devralan türler (durak ve masraf seferden, kanıt sevkiyattan, sevkiyat talepten) şirketi burada yazar; istemcinin
    /// gönderdiği değer ezilir. Varsayılan bir şey yapmaz (talep ve sefer: boru hattının verdiği aktif şirket ya da istemcinin erişilebilir seçimi).
    /// </summary>
    protected virtual Task InheritCompanyAsync(TEntity entity, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Sorumlu alanı olan türde verilmeyen sorumlu işlemi yapana atanır; kademeli etkide devralınan (boş dahi) değer kalır.</summary>
    private async Task DefaultOwnerAsync(TEntity entity, CancellationToken cancellationToken)
    {
        if (!context.Gate.Cascade && FieldsByName.TryGetValue(Field.OwnerName, out var owner) && owner.Read(entity) is null)
        {
            owner.Write(entity, await context.DefaultOwnerAsync(cancellationToken));
        }
    }

    /// <summary>Kayıt silinmeden önce (bağlı kayıtları denetlemek ya da kaldırmak için).</summary>
    protected virtual Task BeforeDeleteAsync(TEntity entity, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Alanlar yazıldıktan sonra (çapraz alan kuralları, benzersizlik); oluşturma ve güncellemede çağrılır.</summary>
    protected virtual Task AppliedAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken) => Task.CompletedTask;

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

    private IQueryable<TEntity> ApplyFilters(IQueryable<TEntity> source, IReadOnlyDictionary<string, string>? filters)
    {
        if (filters is null)
        {
            return source;
        }

        var errors = new List<RecordFieldError>();
        foreach (var (name, value) in filters)
        {
            // Şirket süzgeci her şirket kapsamlı türde vardır (ör. sefere eklenebilecek sevkiyat adayları seferin şirketiyle listelenir).
            if (name == CompanyField && LogisticsCompanyScope.IsScoped<TEntity>())
            {
                if (FilterValue.Id(value) is { } company)
                {
                    source = LogisticsCompanyScope.InCompany(source, company);
                }
                else
                {
                    errors.Add(new RecordFieldError(name, ServerMessages.Validation.InvalidFilterValue));
                }

                continue;
            }

            if (name == Field.OwnerName && OwnerScopeKey == EntityKey)
            {
                // "me" isteği yapan kullanıcıdır.
                Guid? owner = string.Equals(value, "me", StringComparison.OrdinalIgnoreCase) ? context.CurrentUserId : FilterValue.Id(value);
                if (owner is { } ownerId && FilterByOwner(source, ownerId) is { } owned)
                {
                    source = owned;
                }
                else
                {
                    errors.Add(new RecordFieldError(name, ServerMessages.Validation.InvalidFilterValue));
                }

                continue;
            }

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
    private async Task ApplyAsync(TEntity entity, JsonObject values, JsonObject? before, CancellationToken cancellationToken)
    {
        var isNew = before is null;
        OwnerOnlyChange = false;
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

        if (isNew)
        {
            // Üst kayıt okunamıyorsa yukarıda "bulunamadı" verildi; okunup güncellenemiyorsa 403.
            if (ChecksScopeOnCreate)
            {
                await EnsureCanWriteAsync(entity, cancellationToken);
            }
        }
        else
        {
            await ApplyOwnerRulesAsync(entity, before!, cancellationToken);
        }

        await AppliedAsync(entity, values, isNew, cancellationToken);
    }

    private async Task ApplyOwnerRulesAsync(TEntity entity, JsonObject before, CancellationToken cancellationToken)
    {
        if (OwnerScopeKey != EntityKey)
        {
            return;
        }

        var after = ToData(entity).Values;
        if (JsonNode.DeepEquals(before[Field.OwnerName], after[Field.OwnerName]))
        {
            return;
        }

        // İki yönde karşılaştırılır: önceki kayıtta hiç bulunmayan bir anahtar (ör. yeni doldurulan özel alan) da değişikliktir.
        OwnerOnlyChange = before.All(p => p.Key == Field.OwnerName || JsonNode.DeepEquals(p.Value, after[p.Key]))
            && after.All(p => p.Key == Field.OwnerName || JsonNode.DeepEquals(p.Value, before[p.Key]));

        Guid? owner = after[Field.OwnerName] is { } node ? Guid.Parse(node.GetValue<string>()) : null;
        if (ChecksNewOwner && !context.Gate.Cascade
            && !await LogisticsOwnerScope.OwnsAsync(context.Access, EntityKey, owner, RecordScopeOperation.Assign, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError(Field.OwnerName, ServerMessages.Record.OwnerOutOfScope)]);
        }
    }

    private static void EnsureVersion(TEntity entity, long? expectedVersion)
    {
        if (expectedVersion is { } expected && expected != entity.Version)
        {
            throw new RecordConflictException(ServerMessages.Record.ConcurrencyVersion(expected, entity.Version));
        }
    }
}
