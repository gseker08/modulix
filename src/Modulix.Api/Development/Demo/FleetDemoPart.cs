using System.Globalization;
using System.Text.Json.Nodes;
using static Modulix.Api.Development.Demo.OperationsDemoHelper;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Filo örnek verisi: araçlar (çekici, dorse, kamyon, kamyonet, panelvan, forklift; öz mal, kiralık ve taşeron), bakım kayıtları ve
/// araçların süreli belgeleri (muayene, trafik sigortası, kasko, takograf kalibrasyonu, egzoz emisyonu). Belgelerin bir kısmı geçerli,
/// bir kısmının süresi yaklaşıyor, bir kısmının süresi dolmuş; bakımlarda da gecikmiş ve yaklaşan örnekler var. Lojistik bölümü bu
/// araçlara plakasıyla ulaşır (<see cref="Plates"/>).
/// </summary>
public sealed class FleetDemoPart : IDemoSeedPart
{
    private const string VehicleKey = "fleet.vehicle";
    private const string MaintenanceKey = "fleet.maintenance";
    private const string CarrierRole = "tasiyici";

    /// <summary>Lojistik bölümünün seferlerde kullandığı araçlar (boşluksuz plaka; hepsi etkin).</summary>
    public static class Plates
    {
        public const string Tractor1 = "34ACM101";
        public const string Tractor2 = "34ACM102";
        public const string Tractor3 = "34ACM103";
        public const string Tractor5 = "34ACM105";
        public const string Trailer1 = "34ACD201";
        public const string Trailer2 = "34ACD202";
        public const string TrailerFrigo = "34ACD203";
        public const string Trailer4 = "34ACD204";
        public const string Truck1 = "34ACK301";
        public const string Truck2 = "41ACK302";
        public const string LightTruck1 = "34ACL401";
        public const string Van1 = "34ACV501";
    }

    private sealed record VehicleRow(
        string Plate, string Kind, string Ownership, string Brand, string Model, int Year, string Vin, decimal? PayloadKg, decimal? VolumeM3,
        decimal? LoadingMeters, int? Pallets, string Status, string? Notes);

    /// <summary>Bakım: <see cref="DaysAgo"/> gün önce yapıldı; sonraki bakım bugüne göre <see cref="NextInDays"/> gün sonra (eksi = gecikmiş).</summary>
    private sealed record MaintenanceRow(
        string Plate, string Kind, int DaysAgo, int? Km, decimal? Cost, int? NextInDays, int? NextKm, string Description);

    /// <summary>Belge: <see cref="FromDaysAgo"/> gün önce başladı, bugüne göre <see cref="ToInDays"/> gün sonra bitiyor (eksi = süresi dolmuş).</summary>
    private sealed record CredentialRow(
        string Plate, string Type, string DocumentNo, string IssuedBy, int FromDaysAgo, int ToInDays, string? Notes = null, bool Revoked = false, bool Pdf = false);

