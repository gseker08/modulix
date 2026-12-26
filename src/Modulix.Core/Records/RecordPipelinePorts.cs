using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Records;

// Boru hattının adımları. Lisans (modül hakkı) ve yetki (rol izinleri) Infrastructure'daki
// uygulamalarla denetlenir; aşağıdaki "her şeye izin ver" sınıfları birim testleri içindir.
// Veri kapsamı v0'da tenant geneli; gerçek uygulaması sonra gelir. Boru hattı ve çağıranlar
// değişmez; yalnızca kayıtlı uygulama değişir.

public interface IEntitlementService
{
    Task<bool> CanUseAsync(Guid tenantId, string featureKey, CancellationToken cancellationToken);
}

public interface IPermissionService
{
    Task<bool> HasPermissionAsync(TenantContext tenant, string entityKey, RecordOperation operation, CancellationToken cancellationToken);
}

/// <summary>
/// Veri kapsamı (Y8): kişinin hangi kullanıcıların sorumlu olduğu kayıtları görebileceği. Boru hattı bunu sorumlu alanı
/// olan kayıt türlerine (<see cref="IRecordStore.OwnerField"/>) uygular: listede sorguda, tek kayıtta sorumluya bakarak.
/// </summary>
public interface IDataScopeService
{
    /// <summary>
    /// Null: tüm kayıtlar. Aksi halde yalnızca sorumlusu bu kullanıcılardan biri olan kayıtlar. Kapsam kayıt türüne göre
    /// çözülür (ADR-0030); <paramref name="entityKey"/> süzülecek kayıt türünün anahtarıdır; <paramref name="operation"/> kapsamın hangi işlem için sorulduğudur.
    /// </summary>
    Task<IReadOnlySet<Guid>?> GetOwnersAsync(TenantContext tenant, string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken);

    /// <summary>Kapsam dışı ortak kayıtlar gizli mi (ADR-0026 K8); varsayılan hayır.</summary>
    Task<bool> HidesOutOfScopeSharedAsync(TenantContext tenant, CancellationToken cancellationToken) => Task.FromResult(false);
}

/// <summary>
/// Hassas alanlar (Y8b): kişinin bu kayıt türünde göremediği alanlar. Boru hattı bu alanları okumada çıkarır, yazmada
/// reddeder (boş değer gönderilmişse yok sayar, böylece kaydın değeri korunur) ve bu alanlara göre süzmeye izin vermez.
/// </summary>
public interface IFieldAccessService
{
    Task<IReadOnlySet<string>> GetHiddenFieldsAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken);
}

/// <summary>Özel alanlar (Y9a): kayıt türünün etkin (arşivlenmemiş) alan tanımları, sıraya göre. İstek boyunca saklanabilir.</summary>
public interface ICustomFieldProvider
{
    Task<IReadOnlyList<Customization.CustomFieldInfo>> GetFieldsAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken);
}

public sealed class NoCustomFields : ICustomFieldProvider
{
    public Task<IReadOnlyList<Customization.CustomFieldInfo>> GetFieldsAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Customization.CustomFieldInfo>>([]);
}

/// <summary>
/// Form düzeni (ADR-0021): firmanın düzeniyle zorunlu kıldığı alanlar (kodun zaten zorunlu tuttukları hariç). Boru hattı
/// oluştururken bunların dolu olmasını, güncellemede boşaltılmamasını ister. İstek boyunca saklanabilir.
/// </summary>
public interface IFormLayoutProvider
{
    Task<IReadOnlySet<string>> GetRequiredFieldsAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken);
}

public sealed class NoFormLayouts : IFormLayoutProvider
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    public Task<IReadOnlySet<string>> GetRequiredFieldsAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken) =>
        Task.FromResult(None);
}

public sealed class AllFieldsVisible : IFieldAccessService
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    public Task<IReadOnlySet<string>> GetHiddenFieldsAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken) =>
        Task.FromResult(None);
}

public sealed class AllowAllEntitlements : IEntitlementService
{
    public Task<bool> CanUseAsync(Guid tenantId, string featureKey, CancellationToken cancellationToken) => Task.FromResult(true);
}

public sealed class AllowAllPermissions : IPermissionService
{
    public Task<bool> HasPermissionAsync(TenantContext tenant, string entityKey, RecordOperation operation, CancellationToken cancellationToken) =>
        Task.FromResult(true);
}

public sealed class TenantWideDataScope : IDataScopeService
{
    public Task<IReadOnlySet<Guid>?> GetOwnersAsync(TenantContext tenant, string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>?>(null);
}

public enum AuditAction
{
    Created = 1,
    Updated = 2,
    Deleted = 3,

    /// <summary>Kayıtlar dışa aktarıldı (ör. denetim kaydının CSV'si, Y5).</summary>
    Exported = 4,

    // Oturum olayları (Y5b): kayıt türü core.account, kayıt kişinin hesabıdır.
    SignedIn = 5,
    SignInFailed = 6,
    LockedOut = 7,
    PasswordReset = 8,
    InvitationAccepted = 9,

