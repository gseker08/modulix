using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Contracts.Records;

/// <summary>
/// Kayıt paylaşımıyla verilen haklar (ADR-0069). Paylaşım yalnızca kayıt kapsamını genişletir, izin anahtarını vermez.
/// Okuma her paylaşımda örtük zorunludur: <see cref="Read"/> bayrağı olmayan satır hiçbir hak vermez.
/// </summary>
[Flags]
public enum RecordShareRights
{
    None = 0,

    /// <summary>Kaydı görme.</summary>
    Read = 1,

    /// <summary>Kaydı güncelleme.</summary>
    Update = 2,

    /// <summary>Kaydı silme.</summary>
    Delete = 4,

    /// <summary>Kaydın sorumlusunu değiştirme.</summary>
    Assign = 8,

    /// <summary>Kaydı başkasıyla paylaşma (paylaşan kendi taşımadığı hakkı veremez).</summary>
    Share = 16,
}

/// <summary>Paylaşımın hedefi: tek üye ya da elle kurulan ekip (departman ekibi hedef olamaz).</summary>
public enum RecordShareTargetKind
{
    User = 1,
    Team = 2,
}

/// <summary>
/// Kayıt paylaşımı çözücüsü (ADR-0069). Sahip kümesine (<c>IDataScopeService.GetOwnersAsync</c>) ek olarak, kullanıcıya doğrudan ya da
/// elle kurulan ekibi üzerinden paylaşılan kayıtları verir. Paylaşım ana kaydın anahtarıyla aranır. Aktif tenant yoksa ya da
/// destek üyeliğinde sonuç boştur.
/// </summary>
public interface IRecordShareResolver
{
    /// <summary>
    /// Kullanıcıya <paramref name="operation"/> için paylaşılmış kayıt kimlikleri (en yeni en çok 5000). Kayıt türü <paramref name="entityKey"/>'dir;
    /// işlem karşılığı: Read→Read, Update→Update, Delete→Delete, Assign→Assign.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> SharedRecordIdsAsync(TenantContext tenant, string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken);

    /// <summary>Kayıt kullanıcıya <paramref name="right"/> hakkıyla paylaşılmış mı (Read'siz satır hiçbir hak vermez)?</summary>
    Task<bool> HasRightAsync(TenantContext tenant, string entityKey, Guid recordId, RecordShareRights right, CancellationToken cancellationToken);

    /// <summary>
    /// Kayıtta kullanıcıya <paramref name="right"/> hakkını (Okuma ile birlikte) veren paylaşım satırları (doğrudan ve elle kurulan ekip üzerinden);
    /// <see cref="HasRightAsync"/> ile aynı süzgeç. "Erişimi denetle" nedeni göstermek için kullanır.
    /// </summary>
    Task<IReadOnlyList<RecordShareGrant>> GrantsAsync(TenantContext tenant, string entityKey, Guid recordId, RecordShareRights right, CancellationToken cancellationToken);
}

/// <summary>Kullanıcıya hak veren paylaşım satırı: doğrudan ise <see cref="TeamId"/> boştur.</summary>
public sealed record RecordShareGrant(
    Guid ShareId, RecordShareTargetKind Kind, Guid? TeamId, RecordShareRights Rights, Guid? GrantedByMembershipId, DateTimeOffset CreatedAt);

/// <summary>
/// İsteğe bağlı depo yeteneği (ADR-0069): kapsamı ana kayıttan türeyen alt kayıt deposu (<see cref="IRecordStore.ScopeEntityKey"/> kendi
/// anahtarından farklı) ana kaydın kimliğini bildirirse boru hattı paylaşımı alt kayda da uygular: alt kayıt, paylaşılan ana kaydı izler.
/// Bu arayüzü uygulamayan alt kayıt deposu paylaşımı tanımaz.
/// </summary>
public interface IParentScopedRecordStore
{
    /// <summary>Kaydın <see cref="IRecordStore.ScopeEntityKey"/> türündeki ana kaydının kimliği; bilinmiyorsa null (paylaşım uygulanmaz).</summary>
    Guid? ParentIdOf(RecordData record);
}

