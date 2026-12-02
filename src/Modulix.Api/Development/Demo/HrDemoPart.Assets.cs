using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>İK örnek verisi: demirbaşlar, zimmetler ve işe giriş/çıkış süreçleri.</summary>
public sealed partial class HrDemoPart
{
    private const string Asset = "hr.asset";
    private const string AssetAssignment = "hr.asset-assignment";
    private const string ChecklistTemplate = "hr.checklist-template";
    private const string ChecklistTemplateItem = "hr.checklist-template-item";
    private const string ChecklistTask = "hr.checklist-task";
    private const string EmployeeChecklist = "hr.employee-checklist";

    /// <summary>Demirbaş. <see cref="Status"/> yalnızca elle verilen durumlar içindir (maintenance, retired); zimmet durumu zimmetle oluşur.</summary>
    private sealed record DemoAsset(
        string Tag, string Name, string Category, string? Brand, string? Model, string? Serial, DateOnly PurchaseDate, decimal Cost,
        string? Status = null, string? Notes = null);

    /// <summary>
    /// Zimmet. <see cref="Acknowledged"/>: çalışan (hesabı varsa) "teslim aldım" der. <see cref="Close"/>: return (iade) ya da lost (kayıp);
    /// <see cref="CloseNote"/> iadedeki durum ya da kayıp açıklamasıdır.
    /// </summary>
    private sealed record DemoAssignment(
        string Tag, string Employee, int DaysAgo, string ConditionOut, bool Acknowledged = false, string? Close = null, string? CloseNote = null,
        int? ExpectedReturnIn = null);

    // Araçlar Filo modülündedir; burada kişiye zimmetlenen ekipman vardır.
    private static readonly DemoAsset[] AssetRows =
    [
        new("DMB-0001", "Dizüstü bilgisayar (Genel Müdür)", "Laptop", "Lenovo", "ThinkPad X1 Carbon Gen 11", "PF4K2M7A", D(2024, 2, 12), 68500m),
        new("DMB-0002", "Dizüstü bilgisayar (Mali İşler)", "Laptop", "Dell", "Latitude 5440", "7HX2KT3", D(2024, 2, 12), 42500m),
        new("DMB-0003", "Dizüstü bilgisayar (Satış)", "Laptop", "Dell", "Latitude 5440", "7HX2KV9", D(2024, 2, 12), 42500m),
        new("DMB-0004", "Dizüstü bilgisayar (Müşteri Hizmetleri)", "Laptop", "HP", "ProBook 450 G10", "5CD3418QWZ", D(2023, 9, 5), 36900m),
        new("DMB-0005", "Dizüstü bilgisayar (Operasyon)", "Laptop", "HP", "ProBook 450 G10", "5CD3418QX4", D(2023, 9, 5), 36900m),
        new("DMB-0006", "Dizüstü bilgisayar (İK)", "Laptop", "Lenovo", "ThinkPad E14 Gen 5", "PF4N81TC", D(2024, 6, 3), 39800m),
        new("DMB-0007", "Dizüstü bilgisayar (Muhasebe)", "Laptop", "Dell", "Latitude 5430", "4JW8RS3", D(2022, 5, 16), 24900m),
        new("DMB-0008", "Dizüstü bilgisayar (yedek)", "Laptop", "Dell", "Latitude 5430", "4JW8RT7", D(2022, 5, 16), 24900m),
        new("DMB-0009", "Cep telefonu (Genel Müdür)", "Phone", "Apple", "iPhone 15", "F2LXK9QW1N", D(2024, 1, 22), 61999m),
        new("DMB-0010", "Cep telefonu (Satış)", "Phone", "Samsung", "Galaxy A55", "R5CX41HZP8K", D(2024, 7, 8), 18499m),
        new("DMB-0011", "Cep telefonu (Filo Sorumlusu)", "Phone", "Samsung", "Galaxy A55", "R5CX41HZQ2M", D(2024, 7, 8), 18499m),
        new("DMB-0012", "Cep telefonu (şoför)", "Phone", "Samsung", "Galaxy A35", "R5CW90BTL3D", D(2024, 7, 8), 13999m),
        new("DMB-0013", "Cep telefonu (şoför)", "Phone", "Samsung", "Galaxy A35", "R5CW90BTM7F", D(2024, 7, 8), 13999m),
        new("DMB-0014", "Kurumsal hat 0532 555 40 14", "SimCard", "Turkcell", null, "8990011234567890014", D(2024, 7, 8), 0m),
        new("DMB-0015", "El terminali (mal kabul)", "Tool", "Zebra", "MC3300ax", "S23147522001", D(2023, 11, 20), 46200m),
        new("DMB-0016", "El terminali (forklift)", "Tool", "Zebra", "MC3300ax", "S23147522002", D(2023, 11, 20), 46200m),
        new("DMB-0017", "El terminali (sevkiyat)", "Tool", "Honeywell", "CT45 XP", "22318D4A71", D(2023, 11, 20), 38750m),
        new("DMB-0018", "El terminali (yedek)", "Tool", "Zebra", "MC3300ax", "S23147522004", D(2023, 11, 20), 46200m, "maintenance",
            "Ekran arızası; yetkili serviste. Tahmini dönüş iki hafta."),
        new("DMB-0019", "Monitör 24\"", "Monitor", "Dell", "P2422H", "CN0V7WJ2", D(2023, 3, 14), 6450m),
        new("DMB-0020", "Monitör 24\"", "Monitor", "Dell", "P2422H", "CN0V7WK8", D(2023, 3, 14), 6450m),
        new("DMB-0021", "Depo giriş kartı", "AccessCard", null, null, "GK-00187", D(2025, 1, 6), 180m),
        new("DMB-0022", "Baret ve çelik burunlu ayakkabı seti", "Ppe", "Yılmaz İş Güvenliği", "S3 / 43 numara", null, D(2025, 10, 13), 2350m),
        new("DMB-0023", "Depo ana kapı anahtarı", "Key", null, null, "ANH-03", D(2019, 6, 1), 0m),
        new("DMB-0024", "Masaüstü bilgisayar (eski muhasebe)", "Desktop", "HP", "ProDesk 400 G4", "CZC7428KLM", D(2017, 10, 2), 7800m, "retired",
            "Ekonomik ömrünü doldurdu; hurdaya ayrıldı."),
    ];

