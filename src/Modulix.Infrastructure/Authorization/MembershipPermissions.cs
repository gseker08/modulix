using Microsoft.EntityFrameworkCore;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Teams;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Authorization;

/// <summary>
/// Bir üyeliğin aktif tenant'taki erişimi: yönetici mi, geçerli izinleri ve izinleri veren roller (doğrudan atananlar ile
/// departmandan gelenler, ADR-0026).
/// </summary>
internal sealed record MembershipAccess(bool IsAdministrator, IReadOnlySet<string> Permissions, IReadOnlyList<GrantingRole> Roles)
{
    /// <summary>
    /// Kayıt kapsamları (Y8, ADR-0026): her rolün kapsamı ayrı bir kümedir ve kayıt sahibi kümeleri birleştirilir. Yönetici
    /// her zaman tüm kayıtları görür, rolü olmayan yalnızca kendisininkileri.
    /// </summary>
    public IReadOnlyList<RecordScope> Scopes => MembershipPermissions.ScopesOf(IsAdministrator, Roles.Select(r => r.Scope));

    /// <summary>Gösterim için en geniş kapsam; yetki kararı <see cref="Scopes"/> ile verilir.</summary>
    public RecordScope Scope => RecordScopeRules.Widest(Scopes);

    /// <summary>
    /// Kapsam dışı ortak firma/kişiler gizli mi (ADR-0026 K8)? Yalnızca <b>tüm</b> etkin roller gizliyorsa: roller izinler gibi
    /// eklenir, bir rol asgari kimliği göstermeye izin veriyorsa gösterilir. Yönetici ve rolü olmayan kişi için hayır.
    /// </summary>
    public bool HidesOutOfScopeShared => !IsAdministrator && Roles.Count > 0 && Roles.All(r => r.HideOutOfScopeShared);

    /// <summary>İzni veren roller; sistem rolü her izni verir.</summary>
    public IEnumerable<GrantingRole> RolesGranting(string permission) =>
        Permissions.Contains(permission) ? Roles.Where(r => r.IsSystem || r.Permissions.Contains(permission)) : [];
}

/// <summary>
/// İzin veren rol ve kaynağı. <see cref="Source"/> doğrudan atama değilse rol departman, ekip ya da departman ekibi üzerinden
/// gelir: <see cref="SourceName"/> o departmanın ya da ekibin adı (departman ekibinde departman adı), <see cref="SourceUnitId"/>
/// departman kaynaklarında departman kimliğidir (ad maskelemesi buna bakar).
/// </summary>
internal sealed record GrantingRole(
    Guid Id,
    string Name,
    bool IsSystem,
    IReadOnlyList<string> Permissions,
    RecordScope Scope = RecordScope.All,
    bool HideOutOfScopeShared = false,
    RoleSourceKind Source = RoleSourceKind.Direct,
    string? SourceName = null,
    Guid? SourceUnitId = null)
{
    /// <summary>Departman kaynaklı rolde departman adı; doğrudan ve elle kurulan ekip rolünde boştur.</summary>
    public string? ViaBusinessUnit => Source is RoleSourceKind.Department or RoleSourceKind.DepartmentTeam ? SourceName : null;
}

/// <summary>Üyeliğin departmanı ve kimlik yolu.</summary>
internal sealed record MembershipUnit(Guid Id, string Name, string Path);

