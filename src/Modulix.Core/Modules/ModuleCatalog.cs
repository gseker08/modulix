using System.Text.RegularExpressions;
using Modulix.Core.Contracts.Credentials;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Settings;

namespace Modulix.Core.Modules;

/// <summary>
/// Uygulamada kayıtlı modüller ve izinleri. Açılışta bir kez oluşturulur; anahtar biçimi,
/// tekrar eden modül veya izin, modül anahtarıyla başlamayan izin varsa uygulama açılmaz.
/// </summary>
public sealed partial class ModuleCatalog
{
    /// <summary>Abonelik anahtarının en fazla uzunluğu (teslim satırında saklanır).</summary>
    public const int SubscriptionKeyMaxLength = 100;

    private readonly Dictionary<string, IModule> modules;
    private readonly Dictionary<string, PermissionDefinition> permissions;
    private readonly Dictionary<string, AuditedEntity> auditedEntities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SettingDefinition> readAuditSettings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string ModuleKey, SettingDefinition Definition)> settings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<SensitiveFields>> sensitiveFields = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string ModuleKey, CustomizableEntity Entity)> customizable = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string ModuleKey, ChoiceListDefinition List)> choiceLists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string ModuleKey, LookupDefinition Lookup)> lookups = new(StringComparer.Ordinal);
    private readonly List<SharedRecordAccess> sharedAccess = [];
    private readonly Dictionary<string, (string ModuleKey, CredentialOwner Owner)> credentialOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Modulix.Core.Contracts.Numbering.NumberSeriesDefinition> numberSeries = new(StringComparer.Ordinal);
    private readonly List<(string ModuleKey, Modulix.Core.Contracts.Numbering.NumberSeriesDefinition Series)> numberSeriesOwners = [];
    private readonly Dictionary<string, (string ModuleKey, EventSubscription Subscription)> subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string ModuleKey, BusinessEventDefinition Definition)> businessEvents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string ModuleKey, ModuleJobDefinition Job)> jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> eventSchemaVersions = new(DomainEventTypes.SchemaVersions, StringComparer.Ordinal);

    public ModuleCatalog(IEnumerable<IModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);

        this.modules = new Dictionary<string, IModule>(StringComparer.Ordinal);
        permissions = new Dictionary<string, PermissionDefinition>(StringComparer.Ordinal);

        foreach (var module in modules)
        {
            if (!AccessKeys.IsValidModuleKey(module.Key))
            {
                throw new InvalidOperationException(
                    $"Geçersiz modül anahtarı: '{module.Key}' ({module.GetType().Name}). Küçük harf ve rakam, 2-{AccessKeys.ModuleKeyMaxLength} karakter.");
            }

            if (!this.modules.TryAdd(module.Key, module))
            {
                throw new InvalidOperationException($"Modül anahtarı iki kez kayıtlı: '{module.Key}'.");
            }

            foreach (var permission in module.Permissions)
            {
                if (!AccessKeys.IsValidPermissionKey(permission.Key)
                    || AccessKeys.ModuleOf(permission.Key) != module.Key)
                {
                    throw new InvalidOperationException(
                        $"Geçersiz izin anahtarı: '{permission.Key}' ({module.Key}). Biçim: '{module.Key}.kaynak.işlem'.");
                }

                if (!permissions.TryAdd(permission.Key, permission))
                {
                    throw new InvalidOperationException($"İzin iki kez tanımlı: '{permission.Key}'.");
                }
            }

            ValidateTemplates(module);

            foreach (var entity in module.AuditedEntities)
            {
                if (!entity.EntityKey.StartsWith(module.Key + ".", StringComparison.Ordinal) || !auditedEntities.TryAdd(entity.EntityKey, entity))
                {
                    throw new InvalidOperationException(
                        $"Geçersiz veya tekrar eden denetim kayıt türü: '{entity.EntityKey}' ({module.Key}). Biçim: '{module.Key}.tür'.");
                }
            }

            foreach (var sensitive in module.SensitiveFields)
            {
                if (!sensitive.EntityKey.StartsWith(module.Key + ".", StringComparison.Ordinal)
                    || !module.Permissions.Any(p => p.Key == sensitive.Permission)
                    || sensitive.Fields.Count == 0)
                {
                    throw new InvalidOperationException(
                        $"Geçersiz hassas alan tanımı: '{sensitive.EntityKey}' ({module.Key}). Kayıt türü ve izin modülün olmalı, en az bir alan verilmeli.");
                }

                (sensitiveFields.TryGetValue(sensitive.EntityKey, out var list) ? list : sensitiveFields[sensitive.EntityKey] = []).Add(sensitive);
            }

            foreach (var entity in module.CustomizableEntities)
            {
                if (!entity.EntityKey.StartsWith(module.Key + ".", StringComparison.Ordinal) || !customizable.TryAdd(entity.EntityKey, (module.Key, entity)))
                {
                    throw new InvalidOperationException(
                        $"Geçersiz veya tekrar eden özelleştirilebilir kayıt türü: '{entity.EntityKey}' ({module.Key}).");
                }
            }

            foreach (var list in module.ChoiceLists)
            {
                ValidateChoiceList(module.Key, list);
                if (!choiceLists.TryAdd(list.Key, (module.Key, list)))
                {
                    throw new InvalidOperationException($"Seçim listesi iki kez tanımlı: '{list.Key}'.");
                }
            }

            foreach (var lookup in module.Lookups)
            {
                ValidateLookup(module, lookup);
                if (!lookups.TryAdd(lookup.Key, (module.Key, lookup)))
                {
                    throw new InvalidOperationException($"Lookup iki kez tanımlı: '{lookup.Key}'.");
                }
            }

            RegisterForms(module);
            RegisterImports(module);

            foreach (var access in module.SharedRecordAccess)
            {
                if (!SharedEntities.All.Contains(access.EntityKey)
                    || !module.Permissions.Any(p => p.Key == access.ReadPermission)
                    || (access.WritePermission is { } write && !module.Permissions.Any(p => p.Key == write)))
                {
                    throw new InvalidOperationException(
                        $"Geçersiz ortak kayıt erişimi: '{access.EntityKey}' ({module.Key}). Kayıt türü ortak kayıt, izinler modülün olmalı.");
                }

                sharedAccess.Add(access);
            }

            foreach (var reference in module.SharedRecordReferences)
            {
                if (!SharedEntities.All.Contains(reference.SharedEntityKey)
                    || !reference.EntityKey.StartsWith(module.Key + ".", StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(reference.Field))
                {
                    throw new InvalidOperationException(
                        $"Geçersiz ortak kayıt referansı: '{reference.EntityKey}.{reference.Field}' ({module.Key}).");
                }
            }

            foreach (var owner in module.CredentialOwners)
            {
                if (!owner.EntityKey.StartsWith(module.Key + ".", StringComparison.Ordinal)
                    || !CredentialCategories.All.Contains(owner.Category)
                    || string.IsNullOrWhiteSpace(owner.DisplayName)
                    || !module.Permissions.Any(p => p.Key == owner.ReadPermission)
                    || !credentialOwners.TryAdd(owner.EntityKey, (module.Key, owner)))
                {
                    throw new InvalidOperationException(
                        $"Geçersiz süreli belge sahibi: '{owner.EntityKey}' ({module.Key}). Kayıt türü ve okuma izni modülün olmalı, kategori tanımlı olmalı, tür bir kez bildirilmeli.");
                }
            }

            foreach (var series in module.NumberSeries)
            {
                if (!series.IsValid
                    || !series.Key.StartsWith(module.Key + ".", StringComparison.Ordinal)
                    || !numberSeries.TryAdd(series.Key, series))
                {
                    throw new InvalidOperationException(
                        $"Geçersiz belge serisi: '{series.Key}' ({module.Key}). Anahtar modül anahtarıyla başlamalı ve bir kez bildirilmeli; önek büyük harf ve rakamdan oluşmalı, basamak sayısı {Modulix.Core.Contracts.Numbering.NumberSeriesDefinition.MinDigits}-{Modulix.Core.Contracts.Numbering.NumberSeriesDefinition.MaxDigits} olmalı.");
                }

                numberSeriesOwners.Add((module.Key, series));
            }

            foreach (var businessEvent in module.BusinessEvents)
            {
                ValidateBusinessEvent(module, businessEvent);
                if (!businessEvents.TryAdd(businessEvent.EventType, (module.Key, businessEvent)))
                {
                    throw new InvalidOperationException($"İş olayı iki kez tanımlı: '{businessEvent.EventType}'.");
                }

                eventSchemaVersions[businessEvent.EventType] = businessEvent.SchemaVersion;
            }

            foreach (var subscription in module.EventSubscriptions)
            {
                ValidateSubscription(module, subscription);
                if (!subscriptions.TryAdd(subscription.Key, (module.Key, subscription)))
                {
                    throw new InvalidOperationException($"Olay aboneliği iki kez tanımlı: '{subscription.Key}'.");
                }
            }

            foreach (var job in module.Jobs)
            {
                ValidateJob(module, job);
                if (!jobs.TryAdd(job.Key, (module.Key, job)))
                {
                    throw new InvalidOperationException($"Zamanlanmış iş iki kez tanımlı: '{job.Key}'.");
                }
            }

            foreach (var setting in module.Settings)
            {
                ValidateSetting(module.Key, setting);
                if (!settings.TryAdd(setting.Key, (module.Key, setting)))
                {
                    throw new InvalidOperationException($"Ayar iki kez tanımlı: '{setting.Key}'.");
                }
            }

            RegisterFeatures(module);
        }

        // Sağlayıcı modül sonradan kaydolabildiği için bağımlı şablon izinleri bütün modüller okununca denetlenir (ADR-0005).
        ValidateTemplateDependencies(sensitiveFields.Values.SelectMany(l => l).Select(s => s.Permission).ToHashSet(StringComparer.Ordinal));

        // Okuma denetimi ayarı (ADR-0075): okuma denetimine girebilen kayıt türü olan her modüle üretilir. Ayar adlarının denetim kaydında
        // görünmesi için aşağıdaki seçenek üretiminden önce eklenir.
        foreach (var module in this.modules.Values.Where(m => ReadAuditRules.AuditableTypes(m).Count > 0))
        {
            var definition = ReadAuditRules.Definition(module);
            ValidateSetting(module.Key, definition);
            if (!settings.TryAdd(definition.Key, (module.Key, definition)))
            {
                throw new InvalidOperationException($"Ayar iki kez tanımlı: '{definition.Key}'.");
            }

            readAuditSettings.Add(module.Key, definition);
        }

        // Denetim kaydında ayarın adı gösterilir (ör. "core.regional.currency" yerine "Para birimi").
        if (auditedEntities.TryGetValue(CoreModule.AuditedEntityKeys.TenantSetting, out var settingEntity))
        {
            auditedEntities[settingEntity.EntityKey] = settingEntity with
            {
                Options = new Dictionary<string, IReadOnlyDictionary<string, string>>(settingEntity.Options)
                {
                    ["key"] = settings.Values.ToDictionary(s => s.Definition.Key, s => s.Definition.DisplayName, StringComparer.Ordinal),
                },
            };
        }

        if (!this.modules.ContainsKey(CoreModule.ModuleKey))
        {
            throw new InvalidOperationException($"Katalogda '{CoreModule.ModuleKey}' modülü yok.");
        }

        AddChoiceValueContributions();

        // Atama e-postası modüllerin sorumlu atanan kayıt türlerine gider (ADR-0007); yeni modül ek iş yapmadan katılır.
        // Sorumlu atanan tür yoksa abonelik de yoktur (boş liste "bütün türler" demektir).
        if (subscriptions.TryGetValue(CoreModule.Subscriptions.AssignmentEmail, out var assignment))
        {
            var owned = this.modules.Values.SelectMany(m => m.OwnedRecords).Select(t => t.EntityKey).Distinct().Order(StringComparer.Ordinal).ToList();
            if (owned.Count == 0)
            {
                subscriptions.Remove(assignment.Subscription.Key);
            }
            else
            {
                subscriptions[assignment.Subscription.Key] = (assignment.ModuleKey, assignment.Subscription with { EntityKeys = owned });
            }
        }

        // Giden webhook (ADR-0064) bütün beyan edilmiş iş olaylarını alır; iş olayı yoksa abonelik de yoktur. Webhook olayı olduğu gibi taşıdığından
        // en yeni sürümleri okuyabilir.
        if (subscriptions.TryGetValue(CoreModule.Subscriptions.Webhooks, out var webhooks))
        {
            if (businessEvents.Count == 0)
            {
                subscriptions.Remove(webhooks.Subscription.Key);
            }
            else
            {
                subscriptions[webhooks.Subscription.Key] = (webhooks.ModuleKey, webhooks.Subscription with
                {
                    EventTypes = [.. businessEvents.Keys.Order(StringComparer.Ordinal)],
                    EntityKeys = [],
                    MaxSchemaVersion = businessEvents.Values.Max(e => e.Definition.SchemaVersion),
                });
            }
        }

        // Abonelikler başka modüllerin kayıt türlerine ve iş olaylarına bağlanabilir (ADR-0039); türler bütün modüller okunduktan
        // sonra denetlenir.
        foreach (var (moduleKey, subscription) in subscriptions.Values)
        {
            var unknown = subscription.EntityKeys.Where(k => !auditedEntities.ContainsKey(k)).ToList();
            if (unknown.Count > 0)
            {
                throw new InvalidOperationException(
                    $"'{subscription.Key}' aboneliğinde bilinmeyen kayıt türü: {string.Join(", ", unknown)} ({moduleKey}).");
            }

            foreach (var eventType in subscription.EventTypes)
            {
                if (!eventSchemaVersions.TryGetValue(eventType, out var version))
                {
                    throw new InvalidOperationException($"'{subscription.Key}' aboneliğinde bilinmeyen olay türü: '{eventType}'.");
                }

                if (subscription.MaxSchemaVersion < version)
                {
                    throw new InvalidOperationException(
                        $"'{subscription.Key}' aboneliği '{eventType}' olayının {version}. sürümünü okuyamıyor (en fazla {subscription.MaxSchemaVersion}).");
                }
            }
        }

        Modules = [.. this.modules.Values.OrderBy(m => m.Key, StringComparer.Ordinal)];

        ValidateDependencies();

        // Kural yetenekleri izinlere, modüllere ve lookup'lara başvurur; hepsi okunduktan sonra doğrulanır (ADR-0027).
        RegisterAutomation();

        // Rapor veri kümeleri seçim listelerine, lookup'lara ve özelleştirilebilir kayıt türlerine başvurur (ADR-0035, dilim 3).
        RegisterReporting();
    }

    /// <summary>"Salt okur" şablonu: açık modüllerin tüm görüntüleme izinleri; çekirdek tanımlar.</summary>
    public const string ReadOnlyTemplateKey = "core.read-only";

    /// <summary>Core modülü ve verilen modüllerden katalog oluşturur.</summary>
    public static ModuleCatalog Create(params IModule[] modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return new ModuleCatalog([new CoreModule(), .. modules]);
    }

    /// <summary>Anahtara göre sıralı.</summary>
    public IReadOnlyList<IModule> Modules { get; }

    public IModule? Find(string moduleKey) => modules.GetValueOrDefault(moduleKey);

    public bool ContainsModule(string moduleKey) => modules.ContainsKey(moduleKey);

    /// <summary>Denetim kaydında gösterilen kayıt türü (Y5); tanımlı değilse <c>null</c>.</summary>
    public AuditedEntity? FindAuditedEntity(string entityKey) => auditedEntities.GetValueOrDefault(entityKey);

    /// <summary>Tüm denetim kayıt türleri, modül sırasıyla.</summary>
    public IEnumerable<AuditedEntity> AuditedEntities =>
        Modules.SelectMany(m => m.AuditedEntities).Select(e => auditedEntities[e.EntityKey]);

    /// <summary>Firma ayarının tanımı ve modülü (Y6); tanımlı değilse <c>null</c>.</summary>
    public (string ModuleKey, SettingDefinition Definition)? FindSetting(string key) =>
        settings.TryGetValue(key, out var setting) ? setting : null;

    /// <summary>Tüm firma ayarları, modül ve tanım sırasıyla.</summary>
    public IEnumerable<(string ModuleKey, SettingDefinition Definition)> Settings =>
        Modules.SelectMany(m => (readAuditSettings.TryGetValue(m.Key, out var generated) ? m.Settings.Append(generated) : m.Settings)
            .Select(s => (m.Key, s)));

    public bool ContainsPermission(string permissionKey) => permissions.ContainsKey(permissionKey);

    /// <summary>
    /// Kayıt türünün, verilen geçerli izinlerle görülemeyen hassas alanları (Y8b). Yönetici tüm izinlere sahip olduğu için
    /// onun için boştur; çağıran yöneticinin izin kümesini (tüm izinler) verir.
    /// </summary>
    public IReadOnlySet<string> HiddenFields(string entityKey, IReadOnlySet<string> grantedPermissions) =>
        sensitiveFields.TryGetValue(entityKey, out var list)
            ? list.Where(s => !grantedPermissions.Contains(s.Permission)).SelectMany(s => s.Fields).ToHashSet(StringComparer.Ordinal)
            : NoFields;

    private static readonly IReadOnlySet<string> NoFields = new HashSet<string>();

    /// <summary>Özel alan eklenebilen kayıt türü ve modülü (Y9a); tanımlı değilse null.</summary>
    public (string ModuleKey, CustomizableEntity Entity)? FindCustomizable(string entityKey) =>
        customizable.TryGetValue(entityKey, out var entity) ? entity : null;

    /// <summary>Özel alan eklenebilen kayıt türleri, modül ve tanım sırasıyla.</summary>
    public IEnumerable<(string ModuleKey, CustomizableEntity Entity)> CustomizableEntities =>
        Modules.SelectMany(m => m.CustomizableEntities.Select(e => (m.Key, e)));

    /// <summary>Düzenlenebilir seçim listesi ve modülü (Y9b); tanımlı değilse null.</summary>
    public (string ModuleKey, ChoiceListDefinition List)? FindChoiceList(string listKey) =>
        choiceLists.TryGetValue(listKey, out var list) ? list : null;

    /// <summary>Seçim listeleri (başka modüllerin katkı değerleri eklenmiş), modül ve tanım sırasıyla.</summary>
    public IEnumerable<(string ModuleKey, ChoiceListDefinition List)> ChoiceLists =>
        Modules.SelectMany(m => m.ChoiceLists.Select(l => choiceLists[l.Key]));

    /// <summary>Lookup tanımı ve modülü (ADR-0016); tanımlı değilse null.</summary>
    public (string ModuleKey, LookupDefinition Lookup)? FindLookup(string key) => lookups.TryGetValue(key, out var lookup) ? lookup : null;

    /// <summary>Lookup tanımları, modül ve tanım sırasıyla.</summary>
    public IEnumerable<(string ModuleKey, LookupDefinition Lookup)> Lookups => Modules.SelectMany(m => m.Lookups.Select(l => (m.Key, l)));

    /// <summary>Ortak kayıt türünü kullanan modüllerin bildirdiği izinler (ADR-0006).</summary>
    public IEnumerable<SharedRecordAccess> SharedAccessTo(string entityKey) => sharedAccess.Where(a => a.EntityKey == entityKey);

    /// <summary>Ortak kayıt türüne başvuran alanlar (ADR-0006), modül sırasıyla.</summary>
    public IEnumerable<SharedRecordReference> SharedReferencesTo(string entityKey) =>
        Modules.SelectMany(m => m.SharedRecordReferences).Where(r => r.SharedEntityKey == entityKey);

    /// <summary>Süreli belge taşıyabilen kayıt türü ve modülü (ADR-0038 K3); bildirilmemişse null.</summary>
    public (string ModuleKey, CredentialOwner Owner)? FindCredentialOwner(string entityKey) =>
        credentialOwners.TryGetValue(entityKey, out var owner) ? owner : null;

    /// <summary>Beyan edilmiş belge serisi (ADR-0049); bildirilmemişse null.</summary>
    public Modulix.Core.Contracts.Numbering.NumberSeriesDefinition? FindNumberSeries(string seriesKey) =>
        numberSeries.GetValueOrDefault(seriesKey);

    /// <summary>Beyan edilmiş belge serileri, modül ve beyan sırasıyla (ADR-0049 dilim 2a: firma yönetimi listesi).</summary>
    public IReadOnlyList<(string ModuleKey, Modulix.Core.Contracts.Numbering.NumberSeriesDefinition Series)> NumberSeries => numberSeriesOwners;

    /// <summary>Süreli belge taşıyabilen kayıt türleri, modül ve tanım sırasıyla.</summary>
    public IEnumerable<(string ModuleKey, CredentialOwner Owner)> CredentialOwners =>
        Modules.SelectMany(m => m.CredentialOwners.Select(o => (m.Key, o)));

    /// <summary>
    /// Erişimi sahip kaydın erişimi olan Core türü (süreli belge) için sahip türlerinin (modül, okuma izni) listesi; diğer türlerde null (türün kendi
    /// okuma izni geçerlidir). Bu türün kuralı bütün sahip türlerinin belgelerini kapsar: kural yazan, tenant'ta modülü açık <b>her</b> sahip türünü
    /// okuyabilmelidir ve kural bu okuma izinleriyle çalışır (yetki yükseltmesi yok). Sahibi bildirilmemişse liste boştur: tür kimseye görünmez.
    /// </summary>
    public IReadOnlyList<(string ModuleKey, string Permission)>? AutomationOwnerReads(string entityKey) =>
        entityKey == CredentialEntities.Credential ? [.. CredentialOwners.Select(o => (o.ModuleKey, o.Owner.ReadPermission))] : null;

    /// <summary>Olay aboneliği ve modülü (ADR-0007); tanımlı değilse null.</summary>
    public (string ModuleKey, EventSubscription Subscription)? FindSubscription(string key) =>
        subscriptions.TryGetValue(key, out var subscription) ? subscription : null;

    /// <summary>Olayın gideceği abonelikler (tür ve kayıt türü eşleşen), anahtar sırasıyla.</summary>
    public IEnumerable<(string ModuleKey, EventSubscription Subscription)> SubscriptionsFor(string eventType, string entityKey) =>
        subscriptions.Values.Where(s => s.Subscription.Matches(eventType, entityKey)).OrderBy(s => s.Subscription.Key, StringComparer.Ordinal);

    /// <summary>Modüllerin zamanlanmış işleri (ADR-0046), anahtar sırasıyla. Host'taki tek zamanlayıcı bunları çalıştırır.</summary>
    public IReadOnlyList<(string ModuleKey, ModuleJobDefinition Job)> Jobs => [.. jobs.Values.OrderBy(j => j.Job.Key, StringComparer.Ordinal)];

    /// <summary>Anahtarı verilen zamanlanmış iş; yoksa <c>null</c>.</summary>
    public (string ModuleKey, ModuleJobDefinition Job)? FindJob(string jobKey) => jobs.TryGetValue(jobKey, out var job) ? job : null;

    /// <summary>Tüm olay abonelikleri, modül ve tanım sırasıyla.</summary>
    public IEnumerable<(string ModuleKey, EventSubscription Subscription)> EventSubscriptions =>
        Modules.SelectMany(m => m.EventSubscriptions).Where(s => subscriptions.ContainsKey(s.Key)).Select(s => subscriptions[s.Key]);

    /// <summary>Kayıt türünün listeye bağlı alanlarının listeleri.</summary>
    public IEnumerable<ChoiceListDefinition> ChoiceListsOf(string entityKey) =>
        choiceLists.Values.Select(l => l.List).Where(l => l.EntityKey == entityKey);

    // Lookup anahtarı ve kaynak kayıt türü modülündür; üye lookup'ının hedefi yoktur, kayıt lookup'ının hedefi vardır; bağımlılık ya ikisiyle birlikte tanımlıdır ya hiç.
    private static void ValidateLookup(IModule module, LookupDefinition lookup)
    {
        var prefix = module.Key + ".";
        if (!lookup.Key.StartsWith(prefix, StringComparison.Ordinal)
            || !lookup.SourceEntityKey.StartsWith(prefix, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(lookup.Field)
            || string.IsNullOrWhiteSpace(lookup.Title)
            || lookup.IsMember != (lookup.TargetEntityKey is null)
            || (!lookup.IsMember && lookup.LabelFields.Count == 0)
            || (lookup.DependsOnField is null) != (lookup.DependsOnFilter is null)
            || (lookup.FixedFilterName is null) != (lookup.FixedFilterValue is null)
            || lookup.PageSize is < 1 or > RecordLookupLimits.MaxPageSize
            || lookup.MinSearchLength is < 1 or > 10)
        {
            throw new InvalidOperationException($"Geçersiz lookup tanımı: '{lookup.Key}' ({module.Key}).");
        }
    }

    // Anahtarlar modülün; değer anahtarı harfle başlar (kayıtta ve süzgeçte metin olarak durur). Kategori varsa her
    // değer bilinen bir kategoriye bağlıdır ve her kategoride en az bir hazır değer vardır.
    /// <summary>
    /// Modüllerin başka modül listesine eklediği hazır değerler (H2) listenin tanımına modül sırasıyla eklenir. Hedef liste tanımlı olmalı, liste
    /// modülün kendi listesi olmamalı, değer anahtarı listede tekil ve geçerli, kategorisi listenin kategorisi olmalıdır.
    /// </summary>
    private void AddChoiceValueContributions()
    {
        foreach (var module in this.modules.Values)
        {
            foreach (var contribution in module.ChoiceValueContributions)
            {
                if (!choiceLists.TryGetValue(contribution.ListKey, out var target) || target.ModuleKey == module.Key || contribution.Values.Count == 0)
                {
                    throw new InvalidOperationException(
                        $"Geçersiz seçim listesi katkısı: '{contribution.ListKey}' ({module.Key}). Liste başka bir modülde tanımlı olmalı ve en az bir değer verilmeli.");
                }

                var merged = target.List with { Values = [.. target.List.Values, .. contribution.Values] };
                try
                {
                    ValidateChoiceList(target.ModuleKey, merged);
                }
                catch (InvalidOperationException)
                {
                    throw new InvalidOperationException(
                        $"Geçersiz seçim listesi katkısı: '{contribution.ListKey}' ({module.Key}). Değer anahtarı listede tekil ve geçerli, kategorisi listenin kategorisi olmalı.");
                }

                choiceLists[contribution.ListKey] = (target.ModuleKey, merged);
            }
        }
    }

    // Bir kategorinin bütün hazır değerleri katkıyla gelebilir (ör. araç belgeleri Filo'dan); bu yüzden kategori başına hazır değer aranmaz.
    private static void ValidateChoiceList(string moduleKey, ChoiceListDefinition list)
    {
        var prefix = moduleKey + ".";
        var keys = list.Values.Select(v => v.Key).ToList();
        var categories = list.Categories.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        if (!list.Key.StartsWith(prefix, StringComparison.Ordinal)
            || !list.EntityKey.StartsWith(prefix, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(list.Field)
            || keys.Count == 0
            || keys.Distinct(StringComparer.Ordinal).Count() != keys.Count
            || !keys.All(ChoiceValueKeys.IsValid)
            || (list.Default is { } preferred && !keys.Contains(preferred))
            || categories.Count != list.Categories.Count
            || (categories.Count == 0
                ? list.Values.Any(v => v.Category is not null)
                : list.Values.Any(v => v.Category is null || !categories.Contains(v.Category))))
        {
            throw new InvalidOperationException($"Geçersiz seçim listesi tanımı: '{list.Key}' ({moduleKey}).");
        }
    }

    public PermissionDefinition? FindPermission(string permissionKey) => permissions.GetValueOrDefault(permissionKey);

    /// <summary>Katalogdaki tüm izin anahtarları; sistem rolü (<see cref="Authorization.Role.IsSystem"/>) bunları verir.</summary>
    public IEnumerable<string> PermissionKeys => permissions.Keys;

    /// <summary>Tenant entitlement'ından bağımsız olarak her zaman açık modüller (yalnızca Core).</summary>
    public static bool IsAlwaysEnabled(string moduleKey) => moduleKey == CoreModule.ModuleKey;

    /// <summary>
    /// Rollerin verdiği izinlerden geçerli olanlar: katalogda tanımlı ve modülü tenant için açık.
    /// Katalogdan kaldırılmış bir izin rolde kalmış olsa bile yok sayılır.
    /// </summary>
    public IReadOnlySet<string> EffectivePermissions(IEnumerable<string> granted, IReadOnlySet<string> enabledModules)
    {
        ArgumentNullException.ThrowIfNull(granted);
        ArgumentNullException.ThrowIfNull(enabledModules);

        return granted
            .Where(ContainsPermission)
            .Where(p => IsEnabled(AccessKeys.ModuleOf(p), enabledModules))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Tenant için açık modüllerin hazır rolleri (ADR-0005), modül sırasıyla; sonda "Salt okur": açık modüllerin tüm
    /// görüntüleme izinleri, yönetim izni olmadan. Hiçbir modül açık değilse "Salt okur" da yoktur.
    /// </summary>
    public IReadOnlyList<RoleTemplate> TemplatesFor(IReadOnlySet<string> enabledModules)
    {
        ArgumentNullException.ThrowIfNull(enabledModules);
        var open = Modules.Where(m => !IsAlwaysEnabled(m.Key) && IsEnabled(m.Key, enabledModules)).ToList();
        var templates = open.SelectMany(m => m.RoleTemplates)
            .Select(t => t with
            {
                Permissions = t.Permissions
                    .Concat(t.DependencyPermissions.Where(p => ContainsPermission(p) && IsEnabled(AccessKeys.ModuleOf(p), enabledModules)))
                    .Distinct(StringComparer.Ordinal)
                    .ToList(),
            })
            .ToList();

        var reads = open.SelectMany(m => m.Permissions).Select(p => p.Key)
            .Where(k => k.EndsWith(".read", StringComparison.Ordinal))
            .ToList();
        if (reads.Count > 0)
        {
            templates.Add(new RoleTemplate(
                ReadOnlyTemplateKey, "Salt okur", "Açık modüllerin tüm kayıtlarını görüntüler; düzenleyemez ve yönetim yapamaz.", reads));
        }

        return templates;
    }

    /// <summary>Modül katalogda var ve tenant için açık mı?</summary>
    public bool IsEnabled(string moduleKey, IReadOnlySet<string> enabledModules) =>
        ContainsModule(moduleKey) && (IsAlwaysEnabled(moduleKey) || enabledModules.Contains(moduleKey));

    // Anahtar modülle başlar; izinler modülün kendi izinleridir; abone sınıfı IEventSubscriber uygular. Olay ve kayıt türleri
    // (başka modülün iş olayı olabilir) kurucunun sonunda, bütün modüller okununca denetlenir.
    private static void ValidateSubscription(IModule module, EventSubscription subscription)
    {
        var key = subscription.Key;
        if (!key.StartsWith(module.Key + ".", StringComparison.Ordinal) || key.Length > SubscriptionKeyMaxLength || !SubscriptionKeyPattern().IsMatch(key))
        {
            throw new InvalidOperationException(
                $"Geçersiz olay aboneliği anahtarı: '{key}' ({module.Key}). Biçim: '{module.Key}.ad' (küçük harf, rakam, tire).");
        }

        if (subscription.EventTypes.Count == 0)
        {
            throw new InvalidOperationException($"'{key}' aboneliğinde olay türü yok.");
        }

        var foreign = subscription.Permissions.Where(p => module.Permissions.All(d => d.Key != p)).ToList();
        if (foreign.Count > 0)
        {
            throw new InvalidOperationException($"'{key}' aboneliğinde modülün tanımlamadığı izin var: {string.Join(", ", foreign)}.");
        }

        if (!typeof(IEventSubscriber).IsAssignableFrom(subscription.Subscriber) || subscription.Subscriber.IsAbstract)
        {
            throw new InvalidOperationException($"'{key}' aboneliğinin abonesi {subscription.Subscriber.Name} IEventSubscriber uygulamıyor.");
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(\\.[a-z0-9]+(-[a-z0-9]+)*)+$")]
    private static partial Regex SubscriptionKeyPattern();

    // Anahtar modülle başlar ve abonelik anahtarıyla aynı biçimdedir (yapılandırma ve kilit adı olur); aralık pozitiftir, kuyruk işinin yoğun aralığı
    // ondan kısadır; iş sınıfı IModuleJob uygular; sistem kimliği modülün kendi aboneliğidir (işin izinleri oradan gelir).
    private static void ValidateJob(IModule module, ModuleJobDefinition job)
    {
        var key = job.Key;
        if (!key.StartsWith(module.Key + ".", StringComparison.Ordinal) || key.Length > SubscriptionKeyMaxLength || !SubscriptionKeyPattern().IsMatch(key))
        {
            throw new InvalidOperationException(
                $"Geçersiz zamanlanmış iş anahtarı: '{key}' ({module.Key}). Biçim: '{module.Key}.ad' (küçük harf, rakam, tire).");
        }

        if (job.DefaultInterval <= TimeSpan.Zero)
        {
            throw new InvalidOperationException($"'{key}' işinin aralığı pozitif olmalı.");
        }

        if (job.BusyInterval is { } busy && (busy <= TimeSpan.Zero || busy >= job.DefaultInterval))
        {
            throw new InvalidOperationException($"'{key}' işinin yoğun aralığı pozitif ve olağan aralıktan kısa olmalı.");
        }

        if (!typeof(IModuleJob).IsAssignableFrom(job.Runner) || job.Runner.IsAbstract)
        {
            throw new InvalidOperationException($"'{key}' işinin sınıfı {job.Runner.Name} IModuleJob uygulamıyor.");
        }

        if (module.EventSubscriptions.All(s => s.Key != job.Identity))
        {
            throw new InvalidOperationException($"'{key}' işinin sistem kimliği '{job.Identity}' modülün olay aboneliklerinde yok ({module.Key}).");
        }
    }

    // İş olayı (ADR-0039): tür modül önekli ve "modül.kayıt.fiil" biçiminde, kayıt olayı adıyla çakışmaz, sürüm 1 ya da üstü,
    // kayıt türü modülün, alan adları dolu ve tekil.
    private static void ValidateBusinessEvent(IModule module, BusinessEventDefinition definition)
    {
        var type = definition.EventType;
        if (!type.StartsWith(module.Key + ".", StringComparison.Ordinal)
            || type.Length > BusinessEventTypeMaxLength
            || !BusinessEventTypePattern().IsMatch(type))
        {
            throw new InvalidOperationException(
                $"Geçersiz iş olayı türü: '{type}' ({module.Key}). Biçim: '{module.Key}.kayıt.fiil' (küçük harf, rakam, tire).");
        }

        if (definition.SchemaVersion < 1)
        {
            throw new InvalidOperationException($"'{type}' iş olayının sürümü 1 ya da üstü olmalı.");
        }

        if (!definition.EntityKey.StartsWith(module.Key + ".", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(definition.DisplayName))
        {
            throw new InvalidOperationException($"'{type}' iş olayının kayıt türü modülün olmalı ve görünen adı dolu olmalı.");
        }

        if (definition.Fields.Any(string.IsNullOrWhiteSpace)
            || definition.Fields.Distinct(StringComparer.Ordinal).Count() != definition.Fields.Count)
        {
            throw new InvalidOperationException($"'{type}' iş olayının alan adları dolu ve tekil olmalı.");
        }
    }

    /// <summary>Olay türünün en fazla uzunluğu (outbox satırında saklanır; <c>OutboxMessage.EventTypeMaxLength</c> ile aynı).</summary>
    public const int BusinessEventTypeMaxLength = 100;

    [GeneratedRegex("^[a-z][a-z0-9]*\\.[a-z0-9]+(-[a-z0-9]+)*\\.[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex BusinessEventTypePattern();

    /// <summary>
    /// Üretilen bütün olay türleri ve güncel sürümleri: kayıt olayları (<see cref="DomainEventTypes.SchemaVersions"/>) ve modüllerin
    /// beyan ettiği iş olayları (ADR-0039). Abonelik doğrulaması ve platform "Olaylar" ekranı bunu kullanır.
    /// </summary>
    public IReadOnlyDictionary<string, int> EventSchemaVersions => eventSchemaVersions;

    /// <summary>İş olayı beyanı ve modülü (ADR-0039); tanımlı değilse null.</summary>
    public (string ModuleKey, BusinessEventDefinition Definition)? FindBusinessEvent(string eventType) =>
        businessEvents.TryGetValue(eventType, out var found) ? found : null;

    /// <summary>İş olayı beyanları, modül ve tanım sırasıyla.</summary>
    public IEnumerable<(string ModuleKey, BusinessEventDefinition Definition)> BusinessEvents =>
        Modules.SelectMany(m => m.BusinessEvents).Select(d => businessEvents[d.EventType]);

    // Ayar anahtarı modülle başlar ve kayıtlı anahtar biçimindedir; varsayılan değer tanıma uyar.
    private static void ValidateSetting(string moduleKey, SettingDefinition setting)
    {
        string normalized;
        try
        {
            normalized = TenantSetting.NormalizeKey(setting.Key);
        }
        catch (ArgumentException)
        {
            normalized = string.Empty;
        }

        if (normalized != setting.Key || !setting.Key.StartsWith(moduleKey + ".", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Geçersiz ayar anahtarı: '{setting.Key}' ({moduleKey}). Biçim: '{moduleKey}.grup.ad'.");
        }

        if (setting.Type == SettingType.Choice && setting.Options.Count == 0)
        {
            throw new InvalidOperationException($"'{setting.Key}' seçenekli ama seçeneği yok.");
        }

        if (SettingRules.Validate(setting, setting.DefaultValue) is { } error)
        {
            throw new InvalidOperationException($"'{setting.Key}' varsayılan değeri geçersiz: {error}");
        }
    }

    // Bağımlı izin (ADR-0005): beyan edilen bağımlılığın hassas olmayan görüntüleme izni. Sağlayıcı kayıtlı değilse (isteğe bağlı)
    // izin denetlenmeden geçilir; şablona da katılmaz.
    private void ValidateTemplateDependencies(IReadOnlySet<string> sensitivePermissions)
    {
        foreach (var module in modules.Values)
        {
            foreach (var template in module.RoleTemplates)
            {
                foreach (var permission in template.DependencyPermissions)
                {
                    if (!AccessKeys.IsValidPermissionKey(permission)
                        || module.Dependencies.All(d => d.ModuleKey != AccessKeys.ModuleOf(permission))
                        || !permission.EndsWith(".read", StringComparison.Ordinal)
                        || (ContainsModule(AccessKeys.ModuleOf(permission))
                            && (!ContainsPermission(permission) || sensitivePermissions.Contains(permission))))
                    {
                        throw new InvalidOperationException(
                            $"'{template.Key}' şablonunda geçersiz bağımlı izin: '{permission}'. İzin beyan edilen bağımlılığın tanımladığı, hassas olmayan bir görüntüleme izni (.read) olmalı.");
                    }
                }
            }
        }
    }

    // Şablon anahtarı modülle başlar; Permissions modülün kendi izinleridir (bağımlı izinler ayrı listededir).
    private static void ValidateTemplates(IModule module)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var template in module.RoleTemplates)
        {
            if (!template.Key.StartsWith(module.Key + ".", StringComparison.Ordinal) || !keys.Add(template.Key))
            {
                throw new InvalidOperationException(
                    $"Geçersiz veya tekrar eden rol şablonu anahtarı: '{template.Key}' ({module.Key}). Biçim: '{module.Key}.ad'.");
            }

            var foreign = template.Permissions.Where(p => module.Permissions.All(d => d.Key != p)).ToList();
            if (foreign.Count > 0)
            {
                throw new InvalidOperationException(
                    $"'{template.Key}' şablonunda modülün tanımlamadığı izin var: {string.Join(", ", foreign)}.");
            }
        }
    }
}
