using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Beta Taşımacılık'a özel üye kurulumu: Beta'nın yeni içerik üyelerini (Selin, Gizem, Tuğba) şirkete/şubeye ve ekiplere yerleştirir,
/// yönetici olmayan üç üyeye (Murat: Sürücü, Esra: Muhasebe, Okan: Depo Görevlisi) dar yetkili rolleri oluşturup atar.
/// Firma kurulumu bölümü Beta'da eski üye kümesiyle yazılmış olabilir; bu yüzden her adım "yoksa oluştur" çalışır.
/// </summary>
public sealed class LimitedRolesDemoPart : IDemoSeedPart
{
    private const string DriverRole = "Sürücü";
    private const string AccountingRole = "Muhasebe";
    private const string WarehouseRole = "Depo Görevlisi";

    private static readonly (string Name, string Description, string[] Members)[] Teams =
    [
        ("Satış ve Müşteri Hizmetleri", "Satış, müşteri ilişkileri ve destek", ["selinb", "gizemk"]),
        ("İK ve Muhasebe", "Bordro, ön muhasebe ve personel işlemleri", ["tugba", "esra"]),
        ("Saha ve Depo", "Sürücüler ve depo görevlileri", ["murat", "okan"]),
    ];

    public string Name => "Beta üyeleri (ekip, şube) ve sınırlı roller";

    public string? ModuleKey => null;

    public int Order => 13;

    // Ekip ve rol tanımları Beta'nın üye anahtarlarıyla yazılıdır.
    public bool AppliesTo(DemoSeedContext context) => context.Tenant.Slug == "beta";

    public async Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        if (context.AllUsers.All(u => !u.Limited))
        {
            return true;
        }

