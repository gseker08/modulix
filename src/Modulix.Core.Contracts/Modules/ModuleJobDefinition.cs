namespace Modulix.Core.Contracts.Modules;

/// <summary>
/// Modülün zamanlanmış işi (ADR-0046): host'taki tek zamanlayıcı işi <see cref="DefaultInterval"/> aralığıyla, modülü açık ve erişime açık
/// her tenant için ayrı ayrı çalıştırır. Kapsamı, tenant bağlamını, lisans kontrolünü, tenant başına kilidi ve kaydı zamanlayıcı yapar;
/// modül yalnızca işin kendisini (<see cref="IModuleJob"/>) yazar.
/// <list type="bullet">
///   <item><see cref="Key"/> modül anahtarıyla başlar (ör. "orders.jobs") ve değişmez: yapılandırma (<c>Jobs:&lt;anahtar&gt;:Enabled</c>,
///   <c>Jobs:&lt;anahtar&gt;:IntervalSeconds</c>), ölçüm adı ve tenant başına kilit bu anahtara bağlıdır.</item>
///   <item><see cref="Identity"/> işin sistem kimliğidir: modülün <see cref="IModule.EventSubscriptions"/> listesindeki bir aboneliğin anahtarı
///   (ör. "orders.scheduler"). İş oturumsuz çalışır ve yalnızca o aboneliğin bildirdiği izinleri taşır.</item>
///   <item><see cref="Runner"/> modülün <see cref="IModule.ConfigureServices"/> içinde scoped kaydettiği <see cref="IModuleJob"/> uygulamasıdır.</item>
///   <item><see cref="RequiresWritableModule"/> açıksa (varsayılan) lisansı salt okunur olan tenant için iş çalışmaz (ADR-0028).</item>
/// </list>
/// </summary>
public sealed record ModuleJobDefinition(string Key, TimeSpan DefaultInterval, Type Runner, string Identity, bool RequiresWritableModule = true)
{
    /// <summary>
    /// İşin eski yapılandırma bölümü (ör. "OrderJobs"): <c>&lt;bölüm&gt;:WorkerEnabled</c> ve <c>&lt;bölüm&gt;:PollIntervalSeconds</c>, yeni
    /// <c>Jobs:&lt;anahtar&gt;</c> ayarı verilmemişse okunmaya devam eder (on-prem yapılandırmaları kırılmasın). Yeni işte verilmez.
    /// </summary>
    public string? LegacySection { get; init; }

    /// <summary>
    /// Tenant başına kilidin anahtarı; varsayılan <see cref="Key"/>. Aynı veriyi işleyen iki iş aynı anahtarı vererek aynı tenant'ta aynı anda
    /// çalışmaz (kilidi alamayan turu atlar).
    /// </summary>
    public string LockKey
    {
        get => field ?? Key;
        init;
    }

    /// <summary>
    /// Kilit doluysa turu atlamadan önce bu kadar beklenir (varsayılan beklenmez). Kilidini sık çalışan bir işle paylaşan seyrek iş, o işin
    /// kısa turuna denk geldiğinde bütün aralığını kaybetmesin diye verilir.
    /// </summary>
    public TimeSpan LockWait { get; init; }

    /// <summary>
    /// Kuyruk işi: doluysa iş, turunda <see cref="ModuleJobResult.HasMoreWork"/> bildirdiğinde bir sonraki tur <see cref="DefaultInterval"/> yerine
    /// bu kadar sonra başlar (sıradaki satırlar beklemesin). Kuyruk işlerinde en kısa aralık normal işlerinkinden düşüktür. Yapılandırma
    /// <c>Jobs:&lt;anahtar&gt;:BusyIntervalSeconds</c> (eski bölümde <c>BusyIntervalSeconds</c>). Aralıkla çalışan işte verilmez.
    /// </summary>
    public TimeSpan? BusyInterval { get; init; }

