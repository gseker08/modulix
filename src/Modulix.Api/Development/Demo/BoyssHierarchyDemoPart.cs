using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Boyss'ta pozisyon hiyerarşisinin (ADR-0070, ADR-0071) etkisini gösteren örnek: yalnızca kendi kayıtlarını gören iki satış üyesi
/// (Tolga: Bölge Satış Şefi, Ece: Saha Satış Temsilcisi) aynı dar rolü taşır, pozisyon ağacında Ece Tolga'nın altındadır ve her
/// biri kendi oturumuyla birkaç müşteri adayı açar. Pozisyon kipi açıkken Tolga, Ece'nin adaylarını da okur (değiştiremez);
/// Ece yalnızca kendininkileri görür. Öteki Boyss üyeleri Yönetici olduğundan fark onlarda görülmez. CRM bölümünden sonra
/// çalışır (o bölümün "dolu" denetimini etkilemesin); her adım "yoksa oluştur"dur.
/// </summary>
public sealed class BoyssHierarchyDemoPart : IDemoSeedPart
{
    private const string RoleName = "Satış Temsilcisi (kendi kayıtları)";
    private const string ParentPosition = "Satış Müdürü";
    private const string ChiefPosition = "Bölge Satış Şefi";
    private const string RepPosition = "Saha Satış Temsilcisi";

    private static readonly string[] RolePermissions =
    [
        "crm.leads.read", "crm.leads.create", "crm.leads.update", "crm.companies.read", "crm.contacts.read",
        "crm.activities.read", "crm.activities.write",
    ];

    // Kişiler ve firmalar uydurmadır.
    private static readonly (string Owner, string Subject, string FirstName, string LastName, string Company, string Email, string City, string Interest)[] Leads =
    [
        ("ece", "PP kopolimer numune talebi", "Serdar", "Akın", "Akın Plastik Ambalaj", "serdar.akin@akinplastik.demo", "Bursa", "Polipropilen kopolimer (enjeksiyon)"),
        ("ece", "SBR kauçuk yıllık alım görüşmesi", "Melike", "Tuna", "Tuna Kauçuk Sanayi", "melike.tuna@tunakaucuk.demo", "Kocaeli", "Sentetik kauçuk (SBR 1502)"),
        ("ece", "DOTP plastifiyan fiyat talebi", "Onur", "Çakır", "Çakır Kablo", "onur.cakir@cakirkablo.demo", "Denizli", "Plastifiyan (DOTP)"),
        ("tolga", "HDPE film sınıfı tedarik teklifi", "Gülşen", "Arıkan", "Arıkan Ambalaj Film", "gulsen.arikan@arikanfilm.demo", "Gaziantep", "HDPE (film sınıfı)"),
    ];

    public string Name => "Pozisyon hiyerarşisi örneği (Boyss: sınırlı rolli satış üyeleri)";

    public string? ModuleKey => "crm";

    public int Order => 26;

    public bool AppliesTo(DemoSeedContext context) => context.Tenant.Slug == "boyss";

    public async Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        if (await FindRoleAsync(context, cancellationToken) is null)
        {
            return false;
        }

        foreach (string key in new[] { "tolga", "ece" })
        {
            if (!await HasRoleAsync(context, key, cancellationToken))
            {
                return false;
            }
        }

        JsonArray positions = (await context.Api.GetAsync("/api/positions", cancellationToken))!.AsArray();
        if (!await IsInAsync(context, positions, ChiefPosition, "tolga", cancellationToken)
            || !await IsInAsync(context, positions, RepPosition, "ece", cancellationToken))
        {
            return false;
        }

        foreach (var lead in Leads)
        {
            if (await context.Api.FindRecordAsync("crm.lead", lead.Email, cancellationToken) is null)
            {
                return false;
            }
        }

