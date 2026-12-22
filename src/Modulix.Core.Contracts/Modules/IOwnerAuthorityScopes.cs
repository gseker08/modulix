namespace Modulix.Core.Contracts.Modules;

/// <summary>Sahip yetkisiyle çalıştırma durdurulduysa nedeni (yalnızca kod; ayrıntı ve kayıt verisi taşımaz, ADR-0071).</summary>
public enum OwnerRunStopReason
{
    /// <summary>Tenant erişime açık değil (askıda, kapalı vb., ADR-0028).</summary>
    TenantNotOperational = 1,

    /// <summary>Modül tenant için kapalı ya da lisansı salt okunur.</summary>
    ModuleNotWritable = 2,

    /// <summary>Sahibin tenant'ta etkin üyeliği yok (pasif, destek ya da başka tenant).</summary>
    OwnerNotActiveMember = 3,

    /// <summary>Çağrı, sahip yetkisine izinli bir zamanlanmış işin içinden yapılmadı.</summary>
    NotInJobContext = 4,
}

/// <summary>Sahip yetkisiyle çalışmanın sonucu: iş çalıştı (<see cref="Value"/>) ya da çalışmadan durduruldu (<see cref="Stopped"/>).</summary>
public sealed record OwnerRunResult<T>(T? Value, OwnerRunStopReason? Stopped)
{
    public bool Ran => Stopped is null;

    public static OwnerRunResult<T> Completed(T value) => new(value, null);

    public static OwnerRunResult<T> Stop(OwnerRunStopReason reason) => new(default, reason);
}

/// <summary>
/// Zamanlanmış işin, iş sahibi kullanıcının yetkisiyle iş yapabilmesi için host uzantısı (ADR-0071). Yalnızca
/// <see cref="ModuleJobDefinition.AllowsOwnerAuthority"/> açık bir işin çalışması sırasında çağrılabilir; uç noktalardan ve arayüzden kullanılmaz.
/// Tenant çağrıdan değil çalışan işin bağlamından gelir. Her çağrıda tenant erişimi, modül lisansı (yazılabilir) ve sahibin etkin üyeliği yeniden
/// denetlenir; iş, sahibin bağlamıyla kurulan TAZE bir kapsamda çalışır (kayıt boru hattı sahibin izin ve kapsamıyla işler) ve kapsam kaydı
/// <paramref name="work"/> sonunda kaydedilmez: iş kendi kaydını kayıt boru hattı üzerinden yapar.
/// </summary>
public interface IOwnerAuthorityScopes
{
    Task<OwnerRunResult<T>> RunAsAsync<T>(
        string moduleKey, Guid ownerUserId, Func<IServiceProvider, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
