using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Fleet.Contracts;

namespace Modulix.Modules.Fleet.Records;

/// <summary>Kayıt depolarının ihtiyaç duyduğu servisler. Tenant filtresi ve RLS <see cref="IModuleData"/> üzerinden uygulanır.</summary>
internal sealed class FleetStoreContext(
    IModuleData data, IChoiceLists choiceLists, ITenantMembers members, ITenantContextAccessor tenant, IRecordAccess access,
    IEnumerable<IVehicleDriverAccess> drivers)
{
    public ITenantMembers Members => members;

    /// <summary>İsteği yapan kullanıcı; kullanıcısız sistem işinde boş.</summary>
    public Guid? CurrentUserId => tenant.Current?.UserId;

    /// <summary>İsteği yapan kullanıcının erişim bilgisi (ADR-0010).</summary>
    public IRecordAccess Access => access;

    /// <summary>
    /// Sorumlusu verilmeyen yeni kaydın sorumlusu: işlemi yapan kullanıcı, yalnız etkin üyeyse (destek üyeliği ve kullanıcısız sistem işi boş kalır).
    /// </summary>
    public async Task<Guid?> DefaultOwnerAsync(CancellationToken cancellationToken) =>
        tenant.Current?.UserId is { } userId && await members.IsActiveMemberAsync(userId, cancellationToken) ? userId : null;

    public IModuleData Data => data;

    /// <summary>Verilen kullanıcıların sürdüğü araçlar (ADR-0080 D4); sağlayan modül yoksa ya da kapalıysa boş.</summary>
    public async Task<IReadOnlyList<Guid>> DrivenVehicleIdsAsync(IReadOnlySet<Guid> userIds, CancellationToken cancellationToken)
    {
        var vehicles = new HashSet<Guid>();
        foreach (var provider in drivers)
        {
            vehicles.UnionWith(await provider.VehicleIdsDrivenByAsync(userIds, cancellationToken));
        }

        return [.. vehicles];
    }

    public IChoiceLists ChoiceLists => choiceLists;
}

/// <summary>Liste filtresi: değeri okuyup sorguya uygular. Değer geçersizse null döner (doğrulama hatası olur).</summary>
internal delegate IQueryable<TEntity>? RecordFilter<TEntity>(IQueryable<TEntity> source, string value);

/// <summary>Filtre değerlerini okuma yardımcıları.</summary>
internal static class FilterValue
{
    public static Guid? Id(string value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    public static DateOnly? Day(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : null;

    /// <summary>ISO 8601 an; saat dilimi verilmemişse UTC sayılır.</summary>
    public static DateTimeOffset? Time(string value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var time) ? time.ToUniversalTime() : null;
}