/// <summary>
/// Birden çok ana kayda bağlı alt kayıt deposu (ör. firma–firma ilişkisi, ADR-0069): kayıt ancak her ana kayıt sahip kapsamında ya da
/// paylaşılmışsa görünür/yazılabilir; yalnız bir ucun paylaşılması yetmez. Tüm ana kayıtlar <see cref="IRecordStore.ScopeEntityKey"/>
/// türündendir. Boru hattı tek kayıtta ve yazma kapısında <see cref="IParentScopedRecordStore.ParentIdOf"/> yerine bunu sorar.
/// </summary>
public interface IMultiParentScopedRecordStore : IParentScopedRecordStore
{
    /// <summary>
    /// Kaydın her ana kaydı için "sahibi <paramref name="owners"/> kümesinde VEYA <paramref name="isParentShared"/> (ana kimlik, işlemin
    /// gerektirdiği hakla)" koşulu sağlanıyor mu?
    /// </summary>
    Task<bool> IsInSharedScopeAsync(
        RecordData record, IReadOnlySet<Guid> owners, Func<Guid, CancellationToken, Task<bool>> isParentShared, CancellationToken cancellationToken);
}

/// <summary>
/// Kayıt silinince (ya da birleştirmede kaynak kayıt gidince) paylaşım satırlarının temizliği (ADR-0069). Satırlar yalnızca bağlam
/// değişikliği olarak işaretlenir; <c>SaveChanges</c> çağıranındır (kayıtla aynı transaction).
/// </summary>
public interface IRecordShareCleanup
{
    /// <summary>Kaydın bütün paylaşım satırlarını siler (tenant süzgeci uygulanır).</summary>
    Task RemoveForRecordAsync(TenantContext tenant, string entityKey, Guid recordId, CancellationToken cancellationToken);
}

/// <summary>
/// Kaydın bir paylaşım satırı (ADR-0069). <see cref="TargetId"/>: kişi paylaşımında kullanıcı (hesap) kimliği, ekip paylaşımında ekip kimliği
/// (üye seçicisi ve ekip listesi aynı kimliği verir). <see cref="Rights"/> her zaman Okuma bayrağını taşır.
/// </summary>
public sealed record RecordShareEntryDto(
    Guid Id,
    RecordShareTargetKind TargetKind,
    Guid TargetId,
    string TargetName,
    RecordShareRights Rights,
    string? GrantedByName,
    DateTimeOffset CreatedAt);

/// <summary>
/// Kayıt paylaşımı yönetimi (ADR-0069): paylaşımları listeler, ekler ya da hakkını değiştirir, kaldırır. Tenant ve kullanıcı oturumdan gelir.
/// Kayıt çağıran için okunabilir olmalıdır (değilse "bulunamadı", varlığı sızmaz); paylaşma yetkisi, kayıtta Güncelleme kapsamı
/// (paylaşımla gelmişse Paylaş bayrağı da) gerektirir (yoksa 403); verilen her hak çağıranın o kayıttaki etkin hakkının alt kümesi olmalıdır
/// (aşım 403). Hedef etkin üye ya da elle kurulan ekiptir (olmayan hedef, kendine paylaşım, geçersiz hak 422). Her değişiklik aynı
/// işlemde denetim kaydına yazılır. İzin anahtarını (<c>crm.&lt;tür&gt;.share</c>) uç noktası denetler.
/// </summary>
public interface IRecordShareService
{
    /// <summary>Kaydın paylaşımları (en eskiden yeniye).</summary>
    Task<RecordResult<IReadOnlyList<RecordShareEntryDto>>> ListAsync(string entityKey, Guid recordId, CancellationToken cancellationToken);

    /// <summary>Aynı (kayıt, hedef) için paylaşım yoksa ekler, varsa haklarını değiştirir (upsert). Okuma bayrağı örtük eklenir.</summary>
    Task<RecordResult<RecordShareEntryDto>> SetAsync(
        string entityKey, Guid recordId, RecordShareTargetKind targetKind, Guid targetId, RecordShareRights rights, CancellationToken cancellationToken);

    /// <summary>Paylaşımı kaldırır; satır bu kayda ait değilse "bulunamadı".</summary>
    Task<RecordResult<bool>> RemoveAsync(string entityKey, Guid recordId, Guid shareId, CancellationToken cancellationToken);
}