    // Sıra önemlidir: iade edilen demirbaş sonraki satırda yeniden zimmetlenebilir.
    private static readonly DemoAssignment[] AssignmentRows =
    [
        new("DMB-0001", "ayse", 650, "Sıfır, kutusunda.", Acknowledged: true),
        new("DMB-0009", "ayse", 670, "Sıfır; kılıf ve şarj aleti ile.", Acknowledged: true),
        new("DMB-0002", "deniz", 650, "Sıfır, kutusunda.", Acknowledged: true),
        new("DMB-0019", "deniz", 900, "Sorunsuz.", Acknowledged: true),
        new("DMB-0003", "can", 650, "Sıfır; çanta ve şarj aleti ile.", Acknowledged: true),
        new("DMB-0010", "can", 500, "Sıfır.", Acknowledged: true),
        new("DMB-0004", "elif", 800, "Sorunsuz."),
        new("DMB-0005", "burak", 800, "Sorunsuz.", Acknowledged: true),
        new("DMB-0023", "burak", 1200, "Tek anahtar; yedeği güvenlikte."),
        new("DMB-0006", "zeynep", 540, "Sıfır, kutusunda.", Acknowledged: true),
        new("DMB-0007", "nihan", 700, "Kullanılmış, sorunsuz.", Close: "return", CloseNote: "Sorunsuz teslim alındı; klavyede hafif aşınma var."),
        new("DMB-0020", "merve", 400, "Sorunsuz."),
        new("DMB-0011", "murat", 500, "Sıfır; araç içi tutucu ile."),
        new("DMB-0012", "hasan", 480, "Sıfır."),
        new("DMB-0014", "hasan", 480, "Hat etkin; yurt dışı paketi tanımlı."),
        new("DMB-0013", "cem", 470, "Sıfır.", Close: "return", CloseNote: "Ekranda çizik var, çalışıyor. Sıfırlanıp depoya alındı."),
        new("DMB-0013", "serkan", 1, "Kullanılmış; ekranda çizik var."),
        new("DMB-0015", "fatma", 360, "Sorunsuz; yedek batarya ile."),
        new("DMB-0016", "emre", 360, "Sorunsuz."),
        new("DMB-0017", "ali", 300, "Sorunsuz.", Close: "lost", CloseNote: "Sevkiyat rampasında kayboldu; tutanak tutuldu, sigortaya bildirildi."),
        new("DMB-0021", "onur", 14, "Yeni basıldı."),
        new("DMB-0022", "onur", 14, "Sıfır."),
        new("DMB-0008", "gizem", 9, "Kullanılmış, sorunsuz. Kendi cihazı serviste olduğu için geçici verildi.", ExpectedReturnIn: 12),
    ];