    // Hesap güvenliği (Y7a): kişinin kendi hesabındaki işlemler. Ad ve e-posta değişikliği Updated olarak yazılır.
    PasswordChanged = 10,
    PasswordResetRequested = 11,
    SessionsClosed = 12,

    // İki adımlı doğrulama (Y7b).
    TwoFactorEnabled = 13,
    TwoFactorDisabled = 14,
    RecoveryCodesRegenerated = 15,
    SignedInWithRecoveryCode = 16,
    TwoFactorReset = 17,

    /// <summary>Yetkisiz aktif şirket seçimi reddedildi (Ç22).</summary>
    CompanySelectionDenied = 18,

    /// <summary>Kayıt başka bir kayda birleştirilip kaldırıldı (ADR-0013); hedef kayıtta ise birleşen kaydın değişiklikleri Updated gibi yazılır.</summary>
    Merged = 19,

    /// <summary>Kişisel erişim anahtarı üretildi (ADR-0047 Ek A); kayıt kişinin hesabıdır, anahtar değeri yazılmaz.</summary>
    AccessKeyCreated = 20,

    AccessKeyRevoked = 21,

    /// <summary>Dış yapay zekâ asistanı bir MCP aracı çağırdı (ADR-0047 Ek A); araç adı ve anahtar kimliği yazılır, girdi ve yanıt metni yazılmaz.</summary>
    AiToolCalled = 22,

    /// <summary>
    /// Kullanıcıya tek bir kayıt gösterildi (ADR-0075; yalnız firmanın okuma denetimini açtığı türlerde). Değişiklik alanı boştur;
    /// kayıt geçmişinde gösterilmez ve geri alma denetiminde değişiklik sayılmaz.
    /// </summary>
    Viewed = 23,

    /// <summary>Yüklenen dosya zararlı içerik taramasında reddedildi (ADR-0040 K3); dosya ve içerik saklanmaz.</summary>
    UploadRejected = 24,
}

/// <summary>
/// Birleştirmede ortak kayda başka modüllerin başvuruları (ADR-0013). Birleştiren modülün kendi başvuruları deposunca
/// taşınır; diğer modüllerin (<see cref="Modulix.Core.Contracts.SharedRecords.SharedRecordReference"/>) başvuruları burada
/// bulunur: taşıyabilen depo (<see cref="IReferenceMover"/>) taşır, taşıyamayan engel olur.
/// </summary>
public interface ISharedReferenceMerger
{
    /// <summary>Kaynak ortak kayda başka modüllerden kaç başvuru var ve hepsi hedefe taşınabilir mi.</summary>
    Task<SharedReferencePlan> PlanAsync(string sharedEntityKey, string ownerPrefix, Guid fromId, Guid toId, CancellationToken cancellationToken);

    /// <summary>Planlanan başvuruları hedefe çevirir (kaydetmez).</summary>
    Task ApplyAsync(string sharedEntityKey, string ownerPrefix, Guid fromId, Guid toId, CancellationToken cancellationToken);
}

/// <summary>Birleştirmede bir kayıt kimliğine bağlı satırların taşınacağı yer (<see cref="EntityKey"/> türünde kaynak → hedef).</summary>
public sealed record RecordRebind(string EntityKey, Guid SourceId, Guid TargetId);

/// <summary>
/// Birleştirmede kaynak kaydın notları ve dosyaları hedefe taşınır (ADR-0013). Uzantı kimliği (ör. <c>crm.company</c>) ve ortak kimlik
/// (ör. <c>core.party</c>) ayrı ayrı verilir.
/// </summary>
public interface IRecordAttachmentMover
{
    /// <summary>Yalnız sayar (türe göre toplanmış "Not taşınır" / "Dosya taşınır"; 0 olan satır yok).</summary>
    Task<IReadOnlyList<MergeImpact>> PlanAsync(IReadOnlyList<RecordRebind> moves, CancellationToken cancellationToken);

    /// <summary>Satırları hedefe bağlar; kaydetmez.</summary>
    Task MoveAsync(IReadOnlyList<RecordRebind> moves, CancellationToken cancellationToken);
}

/// <summary>Taşınacak başvurular (<see cref="Impacts"/>) ve taşınamayanlar (<see cref="Blockers"/>).</summary>
public sealed record SharedReferencePlan(IReadOnlyList<MergeImpact> Impacts, IReadOnlyList<string> Blockers)
{
    public static SharedReferencePlan None { get; } = new([], []);
}

/// <summary>Audit kaydı: kim, ne, ne zaman. <see cref="Changes"/>: alan → { old, new }.</summary>
public sealed record AuditEntry(
    Guid TenantId,
    Guid UserId,
    string EntityKey,
    Guid RecordId,
    AuditAction Action,
    JsonObject Changes,
    ExecutionSource Source,
    string? CorrelationId)
{
    /// <summary>Değişikliği yapan olay aboneliği (ADR-0007, ör. "core.assignment-email"); kişinin değişikliğinde boş.</summary>
    public string? Subscription { get; init; }

    /// <summary>
    /// Anonim yazmanın denetim satırı (<see cref="RecordCommand.Anonymous"/>): kullanıcı, kayıt kimliği, değişiklikler ve iz kimliği boştur;
    /// yazıcı satırın zamanını güne indirir ve kimliğini zamandan bağımsız üretir (sıralı kimlik yazma anını belli ederdi).
    /// </summary>
    public bool Anonymous { get; init; }
}

/// <summary>
/// Outbox'a yazılacak olay (ADR-0007); zarfın alanları <see cref="Contracts.Events.EventEnvelope"/>'ta açıklanır.
/// Boru hattı doldurur; çağıranlar yalnızca nedeni verir (<see cref="RecordCommand.Reason"/>).
/// </summary>
public sealed record DomainEvent(Guid TenantId, string EventType, string EntityKey, Guid RecordId, JsonObject Payload)
{
    /// <summary>İşlemin işletici şirketi; ortak kayıtlarda boş olabilir.</summary>
    public Guid? CompanyId { get; init; }

