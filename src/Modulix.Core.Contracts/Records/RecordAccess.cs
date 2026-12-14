using Modulix.Core.Contracts.Authorization;

namespace Modulix.Core.Contracts.Records;

/// <summary>
/// İsteği yapan kullanıcının erişim bilgisi (ADR-0010). Modüller bağlı kayıt doğrularken ve ortak kaydın görünürlüğüne
/// karar verirken kullanır; boru hattının uyguladığı kurallarla aynı kaynaktan gelir. Aktif tenant yoksa erişim yoktur.
/// </summary>
public interface IRecordAccess
{
    /// <summary>
    /// Veri kapsamı (Y8): null ise tüm kayıtlar; aksi halde yalnızca sorumlusu bu kullanıcılardan biri olan kayıtlar.
    /// Kapsam kayıt türüne göre sorulur (ADR-0030): <paramref name="entityKey"/> kapsamı süzülecek kayıt türünün anahtarıdır
    /// (ör. <c>crm.opportunity</c>); <paramref name="operation"/> kapsamın hangi işlem için sorulduğudur. Aktif tenant yoksa boş küme.
    /// </summary>
    Task<IReadOnlySet<Guid>?> GetOwnersAsync(string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken);

    /// <summary>
    /// Kayıt paylaşımı (ADR-0069): kullanıcıya <paramref name="operation"/> hakkıyla paylaşılmış kayıt kimlikleri (<paramref name="entityKey"/>
    /// ana kaydın türüdür). Paylaşım yalnızca sahip kapsamının alternatifidir; izin anahtarını ve şirket kapsamını vermez, çağıran bunları ayrıca denetler.
    /// Aktif tenant yoksa boş küme.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> GetSharedIdsAsync(string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<Guid>>([]);

    /// <summary>Kullanıcının kayıt türünde işlem izni (modül tenant için açık ve izin rollerinde) var mı?</summary>
    Task<bool> CanAsync(string entityKey, RecordOperation operation, CancellationToken cancellationToken);

    /// <summary>
    /// Kayıt türünde kullanıcıdan gizlenen hassas alanlar (Y8b; boru hattının uyguladığı kuralla aynı). Uç nokta toplu bir değeri (ör. tutar toplamı)
    /// gizli alandan türetiyorsa bununla karar verir. Aktif tenant yoksa bütün alanlar gizli sayılır: <paramref name="hiddenWithoutTenant"/> döner.
    /// </summary>
    Task<IReadOnlySet<string>> GetHiddenFieldsAsync(string entityKey, IReadOnlySet<string> hiddenWithoutTenant, CancellationToken cancellationToken);

    /// <summary>
    /// Kullanıcının tüm rolleri "kapsam dışı ortak kayıtları gizle" diyor mu (ADR-0026 K8)? Evetse kapsam dışı ortak firma ve
    /// kişiler asgari kimlikle bile görünmez. Yönetici, rolü olmayan kişi ve olay işleyicisi için hayırdır.
    /// </summary>
    Task<bool> HidesOutOfScopeSharedRecordsAsync(CancellationToken cancellationToken) => Task.FromResult(false);
}