/// <summary>
/// Üyeliğin rollerinden (doğrudan ve departmandan gelen) ve tenant'ın açık modüllerinden geçerli izinleri hesaplar. Oturumdaki
/// kişinin erişimi (<see cref="CurrentAccess"/>), rol düzenlerken işlemi yapanın sınırı ve kullanıcı detayındaki "Erişim" görünümü
/// aynı hesabı kullanır; ekranda görünen ile sunucunun uyguladığı ayrışmaz.
/// Roller ve departman istek (scope) içinde üyelik başına bir kez okunur: izin, kayıt kapsamı ve kapsam dışı ortak kayıt kararları
/// aynı istekte ayrı ayrı sorulur. Bu bağlamda bir kayıt yazılınca (<see cref="DbContext.SavedChanges"/>) bellek boşaltılır; rol ya da
/// departman değiştiren işlemden sonraki okuma güncel veriyi görür. İstekler arasında roller, departman ve kapsam istisnaları aktif
/// tenant'ın anahtarıyla kısa süre önbellekte tutulur (ADR-0048, <see cref="AccessCache"/>).
/// </summary>
internal sealed class MembershipPermissions
{
    private readonly ModulixDbContext db;
    private readonly ModuleCatalog catalog;
    private readonly AccessCache cache;
    private readonly ITenantContextAccessor tenantAccessor;
    private readonly Dictionary<Guid, List<GrantingRole>> rolesByMembership = [];
    private readonly Dictionary<Guid, MembershipUnit?> unitByMembership = [];
    private readonly Dictionary<(Guid TenantId, Guid RoleId), List<Guid>> holdersByRole = [];

    public MembershipPermissions(ModulixDbContext db, ModuleCatalog catalog, AccessCache cache, ITenantContextAccessor tenantAccessor)
    {
        this.db = db;
        this.catalog = catalog;
        this.cache = cache;
        this.tenantAccessor = tenantAccessor;
        db.SavedChanges += (_, _) => Forget();
    }

    public async Task<MembershipAccess> GetAsync(Guid membershipId, IReadOnlySet<string> enabledModules, CancellationToken cancellationToken)
    {
        var roles = await LoadRolesAsync(membershipId, cancellationToken);

        // Sistem rolü ("Yönetici") katalogdaki tüm izinleri verir; yeni açılan modülün izinleri de kendiliğinden gelir.
        // Yönetici olmak yalnızca doğrudan atamayla olur: sistem rolü departmana atanamaz, atansa bile yetki vermez.
        var isAdministrator = roles.Any(r => r.IsSystem && r.Source == RoleSourceKind.Direct);
        var effective = roles.Where(r => !r.IsSystem || r.Source == RoleSourceKind.Direct).ToList();
        var granted = isAdministrator ? catalog.PermissionKeys : effective.SelectMany(r => r.Permissions);
        return new MembershipAccess(isAdministrator, catalog.EffectivePermissions(granted, enabledModules), effective);
    }