    public int SchemaVersion { get; init; } = 1;

    public long? Sequence { get; init; }

    public Guid UserId { get; init; }

    public ExecutionSource Source { get; init; } = ExecutionSource.Api;

    public string? CorrelationId { get; init; }

    public Guid? CausationId { get; init; }

    public int Depth { get; init; }

    public string? Reason { get; init; }
}

public interface IAuditWriter
{
    /// <summary>Kaydı hazırlar; <see cref="IUnitOfWork.SaveChangesAsync"/> ile kaydın kendisiyle birlikte yazılır.</summary>
    void Add(AuditEntry entry);
}

public interface IDomainEventOutbox
{
    /// <summary>Olayı outbox'a hazırlar; kaydın kendisiyle aynı işlemde yazılır.</summary>
    void Add(DomainEvent domainEvent);
}

public interface IUnitOfWork
{
    /// <summary>Hazırlanan tüm değişiklikleri tek işlemde yazar. Çakışmada <see cref="RecordConflictException"/>.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Açık bir işlem başlatır; <see cref="IUnitOfWorkTransaction.CommitAsync"/> çağrılmadan atılırsa geri alınır. Zaten işlem
    /// varsa null döner (katılınır). Varsayılan: işlem desteği olmayan birim (testler).
    /// </summary>
    Task<IUnitOfWorkTransaction?> BeginTransactionAsync(CancellationToken cancellationToken) => Task.FromResult<IUnitOfWorkTransaction?>(null);

    /// <summary>
    /// Bu çağrıdan sonra bekleyenlerde oluşan değişiklikleri (ekleme, güncelleme, silme; kayıt, denetim, olay) izlemeye başlar. İşlem
    /// başarısız olursa <see cref="IPendingChanges.Discard"/> bunları geri alır; yoksa aynı kapsamdaki sonraki bir kaydetme reddedilen
    /// işlemi de yazardı. Varsayılan: bekleyen satır tutmayan birim (testler).
    /// </summary>
    IPendingChanges TrackChanges() => NoPendingChanges.Instance;
}

/// <summary><see cref="IUnitOfWork.TrackChanges"/> ile başlayan izleme; atılınca izleme biter.</summary>
public interface IPendingChanges : IDisposable
{
    /// <summary>
    /// İzleme başladığından beri oluşan ve henüz yazılmamış değişiklikleri geri alır; izleme öncesinde bekleyen değişiklikler kalır.
    /// </summary>
    void Discard();
}

internal sealed class NoPendingChanges : IPendingChanges
{
    public static readonly NoPendingChanges Instance = new();

    public void Discard()
    {
    }

    public void Dispose()
    {
    }
}

public interface IUnitOfWorkTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

public interface IRecordStoreRegistry
{
    IRecordStore? Find(string entityKey);

    /// <summary>Kayıtlı bütün depolar (ADR-0030: kapsam uygulanan kayıt türlerini listelemek için).</summary>
    IReadOnlyCollection<IRecordStore> Stores { get; }
}

public sealed class RecordStoreRegistry(IEnumerable<IRecordStore> stores) : IRecordStoreRegistry
{
    private readonly Dictionary<string, IRecordStore> _stores =
        stores.ToDictionary(s => s.EntityKey, StringComparer.OrdinalIgnoreCase);

    public IRecordStore? Find(string entityKey) => _stores.GetValueOrDefault(entityKey);

    public IReadOnlyCollection<IRecordStore> Stores => _stores.Values;
}

/// <summary>Boru hattı, çalıştırdığı komutun nedenini kayıt depolarına bu sınıf üzerinden bildirir (istek ömürlü).</summary>
public sealed class RecordCommandContext : IRecordCommandContext
{
    public string? Reason { get; private set; }

    /// <summary>Komut süresince nedeni ayarlar; dönen nesne atılınca önceki değer geri gelir (iç içe çağrılarda doğru kalır).</summary>
    public IDisposable Enter(string? reason)
    {
        var previous = Reason;
        Reason = reason;
        return new Restore(this, previous);
    }

    private sealed class Restore(RecordCommandContext context, string? previous) : IDisposable
    {
        public void Dispose() => context.Reason = previous;
    }
}
