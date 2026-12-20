using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Events;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Authorization;

/// <summary>
/// Boru hattının veri kapsamı adımı (Y8, ADR-0030): kişinin rollerindeki kapsamların birleşimi, kayıt türüne göre. "Ekibimin kayıtları"nda kişi ve ekip
/// arkadaşları (kişinin ekiplerinden herhangi birindeki herkes) sorumlu olabilir. İstek başına bir kez hesaplanır
/// (scoped); rol veya ekip değişikliği bir sonraki istekte geçerli olur. Olay abonesinin kapsamı tenant genelidir (ADR-0007).
/// </summary>
internal sealed class MembershipDataScope(
    ModulixDbContext db, MembershipPermissions permissions, ScopeLimits limits, EventHandlingScope handling, ManagerHierarchyScope hierarchy)
    : IDataScopeService
{
    private readonly Dictionary<(Guid MembershipId, string EntityKey, RecordScopeOperation Operation), IReadOnlySet<Guid>?> cached = [];

    // Hiyerarşisiz "temel" okuma (rol kapsamı + platform tavanı); yazma kesişimi ve açıklama bunu kullanır. HierarchyAllowed: tavan Own değil.
    private readonly Dictionary<(Guid MembershipId, string EntityKey, RecordScopeOperation Operation), (IReadOnlySet<Guid>? Owners, bool HierarchyAllowed)> baseCached = [];

    /// <summary>
    /// Kapsam kayıt türüne göre çözülür (ADR-0030): rolün türe özel istisnası varsa o, yoksa varsayılan kapsamı; sonra platformun
    /// o tür için koyduğu tavana indirilir (okuma tarafı savunması, tavan sonradan daralsa da rol kaydı beklenmez). İstek başına
    /// (üyelik, tür, işlem) üçlüsü için bir kez hesaplanır. Tavan ve istisna kaydı yoksa sonuç eski tek-kapsam hesabıyla aynıdır.
    /// </summary>
    public async Task<IReadOnlySet<Guid>?> GetOwnersAsync(TenantContext tenant, string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKey);

        if (handling.Subscription is not null)
        {
            return null;
        }

        if (cached.TryGetValue((tenant.MembershipId, entityKey, operation), out var hit))
        {
            return hit;
        }

        IReadOnlySet<Guid>? owners;
        if (operation == RecordScopeOperation.Read)
        {
            // Okuma = temel ∪ yönetici hiyerarşisi (ADR-0070); temel tenant geneliyse (null) hiyerarşi etkisizdir.
            var (baseOwners, hierarchyAllowed) = await BaseOwnersAsync(tenant, entityKey, operation, cancellationToken);
            owners = baseOwners is not null && hierarchyAllowed
                ? baseOwners.Union(await hierarchy.SubordinateUsersAsync(tenant, cancellationToken)).ToHashSet()
                : baseOwners;
        }
        else
        {
            // Yazma, silme ve atama okumayı aşamaz: sahip kümesi TEMEL okuma kümesiyle kesilir. Hiyerarşi yazmaya sızmaz
            // (aksi halde okuma=Ekip, yazma=Tümü rolünde Intersect(okuma, null) hiyerarşiyi yazma kümesine taşırdı).
            var (baseRead, _) = await BaseOwnersAsync(tenant, entityKey, RecordScopeOperation.Read, cancellationToken);
            var (operationOwners, _) = await BaseOwnersAsync(tenant, entityKey, operation, cancellationToken);
            owners = Intersect(baseRead, operationOwners);
        }

        cached[(tenant.MembershipId, entityKey, operation)] = owners;
        return owners;
    }

    /// <summary>Hiyerarşisiz temel okuma kümesi (Erişimi denetle açıklaması için); <c>null</c> tenant geneli.</summary>
    internal async Task<IReadOnlySet<Guid>?> GetBaseReadOwnersAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken) =>
        (await BaseOwnersAsync(tenant, entityKey, RecordScopeOperation.Read, cancellationToken)).Owners;

    /// <summary>Temel kapsam (hiyerarşisiz) önbellekli; platform tavanı Own ise hiyerarşi eklenemez bayrağı da döner.</summary>
    private async Task<(IReadOnlySet<Guid>? Owners, bool HierarchyAllowed)> BaseOwnersAsync(
        TenantContext tenant, string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken)
    {
        var key = (tenant.MembershipId, entityKey, operation);
        if (baseCached.TryGetValue(key, out var hit))
        {
            return hit;
        }

        var result = await OwnersAsync(tenant, entityKey, operation, cancellationToken);
        baseCached[key] = result;
        return result;
    }

    /// <summary>Olay işleyicisi tenant genelini görür (<c>GetOwnersAsync</c> ile aynı kural); kullanıcı isteğinde rollerin ayarına bakılır.</summary>
    public async Task<bool> HidesOutOfScopeSharedAsync(TenantContext tenant, CancellationToken cancellationToken) =>
        handling.Subscription is null && await permissions.HidesOutOfScopeSharedAsync(tenant.MembershipId, cancellationToken);

    /// <summary>
    /// Kişinin etkin rollerinin (doğrudan ve departmandan gelen) her kapsamı bir sahip kümesi üretir; sonuç kümelerin
    /// birleşimidir (ADR-0026 K5). Herhangi biri "tümü" ise süzgeç yoktur (<c>null</c>). Her kapsam kişinin kendi kayıtlarını
    /// kapsar. "Departman ve altı" kök departmanda tüm firmadır ve "tümü"ne indirgenir (sahipsiz kayıtlar dahil).
    /// </summary>
    private async Task<(IReadOnlySet<Guid>? Owners, bool HierarchyAllowed)> OwnersAsync(TenantContext tenant, string entityKey, RecordScopeOperation operation, CancellationToken cancellationToken)
    {
        var (isAdministrator, byType) = await permissions.GetScopesForTypesAsync(tenant.MembershipId, [entityKey], operation, cancellationToken);
        var scopes = byType[entityKey];
        bool hierarchyAllowed = true;

        // Platform tavanı (ADR-0030 K5/2, K6): tavan olan türde kapsam tavana indirilir; yönetici yalnızca tavan onu da bağlıyorsa.
        if ((await limits.GetAsync(tenant.TenantId, cancellationToken)).TryGetValue(entityKey, out var limit)
            && (!isAdministrator || limit.AppliesToAdministrators))
        {
            scopes = [.. scopes.Select(s => RecordScopeRules.Clamp(s, limit.MaxScope)).Distinct()];
            hierarchyAllowed = limit.MaxScope != RecordScope.Own;
        }

        if (scopes.Contains(RecordScope.All))
        {
            return (null, hierarchyAllowed);
        }

        var owners = new HashSet<Guid> { tenant.UserId };
        foreach (var scope in scopes.Distinct())
        {
            switch (scope)
            {
                case RecordScope.Team:
                    owners.UnionWith(await TeamOwnersAsync(db, tenant.MembershipId, tenant.UserId, cancellationToken));
                    break;
                case RecordScope.Unit or RecordScope.UnitAndBelow:
                    var unit = await permissions.GetUnitAsync(tenant.MembershipId, cancellationToken);
                    if (unit is null)
                    {
                        break;
                    }

                    var includeBelow = scope == RecordScope.UnitAndBelow;
                    if (includeBelow && unit.Path.Count(c => c == '/') == 2)
                    {
                        return (null, hierarchyAllowed);
                    }

                    owners.UnionWith(await UnitOwnersAsync(unit, includeBelow, cancellationToken));
                    break;
            }
        }

        return (owners, hierarchyAllowed);
    }

    /// <summary>İki sahip kümesinin kesişimi; <c>null</c> tenant geneli demektir (diğer küme olduğu gibi kalır).</summary>
    private static IReadOnlySet<Guid>? Intersect(IReadOnlySet<Guid>? read, IReadOnlySet<Guid>? operation)
    {
        if (read is null)
        {
            return operation;
        }

        if (operation is null)
        {
            return read;
        }

        return operation.Where(read.Contains).ToHashSet();
    }

    /// <summary>
    /// Departmandaki (ve istenirse alt departmanlardaki) bütün üyeliklerin kullanıcı kimlikleri; pasif ve devre dışı
    /// üyelikler dahildir, böylece ayrılan çalışanın kayıtları departmanda kalır (ADR-0026 K7).
    /// </summary>
    private async Task<IReadOnlyList<Guid>> UnitOwnersAsync(MembershipUnit unit, bool includeBelow, CancellationToken cancellationToken)
    {
        var unitIds = includeBelow ? await permissions.GetUnitTreeIdsAsync(unit.Path, cancellationToken) : [unit.Id];
        return await (
            from member in db.BusinessUnitMembers.AsNoTracking()
            join membership in db.Memberships.AsNoTracking() on member.MembershipId equals membership.Id
            where unitIds.Contains(member.BusinessUnitId) && membership.TenantId == member.TenantId
            select membership.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Kişi ve kişinin ekiplerinden herhangi birindeki üyeler (kullanıcı kimlikleri). Ekip üyelikleri tenant verisidir (sorgu
    /// filtresi ve RLS yalnızca aktif tenant'ınkileri döndürür); üyelik–kullanıcı eşleştirmesi aynı sorguda yapılır (ADR-0020).
    /// </summary>
    internal static async Task<IReadOnlySet<Guid>> TeamOwnersAsync(
        ModulixDbContext db, Guid membershipId, Guid userId, CancellationToken cancellationToken)
    {
        // Departmanın otomatik varsayılan ekibi kapsamı genişletmez (ADR-0068): yalnızca elle kurulan ekipler sayılır.
        var manualTeamIds = db.Teams.Where(t => t.BusinessUnitId == null).Select(t => t.Id);
        var teamIds = db.TeamMembers
            .Where(tm => tm.MembershipId == membershipId && manualTeamIds.Contains(tm.TeamId))
            .Select(tm => tm.TeamId);
        var teammates = await (
            from member in db.TeamMembers.AsNoTracking()
            join membership in db.Memberships.AsNoTracking() on member.MembershipId equals membership.Id
            where teamIds.Contains(member.TeamId)
            select membership.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);
        return teammates.Append(userId).ToHashSet();
    }
}
