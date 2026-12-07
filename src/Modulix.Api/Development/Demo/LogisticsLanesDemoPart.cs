using System.Text.Json.Nodes;
using Modulix.Shared.Records;
using static Modulix.Api.Development.Demo.DemoMasterData;
using static Modulix.Api.Development.Demo.OperationsDemoHelper;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Lojistik güzergâh ve tarife örnek verisi: müşterilerin düzenli taşıma talep ettiği güzergâhlar ile anlaşmalı taşıyıcıların çalıştığı
/// güzergâhlar (aynı çıkış-varışta eşleşenler kârlılık ekranını doldurur), her güzergâhta geçen yılın süresi dolmuş ve bu yılın geçerli
/// tarifesi; ayrıca ilk üç sevkiyat için müşteri takip bağlantısı.
/// </summary>
public sealed class LogisticsLanesDemoPart : IDemoSeedPart
{
    private const string LaneKey = "logistics.lane";
    private const string RateKey = "logistics.lane-rate";
    private const string ShipmentKey = "logistics.shipment";
    private const string CarrierRole = "tasiyici";

    /// <summary>Güzergâh: <see cref="Price"/> bu yılın sefer başı tutarı (müşteride satış, taşıyıcıda maliyet); geçen yılınki %22 düşüktür.</summary>
    private sealed record LaneRow(string Party, string Role, string Origin, string Destination, string? VehicleType, decimal Price, string? Notes = null);

    private static readonly LaneRow[] Lanes =
    [
        new(AnkaGida, "customer", "İstanbul", "Ankara", "Frigorifik tır", 32700m, "Haftada üç sefer; soğuk zincir."),
        new(AnkaGida, "customer", "İstanbul", "İzmir", "Frigorifik tır", 34900m),
        new(DeltaYapi, "customer", "Kocaeli", "Ankara", "Lowbed", 64000m, "Proje taşıması; yol izni gerekir."),
        new(EgeTekstil, "customer", "İzmir", "İstanbul", "Tır", 29800m, "İhracat yüklemeleri; Ambarlı teslim."),
        new(MarmaraOtomotiv, "customer", "Bursa", "Kocaeli", "Kamyon", 9800m, "Günlük milk-run."),
        new(BosforKimya, "customer", "Kocaeli", "Mersin", "Tanker (ADR)", 47500m),
        new(ToroslarTarim, "customer", "Mersin", "İstanbul", "Frigorifik tır", 39500m, "Sezonluk; Kasım–Mayıs yoğun."),
        new(KuzeyMobilya, "customer", "Kayseri", "İstanbul", "Tır", 31000m),
        new(AnadoluElektronik, "customer", "İstanbul", "Gaziantep", "Tır", 46500m),
        new(YildizNakliyat, "carrier", "İstanbul", "Ankara", "Frigorifik tır", 26400m),
        new(YildizNakliyat, "carrier", "Mersin", "İstanbul", "Frigorifik tır", 33500m, "Dönüş yükü bulunduğunda %5 indirim."),
        new(YildizNakliyat, "carrier", "İstanbul", "Gaziantep", "Tır", 41000m),
        new(YildizNakliyat, "carrier", "Kayseri", "İstanbul", "Tır", 25800m),
        new(DoguNakliyat, "carrier", "İstanbul", "Ankara", "Frigorifik tır", 27900m),
        new(DoguNakliyat, "carrier", "İzmir", "İstanbul", "Tır", 24600m),
        new(DoguNakliyat, "carrier", "Kocaeli", "Mersin", "Tanker (ADR)", 40200m),
    ];

    public string Name => "Lojistik güzergâh ve tarifeler, takip bağlantıları";

    public string? ModuleKey => "logistics";

    public int Order => 56;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync(LaneKey, cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        CancellationToken ct = cancellationToken;
        DemoApi planner = await context.AsAsync(context.UserOrAdmin("burak").Key);
        DateOnly yearStart = new(context.Today.Year, 1, 1);

        Dictionary<string, Guid?> parties = new(StringComparer.Ordinal);
        foreach (LaneRow row in Lanes)
        {
            if (!parties.TryGetValue(row.Party, out Guid? partyId))
            {
                partyId = await context.Api.FindRecordAsync(PartyKey, row.Party, ct);
                if (partyId is not null && row.Role == "carrier" && !await EnsureRoleAsync(context.Api, partyId.Value, CarrierRole, ct))
                {
                    partyId = null;
                }

                parties[row.Party] = partyId;
            }

            if (partyId is null)
            {
                continue;
            }

            Guid laneId = await planner.CreateRecordAsync(LaneKey, WithoutNulls(new JsonObject
            {
                ["partyId"] = partyId.Value.ToString(), ["role"] = row.Role, ["originCity"] = row.Origin, ["destinationCity"] = row.Destination,
                ["vehicleType"] = row.VehicleType, ["notes"] = row.Notes,
            }), ct);

            await planner.CreateRecordAsync(RateKey, RateValues(laneId, yearStart.AddYears(-1), yearStart.AddDays(-1), Math.Round(row.Price * 0.78m, 0)), ct);
            await planner.CreateRecordAsync(RateKey, RateValues(laneId, yearStart, null, row.Price), ct);
        }

        JsonArray shipments = (await planner.GetAsync($"/api/records/{ShipmentKey}?pageSize=3", ct))!["items"]!.AsArray();
        foreach (JsonNode? shipment in shipments)
        {
            try
            {
                await planner.PostAsync($"/api/logistics/shipments/{shipment!["id"]!.GetValue<Guid>()}/tracking-link", null, ct);
            }
            catch (DemoSeedException)
            {
                // Sevkiyatın durumu takip bağlantısına uygun değil (ör. iptal); sıradaki denenir.
            }
        }
    }

    private static JsonObject RateValues(Guid laneId, DateOnly from, DateOnly? to, decimal amount) => WithoutNulls(new JsonObject
    {
        ["laneId"] = laneId.ToString(), ["validFrom"] = Iso(from), ["validTo"] = to is null ? null : Iso(to.Value), ["currency"] = "TRY",
        ["unit"] = "trip", ["amount"] = amount, ["isActive"] = true,
    });
}
