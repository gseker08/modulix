using System.Text.Json.Nodes;
using Modulix.Modules.Crm;
using static Modulix.Api.Development.Demo.BoyssCrmData;

namespace Modulix.Api.Development.Demo;

// Boyss Petrokimya: ek müşteriye özel fiyat listeleri, kampanya fiyat listesi ve hacim indirim listeleri (her tür en az 10 kayıt olsun diye).
internal sealed partial class CrmDemoRun
{
    private static readonly BoyssDiscountList[] BoyssMoreDiscountLists =
    [
        new("kaucuk", "Sentetik kauçuk balya indirimi", "Percent", null, [(5_000m, 14_999.99m, 1m), (15_000m, 39_999.99m, 2.5m), (40_000m, null, 4m)]),
        new("pigment", "Pigment ve masterbatch hammaddesi indirimi", "Percent", null, [(1_000m, 9_999.99m, 1.5m), (10_000m, 24_999.99m, 3m), (25_000m, null, 4.5m)]),
        new("kaydirici", "Kaydırıcı ve proses katkısı koli indirimi (USD/kg)", "Amount", "USD", [(200m, 999.99m, 0.05m), (1_000m, null, 0.12m)]),
        new("fuar", "PlastEurasia fuar kampanyası", "Percent", null, [(500m, null, 2m)], Active: false),
    ];

    /// <summary>Hacim indirim listelerini ve müşteriye özel / kampanya fiyat listelerini ekler (<see cref="SeedBoyssPricingAsync"/> sonunda çağrılır).</summary>
    private async Task SeedBoyssMorePricingAsync(DemoApi api, DateTimeOffset yearStart)
    {
        foreach (BoyssDiscountList list in BoyssMoreDiscountLists)
        {
            Guid id = await CreateAsync(api, "crm.discount-list", new JsonObject { ["name"] = list.Name, ["kind"] = list.Kind, ["currency"] = list.Currency });
            foreach ((decimal begin, decimal? end, decimal value) in list.Ranges)
            {
                await CreateAsync(api, "crm.discount-list-range", new JsonObject
                {
                    ["discountListId"] = id.ToString(), ["beginQuantity"] = begin, ["endQuantity"] = end, ["value"] = value,
                });
            }

            if (!list.Active)
            {
                await api.UpdateRecordAsync("crm.discount-list", id, new JsonObject { ["isActive"] = false }, ct);
            }

            discountLists[list.Key] = id;
        }

        (string Name, string Currency, string Company, (string Code, decimal Price)[] Items)[] customerLists =
        [
            ("Ege Profil Yıllık Anlaşma Fiyatları (USD)", "USD", BoyssDemoData.EgeProfil,
                [(CaZnProfil, 3.10m), (TiO2, 2.95m), (Cpe, 1.75m), (AkrilikProses, 3.85m)]),
            ("Anadolu Kauçuk Çeyreklik Anlaşma Fiyatları (USD)", "USD", BoyssDemoData.AnadoluKaucuk,
                [(Epdm, 2.95m), (KarbonSiyahi, 1.25m), (Dcp40, 3.40m), (CinkoOksit, 2.60m)]),
            ("Körfez Masterbatch Çeyreklik Anlaşma Fiyatları (USD)", "USD", BoyssDemoData.KorfezMasterbatch,
                [(TiO2, 2.95m), (KarbonSiyahi, 1.25m), (PeWax, 2.15m), (Erukamid, 4.80m)]),
            ("Trakya Boya Solvent Anlaşma Fiyatları (TL)", "TRY", BoyssDemoData.TrakyaBoya,
                [(Mek, 60.90m), (EtilAsetat, 46.20m), (KobaltOktoat, 520.80m)]),
        ];
        foreach ((string name, string currency, string company, (string Code, decimal Price)[] items) in customerLists)
        {
            Guid list = await CreateListAsync(api, name, currency, "Customer", company: company, from: yearStart);
            foreach ((string code, decimal price) in items)
            {
                await AddPriceAsync(api, list, code, price);
            }

            await PublishAsync(api, list);
        }

        // Kış kampanyası: liste fiyatının %95'i, kampanya segmentindeki müşterilere.
        string campaignGroup = await OperationsDemoHelper.EnsureChoiceAsync(context.Api, CrmModule.Lists.CustomerGroup, "Kampanya", null, ct);
        Guid campaign = await CreateListAsync(api, "Kış Dönemi Kampanya Fiyatları (USD)", "USD", "Segment", segment: campaignGroup, from: yearStart);
        foreach (string code in new[] { Lldpe, PpHomo, Hdpe, Dotp, TiO2, KarbonSiyahi })
        {
            await CreateAsync(api, "crm.price-list-item", new JsonObject
            {
                ["priceListId"] = campaign.ToString(), ["productId"] = Product(code).ToString(), ["pricingMethod"] = "PercentOfList",
                ["percent"] = 95m, ["roundingPolicy"] = "Nearest", ["roundingOption"] = "MultipleOf", ["roundingAmount"] = 0.01m,
            });
        }

        await PublishAsync(api, campaign);
    }
}