    // Motorlu araçlarda kapasite kendi kasasınındır; çekicide yük dorsede taşınır. Dorse ölçüleri standart 13,6 m tenteli/frigo.
    private static readonly VehicleRow[] Vehicles =
    [
        new("34 ACM 101", "Tractor", "owned", "Mercedes-Benz", "Actros 1845 LS", 2021, "WDB9634AC2M100101", null, null, null, null, "active", "Euro 6; uluslararası seferlere uygun (L2 belgeli)."),
        new("34 ACM 102", "Tractor", "owned", "Ford Trucks", "F-MAX 500", 2022, "NM09634AC2M100102", null, null, null, null, "active", "Euro 6; ADR donanımlı."),
        new("34 ACM 103", "Tractor", "owned", "Scania", "R 450 A4x2NA", 2020, "YS29634AC2M100103", null, null, null, null, "active", null),
        new("41 ACM 104", "Tractor", "owned", "Volvo", "FH 460", 2019, "YV29634AC2M100104", null, null, null, null, "maintenance", "Şanzıman arızası nedeniyle yetkili serviste; parça bekleniyor."),
        new("34 ACM 105", "Tractor", "leased", "MAN", "TGX 18.470", 2023, "WMA9634AC2M100105", null, null, null, null, "active", "36 aylık operasyonel kiralama; sözleşme bitişi 2027."),
        new("34 ACD 201", "SemiTrailer", "owned", "Tırsan", "Perdeli Mega (tenteli)", 2021, "NP99634AC2M100201", 27000m, 92m, 13.6m, 33, "active", null),
        new("34 ACD 202", "SemiTrailer", "owned", "Krone", "Profi Liner SDP 27", 2020, "WKE9634AC2M100202", 27500m, 90m, 13.6m, 33, "active", "XL sertifikalı; rulo ve ağır yük bağlama donanımı var."),
        new("34 ACD 203", "SemiTrailer", "owned", "Schmitz Cargobull", "S.KO Cool (frigorifik)", 2022, "WSM9634AC2M100203", 25000m, 86m, 13.4m, 33, "active", "Çift ısı bölmeli; -25 °C / +25 °C. ATP belgeli."),
        new("34 ACD 204", "SemiTrailer", "owned", "Tırsan", "Kayar Perdeli Maxima", 2019, "NP99634AC2M100204", 27000m, 92m, 13.6m, 33, "active", null),
        new("34 ACD 205", "SemiTrailer", "owned", "Kässbohrer", "K.SCS X (tenteli)", 2014, "WKV9634AC2M100205", 26000m, 90m, 13.6m, 33, "passive", "Şasi hasarı sonrası kullanım dışı; satış için ekspertiz bekleniyor."),
        new("34 ACK 301", "Truck", "owned", "Ford Trucks", "1833 DC (kapalı kasa)", 2021, "NM09634AC2M100301", 12000m, 48m, 7.4m, 18, "active", "Şehirlerarası parsiyel dağıtım."),
        new("41 ACK 302", "Truck", "owned", "Mercedes-Benz", "Atego 1518 (tenteli)", 2018, "WDB9634AC2M100302", 8000m, 38m, 6.2m, 15, "active", "Kocaeli depo çıkışlı dağıtım aracı."),
        new("34 ACL 401", "LightTruck", "owned", "Isuzu", "NPR 8 Long", 2020, "NNA9634AC2M100401", 4500m, 24m, 5.0m, 10, "active", "Hidrolik liftli; şehir içi dağıtım."),
        new("34 ACL 402", "LightTruck", "leased", "Mitsubishi Fuso", "Canter 8B", 2022, "TYB9634AC2M100402", 4200m, 22m, 4.6m, 8, "active", "24 aylık kiralama."),
        new("34 ACV 501", "Van", "owned", "Ford", "Transit 350 L Van", 2023, "NM09634AC2M100501", 1300m, 11.5m, 3.5m, 4, "active", "Ekspres ve evrak teslimleri."),
        new("01 YLD 345", "Tractor", "subcontracted", "DAF", "XF 480 FT", 2020, "XLR9634AC2M100601", null, null, null, null, "active", "Yıldız Nakliyat'ın Adana hattında çalışan çekicisi."),
        new("01 YLD 346", "SemiTrailer", "subcontracted", "Tırsan", "Perdeli Mega (tenteli)", 2019, "NP99634AC2M100602", 27000m, 92m, 13.6m, 33, "active", "Yıldız Nakliyat'ın dorsesi."),
    ];

    // Forkliftler: tür firmanın listesine eklenir ("İstif makinesi", motorlu); plaka yerine iş makinesi tescil numarası.
    private static readonly VehicleRow[] Forklifts =
    [
        new("34 FL 0412", "", "owned", "Toyota", "8FBE20 (akülü, 2 t)", 2021, "JT49634AC2M100701", 2000m, null, null, 1, "active", "Tuzla serbest depo; kaldırma yüksekliği 4,7 m."),
        new("34 FL 0413", "", "owned", "Linde", "H30D (dizel, 3 t)", 2018, "W4X9634AC2M100702", 3000m, null, null, 1, "active", "Gebze antrepo rampası."),
        new("34 FL 0414", "", "leased", "Jungheinrich", "ETV 216 (reach truck)", 2022, "WJH9634AC2M100703", 1600m, null, null, 1, "active", "Dar koridor; kaldırma yüksekliği 9,5 m."),
    ];