    private static async Task SeedAssetsAsync(Run run)
    {
        DemoApi hr = await run.AsAsync(HrUser);
        Dictionary<string, Guid> assets = new(StringComparer.Ordinal);
        foreach (DemoAsset row in AssetRows)
        {
            JsonObject values = new()
            {
                ["assetTag"] = row.Tag,
                ["name"] = row.Name,
                ["categoryKey"] = row.Category,
                ["brand"] = row.Brand,
                ["model"] = row.Model,
                ["serialNumber"] = row.Serial,
                ["purchaseDate"] = Iso(row.PurchaseDate),
                ["notes"] = row.Notes,
            };
            if (row.Cost > 0)
            {
                values["purchaseCost"] = row.Cost;
                values["currency"] = "TRY";
            }

            if (row.Status is not null)
            {
                values["status"] = row.Status;
            }

            assets[row.Tag] = await hr.CreateRecordAsync(Asset, values, run.Ct);
        }

        foreach (DemoAssignment row in AssignmentRows)
        {
            JsonObject values = new()
            {
                ["assetId"] = assets[row.Tag].ToString(),
                ["employeeId"] = run.Employees[row.Employee].ToString(),
                ["assignedOn"] = Iso(run.Day(-row.DaysAgo)),
                ["conditionOut"] = row.ConditionOut,
            };
            if (row.ExpectedReturnIn is { } days)
            {
                values["expectedReturnOn"] = Iso(run.Day(days));
            }

            Guid id = await hr.CreateRecordAsync(AssetAssignment, values, run.Ct);
            if (row.Acknowledged && run.IsUser(row.Employee))
            {
                await ActAsync(await run.AsAsync(row.Employee), "asset-assignments", AssetAssignment, id, "acknowledge", null, run.Ct);
            }

            if (row.Close is not null)
            {
                await ActAsync(hr, "asset-assignments", AssetAssignment, id, row.Close, row.CloseNote, run.Ct);
            }
        }
    }

    // ---- İşe giriş / çıkış ----

    /// <summary>Şablon adımı: sorumlu (hr, manager, employee), başlangıca göre gün farkı, görev türü (manual, assetReturn).</summary>
    private sealed record DemoStep(string Title, string Responsible, int DueOffset, string? Description = null, string TaskType = "manual");

    private sealed record DemoTemplate(string Name, string Kind, string Description, bool IsActive, DemoStep[] Steps);

    private const string Onboarding = "İşe giriş süreci";
    private const string DriverOnboarding = "Şoför işe giriş süreci";
    private const string Offboarding = "İşten çıkış süreci";

    private static readonly DemoTemplate[] TemplateRows =
    [
        new(Onboarding, "onboarding", "Ofis ve depo personeli için standart işe giriş adımları.", true,
        [
            new("Özlük evraklarının teslim alınması", "hr", 0, "Kimlik fotokopisi, ikametgâh, diploma, sağlık raporu, adli sicil kaydı, banka hesap bilgisi."),
            new("SGK işe giriş bildirgesi", "hr", -1, "İşe başlamadan en geç bir gün önce verilir."),
            new("İş sözleşmesi ve KVKK aydınlatma metninin imzalanması", "employee", 0),
            new("Zimmetlerin hazırlanması ve teslimi", "hr", 1, "Bilgisayar, telefon, giriş kartı, koruyucu ekipman."),
            new("Kullanıcı hesabı ve yetkilerin tanımlanması", "hr", 1),
            new("Temel iş sağlığı ve güvenliği eğitimi", "hr", 3, "Depo personeli için eğitim tamamlanmadan sahaya çıkılmaz."),
            new("Ekip tanışması ve görev tanımının paylaşılması", "manager", 2),
            new("Deneme süresi değerlendirmesi", "manager", 60),
        ]),
        new(DriverOnboarding, "onboarding", "Şoförler için ek belge ve araç teslim adımları.", true,
        [
            new("Ehliyet, SRC ve psikoteknik belgelerinin kontrolü", "hr", 0, "Belgelerin geçerlilik tarihleri çalışan kartına işlenir."),
            new("SGK işe giriş bildirgesi", "hr", -1),
            new("Sürücü kartı (takograf) kontrolü", "manager", 1),
            new("Araç teslim tutanağı ve hasar kontrolü", "manager", 2),
            new("Güzergâh, yükleme emniyeti ve acil durum eğitimi", "manager", 5),
            new("Kurumsal hat ve telefon teslimi", "hr", 2),
        ]),
        new(Offboarding, "offboarding", "Ayrılan çalışan için kapanış adımları.", true,
        [
            new("İstifa dilekçesi ya da fesih bildiriminin alınması", "hr", 0),
            new("İş devri ve açık işlerin teslimi", "manager", 0),
            new("Zimmetlerin iade alınması", "hr", 0, "Açık zimmet varken bu görev tamamlanamaz.", "assetReturn"),
            new("Kullanıcı hesabı ve erişimlerin kapatılması", "hr", 0),
            new("Çıkış görüşmesi", "hr", 1),
            new("SGK işten ayrılış bildirgesi", "hr", 10, "Ayrılış tarihinden itibaren on gün içinde."),
            new("Son bordro, kıdem ve izin ücreti hesaplaması", "hr", 15),
        ]),
        new("Stajyer işe giriş süreci (eski)", "onboarding", "Standart işe giriş süreciyle birleştirildi; artık kullanılmıyor.", false,
        [
            new("Staj sözleşmesi ve okul onay yazısı", "hr", 0),
            new("Staj defteri ve danışman ataması", "manager", 1),
        ]),
    ];

