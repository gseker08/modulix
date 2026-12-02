using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using static Modulix.Api.Development.Demo.OperationsDemoHelper;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Depo / gümrüklü antrepo örnek verisi. Tuzla serbest depo ve Gebze gümrüklü antrepo (alanlar, lokasyon seviyeleri, adres kodlu
/// lokasyonlar), mal sahiplerinin gümrük müşavirine verdiği vekâletler, GTİP'li stok kartları, antrepo beyannameleri ve satırları,
/// rejim bağlamaları, partiler ve stok defteri (giriş, transfer, çıkış, ters kayıt). Bakiyeler hareketlerden türer; antrepo
/// partilerinin giriş toplamı beyanname satırındaki miktara eşittir. Veri ve tablolar <c>WarehouseDemoPart.Data.cs</c> dosyasındadır.
/// Platform başvuru verisi (GTİP cetveli, rejim profilleri) yoksa platform yöneticisinin oturumuyla yüklenir.
/// </summary>
public sealed partial class WarehouseDemoPart : IDemoSeedPart
{
    private const string FacilityKey = "warehouse.facility";
    private const string ZoneKey = "warehouse.zone";
    private const string LevelKey = "warehouse.location-level";
    private const string LocationKey = "warehouse.location";
    private const string PowerOfAttorneyKey = "warehouse.power-of-attorney";
    private const string StockItemKey = "warehouse.stock-item";
    private const string DeclarationKey = "warehouse.customs-declaration";
    private const string DeclarationLineKey = "warehouse.customs-declaration-line";
    private const string RegimeBindingKey = "warehouse.regime-binding";
    private const string LotKey = "warehouse.lot";
    private const string MovementKey = "warehouse.stock-movement";

    private const string ImporterRole = "ithalatci-malik";
    private const string BrokerRole = "gumruk-musaviri";
    private const string RegimeList = "warehouse.customs-regime";
    private const string Warehousing = "R7100";

    public string Name => "Depo ve gümrüklü antrepo";

    public string? ModuleKey => "warehouse";

    public int Order => 50;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync(FacilityKey, cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        DemoApi admin = context.Api;
        DemoApi operations = await context.AsAsync(context.UserOrAdmin("burak").Key);

        // Taraflar: mal sahipleri (ithalatçı/malik) ve gümrük müşaviri; rol yoksa eklenir.
        Dictionary<string, Guid> parties = new(StringComparer.Ordinal);
        foreach (string owner in Owners)
        {
            parties[owner] = await PartyAsync(admin, owner, ImporterRole, cancellationToken);
        }

        Guid broker = await PartyAsync(admin, DemoMasterData.SahinGumruk, BrokerRole, cancellationToken);

        // Platform başvuru verisi ve firmanın rejim listesi/bağlamaları.
        await EnsureGtipCatalogAsync(context, cancellationToken);
        string freeCirculation = await EnsureChoiceAsync(admin, RegimeList, "4000 — Serbest dolaşıma giriş", null, cancellationToken);
        await BindRegimesAsync(context, freeCirculation, cancellationToken);

        Dictionary<string, Guid> locations = await CreateFacilitiesAsync(operations, cancellationToken);

        foreach (PowerOfAttorneyRow row in PowersOfAttorney)
        {
            await admin.CreateRecordAsync(PowerOfAttorneyKey, WithoutNulls(new JsonObject
            {
                ["importerPartyId"] = parties[row.Importer].ToString(),
                ["brokerPartyId"] = broker.ToString(),
                ["validFrom"] = Iso(context.Today.AddDays(-row.FromDaysAgo)),
                ["validTo"] = row.ToInDays is { } to ? Iso(context.Today.AddDays(to)) : null,
                ["scope"] = row.Scope,
                ["documentReference"] = row.Document,
                ["isActive"] = row.Active,
            }), cancellationToken);
        }

        Dictionary<string, Guid> items = new(StringComparer.Ordinal);
        foreach (StockItemRow row in StockItems)
        {
            items[row.Code] = await operations.CreateRecordAsync(StockItemKey, WithoutNulls(new JsonObject
            {
                ["code"] = row.Code,
                ["name"] = row.Name,
                ["unitKey"] = row.Unit,
                ["gtip"] = row.Gtip,
                ["description"] = row.Description,
                ["isActive"] = row.Active,
            }), cancellationToken);
        }

        Dictionary<string, Guid> lines = await CreateDeclarationsAsync(context, parties, broker, freeCirculation, cancellationToken);

        Dictionary<string, Guid> lots = new(StringComparer.Ordinal);
        foreach (LotRow row in Lots)
        {
            JsonObject values = new()
            {
                ["lotNo"] = row.LotNo,
                ["stockItemId"] = items[row.Item].ToString(),
                ["ownerPartyId"] = parties[row.Owner].ToString(),
                ["description"] = row.Description,
            };
            if (row.DeclarationLine is { } line)
            {
                values["declarationLineId"] = lines[line].ToString();
            }

            lots[row.LotNo] = await operations.CreateRecordAsync(LotKey, values, cancellationToken);
        }

        await WriteLedgerAsync(context, lots, locations, cancellationToken);

        // Çıkışı tamamlanan parti pasife alınır (geçmişi ve sıfır bakiyesi kalır).
        await operations.UpdateRecordAsync(LotKey, lots[ClosedLot], new JsonObject { ["isActive"] = false }, cancellationToken);
    }

    private static async Task<Guid> PartyAsync(DemoApi api, string name, string role, CancellationToken ct)
    {
        Guid id = await api.RequireRecordAsync(PartyKey, name, ct);
        return await EnsureRoleAsync(api, id, role, ct)
            ? id
            : throw new DemoSeedException($"Örnek veri: '{name}' firmasına '{role}' ilişki rolü eklenemedi (firma yazma izni gerekli).");
    }

    /// <summary>Tesisler, alanlar, lokasyon seviyeleri ve lokasyon ağacı; dönen sözlük "TESİS:KOD" → lokasyon kimliği.</summary>
    private static async Task<Dictionary<string, Guid>> CreateFacilitiesAsync(DemoApi api, CancellationToken ct)
    {
        Dictionary<string, Guid> locations = new(StringComparer.Ordinal);
        foreach (FacilityRow facility in Facilities)
        {
            Guid facilityId = await api.CreateRecordAsync(FacilityKey, new JsonObject
            {
                ["code"] = facility.Code,
                ["name"] = facility.Name,
                ["description"] = facility.Description,
                ["countryCode"] = "TR",
                ["customsEnabled"] = facility.Customs,
                ["isActive"] = facility.Active,
            }, ct);

            Dictionary<string, Guid> zones = new(StringComparer.Ordinal);
            foreach (ZoneRow zone in facility.Zones)
            {
                zones[zone.Code] = await api.CreateRecordAsync(ZoneKey, new JsonObject
                {
                    ["facilityId"] = facilityId.ToString(),
                    ["code"] = zone.Code,
                    ["name"] = zone.Name,
                    ["kindKey"] = zone.Controlled ? "Controlled" : "Free",
                    ["description"] = zone.Description,
                }, ct);
            }

            for (int i = 0; i < facility.Levels.Length; i++)
            {
                LevelRow level = facility.Levels[i];
                await api.CreateRecordAsync(LevelKey, new JsonObject
                {
                    ["facilityId"] = facilityId.ToString(),
                    ["position"] = i + 1,
                    ["key"] = level.Key,
                    ["name"] = level.Name,
                    ["characterSet"] = level.CharacterSet,
                    ["minLength"] = level.Min,
                    ["maxLength"] = level.Max,
                    ["separator"] = "-",
                }, ct);
            }

            // Antrepoda kod tesisle başlar (GBZ-A-01-1): kök düğüm tesisin kendisidir.
            Guid? root = null;
            string prefix = string.Empty;
            if (facility.RootValue is { } rootValue)
            {
                root = await LocationAsync(api, facilityId, null, null, rootValue, facility.Name, ct);
                prefix = rootValue + "-";
            }

            foreach (AisleRow aisle in facility.Aisles)
            {
                Guid aisleId = await LocationAsync(api, facilityId, root, zones[aisle.Zone], aisle.Value, aisle.Name, ct);
                for (int rack = 1; rack <= aisle.Racks; rack++)
                {
                    string rackValue = rack.ToString("D2", CultureInfo.InvariantCulture);
                    Guid rackId = await LocationAsync(api, facilityId, aisleId, null, rackValue, null, ct);
                    locations[$"{facility.Code}:{prefix}{aisle.Value}-{rackValue}"] = rackId;
                    for (int tier = 1; tier <= aisle.Tiers; tier++)
                    {
                        string tierValue = tier.ToString(CultureInfo.InvariantCulture);
                        locations[$"{facility.Code}:{prefix}{aisle.Value}-{rackValue}-{tierValue}"] =
                            await LocationAsync(api, facilityId, rackId, null, tierValue, null, ct);
                    }
                }
            }
        }

        return locations;
    }

    private static Task<Guid> LocationAsync(DemoApi api, Guid facilityId, Guid? parentId, Guid? zoneId, string value, string? name, CancellationToken ct)
    {
        JsonObject values = new() { ["facilityId"] = facilityId.ToString(), ["value"] = value };
        if (parentId is { } parent)
        {
            values["parentId"] = parent.ToString();
        }

        if (zoneId is { } zone)
        {
            values["zoneId"] = zone.ToString();
        }

        if (name is not null)
        {
            values["name"] = name;
        }

        return api.CreateRecordAsync(LocationKey, values, ct);
    }

    /// <summary>Beyannameler ve satırları; dönen sözlük "tescil no/satır no" → satır kimliği. İptal edilecek beyanname önce satırlarıyla girilir.</summary>
    private static async Task<Dictionary<string, Guid>> CreateDeclarationsAsync(
        DemoSeedContext context, Dictionary<string, Guid> parties, Guid broker, string freeCirculation, CancellationToken ct)
    {
        // Beyannameleri gümrük işlerini izleyen mali işler ve operasyon sorumlusu girer.
        DemoApi[] clerks = [await context.AsAsync(context.UserOrAdmin("burak").Key), await context.AsAsync(context.UserOrAdmin("deniz").Key)];
        Dictionary<string, Guid> lines = new(StringComparer.Ordinal);
        for (int i = 0; i < Declarations.Length; i++)
        {
            DeclarationRow row = Declarations[i];
            DemoApi api = clerks[i % clerks.Length];
            DateOnly registered = context.Today.AddDays(-row.DaysAgo);
            string registrationNo = RegistrationNo(registered, row.Sequence, row.FreeCirculation ? "IM" : "AN");
            Guid id = await api.CreateRecordAsync(DeclarationKey, WithoutNulls(new JsonObject
            {
                ["registrationNo"] = registrationNo,
                ["registrationDate"] = Iso(registered),
                ["customsOffice"] = row.Office,
                ["regimeKey"] = row.FreeCirculation ? freeCirculation : Warehousing,
                ["statusKey"] = row.Status == "Cancelled" ? "Registered" : row.Status,
                ["importerPartyId"] = parties[row.Importer].ToString(),
                ["brokerPartyId"] = row.WithBroker ? broker.ToString() : null,
                ["externalReference"] = row.ExternalReference,
                ["description"] = row.Description,
            }), ct);

            foreach (DeclarationLineRow line in DeclarationLines.Where(l => l.Declaration == row.Sequence))
            {
                lines[$"{row.Sequence}/{line.LineNo}"] = await api.CreateRecordAsync(DeclarationLineKey, new JsonObject
                {
                    ["declarationId"] = id.ToString(),
                    ["lineNo"] = line.LineNo,
                    ["gtip"] = StockItems.Single(s => s.Code == line.Item).Gtip,
                    ["description"] = line.Description,
                    ["containerTypeKey"] = line.Container,
                    ["containerCount"] = line.ContainerCount,
                    ["grossKg"] = line.GrossKg,
                    ["netKg"] = line.NetKg,
                    ["originCountryKey"] = line.Origin,
                    ["quantity"] = line.Quantity,
                    ["unitKey"] = line.Unit,
                }, ct);
            }

            if (row.Status == "Cancelled")
            {
                await api.UpdateRecordAsync(DeclarationKey, id, new JsonObject { ["statusKey"] = "Cancelled" }, ct);
            }
        }

        return lines;
    }

    /// <summary>Tescil numarası: yıl (2) + gümrük idaresi kodu (6) + rejim harfleri (2) + sıra (6); rejim profilindeki desene uyar.</summary>
    private static string RegistrationNo(DateOnly registered, int sequence, string kind) =>
        string.Create(CultureInfo.InvariantCulture, $"{registered.Year % 100:D2}410300{kind}{sequence:D6}");

    /// <summary>Stok defteri: hareketler sırayla yazılır (bakiye aynı işlemde türetilir); ters kayıt özgün hareketi geri alır.</summary>
    private static async Task WriteLedgerAsync(
        DemoSeedContext context, Dictionary<string, Guid> lots, Dictionary<string, Guid> locations, CancellationToken ct)
    {
        Dictionary<string, Guid> written = new(StringComparer.Ordinal);
        foreach (MovementRow row in Movements)
        {
            DemoApi api = await context.AsAsync(context.UserOrAdmin(row.User).Key);
            JsonObject values = new() { ["typeKey"] = row.Type, ["documentReference"] = row.Document };
            if (row.Reverses is { } original)
            {
                values["reversesMovementId"] = written[original].ToString();
            }
            else
            {
                values["lotId"] = lots[row.Lot].ToString();
                values["quantity"] = row.Quantity;
                if (row.From is { } from)
                {
                    values["fromLocationId"] = locations[from].ToString();
                }

                if (row.To is { } to)
                {
                    values["toLocationId"] = locations[to].ToString();
                }
            }

            if (row.Reason is not null)
            {
                values["reasonKey"] = row.Reason;
            }

            written[row.Document] = await api.CreateRecordAsync(MovementKey, values, ct);
        }
    }

    /// <summary>
    /// GTİP cetveli platform başvuru verisidir (<c>/api/platform/gtip</c>): hiç sürüm yoksa stok kartlarındaki kodları içeren küçük bir
    /// örnek cetvel yüklenir; böylece stok kartı ve beyanname formundaki GTİP denetimi "katalogda var" sonucu verir.
    /// </summary>
    private static async Task EnsureGtipCatalogAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi platform = await context.PlatformAsync();
        JsonNode? versions = await platform.GetAsync("/api/platform/gtip/versions", ct);
        if (versions is JsonArray { Count: > 0 })
        {
            return;
        }

        StringBuilder csv = new("GTİP;Eşya Tanımı;Ölçü Birimi\r\n");
        foreach ((string code, string description, string unit) in GtipCatalog)
        {
            csv.Append(CultureInfo.InvariantCulture, $"{code};{description};{unit}\r\n");
        }

        string effectiveFrom = Iso(new DateOnly(context.Today.Year - 1, 1, 1));
        string url = $"/api/platform/gtip/versions?fileName=ornek-gtip-cetveli.csv&name={Uri.EscapeDataString("Örnek GTİP cetveli (demo)")}&effectiveFrom={effectiveFrom}";
        using ByteArrayContent body = new(Encoding.UTF8.GetBytes(csv.ToString()));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using HttpResponseMessage response = await platform.Http.PostAsync(url, body, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new DemoSeedException(
                $"Örnek veri isteği başarısız: POST {url} -> {(int)response.StatusCode}\n{await response.Content.ReadAsStringAsync(ct)}");
        }
    }

    /// <summary>
    /// Rejim profilleri platformda yoksa oluşturulup yayınlanır (doğrulanmamış, uyarı düzeyi); firmanın rejimleri bu profillere bağlanır.
    /// Antrepo rejimi profilin düzeyini devralır, serbest dolaşım rejiminde firma kuralı "engelle"ye sıkılaştırır.
    /// </summary>
    private static async Task BindRegimesAsync(DemoSeedContext context, string freeCirculation, CancellationToken ct)
    {
        DemoApi platform = await context.PlatformAsync();
        const string profilesUrl = "/api/platform/regime-profiles";
        JsonArray existing = (await platform.GetAsync(profilesUrl, ct))!.AsArray();
        foreach ((string code, string name, string regimeCode, string letters) in RegimeProfiles)
        {
            if (existing.Any(p => p!["code"]!.GetValue<string>() == code))
            {
                continue;
            }

            Guid id = await platform.CreateAsync(profilesUrl, new { code, name }, ct);
            await platform.PutAsync($"{profilesUrl}/{id}/draft", new
            {
                schemaVersion = 1,
                regimeCode,
                registrationNo = new
                {
                    pattern = $"\\d{{8}}{letters}\\d{{6}}",
                    minLength = 16,
                    maxLength = 16,
                    example = $"26410300{letters}000123",
                    enforcement = "Warn",
                },
            }, ct);
            await platform.PostAsync($"{profilesUrl}/{id}/publish", new { verified = false, note = (string?)null }, ct);
        }

        JsonArray published = (await context.Api.GetAsync("/api/warehouse/regime/profiles", ct))!.AsArray();
        Guid Profile(string code) => published.First(p => p!["code"]!.GetValue<string>() == code)!["profileId"]!.GetValue<Guid>();

        await context.Api.CreateRecordAsync(RegimeBindingKey, new JsonObject
        {
            ["regimeKey"] = Warehousing,
            ["profileId"] = Profile(RegimeProfiles[0].Code).ToString(),
            ["enforcement"] = "Inherit",
        }, ct);
        await context.Api.CreateRecordAsync(RegimeBindingKey, new JsonObject
        {
            ["regimeKey"] = freeCirculation,
            ["profileId"] = Profile(RegimeProfiles[1].Code).ToString(),
            ["enforcement"] = "Block",
        }, ct);
    }
}