        JsonArray roles = (await context.Api.GetAsync("/api/roles", cancellationToken))!.AsArray();
        JsonArray teams = (await context.Api.GetAsync("/api/teams", cancellationToken))!.AsArray();
        return new[] { DriverRole, AccountingRole, WarehouseRole }.All(n => roles.Any(r => r!["name"]!.GetValue<string>() == n))
            && Teams.All(t => teams.Any(x => x!["name"]!.GetValue<string>() == t.Name));
    }

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await PlaceMembersAsync(context, cancellationToken);
        await SeedTeamsAsync(context, cancellationToken);
        await SeedRolesAsync(context, cancellationToken);
    }

    /// <summary>Yeni üyeleri varsayılan şirkete ve ilk şubeye atar (firma kurulumu bölümü yalnızca eski üyeleri atamış olabilir).</summary>
    private static async Task PlaceMembersAsync(DemoSeedContext context, CancellationToken ct)
    {
        JsonArray companies = (await context.Api.GetAsync("/api/companies", ct))!.AsArray();
        Guid companyId = companies.First(c => c!["isDefault"]!.GetValue<bool>())!["id"]!.GetValue<Guid>();
        JsonArray branches = (await context.Api.GetAsync($"/api/companies/{companyId}/branches", ct))!.AsArray();
        Guid? branchId = branches.FirstOrDefault()?["id"]?.GetValue<Guid>();

        foreach (DemoUser user in context.AllUsers.Where(u => u.Limited || u.ActsAs is not null && u.Key != u.ActsAs))
        {
            await context.Api.PutAsync($"/api/memberships/{user.MembershipId}/companies", new
            {
                assignments = new[] { new { companyId, branchId } },
            }, ct);
        }
    }

    private static async Task SeedTeamsAsync(DemoSeedContext context, CancellationToken ct)
    {
        JsonArray existing = (await context.Api.GetAsync("/api/teams", ct))!.AsArray();
        foreach ((string name, string description, string[] members) in Teams)
        {
            if (existing.Any(t => t!["name"]!.GetValue<string>() == name))
            {
                continue;
            }

            Guid teamId = await context.Api.CreateAsync("/api/teams", new { name, description }, ct);
            await context.Api.PutAsync($"/api/teams/{teamId}/members", new
            {
                membershipIds = members.Select(m => context.AllUsers.First(u => u.Key == m).MembershipId).ToArray(),
            }, ct);
        }
    }

    private static async Task SeedRolesAsync(DemoSeedContext context, CancellationToken ct)
    {
        JsonArray permissions = (await context.Api.GetAsync("/api/roles/permissions", ct))!.AsArray();
        string[] keys = [.. permissions.Select(p => p!["key"]!.GetValue<string>())];

        // Sürücü: yalnızca sefer ve sevkiyat okuma, kayıtlarda kendi kapsamı.
        Guid driver = await EnsureRoleAsync(context, DriverRole,
            [.. keys.Where(k => k is "logistics.trips.read" or "logistics.shipments.read")], scope: 3, ct);

        // Muhasebe: muhasebe modülünde tam yetki; başka modülde yok.
        Guid accounting = await EnsureRoleAsync(context, AccountingRole,
            [.. keys.Where(k => k.StartsWith("accounting.", StringComparison.Ordinal))], scope: 1, ct);

        // Depo görevlisi: depo okuma/yazma, CRM'de yalnızca okuma.
        Guid warehouse = await EnsureRoleAsync(context, WarehouseRole,
            [.. keys.Where(k => k.StartsWith("warehouse.", StringComparison.Ordinal) || (k.StartsWith("crm.", StringComparison.Ordinal) && k.EndsWith(".read", StringComparison.Ordinal)))],
            scope: 1, ct, ownScopeFor: "crm.");

        await AssignAsync(context, "murat", driver, ct);
        await AssignAsync(context, "esra", accounting, ct);
        await AssignAsync(context, "okan", warehouse, ct);
    }

    /// <summary>
    /// Rol yoksa oluşturur. <paramref name="ownScopeFor"/> verilirse o önekle başlayan ilk iki kayıt türünde kapsam "kendi kayıtları"na
    /// daraltılır (kayıt türü bazında kapsam örneği).
    /// </summary>
    private static async Task<Guid> EnsureRoleAsync(
        DemoSeedContext context, string name, string[] permissions, int scope, CancellationToken ct, string? ownScopeFor = null)
    {
        JsonArray roles = (await context.Api.GetAsync("/api/roles", ct))!.AsArray();
        if (roles.FirstOrDefault(r => r!["name"]!.GetValue<string>() == name) is { } existing)
        {
            return existing["id"]!.GetValue<Guid>();
        }

        JsonObject overrides = [];
        if (ownScopeFor is not null)
        {
            JsonArray scopeTypes = (await context.Api.GetAsync("/api/roles/scope-types", ct))!.AsArray();
            foreach (string entityKey in scopeTypes.Select(t => t!["entityKey"]!.GetValue<string>()).Where(k => k.StartsWith(ownScopeFor, StringComparison.Ordinal)).Take(2))
            {
                overrides[entityKey] = 3; // RecordScope.Own
            }
        }

        return await context.Api.CreateAsync("/api/roles", new JsonObject
        {
            ["name"] = name,
            ["permissions"] = new JsonArray([.. permissions.Select(p => (JsonNode?)JsonValue.Create(p))]),
            ["scope"] = scope,
            ["scopeOverrides"] = overrides,
        }, ct);
    }

    private static async Task AssignAsync(DemoSeedContext context, string userKey, Guid roleId, CancellationToken ct)
    {
        DemoUser user = context.AllUsers.First(u => u.Key == userKey);
        JsonArray assigned = (await context.Api.GetAsync($"/api/memberships/{user.MembershipId}/roles", ct))!.AsArray();
        if (assigned.Count == 1 && assigned[0]!["id"]!.GetValue<Guid>() == roleId)
        {
            return;
        }

        await context.Api.PutAsync($"/api/memberships/{user.MembershipId}/roles", new { roleIds = new[] { roleId } }, ct);
    }
}