    /// <summary>
    /// Açıksa iş, <see cref="IOwnerAuthorityScopes"/> ile sahibi olan bir kullanıcının yetkisiyle iş yapabilir (ADR-0072). Varsayılan kapalıdır;
    /// bayrak yalnızca işin kodu ve katalog tanımıyla verilir, istemciden gelmez.
    /// </summary>
    public bool AllowsOwnerAuthority { get; init; }

    /// <summary>
    /// Açıksa firma işi duraklatamaz (sistem işleri ekranı): sistemin kendi bakım işleri (ör. geçmiş temizleme) duraklatılırsa kendini
    /// temizleyemez. Varsayılan kapalıdır.
    /// </summary>
    public bool NotPausable { get; init; }

    /// <summary>İşi duraklatılamaz işaretler (<c>with { NotPausable = true }</c> ile aynı).</summary>
    public ModuleJobDefinition AsNotPausable() => this with { NotPausable = true };

    /// <summary>İşi sahip yetkisine izinli işaretler (<c>with { AllowsOwnerAuthority = true }</c> ile aynı).</summary>
    public ModuleJobDefinition WithOwnerAuthority() => this with { AllowsOwnerAuthority = true };

    public static ModuleJobDefinition For<TJob>(string key, TimeSpan defaultInterval, string identity, bool requiresWritableModule = true)
        where TJob : class, IModuleJob =>
        new(key, defaultInterval, typeof(TJob), identity, requiresWritableModule);
}

/// <summary>
/// İşin çalıştığı tenant. Tenant bağlamı ve sistem kimliği zamanlayıcı tarafından kurulmuştur; iş servislerini kurucusundan alır.
/// <see cref="Settings"/> işin yapılandırma bölümündeki (<c>Jobs:&lt;anahtar&gt;</c>, verilmeyen ad için eski bölüm) düz değerlerdir; iş kendi
/// ayarlarını (ör. parti boyutu) buradan okur, yapılandırma kitaplığına başvurmaz.
/// </summary>
public sealed record ModuleJobContext(Guid TenantId)
{
    public IReadOnlyDictionary<string, string?> Settings { get; init; } = new Dictionary<string, string?>();

    /// <summary>Ayardaki pozitif tam sayı; yoksa, sayı değilse ya da pozitif değilse <paramref name="fallback"/>.</summary>
    public int PositiveInt(string name, int fallback) =>
        Settings.TryGetValue(name, out var value) && int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed) && parsed > 0
            ? parsed
            : fallback;
}

/// <summary>
/// Tur özeti. <see cref="Summary"/> doluysa zamanlayıcı günlüğe yazar (yalnızca bir şey yapıldığında doldurun; her turda gürültü olmasın);
/// <see cref="IsWarning"/> açıksa uyarı düzeyinde. <see cref="Details"/> modülün kendi özet nesnesidir; testler ve tanılama için taşınır,
/// zamanlayıcı yorumlamaz. <see cref="HasMoreWork"/> yalnızca kuyruk işlerinde (<see cref="ModuleJobDefinition.BusyInterval"/>) anlamlıdır:
/// sırada iş kaldıysa bir sonraki tur kısa aralıkla başlar.
/// </summary>
public sealed record ModuleJobResult(string? Summary = null, object? Details = null)
{
    public bool IsWarning { get; init; }

    public bool HasMoreWork { get; init; }

    /// <summary>
    /// Turda işlenen kayıt sayısı (isteğe bağlı; sistem işleri geçmişi için). Verilmezse (null) tur "iş yapmadı" sayılır ve yalnızca
    /// <see cref="Summary"/> dolu olduğunda geçmişe satır yazılır; sıfırdan büyükse tur geçmişe yazılır.
    /// </summary>
    public int? ProcessedCount { get; init; }

    public static ModuleJobResult Nothing { get; } = new();
}

/// <summary>
/// Zamanlanmış işin modüldeki uygulaması. Tek tenant için çalışır; değişiklikleri kendisi kaydetmez (zamanlayıcı tur sonunda kaydeder).
/// Aynı turun iki kez çalışması güvenli olmalıdır (kaçırılan tur bir sonrakinde yeniden denenir).
/// </summary>
public interface IModuleJob
{
    Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken);
}