    private static readonly MaintenanceRow[] Maintenance =
    [
        new("34ACM101", "Periodic", 310, 412_500, 18_750m, null, 472_500, "60.000 km periyodik bakım: motor yağı, yağ/yakıt/hava filtreleri, AdBlue filtresi."),
        new("34ACM101", "Tires", 150, 448_200, 62_400m, null, null, "Çeker aks 4 lastik değişimi (315/70 R22.5), rot-balans."),
        new("34ACM101", "Periodic", 35, 471_900, 21_300m, 145, 531_900, "Periyodik bakım; fren balataları ön aks değişti. Yetkili servis: Hadımköy."),
        new("34ACM102", "Periodic", 200, 268_000, 17_900m, -12, 328_000, "Periyodik bakım; sonraki bakım randevusu alınacak."),
        new("34ACM102", "Repair", 58, 301_450, 9_850m, null, null, "AdBlue pompası arızası; pompa ve sensör değişimi."),
        new("34ACM103", "Periodic", 170, 536_000, 19_400m, 10, 596_000, "Periyodik bakım; debriyaj seti kontrol edildi, değişim önerildi."),
        new("34ACM103", "Inspection", 20, 571_300, 4_200m, null, null, "Muayene hazırlığı: fren testi, far ayarı, eksik reflektörler tamamlandı."),
        new("41ACM104", "Periodic", 240, 688_000, 20_100m, null, 748_000, "Periyodik bakım."),
        new("41ACM104", "Repair", 6, 731_200, null, null, null, "Şanzıman arızası (vites geçiş modülü); araç serviste, tutar onarım bitince girilecek."),
        new("34ACM105", "Periodic", 75, 118_400, 16_200m, 105, 178_400, "Kiralama sözleşmesi kapsamında periyodik bakım; kiralama firması yetkili servisi."),
        new("34ACD201", "Tires", 120, null, 54_600m, null, null, "6 dorse lastiği değişimi (385/65 R22.5)."),
        new("34ACD201", "Periodic", 45, null, 7_300m, 320, null, "Yıllık dorse bakımı: aks, körük, fren kampanaları, branda kontrolü."),
        new("34ACD202", "Periodic", 90, null, 6_900m, 275, null, "Yıllık dorse bakımı; arka tampon lambaları yenilendi."),
        new("34ACD203", "Periodic", 28, null, 23_800m, 152, null, "Frigorifik ünite 6 aylık bakımı (kompresör yağı, kayış, gaz basıncı); kalibrasyon raporu alındı."),
        new("34ACD204", "Accident", 66, null, 38_500m, null, null, "Yan perde ve taşıyıcı dikme hasarı (rampa çarpması); kasko dosyası açıldı."),
        new("34ACK301", "Periodic", 130, 203_700, 12_600m, 52, 233_700, "30.000 km periyodik bakım."),
        new("34ACK301", "Tires", 15, 228_900, 28_800m, null, null, "Ön aks 2 lastik değişimi, rot ayarı."),
        new("41ACK302", "Periodic", 215, 344_100, 11_200m, -30, 374_100, "Periyodik bakım; sonraki bakım gecikti, araç yoğun dağıtımda."),
        new("34ACL401", "Periodic", 100, 156_800, 8_400m, 80, 176_800, "20.000 km periyodik bakım; lift hidrolik yağı değişti."),
        new("34ACL401", "Repair", 12, 171_250, 6_150m, null, null, "Hidrolik lift silindir keçesi kaçağı giderildi."),
        new("34ACL402", "Periodic", 60, 64_300, 7_900m, 120, 84_300, "Kiralama kapsamında periyodik bakım."),
        new("34ACV501", "Periodic", 40, 58_900, 5_600m, 325, 88_900, "Yıllık bakım: motor yağı, filtreler, polen filtresi."),
        new("34FL0412", "Periodic", 85, null, 9_200m, 95, null, "500 saat bakımı; akü hücreleri ölçüldü, zincir ve çatal kontrolü yapıldı."),
        new("34FL0413", "Repair", 22, null, 14_700m, null, null, "Direksiyon hidrolik pompası değişimi."),
        new("34FL0414", "Periodic", 50, null, 8_100m, 130, null, "Periyodik bakım ve yıllık periyodik kontrol (yetkili makine mühendisi raporu)."),
    ];