        return true;
    }

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        Guid roleId = await FindRoleAsync(context, cancellationToken) ?? await context.Api.CreateAsync("/api/roles", new JsonObject
        {
            ["name"] = RoleName,
            ["permissions"] = new JsonArray([.. RolePermissions.Select(p => (JsonNode?)JsonValue.Create(p))]),
            ["scope"] = 3, // RecordScope.Own
        }, cancellationToken);

        foreach (string key in new[] { "tolga", "ece" })
        {
            // Üyenin elle değiştirilmiş rolüne dokunulmaz: yalnızca rolü olmayan üyeye atanır.
            Guid membershipId = Member(context, key).MembershipId;
            JsonArray assigned = (await context.Api.GetAsync($"/api/memberships/{membershipId}/roles", cancellationToken))!.AsArray();
            if (assigned.Count == 0)
            {
                await context.Api.PutAsync($"/api/memberships/{membershipId}/roles", new { roleIds = new[] { roleId } }, cancellationToken);
            }
        }

        JsonArray positions = (await context.Api.GetAsync("/api/positions", cancellationToken))!.AsArray();
        Guid parentId = positions.FirstOrDefault(p => p!["name"]!.GetValue<string>() == ParentPosition)?["id"]?.GetValue<Guid>()
            ?? throw new DemoSeedException($"Örnek veri: '{ParentPosition}' pozisyonu bulunamadı. Pozisyon ağacı bölümü çalıştı mı?");
        Guid chiefId = await EnsurePositionAsync(context, positions, ChiefPosition, parentId, "tolga", cancellationToken);
        await EnsurePositionAsync(context, positions, RepPosition, chiefId, "ece", cancellationToken);

        foreach (var lead in Leads)
        {
            if (await context.Api.FindRecordAsync("crm.lead", lead.Email, cancellationToken) is not null)
            {
                continue;
            }

            // Aday, sahibinin kendi oturumuyla açılır: kayıt sahibi o üye olur.
            DemoApi api = await context.AsMemberAsync(lead.Owner);
            await api.CreateRecordAsync("crm.lead", new JsonObject
            {
                ["subject"] = lead.Subject, ["firstName"] = lead.FirstName, ["lastName"] = lead.LastName, ["companyName"] = lead.Company,
                ["email"] = lead.Email, ["city"] = lead.City, ["country"] = "TR", ["productInterest"] = lead.Interest,
            }, cancellationToken);
        }
    }

    private static DemoUser Member(DemoSeedContext context, string key) =>
        context.AllUsers.FirstOrDefault(u => u.Key == key)
        ?? throw new DemoSeedException($"Örnek veri: '{key}' kullanıcısı {context.Tenant.Slug} firmasının üyesi değil.");

    private static async Task<Guid?> FindRoleAsync(DemoSeedContext context, CancellationToken ct) =>
        (await context.Api.GetAsync("/api/roles", ct))!.AsArray()
            .FirstOrDefault(r => r!["name"]!.GetValue<string>() == RoleName)?["id"]?.GetValue<Guid>();

    private static async Task<bool> HasRoleAsync(DemoSeedContext context, string key, CancellationToken ct) =>
        (await context.Api.GetAsync($"/api/memberships/{Member(context, key).MembershipId}/roles", ct))!.AsArray().Count > 0;

    /// <summary>Üye bir pozisyonda mı? (Adı verilen pozisyon yoksa hayır; üye elle başka pozisyona alınmışsa evet sayılır.)</summary>
    private static async Task<bool> IsInAsync(DemoSeedContext context, JsonArray positions, string name, string key, CancellationToken ct)
    {
        if (positions.All(p => p!["name"]!.GetValue<string>() != name))
        {
            return false;
        }

        return await PositionOfAsync(context, positions, key, ct) is not null;
    }

    private static async Task<Guid?> PositionOfAsync(DemoSeedContext context, JsonArray positions, string key, CancellationToken ct)
    {
        Guid membershipId = Member(context, key).MembershipId;
        foreach (JsonNode? position in positions.Where(p => p!["memberCount"]!.GetValue<int>() > 0))
        {
            Guid id = position!["id"]!.GetValue<Guid>();
            JsonArray members = (await context.Api.GetAsync($"/api/positions/{id}/members", ct))!.AsArray();
            if (members.Any(m => m!["membershipId"]!.GetValue<Guid>() == membershipId))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>Pozisyon yoksa verilen üstün altında açar; pozisyonu olmayan üyeyi oraya atar (elle yapılmış atama korunur).</summary>
    private static async Task<Guid> EnsurePositionAsync(
        DemoSeedContext context, JsonArray positions, string name, Guid parentId, string memberKey, CancellationToken ct)
    {
        Guid id = positions.FirstOrDefault(p => p!["name"]!.GetValue<string>() == name)?["id"]?.GetValue<Guid>()
            ?? await context.Api.CreateAsync("/api/positions", new { name, parentPositionId = parentId, isActive = true, version = 0 }, ct);
        if (await PositionOfAsync(context, positions, memberKey, ct) is null)
        {
            await context.Api.PutAsync($"/api/users/{Member(context, memberKey).MembershipId}/position", new { positionId = id }, ct);
        }

        return id;
    }
}
