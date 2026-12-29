using System.Text.Json.Nodes;
using Modulix.Modules.Crm;
using static Modulix.Api.Development.Demo.BoyssDemoData;
using static Modulix.Api.Development.Demo.DemoMasterData;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Demo firmalarının segmentasyonu: müşteri grubu, satış kanalı ve büyüklük. Tekliflerden önce atanır; liste seçilmemiş teklif satırları
/// firmanın grubunun fiyat listesinden fiyatlanır.
/// </summary>
internal sealed partial class CrmDemoRun
{
    public async Task SeedSegmentationAsync()
    {
        // Acme'nin e-ticaret segment listesinin grubu listeye fiyatlandırma bölümünde eklenir; burada anahtarı okunur.
        string eCommerce = await OperationsDemoHelper.EnsureChoiceAsync(context.Api, CrmModule.Lists.CustomerGroup, "E-ticaret", null, ct);
        (string Company, string Group, string Channel, string Size)[] rows =
        [
            (AnkaGida, "Kurumsal", "Dogrudan", "Buyuk"),
            (DeltaYapi, "SonKullanici", "Dogrudan", "Kucuk"),
            (EgeTekstil, "Kurumsal", "Ihracat", "Buyuk"),
            (MarmaraOtomotiv, "Kurumsal", "Dogrudan", "Buyuk"),
            (BosforKimya, "Distributor", "Dogrudan", "Orta"),
            (AnadoluElektronik, eCommerce, "ETicaret", "Orta"),
            (ToroslarTarim, "SonKullanici", "Ihracat", "Kucuk"),
            (KuzeyMobilya, "SonKullanici", "Dogrudan", "Kucuk"),
            (SahinGumruk, "Bayi", "BayiKanali", "Mikro"),
            (YildizNakliyat, "Bayi", "BayiKanali", "Kucuk"),
            (PetroYakit, "Distributor", "Dogrudan", "Buyuk"),
            (GuvenSigorta, "Kurumsal", "Dogrudan", "Orta"),
        ];

        // Beta kendi firmalarına ek olarak Acme listesini de alır.
        if (context.Tenant.Slug != "acme")
        {
            rows =
            [
                .. rows,
                (KaradenizFindik, "Kurumsal", "Ihracat", "Buyuk"),
                (IcAnadoluCelik, "Kurumsal", "Dogrudan", "Orta"),
                (TrakyaCam, "SonKullanici", "Dogrudan", "Kucuk"),
                (AkdenizNarenciye, "SonKullanici", "Ihracat", "Kucuk"),
                (DoguNakliyat, "Bayi", "BayiKanali", "Kucuk"),
            ];
        }

        await AssignSegmentationAsync(rows);
    }

    public Task SeedBoyssSegmentationAsync() => AssignSegmentationAsync(
    [
        (MarmaraKablo, "Kurumsal", "Dogrudan", "Buyuk"),
        (EgeProfil, "Kurumsal", "Ihracat", "Buyuk"),
        (AnadoluKaucuk, "SonKullanici", "Dogrudan", "Orta"),
        (TrakyaBoya, "SonKullanici", "Dogrudan", "Orta"),
        (BursaOtomotivPlastik, "Kurumsal", "Dogrudan", "Buyuk"),
        (CukurovaAmbalaj, "SonKullanici", "Dogrudan", "Orta"),
        (KorfezMasterbatch, "Distributor", "Ihracat", "Orta"),
        (BaskentYapiKimya, "Bayi", "BayiKanali", "Kucuk"),
        (IcAnadoluHortum, "Bayi", "BayiKanali", "Kucuk"),
        (AkdenizTaban, "SonKullanici", "ETicaret", "Mikro"),
        (GuneyKimya, "Bayi", "BayiKanali", "Orta"),
        (TuzlaAntrepo, "Kurumsal", "Dogrudan", "Orta"),
        (KuzeyGumruk, "Kurumsal", "Dogrudan", "Mikro"),
        (DorukAdr, "Kurumsal", "Dogrudan", "Kucuk"),
        (LimanSolvent, "Distributor", "Dogrudan", "Buyuk"),
    ]);

    private async Task AssignSegmentationAsync((string Company, string Group, string Channel, string Size)[] rows)
    {
        foreach ((string company, string group, string channel, string size) in rows)
        {
            Guid id = await context.Api.RequireRecordAsync("crm.company", company, ct);
            await context.Api.UpdateRecordAsync("crm.company", id, new JsonObject
            {
                ["customerGroup"] = group, ["salesChannel"] = channel, ["sizeBand"] = size,
            }, ct);
        }
    }
}