    private static readonly CredentialRow[] Credentials =
    [
        // Muayene
        new("34ACM101", "Inspection", "MUA-2026-0418731", "TÜVTÜRK Hadımköy", 150, 215, Pdf: true),
        new("34ACM102", "Inspection", "MUA-2026-0390214", "TÜVTÜRK Tuzla", 95, 270),
        new("34ACM103", "Inspection", "MUA-2025-1187342", "TÜVTÜRK Tuzla", 356, 9, "Muayene randevusu alındı; hazırlık bakımı yapıldı."),
        new("41ACM104", "Inspection", "MUA-2026-0277815", "TÜVTÜRK Gebze", 210, 155),
        new("34ACM105", "Inspection", "MUA-2026-0533907", "TÜVTÜRK Hadımköy", 40, 325),
        new("34ACD201", "Inspection", "MUA-2026-0418732", "TÜVTÜRK Hadımköy", 150, 215),
        new("34ACD202", "Inspection", "MUA-2026-0301166", "TÜVTÜRK Tuzla", 188, 177),
        new("34ACD203", "Inspection", "MUA-2026-0495520", "TÜVTÜRK Tuzla", 70, 295),
        new("34ACD204", "Inspection", "MUA-2025-1094417", "TÜVTÜRK Gebze", 405, -40, "Süresi doldu; hasar onarımı sonrası muayeneye girecek."),
        new("34ACD205", "Inspection", "MUA-2024-0872213", "TÜVTÜRK Gebze", 760, -395, "Araç kullanım dışı; yenilenmedi."),
        new("34ACK301", "Inspection", "MUA-2026-0355641", "TÜVTÜRK Tuzla", 120, 245),
        new("41ACK302", "Inspection", "MUA-2026-0189023", "TÜVTÜRK Gebze", 262, 103),
        new("34ACL401", "Inspection", "MUA-2025-1142268", "TÜVTÜRK Tuzla", 379, -14, "Süresi doldu; araç trafiğe çıkarılmamalı."),
        new("34ACL402", "Inspection", "MUA-2026-0467755", "TÜVTÜRK Hadımköy", 82, 283),
        new("34ACV501", "Inspection", "MUA-2026-0512094", "TÜVTÜRK Tuzla", 55, 675, "Hafif ticari: iki yılda bir."),

        // Trafik sigortası (yıllık)
        new("34ACM101", "TrafficInsurance", "TRF-310045781", "Güven Sigorta", 200, 165, Pdf: true),
        new("34ACM102", "TrafficInsurance", "TRF-310046902", "Güven Sigorta", 110, 255),
        new("34ACM103", "TrafficInsurance", "TRF-310041277", "Güven Sigorta", 300, 65),
        new("41ACM104", "TrafficInsurance", "TRF-310039865", "Güven Sigorta", 340, 25, "Yenileme teklifi istendi."),
        new("34ACM105", "TrafficInsurance", "TRF-310048110", "Güven Sigorta", 45, 320),
        new("34ACD201", "TrafficInsurance", "TRF-310045782", "Güven Sigorta", 200, 165),
        new("34ACD202", "TrafficInsurance", "TRF-310043350", "Güven Sigorta", 255, 110),
        new("34ACD203", "TrafficInsurance", "TRF-310047425", "Güven Sigorta", 80, 285),
        new("34ACD204", "TrafficInsurance", "TRF-310040618", "Güven Sigorta", 318, 47),
        new("34ACD205", "TrafficInsurance", "TRF-310022190", "Güven Sigorta", 565, -200, "Araç kullanım dışı; poliçe yenilenmedi."),
        new("34ACK301", "TrafficInsurance", "TRF-310038954", "Güven Sigorta", 360, 5, "Poliçe 5 gün içinde bitiyor; yenileme onayı bekleniyor.", Pdf: true),
        new("34ACK301", "TrafficInsurance", "TRF-310029417", "Güven Sigorta", 725, -361, "Önceki dönem poliçesi."),
        new("41ACK302", "TrafficInsurance", "TRF-310044096", "Güven Sigorta", 230, 135),
        new("34ACL401", "TrafficInsurance", "TRF-310046233", "Güven Sigorta", 140, 225),
        new("34ACL402", "TrafficInsurance", "TRF-310047871", "Güven Sigorta", 82, 283, "Kiralama firması adına düzenlendi."),
        new("34ACV501", "TrafficInsurance", "TRF-310048560", "Güven Sigorta", 55, 310),

        // Kasko
        new("34ACM101", "Casco", "KSK-770012845", "Güven Sigorta", 200, 165),
        new("34ACM102", "Casco", "KSK-770013390", "Güven Sigorta", 344, 21, "Yenileme teklifi geldi; prim artışı için pazarlık sürüyor."),
        new("34ACM103", "Casco", "KSK-770011602", "Güven Sigorta", 300, 65),
        new("34ACM105", "Casco", "KSK-770014127", "Güven Sigorta", 45, 320, "Kiralama sözleşmesi gereği tam kasko."),
        new("34ACD203", "Casco", "KSK-770013951", "Güven Sigorta", 80, 285, "Frigorifik ünite teminata dahil."),
        new("34ACD204", "Casco", "KSK-770010488", "Güven Sigorta", 318, 47, "Rampa hasarı dosyası: 2026/H-1187."),
        new("34ACK301", "Casco", "KSK-770009915", "Güven Sigorta", 420, -55, "Süresi doldu; yenilenmedi (trafik sigortasıyla birlikte değerlendirilecek)."),
        new("34ACV501", "Casco", "KSK-770014402", "Güven Sigorta", 55, 310),
        new("41ACM104", "Casco", "KSK-770008231", "Güven Sigorta", 500, 230, "Sigortacı değişikliği nedeniyle iptal edildi.", Revoked: true),

        // Takograf kalibrasyonu (iki yılda bir) ve egzoz emisyonu
        new("34ACM101", "TachographCalibration", "TKG-34-118204", "Takosan Yetkili Servis", 400, 330),
        new("34ACM102", "TachographCalibration", "TKG-34-121877", "Takosan Yetkili Servis", 250, 480),
        new("34ACM103", "TachographCalibration", "TKG-34-109455", "Takosan Yetkili Servis", 712, 18, "Kalibrasyon süresi doluyor; servis randevusu alınacak."),
        new("41ACM104", "TachographCalibration", "TKG-41-104310", "Takosan Yetkili Servis", 760, -30, "Süresi doldu; araç servisten çıkınca yaptırılacak."),
        new("34ACK301", "TachographCalibration", "TKG-34-117093", "Takosan Yetkili Servis", 380, 350),
        new("34ACM101", "ExhaustEmission", "EGZ-34-5520187", "TÜVTÜRK Hadımköy", 150, 580),
        new("34ACK301", "ExhaustEmission", "EGZ-34-5498120", "TÜVTÜRK Tuzla", 120, 610),
        new("34ACL401", "ExhaustEmission", "EGZ-34-5377904", "TÜVTÜRK Tuzla", 379, 351),

        // Taşeron araçların belgeleri taşıyıcıdan alınan kopyalardır.
        new("01YLD345", "Inspection", "MUA-2026-0144502", "TÜVTÜRK Adana", 240, 125, "Taşıyıcıdan alınan kopya."),
        new("01YLD345", "TrafficInsurance", "TRF-455018823", "Çukurova Sigorta Acentesi", 190, 175, "Taşıyıcıdan alınan kopya."),
        new("01YLD346", "Inspection", "MUA-2025-1203318", "TÜVTÜRK Adana", 350, 15, "Taşıyıcıya yenileme hatırlatıldı."),
    ];