    /// <summary>Üyeliğin kayıt kapsamları; izinlerden bağımsızdır (modül hakları gerekmez).</summary>
    public async Task<IReadOnlyList<RecordScope>> GetScopesAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        var roles = await LoadRolesAsync(membershipId, cancellationToken);
        return ScopesOf(roles.Any(r => r.IsSystem && r.Source == RoleSourceKind.Direct), roles.Where(r => !r.IsSystem || r.Source == RoleSourceKind.Direct).Select(r => r.Scope));
    }

    /// <summary>
    /// Üyeliğin bir kayıt türündeki kayıt kapsamları (ADR-0030 K2/K3): her etkin rol için tür istisnası varsa o, yoksa rolün
    /// varsayılan kapsamı; sonuç kümeler birleştirilerek kullanılır (<see cref="ScopesOf"/>). <c>IsAdministrator</c> yönetici
    /// sistem rolünün doğrudan atanmış olduğunu söyler (platform tavanı yöneticiyi yalnızca <c>AppliesToAdministrators</c> ise bağlar).
    /// Platform tavanı burada uygulanmaz; <see cref="MembershipDataScope"/> uygular.
    /// </summary>
    public async Task<(bool IsAdministrator, IReadOnlyList<RecordScope> Scopes)> GetScopesForAsync(
        Guid membershipId, string entityKey, CancellationToken cancellationToken)
    {
        var (isAdministrator, byType) = await GetScopesForTypesAsync(membershipId, [entityKey], cancellationToken);
        return (isAdministrator, byType[entityKey]);
    }

    /// <summary>
    /// <see cref="GetScopesForAsync"/>'in çok türlü hâli: roller ve istisnalar bir kez okunur, her tür için aynı kural uygulanır.
    /// Platform tavanı önizlemesi gibi bir üyeliğin birçok türdeki kapsamını isteyenler tür başına sorguyu tekrarlamaz.
    /// </summary>
    public Task<(bool IsAdministrator, IReadOnlyDictionary<string, IReadOnlyList<RecordScope>> ScopesByType)> GetScopesForTypesAsync(
        Guid membershipId, IReadOnlyCollection<string> entityKeys, CancellationToken cancellationToken) =>
        GetScopesForTypesAsync(membershipId, entityKeys, RecordScopeOperation.Read, cancellationToken);

    /// <summary>
    /// İşlem başına etkin düzey (yalnızca bu yöntem hücreleri okur). Okuma: bugünkü hesap (tür istisnası, yoksa rol kapsamı).
    /// Güncelleme/silme/atama: her etkin rol için (rol, tür, işlem) hücresi; yoksa (atamada) güncelleme hücresi; o da yoksa rolün
    /// okuma düzeyi. Güncelleme/silme/atamaya yalnızca <see cref="WriteScopeRules"/> uyarınca katkı veren roller girer.
    /// Roller arası birleşimi çağıran yapar. Okumayla kesişim burada değil <see cref="MembershipDataScope"/>'ta uygulanır.
    /// Yönetici ve rolü olmayan üyelik için hücre yoktur (sabit kapsam).
    /// </summary>
    public async Task<(bool IsAdministrator, IReadOnlyDictionary<string, IReadOnlyList<RecordScope>> ScopesByType)> GetScopesForTypesAsync(
        Guid membershipId, IReadOnlyCollection<string> entityKeys, RecordScopeOperation operation, CancellationToken cancellationToken)
    {
        var roles = await LoadRolesAsync(membershipId, cancellationToken);
        var effective = roles.Where(r => !r.IsSystem || r.Source == RoleSourceKind.Direct).ToList();
        var isAdministrator = roles.Any(r => r.IsSystem && r.Source == RoleSourceKind.Direct);
        var byType = new Dictionary<string, IReadOnlyList<RecordScope>>(StringComparer.Ordinal);
        if (isAdministrator || effective.Count == 0)
        {
            var fixedScopes = ScopesOf(isAdministrator, []);
            foreach (var key in entityKeys)
            {
                byType[key] = fixedScopes;
            }

            return (isAdministrator, byType);
        }

        // İstisnalar tenant'ın bütün rollerinde birlikte okunur (küçük tablo) ve önbellekte tutulur; burada etkin rollere bakılır.
        var byRoleAndType = await CachedAsync<IReadOnlyDictionary<(Guid RoleId, string EntityKey), RecordScope>>("scope-overrides", Guid.Empty, async () =>
            (await db.RoleScopeOverrides.AsNoTracking()
                .Select(o => new { o.RoleId, o.EntityKey, o.Scope })
                .ToListAsync(cancellationToken))
            .ToDictionary(o => (o.RoleId, o.EntityKey), o => o.Scope));

        IReadOnlyDictionary<(Guid RoleId, string EntityKey, RecordScopeOperation Operation), RecordScope> cells =
            new Dictionary<(Guid, string, RecordScopeOperation), RecordScope>();
        if (operation != RecordScopeOperation.Read)
        {
            cells = await CachedAsync<IReadOnlyDictionary<(Guid RoleId, string EntityKey, RecordScopeOperation Operation), RecordScope>>("scope-operation-overrides", Guid.Empty, async () =>
                (await db.RoleScopeOperationOverrides.AsNoTracking()
                    .Select(o => new { o.RoleId, o.EntityKey, o.Operation, o.Scope })
                    .ToListAsync(cancellationToken))
                .ToDictionary(o => (o.RoleId, o.EntityKey, o.Operation), o => o.Scope));
        }

        foreach (var key in entityKeys)
        {
            IReadOnlyList<GrantingRole> contributing = ContributingRoles(key, operation, effective);
            byType[key] = ScopesOf(false, contributing.Select(r =>
            {
                if (operation != RecordScopeOperation.Read)
                {
                    if (cells.TryGetValue((r.Id, key, operation), out var cell))
                    {
                        return cell;
                    }

                    // Atama tanımsızsa güncelleme düzeyine düşer.
                    if (operation == RecordScopeOperation.Assign && cells.TryGetValue((r.Id, key, RecordScopeOperation.Update), out var update))
                    {
                        return update;
                    }
                }

                return byRoleAndType.TryGetValue((r.Id, key), out var scope) ? scope : r.Scope;
            }));
        }

        return (false, byType);
    }

    /// <summary>
    /// Türün kapsam birleşimine giren roller. Onay talebinde (ADR-0084) okuma ve yazmada yalnızca karar verme ya da onay yönetimi
    /// izni içeren roller sayılır (talep açma izni sayılmaz: hemen her kullanıcıda vardır ve rol kapsamının varsayılanı "Tümü"dür);
    /// hiçbiri yoksa kapsam "kendi" kalır (bütün rollere dönülmez: başka bir rolün kapsamı talepleri açmaz). Diğer türlerde okumada
    /// bütün roller, yazma işlemlerinde türün modülünde okuma dışı izni olanlar (<see cref="WriteScopeRules"/>).
    /// </summary>
    private static IReadOnlyList<GrantingRole> ContributingRoles(string entityKey, RecordScopeOperation operation, List<GrantingRole> roles)
    {
        if (string.Equals(entityKey, CoreModule.AuditedEntityKeys.ApprovalRequest, StringComparison.Ordinal))
        {
            return [.. roles.Where(r => r.IsSystem || r.Permissions.Contains(CoreModule.Permissions.DecideApprovals)
                || r.Permissions.Contains(CoreModule.Permissions.ManageApprovals))];
        }

        return operation == RecordScopeOperation.Read ? roles : WriteScopeRules.Contributors(entityKey, roles, r => r.IsSystem, r => r.Permissions);
    }

    /// <summary>Üyeliğin rolleri kapsam dışı ortak kayıtları gizliyor mu (ADR-0026 K8); bkz. <see cref="MembershipAccess.HidesOutOfScopeShared"/>.</summary>
    public async Task<bool> HidesOutOfScopeSharedAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        var roles = await LoadRolesAsync(membershipId, cancellationToken);
        var effective = roles.Where(r => !r.IsSystem || r.Source == RoleSourceKind.Direct).ToList();
        return !effective.Any(r => r.IsSystem) && effective.Count > 0 && effective.All(r => r.HideOutOfScopeShared);
    }

    /// <summary>Üyeliğin en geniş kapsamı (gösterim için); karar <see cref="GetScopesAsync"/> ile verilir.</summary>
    public async Task<RecordScope> GetScopeAsync(Guid membershipId, CancellationToken cancellationToken) =>
        RecordScopeRules.Widest(await GetScopesAsync(membershipId, cancellationToken));

    /// <summary>Üyeliğin departmanı; departmansız üyelik (bozuk veri) için null.</summary>
    public async Task<MembershipUnit?> GetUnitAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        if (unitByMembership.TryGetValue(membershipId, out var known))
        {
            return known;
        }

        var found = await CachedAsync("unit", membershipId, () => (
            from member in db.BusinessUnitMembers.AsNoTracking()
            join unit in db.BusinessUnits.AsNoTracking() on member.BusinessUnitId equals unit.Id
            where member.MembershipId == membershipId
            select new MembershipUnit(unit.Id, unit.Name, unit.Path))
            .SingleOrDefaultAsync(cancellationToken));
        unitByMembership[membershipId] = found;
        return found;
    }

    /// <summary>
    /// Kişinin görebildiği ve yönetebildiği departmanlar (ADR-0026): null tüm departmanlardır (tüm kayıtlar kapsamı). Aksi halde
    /// kendi departmanı; "departman ve altı" kapsamı varsa altındaki departmanlar da. Başka bayilerin departman adları, üyeleri ve
    /// rolleri bu kümenin dışında kalır; departman uçları, kullanıcı listesindeki departman adı ve davet bu kümeye bakar.
    /// Departmanı olmayan (bozuk veri) üye hiçbir departmanı göremez. Üyeliği olmayan bağlam (platform yöneticisinin işlemi,
    /// sistem, iç çağrılar) bir üyelik değildir ve kısıtlanmaz: gerçek bir istekte işlemi yapan her zaman sunucuca doğrulanmış
    /// bir üyeliktir, üyeliği olmayan kimse bu uçlara izinle erişemez.
    /// </summary>
    public async Task<IReadOnlySet<Guid>?> GetVisibleUnitIdsAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        if (membershipId == Guid.Empty || !await db.Memberships.AsNoTracking().AnyAsync(m => m.Id == membershipId, cancellationToken))
        {
            return null;
        }

        var scopes = await GetScopesAsync(membershipId, cancellationToken);
        if (scopes.Contains(RecordScope.All))
        {
            return null;
        }

        var visible = new HashSet<Guid>();
        if (await GetUnitAsync(membershipId, cancellationToken) is { } unit)
        {
            visible.Add(unit.Id);
            if (scopes.Contains(RecordScope.UnitAndBelow))
            {
                visible.UnionWith(await GetUnitTreeIdsAsync(unit.Path, cancellationToken));
            }
        }

        return visible;
    }

    /// <summary>
    /// Departman ve altı kapsamı için: verilen departmanın kendisi ve altındaki departmanların kimlikleri (kimlik yolu
    /// önekiyle). Kök departmanda tüm departmanlardır.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> GetUnitTreeIdsAsync(string unitPath, CancellationToken cancellationToken)
    {
        // Ağaç küçüktür (tenant başına onlarca departman); yol karşılaştırması bellekte, ham SQL ve LIKE kaçışı olmadan yapılır.
        var units = await db.BusinessUnits.AsNoTracking().Select(u => new { u.Id, u.Path }).ToListAsync(cancellationToken);
        return units.Where(u => u.Path.StartsWith(unitPath, StringComparison.Ordinal)).Select(u => u.Id).ToList();
    }

    /// <summary>
    /// Bir departmanın kullanıcılarına verdiği roller (ADR-0026 K6): o departmana atananlar ile üst departmanlarda "alt
    /// departmanlara da uygula" işaretli olanlar; sistem rolü yetki vermez. Departman taşıma önizlemesinde kaybedilen ve
    /// kazanılan rolleri bulmak için kullanılır.
    /// </summary>
    public async Task<IReadOnlyList<(Guid Id, string Name)>> GetUnitRolesAsync(Guid unitId, string unitPath, CancellationToken cancellationToken)
    {
        var assigned = await (
            from assignment in db.BusinessUnitRoles.AsNoTracking()
            join owner in db.BusinessUnits.AsNoTracking() on assignment.BusinessUnitId equals owner.Id
            join role in db.Roles.AsNoTracking() on assignment.RoleId equals role.Id
            where !role.IsSystem
            select new { assignment.InheritToChildren, OwnerId = owner.Id, OwnerPath = owner.Path, role.Id, role.Name })
            .ToListAsync(cancellationToken);
        return assigned
            .Where(a => a.OwnerId == unitId || (a.InheritToChildren && unitPath.StartsWith(a.OwnerPath, StringComparison.Ordinal)))
            .Select(a => (a.Id, a.Name))
            .DistinctBy(r => r.Id)
            .OrderBy(r => r.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    internal static IReadOnlyList<RecordScope> ScopesOf(bool isAdministrator, IEnumerable<RecordScope> roleScopes) =>
        isAdministrator ? [RecordScope.All] : roleScopes.Distinct().DefaultIfEmpty(RecordScope.Own).ToList();

    /// <summary>Bu istekte okunan roller ve departmanlar unutulur; sonraki soru veritabanına gider.</summary>
    public void Forget()
    {
        rolesByMembership.Clear();
        unitByMembership.Clear();
        holdersByRole.Clear();
    }

    /// <summary>Doğrudan roller ve departmandan gelenler (yinelenen rol önce doğrudan olarak sayılır); istek içinde üyelik başına bir kez.</summary>
    private async Task<List<GrantingRole>> LoadRolesAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        if (!rolesByMembership.TryGetValue(membershipId, out var roles))
        {
            roles = await CachedAsync("roles", membershipId, () => ReadRolesAsync(membershipId, cancellationToken));
            rolesByMembership[membershipId] = roles;
        }

        return roles;
    }

    /// <summary>
    /// Aktif tenant varken değer o tenant'ın anahtarıyla önbellekten gelir (sorgular RLS altında o tenant'ın verisini okur); tenant
    /// bağlamı olmayan çağrı (platform işlemi) her zaman veritabanına gider.
    /// </summary>
    private Task<T> CachedAsync<T>(string kind, Guid id, Func<Task<T>> load) =>
        tenantAccessor.Current is { } tenant ? cache.GetOrLoadAsync(kind, tenant.TenantId, id, db, load) : load();

    private async Task<List<GrantingRole>> ReadRolesAsync(Guid membershipId, CancellationToken cancellationToken)
    {
        var units = new Dictionary<Guid, MembershipUnit>();
        if (await GetUnitAsync(membershipId, cancellationToken) is { } unit)
        {
            units[membershipId] = unit;
        }

        return (await ReadRolesAsync([membershipId], units, onlyRoleIds: null, cancellationToken))[membershipId];
    }

    /// <summary>
    /// Birçok üyeliğin etkin rolleri (kullanıcı listesi ve dışa aktarma); tek üyelikle aynı kural, üyelik sayısından bağımsız
    /// sorgu sayısıyla. Önbelleğe girmez.
    /// </summary>
    public Task<IReadOnlyDictionary<Guid, List<GrantingRole>>> GetRolesAsync(
        IReadOnlyCollection<Guid> membershipIds, CancellationToken cancellationToken) =>
        GetRolesAsync(membershipIds, onlyRoleIds: null, cancellationToken);

    private async Task<IReadOnlyDictionary<Guid, List<GrantingRole>>> GetRolesAsync(
        IReadOnlyCollection<Guid> membershipIds, IReadOnlyCollection<Guid>? onlyRoleIds, CancellationToken cancellationToken)
    {
        var units = await (
            from member in db.BusinessUnitMembers.AsNoTracking()
            join unit in db.BusinessUnits.AsNoTracking() on member.BusinessUnitId equals unit.Id
            where membershipIds.Contains(member.MembershipId)
            select new { member.MembershipId, unit.Id, unit.Name, unit.Path })
            .ToListAsync(cancellationToken);
        return await ReadRolesAsync(
            membershipIds, units.ToDictionary(u => u.MembershipId, u => new MembershipUnit(u.Id, u.Name, u.Path)), onlyRoleIds, cancellationToken);
    }

    // onlyRoleIds doluysa yalnızca o roller okunur; kaynak önceliği rol başına işlediği için sonuç süzülmüş tam hesapla aynıdır.
    private async Task<Dictionary<Guid, List<GrantingRole>>> ReadRolesAsync(
        IReadOnlyCollection<Guid> membershipIds, IReadOnlyDictionary<Guid, MembershipUnit> units, IReadOnlyCollection<Guid>? onlyRoleIds,
        CancellationToken cancellationToken)
    {
        IQueryable<Role> roleSet = db.Roles.AsNoTracking();
        if (onlyRoleIds is not null)
        {
            roleSet = roleSet.Where(r => onlyRoleIds.Contains(r.Id));
        }

        // Roller ve atamalar tenant verisidir: sorgu filtresi ve RLS yalnızca aktif tenant'ınkileri döndürür.
        var direct = (await (
            from assignment in db.MembershipRoles.AsNoTracking()
            join role in roleSet on assignment.RoleId equals role.Id
            where membershipIds.Contains(assignment.MembershipId)
            orderby role.Name
            select new { assignment.MembershipId, Role = role })
            .ToListAsync(cancellationToken))
            .ToLookup(a => a.MembershipId, a => a.Role);

        // Departman atamaları: kullanıcının kendi departmanındakiler ve üst departmanlarda "alt departmanlara da uygula"
        // işaretli olanlar. Atama sayısı küçüktür; yol karşılaştırması bellekte yapılır.
        var assigned = units.Count == 0
            ? []
            : await (
                from assignment in db.BusinessUnitRoles.AsNoTracking()
                join owner in db.BusinessUnits.AsNoTracking() on assignment.BusinessUnitId equals owner.Id
                join role in roleSet on assignment.RoleId equals role.Id
                select new { assignment.InheritToChildren, OwnerId = owner.Id, OwnerName = owner.Name, OwnerPath = owner.Path, Role = role })
                .ToListAsync(cancellationToken);

        // Ekip rolleri: üyenin olduğu ekiplere atanan roller. Sistem rolü ekip üzerinden yetki vermez; destek üyeliği ekip dalından
        // izin almaz (destek erişimi kendi izin kümesiyle çalışır, ADR-0028). Departman ekibinde kaynak adı departman adıdır.
        var teamRows = (await (
            from member in db.TeamMembers.AsNoTracking()
            join membership in db.Memberships.AsNoTracking() on member.MembershipId equals membership.Id
            join team in db.Teams.AsNoTracking() on member.TeamId equals team.Id
            join assignment in db.TeamRoles.AsNoTracking() on team.Id equals assignment.TeamId
            join role in roleSet on assignment.RoleId equals role.Id
            where membershipIds.Contains(member.MembershipId) && membership.Status != MembershipStatus.Support && !role.IsSystem
            select new
            {
                member.MembershipId,
                TeamName = team.Name,
                team.BusinessUnitId,
                UnitName = db.BusinessUnits.Where(u => u.Id == team.BusinessUnitId).Select(u => u.Name).FirstOrDefault(),
                Role = role,
            })
            .ToListAsync(cancellationToken))
            .ToLookup(a => a.MembershipId);

        var result = new Dictionary<Guid, List<GrantingRole>>();
        foreach (var membershipId in membershipIds)
        {
            var own = direct[membershipId]
                .Select(r => new GrantingRole(r.Id, r.Name, r.IsSystem, r.Permissions, r.Scope, r.HideOutOfScopeShared))
                .ToList();
            var taken = own.Select(r => r.Id).ToHashSet();

            var viaUnit = units.TryGetValue(membershipId, out var unit)
                ? assigned
                    .Where(a => a.OwnerId == unit.Id || (a.InheritToChildren && unit.Path.StartsWith(a.OwnerPath, StringComparison.Ordinal)))
                    .Where(a => !taken.Contains(a.Role.Id))
                    .OrderBy(a => a.Role.Name, StringComparer.CurrentCulture)
                    .Select(a => new GrantingRole(
                        a.Role.Id, a.Role.Name, a.Role.IsSystem, a.Role.Permissions, a.Role.Scope, a.Role.HideOutOfScopeShared,
                        RoleSourceKind.Department, a.OwnerName, a.OwnerId))
                    .DistinctBy(r => r.Id)
                    .ToList()
                : [];

            taken.UnionWith(viaUnit.Select(r => r.Id));
            var viaTeam = teamRows[membershipId]
                .Where(a => !taken.Contains(a.Role.Id))
                .OrderBy(a => a.Role.Name, StringComparer.CurrentCulture)
                .ThenBy(a => a.TeamName, StringComparer.CurrentCulture)
                .Select(a => new GrantingRole(
                    a.Role.Id, a.Role.Name, a.Role.IsSystem, a.Role.Permissions, a.Role.Scope, a.Role.HideOutOfScopeShared,
                    a.BusinessUnitId is null ? RoleSourceKind.Team : RoleSourceKind.DepartmentTeam,
                    a.BusinessUnitId is null ? a.TeamName : a.UnitName,
                    a.BusinessUnitId))
                .DistinctBy(r => r.Id)
                .ToList();

            result[membershipId] = [.. own, .. viaUnit, .. viaTeam];
        }

        return result;
    }

    /// <summary>Üyeliğin etkin rolleri (doğrudan, departman, ekip); doğrudan atanmamış sistem rolü yetki vermediği için hariçtir.</summary>
    public async Task<IReadOnlyList<Guid>> GetEffectiveRoleIdsAsync(Guid membershipId, CancellationToken cancellationToken) =>
        [.. (await LoadRolesAsync(membershipId, cancellationToken)).Where(IsEffective).Select(r => r.Id)];

    /// <summary>
    /// <see cref="GetEffectiveRoleIdsAsync"/>'in tersi (rol onaycısı, ADR-0027): rol kimliğinden o role etkin olarak sahip olan
    /// kullanıcılara. Yalnızca bu firmanın etkin üyeleri sayılır (destek ve pasif üyelik değil). Atamaların dokunabileceği üyelikler
    /// geniş tutularak toplanır, kimin role gerçekten sahip olduğuna <see cref="GetRolesAsync"/> karar verir; böylece devralma kuralı
    /// tek yerdedir. Sorgu sayısı rol ve üye sayısından bağımsızdır. Bir rolün sahipleri istek içinde bir kez çözülür (yazmada unutulur).
    /// </summary>
    public async Task<ILookup<Guid, Guid>> GetActiveRoleHolderUserIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken)
    {
        List<Guid> unknown = [.. roleIds.Distinct().Where(id => !holdersByRole.ContainsKey((tenantId, id)))];
        if (unknown.Count > 0)
        {
            await ResolveRoleHoldersAsync(tenantId, unknown, cancellationToken);
        }

        return roleIds.Distinct()
            .SelectMany(id => holdersByRole[(tenantId, id)].Select(userId => (RoleId: id, UserId: userId)))
            .ToLookup(h => h.RoleId, h => h.UserId);
    }

    private async Task ResolveRoleHoldersAsync(Guid tenantId, List<Guid> roleIds, CancellationToken cancellationToken)
    {
        var candidates = await db.MembershipRoles.AsNoTracking()
            .Where(a => roleIds.Contains(a.RoleId))
            .Select(a => a.MembershipId)
            .Union(
                from assignment in db.TeamRoles.AsNoTracking()
                join member in db.TeamMembers.AsNoTracking() on assignment.TeamId equals member.TeamId
                where roleIds.Contains(assignment.RoleId)
                select member.MembershipId)
            .ToListAsync(cancellationToken);

        var ownerPaths = await (
            from assignment in db.BusinessUnitRoles.AsNoTracking()
            join owner in db.BusinessUnits.AsNoTracking() on assignment.BusinessUnitId equals owner.Id
            where roleIds.Contains(assignment.RoleId)
            select owner.Path)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (ownerPaths.Count > 0)
        {
            var units = await db.BusinessUnits.AsNoTracking().Select(u => new { u.Id, u.Path }).ToListAsync(cancellationToken);
            var unitIds = units.Where(u => ownerPaths.Any(p => u.Path.StartsWith(p, StringComparison.Ordinal))).Select(u => u.Id).ToList();
            candidates.AddRange(await db.BusinessUnitMembers.AsNoTracking()
                .Where(m => unitIds.Contains(m.BusinessUnitId))
                .Select(m => m.MembershipId)
                .ToListAsync(cancellationToken));
        }

        // Üyelikler platform tablosudur (RLS dışı): firma süzgeci zorunludur.
        var members = await db.Memberships.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.Status == MembershipStatus.Active && candidates.Contains(m.Id))
            .Select(m => new { m.Id, m.UserId })
            .ToListAsync(cancellationToken);
        var roles = await GetRolesAsync([.. members.Select(m => m.Id)], roleIds, cancellationToken);
        var holders = members
            .SelectMany(m => roles[m.Id].Where(IsEffective).Select(r => (RoleId: r.Id, m.UserId)))
            .ToLookup(h => h.RoleId, h => h.UserId);
        foreach (var roleId in roleIds)
        {
            holdersByRole[(tenantId, roleId)] = [.. holders[roleId]];
        }
    }

    /// <summary>Doğrudan atanmamış sistem rolü yetki vermez.</summary>
    private static bool IsEffective(GrantingRole role) => !role.IsSystem || role.Source == RoleSourceKind.Direct;
}
