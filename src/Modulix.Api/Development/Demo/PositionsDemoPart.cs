using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Boyss Petrokimya'nın pozisyon ağacı (ADR-0071): genel müdürün altında finans, satış ve tedarik zinciri kolları, onların
/// altında uzman pozisyonları (birkaçı boş kadro). Demo üyeleri görevlerine uyan pozisyona atanır ve hiyerarşi kapalıysa
/// pozisyon kipine alınır; böylece üst pozisyondaki üye alt pozisyonlardakilerin kayıtlarını okur. Her adım "yoksa oluştur"
/// çalışır: elle açılmış pozisyonlara, yapılmış atamalara ve seçilmiş kipe dokunulmaz.
/// </summary>
public sealed class PositionsDemoPart : IDemoSeedPart
{
    private const string ModeKey = "core.hierarchy.mode";

    // Üstten alta sıralı: üst pozisyon kendi satırından önce gelir. Üye boşsa pozisyon boş kadrodur.
    private static readonly (string Name, string? Parent, string? Member)[] Tree =
    [
        ("Genel Müdür", null, "kerem"),
        ("Finans ve Muhasebe Müdürü", "Genel Müdür", "nilay"),
        ("Muhasebe Uzmanı", "Finans ve Muhasebe Müdürü", null),
        ("Satış Müdürü", "Genel Müdür", "baris"),
        ("Satış Temsilcisi (Katkılar ve Özel Kimyasallar)", "Satış Müdürü", "ozge"),
        ("Satış Temsilcisi (Polimerler ve Kauçuk)", "Satış Müdürü", null),
        ("Müşteri Hizmetleri ve Sipariş Uzmanı", "Satış Müdürü", "irem"),
        ("Tedarik Zinciri ve Lojistik Müdürü", "Genel Müdür", "volkan"),
        ("Depo Sorumlusu", "Tedarik Zinciri ve Lojistik Müdürü", null),
    ];

    public string Name => "Pozisyon ağacı (Boyss)";

    public string? ModuleKey => null;

    public int Order => 14;

    public bool AppliesTo(DemoSeedContext context) => context.Tenant.Slug == "boyss";

    public async Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        JsonArray positions = (await context.Api.GetAsync("/api/positions", cancellationToken))!.AsArray();
        if (Tree.Any(node => Find(positions, node.Name, node.Parent) is null))
        {
            return false;
        }

        // Yarıda kalan çalıştırma tamamlanabilsin: atamalar ve kip de yerinde olmalı.
        HashSet<Guid> placed = await PlacedAsync(context, positions, cancellationToken);
        return Tree.All(node => node.Member is null || placed.Contains(context.User(node.Member).MembershipId))
            && !await IsHierarchyOffAsync(context, cancellationToken);
    }

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        JsonArray positions = (await context.Api.GetAsync("/api/positions", cancellationToken))!.AsArray();

        // Zaten bir pozisyonu olan üyeye dokunulmaz (elle yapılmış atama korunur).
        HashSet<Guid> placed = await PlacedAsync(context, positions, cancellationToken);

        Dictionary<string, Guid> ids = new(StringComparer.Ordinal);
        foreach ((string name, string? parent, string? member) in Tree)
        {
            Guid? parentId = parent is null ? null : ids[parent];
            Guid id = Find(positions, name, parent) is { } existing
                ? existing["id"]!.GetValue<Guid>()
                : await context.Api.CreateAsync("/api/positions", new { name, parentPositionId = parentId, isActive = true, version = 0 }, cancellationToken);
            ids[name] = id;

            if (member is not null && placed.Add(context.User(member).MembershipId))
            {
                await context.Api.PutAsync($"/api/users/{context.User(member).MembershipId}/position", new { positionId = id }, cancellationToken);
            }
        }

        await EnablePositionModeAsync(context, cancellationToken);
    }

    /// <summary>Ağaçtaki pozisyon: aynı ad, aynı üst pozisyon adı (kökte üst yok).</summary>
    private static JsonNode? Find(JsonArray positions, string name, string? parent) =>
        positions.FirstOrDefault(p => p!["name"]!.GetValue<string>() == name && ParentName(positions, p) == parent);

    private static string? ParentName(JsonArray positions, JsonNode position) =>
        position["parentPositionId"]?.GetValue<Guid>() is { } parentId
            ? positions.First(p => p!["id"]!.GetValue<Guid>() == parentId)!["name"]!.GetValue<string>()
            : null;

    /// <summary>Herhangi bir pozisyona atanmış üyelikler.</summary>
    private static async Task<HashSet<Guid>> PlacedAsync(DemoSeedContext context, JsonArray positions, CancellationToken ct)
    {
        HashSet<Guid> placed = [];
        foreach (JsonNode? position in positions)
        {
            if (position!["memberCount"]!.GetValue<int>() == 0)
            {
                continue;
            }

            JsonArray members = (await context.Api.GetAsync($"/api/positions/{position["id"]!.GetValue<Guid>()}/members", ct))!.AsArray();
            placed.UnionWith(members.Select(m => m!["membershipId"]!.GetValue<Guid>()));
        }

        return placed;
    }

    private static async Task<JsonNode> ModeSettingAsync(DemoSeedContext context, CancellationToken ct)
    {
        JsonNode settings = (await context.Api.GetAsync("/api/settings", ct))!;
        return settings["settings"]!.AsArray().FirstOrDefault(s => s!["key"]!.GetValue<string>() == ModeKey)
            ?? throw new DemoSeedException($"Örnek veri: '{ModeKey}' ayarı bulunamadı.");
    }

    private static bool IsOff(JsonNode mode) => mode["value"]?.GetValue<string>() is null or "" or "off";

    private static async Task<bool> IsHierarchyOffAsync(DemoSeedContext context, CancellationToken ct) =>
        IsOff(await ModeSettingAsync(context, ct));

    /// <summary>Hiyerarşi kapalıysa pozisyon kipine alır; yönetici kipini seçmiş firmada seçim korunur.</summary>
    private static async Task EnablePositionModeAsync(DemoSeedContext context, CancellationToken ct)
    {
        JsonNode mode = await ModeSettingAsync(context, ct);
        if (!IsOff(mode))
        {
            return;
        }

        await context.Api.PutAsync("/api/settings", new JsonObject
        {
            ["values"] = new JsonObject
            {
                [ModeKey] = new JsonObject { ["value"] = "position", ["version"] = mode["version"]!.GetValue<long>() },
            },
        }, ct);
    }
}