    public string Name => "Filo (araçlar, bakım, araç belgeleri)";

    public string? ModuleKey => "fleet";

    public int Order => 52;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync(VehicleKey, cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        // Araç ve bakım kayıtlarını operasyon sorumlusu, sigorta belgelerini mali işler girer.
        DemoApi operations = await context.AsAsync(context.UserOrAdmin("burak").Key);
        DemoApi finance = await context.AsAsync(context.UserOrAdmin("deniz").Key);

        Guid? carrier = await CarrierAsync(context, cancellationToken);
        string forkliftKind = await EnsureChoiceAsync(context.Api, "fleet.vehicle-kind", "İstif makinesi (forklift)", "powered", cancellationToken);

        Dictionary<string, Guid> vehicles = new(StringComparer.Ordinal);
        foreach (VehicleRow row in Vehicles.Concat(Forklifts.Select(f => f with { Kind = forkliftKind })))
        {
            bool subcontracted = row.Ownership == "subcontracted";
            if (subcontracted && carrier is null)
            {
                continue;
            }

            vehicles[Compact(row.Plate)] = await operations.CreateRecordAsync(VehicleKey, VehicleValues(row, subcontracted ? carrier : null), cancellationToken);
        }

        foreach (MaintenanceRow row in Maintenance.Where(m => vehicles.ContainsKey(m.Plate)))
        {
            await operations.CreateRecordAsync(MaintenanceKey, MaintenanceValues(context, row, vehicles[row.Plate]), cancellationToken);
        }

        foreach (CredentialRow row in Credentials.Where(c => vehicles.ContainsKey(c.Plate)))
        {
            DemoApi api = row.Type is "TrafficInsurance" or "Casco" ? finance : operations;
            Guid id = await CredentialAsync(
                api, VehicleKey, vehicles[row.Plate], row.Type, row.DocumentNo, row.IssuedBy, context.Today.AddDays(-row.FromDaysAgo),
                context.Today.AddDays(row.ToInDays), row.Notes, cancellationToken, row.Revoked);
            if (row.Pdf)
            {
                await AttachPdfAsync(api, CredentialKey, id, $"{row.DocumentNo}.pdf", $"{row.Plate} - {row.DocumentNo} ({row.IssuedBy})", cancellationToken);
            }
        }
    }

