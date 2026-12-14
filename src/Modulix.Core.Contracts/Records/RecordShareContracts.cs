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
}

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
/// Kayıt silinince (ya da birleştirmede kaynak kayıt gidince) paylaşım satırlarının temizliği (ADR-0069). Satırlar yalnızca bağlam
/// değişikliği olarak işaretlenir; <c>SaveChanges</c> çağıranındır (kayıtla aynı transaction).
/// </summary>
public interface IRecordShareCleanup
{
    /// <summary>Kaydın bütün paylaşım satırlarını siler (tenant süzgeci uygulanır).</summary>
    Task RemoveForRecordAsync(TenantContext tenant, string entityKey, Guid recordId, CancellationToken cancellationToken);
}
