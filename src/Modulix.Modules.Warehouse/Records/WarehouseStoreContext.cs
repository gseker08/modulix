using Modulix.Core.Contracts.Customization;
using Modulix.Modules.Warehouse.Contracts.Customs;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>Kayıt depolarının ihtiyaç duyduğu servisler. Tenant filtresi ve RLS <see cref="IModuleData"/> üzerinden uygulanır.</summary>
internal sealed class WarehouseStoreContext(
    IModuleData data, IChoiceLists choiceLists, IRegimeProfileCatalog regimeProfiles, ITenantContextAccessor tenant, ITenantMembers members,
    IRecordAccess access)
{
    /// <summary>İsteğin doğrulanmış tenant, kullanıcı ve üyelik bilgisi (hareketi kimin yazdığı sunucuca belirlenir).</summary>
    public ITenantContextAccessor Tenant => tenant;

    public ITenantMembers Members => members;

    /// <summary>İsteği yapan kullanıcının erişim bilgisi (ADR-0010).</summary>
    public IRecordAccess Access => access;

    /// <summary>İsteği yapan kullanıcı; kullanıcısız sistem işinde boş.</summary>
    public Guid? CurrentUserId => tenant.Current?.UserId;

    /// <summary>
    /// Sorumlusu verilmeyen yeni kaydın sorumlusu: işlemi yapan kullanıcı, yalnız etkin üyeyse (destek üyeliği ve kullanıcısız sistem işi boş kalır).
    /// </summary>
    public async Task<Guid?> DefaultOwnerAsync(CancellationToken cancellationToken) =>
        tenant.Current?.UserId is { } userId && await members.IsActiveMemberAsync(userId, cancellationToken) ? userId : null;

    public IModuleData Data => data;

    public IChoiceLists ChoiceLists => choiceLists;

    /// <summary>Platformun yayınladığı rejim profilleri (yalnızca okuma).</summary>
    public IRegimeProfileCatalog RegimeProfiles => regimeProfiles;
}

/// <summary>Liste filtresi: değeri okuyup sorguya uygular. Değer geçersizse null döner (doğrulama hatası olur).</summary>
internal delegate IQueryable<TEntity>? RecordFilter<TEntity>(IQueryable<TEntity> source, string value);

/// <summary>Filtre değerlerini okuma yardımcıları.</summary>
internal static class FilterValue
{
    public static bool? Bool(string value) => bool.TryParse(value, out var flag) ? flag : null;

    public static Guid? Id(string value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    /// <summary>ISO 8601 an; saat dilimi verilmemişse UTC sayılır.</summary>
    public static DateTimeOffset? Time(string value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var time) ? time.ToUniversalTime() : null;
}