    /// <summary>
    /// Başlatılan süreç. <see cref="Done"/> sırayla tamamlanan görev sayısı (-1: hepsi); <see cref="SkipIndex"/> gerekçeyle atlanan görev;
    /// <see cref="CancelReason"/> doluysa süreç iptal edilir.
    /// </summary>
    private sealed record DemoChecklist(
        string Employee, string Template, int StartOffset, int Done, int? SkipIndex = null, string? SkipReason = null, string? CancelReason = null);

    private static readonly DemoChecklist[] ChecklistRows =
    [
        new("onur", Onboarding, -15, 5),
        new("ece", Onboarding, -78, -1, 7, "Stajyer için deneme süresi değerlendirmesi yapılmıyor."),
        new("serkan", DriverOnboarding, -442, -1),
        new("buse", Onboarding, -300, -1),
        new("cem", Offboarding, -92, -1),
        new("nihan", Offboarding, -32, 4, 4, "Çalışan şehir dışına taşındı; görüşme yapılamadı."),
        new("tolga", Offboarding, -50, 1, CancelReason: "Çalışan istifasını geri çekti."),
    ];

    private static async Task SeedChecklistsAsync(Run run)
    {
        DemoApi hr = await run.AsAsync(HrUser);
        Dictionary<string, Guid> templates = new(StringComparer.Ordinal);
        foreach (DemoTemplate template in TemplateRows)
        {
            Guid templateId = await hr.CreateRecordAsync(ChecklistTemplate, new JsonObject
            {
                ["name"] = template.Name, ["kind"] = template.Kind, ["description"] = template.Description,
            }, run.Ct);
            templates[template.Name] = templateId;
            for (int i = 0; i < template.Steps.Length; i++)
            {
                DemoStep step = template.Steps[i];
                await hr.CreateRecordAsync(ChecklistTemplateItem, new JsonObject
                {
                    ["templateId"] = templateId.ToString(),
                    ["sequence"] = (i + 1) * 10,
                    ["title"] = step.Title,
                    ["description"] = step.Description,
                    ["responsibleRole"] = step.Responsible,
                    ["dueOffsetDays"] = step.DueOffset,
                    ["taskType"] = step.TaskType,
                }, run.Ct);
            }

            if (!template.IsActive)
            {
                await hr.UpdateRecordAsync(ChecklistTemplate, templateId, new JsonObject { ["isActive"] = false }, run.Ct);
            }
        }

        foreach (DemoChecklist row in ChecklistRows)
        {
            JsonNode checklist = (await hr.PostAsync("/api/hr/employee-checklists/start", new
            {
                employeeId = run.Employees[row.Employee], templateId = templates[row.Template], startDate = Iso(run.Day(row.StartOffset)),
            }, run.Ct))!;
            Guid checklistId = checklist["id"]!.GetValue<Guid>();

            JsonNode page = (await hr.GetAsync($"/api/records/{ChecklistTask}?checklistId={checklistId}&pageSize=100", run.Ct))!;
            List<JsonNode> tasks = [.. page["items"]!.AsArray().Select(t => t!).OrderBy(t => t["values"]!["sequence"]!.GetValue<int>())];
            for (int i = 0; i < tasks.Count; i++)
            {
                Guid taskId = tasks[i]["id"]!.GetValue<Guid>();
                if (i == row.SkipIndex)
                {
                    await ActAsync(hr, "checklist-tasks", ChecklistTask, taskId, "skip", row.SkipReason, run.Ct);
                }
                else if (row.Done < 0 || i < row.Done)
                {
                    // Görevi sorumlusu kapatır: yönetici adımını amir (burak), çalışan adımını hesabı varsa kendisi, gerisini İK.
                    string role = tasks[i]["values"]!["responsibleRole"]!.GetValue<string>();
                    string actor = role == "manager" ? "burak" : role == "employee" && run.IsUser(row.Employee) ? row.Employee : HrUser;
                    await ActAsync(await run.AsAsync(actor), "checklist-tasks", ChecklistTask, taskId, "complete", null, run.Ct);
                }
            }

            if (row.CancelReason is not null)
            {
                await ActAsync(hr, "employee-checklists", EmployeeChecklist, checklistId, "cancel", row.CancelReason, run.Ct);
            }
        }
    }
}