    /// <summary>Taşeron araçların sahibi Yıldız Nakliyat; "Taşıyıcı" ilişki rolü yoksa eklenir. Rol verilemezse taşeron araçlar atlanır.</summary>
    private static async Task<Guid?> CarrierAsync(DemoSeedContext context, CancellationToken ct)
    {
        Guid? carrier = await context.Api.FindRecordAsync(PartyKey, DemoMasterData.YildizNakliyat, ct);
        return carrier is { } id && await EnsureRoleAsync(context.Api, id, CarrierRole, ct) ? id : null;
    }

    private static JsonObject VehicleValues(VehicleRow row, Guid? carrier)
    {
        JsonObject values = new()
        {
            ["plate"] = row.Plate,
            ["kindKey"] = row.Kind,
            ["ownership"] = row.Ownership,
            ["brand"] = row.Brand,
            ["model"] = row.Model,
            ["modelYear"] = row.Year,
            ["vin"] = row.Vin,
            ["status"] = row.Status,
        };
        Set(values, "carrierPartyId", carrier?.ToString());
        Set(values, "payloadKg", row.PayloadKg);
        Set(values, "volumeM3", row.VolumeM3);
        Set(values, "loadingMeters", row.LoadingMeters);
        Set(values, "palletCapacity", row.Pallets);
        Set(values, "notes", row.Notes);
        return values;
    }

    private static JsonObject MaintenanceValues(DemoSeedContext context, MaintenanceRow row, Guid vehicleId)
    {
        JsonObject values = new()
        {
            ["vehicleId"] = vehicleId.ToString(),
            ["kindKey"] = row.Kind,
            ["performedOn"] = Iso(context.Today.AddDays(-row.DaysAgo)),
            ["description"] = row.Description,
        };
        Set(values, "odometerKm", row.Km);
        Set(values, "nextDueKm", row.NextKm);
        if (row.Cost is { } cost)
        {
            values["cost"] = cost;
            values["currency"] = "TRY";
        }

        if (row.NextInDays is { } next)
        {
            values["nextDueDate"] = Iso(context.Today.AddDays(next));
        }

        return values;
    }

    private static void Set(JsonObject values, string name, JsonNode? value)
    {
        if (value is not null)
        {
            values[name] = value;
        }
    }

    private static string Compact(string plate) => string.Concat(plate.Where(c => !char.IsWhiteSpace(c))).ToUpper(CultureInfo.InvariantCulture);
}
