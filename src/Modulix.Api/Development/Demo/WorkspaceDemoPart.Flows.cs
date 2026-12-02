using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modulix.Api.Reports;
using Modulix.Core.Contracts.Automation;
using Modulix.Infrastructure.Automation;

namespace Modulix.Api.Development.Demo;

// Çalışma alanı bölümünün akışları: rapor merkezi ve panolar, onaylar, içe aktarma, alan kuralları, tarihe bağlı otomasyon.
public sealed partial class WorkspaceDemoPart
{
    // ---- Rapor merkezi ve panolar

    /// <summary>Katalogdaki hazır raporlardan en fazla bu kadarı kayıtlı rapora çevrilir.</summary>
    private const int MaxReports = 14;

    private sealed record SavedReport(Guid Id, string Name, DemoUser Owner, bool Summary, long Version);

    private static async Task SeedReportsAsync(DemoSeedContext context, CancellationToken ct)
    {
        // Hazır raporlar modüllerin bildirdiği, o firmada kullanılabilir veri kümelerinden gelir (her firmada kendi modülleri).
        JsonNode? catalog = await context.Api.GetAsync("/api/reports/catalog", ct);
        List<(string Title, string Description, JsonNode Spec)> ready =
        [
            .. catalog!["datasets"]!.AsArray()
                .Where(d => d!["available"]!.GetValue<bool>())
                .SelectMany(d => d!["readyReports"]!.AsArray().Take(3))
                .Select(r => (r!["title"]!.GetValue<string>(), r["description"]!.GetValue<string>(), r["spec"]!))
                .Take(MaxReports),
        ];

        List<SavedReport> reports = [];
        for (int i = 0; i < ready.Count; i++)
        {
            DemoUser owner = Member(context, i);
            DemoApi api = await context.AsAsync(owner.Key);
            JsonNode? detail = await api.PostAsync("/api/reports", new { name = ready[i].Title, description = ready[i].Description, spec = ready[i].Spec.DeepClone() }, ct);
            JsonNode summary = detail!["summary"]!;
            bool isSummary = ready[i].Spec["groups"]!.AsArray().Count > 0;
            long version = summary["version"]!.GetValue<long>();

            // Paylaşım: üçte biri bütün firmayla, üçte biri seçili kişilerle, kalanı özel.
            Guid id = summary["id"]!.GetValue<Guid>();
            if (i % 3 != 2)
            {
                Guid[] users = i % 3 == 0 ? [] : [.. context.Users.Where(u => u.Key != owner.Key).Take(2).Select(u => u.UserId)];
                await api.PutAsync($"/api/reports/{id}/sharing", new { visibility = i % 3 == 0 ? "tenant" : "users", users, expectedVersion = version }, ct);
            }

            reports.Add(new SavedReport(id, ready[i].Title, owner, isSummary, version));
        }

        if (reports.Count == 0)
        {
            return;
        }

        // Sık kullanılanlar: herkes kendi raporunu ve firmayla paylaşılanlardan birkaçını işaretler.
        List<SavedReport> shared = [.. reports.Where((_, i) => i % 3 == 0)];
        foreach (DemoUser user in context.Users)
        {
            DemoApi api = await context.AsAsync(user.Key);
            foreach (SavedReport report in reports.Where(r => r.Owner.Key == user.Key).Take(1).Concat(shared.Take(2)).DistinctBy(r => r.Id))
            {
                await api.PutAsync($"/api/reports/{report.Id}/favorite", new { favorite = true }, ct);
            }
        }

        // Dışa aktarmalar: sahibinin oturumuyla, CSV ve Excel.
        foreach ((SavedReport report, int i) in reports.Take(5).Select((r, i) => (r, i)))
        {
            DemoApi api = await context.AsAsync(report.Owner.Key);
            await api.PostAsync($"/api/reports/{report.Id}/exports?format={(i % 2 == 0 ? "xlsx" : "csv")}", null, ct);
        }

        await SeedSchedulesAsync(context, reports, ct);
        await SeedDashboardsAsync(context, reports, ct);
    }

    private static async Task SeedSchedulesAsync(DemoSeedContext context, List<SavedReport> reports, CancellationToken ct)
    {
        // İlk rapor: her gün, bir sonraki saat başında (aşağıda koşturulur); diğerleri haftalık ve aylık.
        TimeZoneInfo istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
        int nextHour = (TimeZoneInfo.ConvertTime(context.Now, istanbul).Hour + 1) % 24;
        object[] plans =
        [
            new { frequency = "daily", hour = nextHour, format = "xlsx" },
            new { frequency = "weekly", hour = 8, dayOfWeek = "monday", format = "csv" },
            new { frequency = "monthly", hour = 7, dayOfMonth = 1, format = "xlsx" },
            new { frequency = "weekly", hour = 17, dayOfWeek = "friday", format = "csv" },
        ];

        DateTimeOffset? firstDue = null;
        for (int i = 0; i < Math.Min(plans.Length, reports.Count); i++)
        {
            SavedReport report = reports[i];
            DemoApi api = await context.AsAsync(report.Owner.Key);
            JsonObject body = JsonSerializer.SerializeToNode(plans[i])!.AsObject();
            body["recipientIds"] = new JsonArray([.. context.Users.Where(u => u.Key != report.Owner.Key).Take(2).Select(u => (JsonNode)u.UserId.ToString())]);
            JsonNode? schedule = await api.PostAsync($"/api/reports/{report.Id}/schedules", body, ct);
            if (i == 0)
            {
                firstDue = schedule!["nextRunAt"]!.GetValue<DateTimeOffset>();
            }
            else if (i == plans.Length - 1)
            {
                // Biri duraklatılmış olsun.
                await api.PutAsync($"/api/reports/schedules/{schedule!["id"]!.GetValue<Guid>()}/enabled", new { enabled = false }, ct);
            }
        }

        // Zamanlanmış rapor işi (arka plan işleyicisi seed'de kapalı): günlük zamanlamanın ilk çalışması, işin kendi koşturucusuyla ve saati
        // zamanlamanın planlı anına (en çok bir saat ileri) ayarlanarak yapılır; dosya, alıcı e-postaları ve çalışma kaydı işin yazdığıdır.
        if (firstDue is { } due)
        {
            ReportScheduleRunner runner = new(
                context.Services.GetRequiredService<IServiceScopeFactory>(), new FixedTime(due.AddMinutes(1)),
                context.Services.GetRequiredService<ILogger<ReportScheduleRunner>>());
            (ReportJobsRun? run, _) = await runner.RunTenantAsync(context.Tenant.Id, ct);
            if (run is not { Delivered: > 0 })
            {
                throw new DemoSeedException($"Örnek veri: zamanlanmış rapor teslim edilmedi ({run}).");
            }
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static async Task SeedDashboardsAsync(DemoSeedContext context, List<SavedReport> reports, CancellationToken ct)
    {
        // Pano bileşeni sahibinin görebildiği rapora bağlanır: yöneticinin panosu firmayla paylaşılanlardan, kişisel pano kendi raporlarından.
        List<SavedReport> tenantWide = [.. reports.Where((_, i) => i % 3 == 0)];
        DemoUser admin = context.Users[0];
        Guid? shared = await CreateDashboardAsync(context, admin, "Yönetim özeti", [.. tenantWide.Concat(reports.Where(r => r.Owner.Key == admin.Key)).DistinctBy(r => r.Id).Take(6)], ct);
        if (shared is { } sharedId)
        {
            JsonNode? detail = await context.Api.GetAsync($"/api/dashboards/{sharedId}", ct);
            await context.Api.PutAsync($"/api/dashboards/{sharedId}/sharing", new { visibility = "tenant", expectedVersion = detail!["summary"]!["version"]!.GetValue<long>() }, ct);

            // Herkes paylaşılan panoyu kendi varsayılanı yapar.
            foreach (DemoUser user in context.Users)
            {
                await (await context.AsAsync(user.Key)).PutAsync($"/api/dashboards/{sharedId}/default", new { isDefault = true }, ct);
            }
        }

        foreach (DemoUser user in context.Users.Skip(1).Take(2))
        {
            List<SavedReport> own = [.. reports.Where(r => r.Owner.Key == user.Key).Concat(tenantWide).DistinctBy(r => r.Id).Take(4)];
            Guid? personal = await CreateDashboardAsync(context, user, $"{user.DisplayName.Split(' ')[0]} — günlük takip", own, ct);
            if (personal is { } personalId && user == context.Users[1])
            {
                JsonNode? detail = await (await context.AsAsync(user.Key)).GetAsync($"/api/dashboards/{personalId}", ct);
                await (await context.AsAsync(user.Key)).PutAsync($"/api/dashboards/{personalId}/sharing", new
                {
                    visibility = "users",
                    users = new[] { admin.UserId },
                    expectedVersion = detail!["summary"]!["version"]!.GetValue<long>(),
                }, ct);
            }
        }
    }

    private static async Task<Guid?> CreateDashboardAsync(DemoSeedContext context, DemoUser owner, string name, List<SavedReport> reports, CancellationToken ct)
    {
        if (reports.Count == 0)
        {
            return null;
        }

        // Özet rapor çubuk grafik, tablo raporu tek sayı (kayıt sayısı) olarak gösterilir.
        var widgets = reports.Select(r => new { reportId = r.Id, kind = r.Summary ? "bar" : "number", title = r.Name }).ToList();
        JsonNode? detail = await (await context.AsAsync(owner.Key)).PostAsync("/api/dashboards", new { name, widgets }, ct);
        return detail!["summary"]!["id"]!.GetValue<Guid>();
    }

    // ---- Onaylar

    private sealed record DemoApproval(string Process, string RequesterKey, string Title, string Description, decimal Amount, string Outcome);

    // Sonuç: pending, approved, rejected, withdrawn, step1 (ilk adım onaylı, ikinci bekliyor).
    private static readonly DemoApproval[] Approvals =
    [
        new(ExpenseApproval, "can", "Müşteri ziyareti seyahat masrafı (İzmir)", "Ege Tekstil ziyareti: uçak, konaklama ve araç kiralama.", 18_450m, "approved"),
        new(ExpenseApproval, "burak", "Forklift akü değişimi", "Depodaki 2 numaralı elektrikli forkliftin aküsü ömrünü doldurdu.", 86_000m, "approved"),
        new(ExpenseApproval, "elif", "Çağrı merkezi kulaklık yenileme", "6 adet gürültü önleyici kulaklık.", 14_700m, "rejected"),
        new(ExpenseApproval, "zeynep", "İSG eğitimi (yıllık)", "Depo personeli için 16 saatlik iş sağlığı ve güvenliği eğitimi.", 32_500m, "pending"),
        new(ExpenseApproval, "burak", "Rampa kapısı onarımı", "3 numaralı rampa seksiyonel kapı motoru arızası.", 54_200m, "step1"),
        new(ExpenseApproval, "can", "Fuar katılım bedeli (logitrans)", "Stant kirası ve katılım ücreti.", 145_000m, "pending"),
        new(ExpenseApproval, "hakan", "Lastik değişimi (4 çekici)", "Kış öncesi 24 adet lastik.", 96_000m, "approved"),
        new(ExpenseApproval, "hakan", "Sürücü konaklama giderleri", "Kasım ayı uzun yol konaklamaları.", 12_800m, "pending"),
        new("Satın alma talebi", "burak", "El terminali alımı (10 adet)", "Depo sayımı ve toplama için barkod okuyuculu el terminali.", 210_000m, "pending"),
        new("Satın alma talebi", "zeynep", "Ofis mobilyası", "Yeni başlayan 3 çalışan için masa ve sandalye.", 41_000m, "approved"),
        new("Satın alma talebi", "can", "CRM eğitim paketi", "Satış ekibi için 2 günlük eğitim.", 27_500m, "withdrawn"),
        new("Satın alma talebi", "hakan", "Araç takip cihazı (5 adet)", "Yeni kiralanan dorseler için.", 38_500m, "rejected"),
        new("Satın alma talebi", "hakan", "Yük sabitleme ekipmanı", "Spanzet ve köşe koruyucu seti.", 9_600m, "approved"),
    ];

    private static async Task SeedApprovalsAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoUser admin = context.Users[0];
        DemoUser finance = context.User("deniz");
        const decimal directorLimit = 50_000m;

        // Vekâletler: Mali İşler gelecek hafta izinde (yönetici vekil); yöneticinin geçen vekâleti geri alınmış.
        DemoApi financeApi = await context.AsAsync(finance.Key);
        await financeApi.PostAsync("/api/approvals/delegations", new
        {
            delegateUserId = admin.UserId,
            startsAt = context.Now.AddDays(7),
            endsAt = context.Now.AddDays(14),
            reason = "Yıllık izin",
        }, ct);
        JsonNode? revoked = await context.Api.PostAsync("/api/approvals/delegations", new
        {
            delegateUserId = finance.UserId,
            startsAt = context.Now.AddDays(1),
            endsAt = context.Now.AddDays(3),
            reason = "Yurt dışı müşteri ziyareti (ertelendi)",
        }, ct);
        await context.Api.PostAsync($"/api/approvals/delegations/{revoked!["id"]!.GetValue<Guid>()}/revoke", null, ct);

        Dictionary<string, Guid> processes = new()
        {
            ["Satın alma talebi"] = await context.Api.CreateAsync("/api/approvals/definitions", new
            {
                name = "Satın alma talebi",
                description = "Demirbaş, ekipman ve hizmet alımları. Genel Müdür onaylar.",
                currency = "TRY",
                steps = new[] { Step("Genel Müdür onayı", 1, admin.UserId, null, 48) },
            }, ct),
        };

        // Kullanımdan kaldırılmış bir süreç.
        Guid retired = await context.Api.CreateAsync("/api/approvals/definitions", new
        {
            name = "Avans talebi (eski)",
            description = "İş avansları artık masraf onayı süreciyle yürütülüyor.",
            currency = "TRY",
            steps = new[] { Step("Mali İşler onayı", 1, finance.UserId, null, 24) },
        }, ct);
        await context.Api.PutAsync($"/api/approvals/definitions/{retired}/active", new { isActive = false }, ct);

        // Bölümün "dolu" işareti olan süreç en son tanımlanır.
        processes[ExpenseApproval] = await context.Api.CreateAsync("/api/approvals/definitions", new
        {
            name = ExpenseApproval,
            description = $"Masraf ve gider talepleri: önce Mali İşler, {directorLimit:N0} TL ve üstünde ayrıca Genel Müdür onaylar.",
            currency = "TRY",
            steps = new[] { Step("Mali İşler onayı", 1, finance.UserId, null, 24), Step("Genel Müdür onayı", 2, admin.UserId, directorLimit, 48) },
        }, ct);

        foreach (DemoApproval approval in Approvals.Where(a => context.Users.Any(u => u.Key == a.RequesterKey)))
        {
            DemoApi requester = await context.AsAsync(approval.RequesterKey);
            JsonNode request = (await requester.PostAsync("/api/approvals/requests", new
            {
                definitionId = processes[approval.Process],
                title = approval.Title,
                description = approval.Description,
                amount = approval.Amount,
                currency = "TRY",
            }, ct))!;
            Guid id = request["id"]!.GetValue<Guid>();
            if (approval.Outcome == "withdrawn")
            {
                await requester.PostAsync($"/api/approvals/requests/{id}/withdraw", null, ct);
                continue;
            }

            // Bekleyen adımlar sırayla, adımın onaycısının oturumuyla karara bağlanır.
            int decisions = approval.Outcome switch { "pending" => 0, "step1" => 1, _ => int.MaxValue };
            while (decisions-- > 0 && request["status"]!.GetValue<string>() == "Pending")
            {
                JsonNode step = request["steps"]!.AsArray().First(s => s!["status"]!.GetValue<string>() == "Active")!;
                DemoUser approver = context.Users.First(u => u.UserId == step["approverUserId"]!.GetValue<Guid>());
                bool reject = approval.Outcome == "rejected";
                request = (await (await context.AsAsync(approver.Key)).PostAsync($"/api/approvals/requests/{id}/{(reject ? "reject" : "approve")}", new
                {
                    comment = reject ? "Bu dönem bütçesinde karşılığı yok; gelecek çeyrekte yeniden değerlendirelim." : "Uygundur.",
                    expectedVersion = request["version"]!.GetValue<long>(),
                }, ct))!;
            }
        }
    }

    private static object Step(string name, int order, Guid approverUserId, decimal? minAmount, int dueHours) =>
        new { name, order, approverUserId, minAmount, dueHours };

    // ---- İçe aktarma

    private const string PersonImport = "core.person";

    private static async Task SeedImportsAsync(DemoSeedContext context, CancellationToken ct)
    {
        // İçe aktarma tasarımı: kişi listesinde e-posta zorunlu, sık görülen sütun adları tanınır.
        JsonNode? designs = await context.Api.GetAsync("/api/customization/import-designs", ct);
        JsonNode design = designs!.AsArray().First(d => d!["entityKey"]!.GetValue<string>() == PersonImport)!;
        await context.Api.PutAsync($"/api/customization/import-designs/{PersonImport}", new
        {
            enabled = true,
            runAutomation = false,
            excluded = Array.Empty<string>(),
            required = new[] { "email" },
            version = design["version"]!.GetValue<long>(),
            aliases = new Dictionary<string, string[]> { ["email"] = ["E-mail", "Mail"], ["phone"] = ["Cep", "GSM"], ["title"] = ["Görev"] },
        }, ct);

        string slug = context.Tenant.Slug;
        string fair =
            "Ad;Soyad;Mail;Cep;Görev\r\n" +
            $"Arda;Kurt;arda.kurt@fuar-{slug}.demo;0532 555 70 01;Lojistik Müdürü\r\n" +
            $"Melis;Doğan;melis.dogan@fuar-{slug}.demo;0533 555 70 02;Satın Alma Uzmanı\r\n" +
            $"Onur;;onur@fuar-{slug}.demo;0535 555 70 03;Depo Şefi\r\n" +
            $"Sevgi;Acar;;0536 555 70 04;Dış Ticaret Sorumlusu\r\n" +
            $"Barış;Önal;baris.onal@fuar-{slug}.demo;0537 555 70 05;Genel Müdür Yardımcısı\r\n" +
            $"Ceren;Uysal;ceren.uysal@fuar-{slug}.demo;0538 555 70 06;Planlama Uzmanı\r\n" +
            $";Yaman;yaman@fuar-{slug}.demo;0539 555 70 07;Operasyon Sorumlusu\r\n" +
            $"Tuna;Erkan;tuna.erkan@fuar-{slug}.demo;0541 555 70 08;Tedarik Zinciri Uzmanı\r\n";
        string partners =
            "Ad;Soyad;E-posta;Telefon;Unvan\r\n" +
            $"İlker;Sönmez;ilker.sonmez@isortagi-{slug}.demo;0542 555 71 01;Acente Müdürü\r\n" +
            $"Nazlı;Çetin;nazli.cetin@isortagi-{slug}.demo;0543 555 71 02;Gümrük Uzmanı\r\n" +
            $"Volkan;Ateş;volkan.ates@isortagi-{slug}.demo;0544 555 71 03;Filo Sorumlusu\r\n";

        // Önce kuru çalışma (kayıt yazmaz), sonra aynı dosyanın gerçek içe aktarması; ikinci dosya hatasızdır.
        DemoApi first = await context.AsAsync(Member(context, 2).Key);
        await ImportAsync(first, "/api/imports/preview", PersonImport, "fuar-ziyaretcileri.csv", fair, ct);
        await ImportAsync(first, "/api/imports", PersonImport, "fuar-ziyaretcileri.csv", fair, ct);
        await ImportAsync(await context.AsAsync(Member(context, 1).Key), "/api/imports", PersonImport, "is-ortagi-yetkilileri.csv", partners, ct);

        if (context.HasModule("crm"))
        {
            // Firma listesi yalnızca denenir: mevcut firmalarla eşleşen ve adı eksik satırlar raporlanır, kayıt yazılmaz.
            string companies =
                "Firma adı;Vergi numarası;Şehir;Telefon\r\n" +
                "Anka Gıda A.Ş.;4477127820;İstanbul;0216 555 01 01\r\n" +
                "Poyraz Soğutma Sistemleri Ltd. Şti.;;Bursa;0224 555 72 01\r\n" +
                ";1234567890;Ankara;0312 555 72 02\r\n" +
                "Lodos Ambalaj Sanayi A.Ş.;;İzmir;0232 555 72 03\r\n";
            await ImportAsync(await context.AsAsync("can"), "/api/imports/preview", "crm.company", "aday-firma-listesi.csv", companies, ct);
        }
    }

    /// <summary>Dosyayı yükler ve arka planda işlenen koşu bitene kadar bekler (firmada aynı anda tek içe aktarma çalışır).</summary>
    private static async Task ImportAsync(DemoApi api, string url, string entityKey, string fileName, string csv, CancellationToken ct)
    {
        using ByteArrayContent content = new(Encoding.UTF8.GetBytes(csv));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        using HttpResponseMessage response = await api.Http.PostAsync($"{url}?entityKey={entityKey}&fileName={fileName}", content, ct);
        string text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new DemoSeedException($"Örnek veri isteği başarısız: POST {url} ({fileName}) -> {(int)response.StatusCode}\n{text}");
        }

        Guid runId = JsonNode.Parse(text)!["run"]!["id"]!.GetValue<Guid>();
        for (int attempt = 0; attempt < 600; attempt++)
        {
            JsonNode? detail = await api.GetAsync($"/api/imports/{runId}?pageSize=1", ct);
            if (detail!["run"]!["status"]!.GetValue<string>() is not ("Pending" or "Running"))
            {
                return;
            }

            await Task.Delay(100, ct);
        }

        throw new DemoSeedException($"Örnek veri: içe aktarma bitmedi ({fileName}).");
    }

    // ---- Alan kuralları (firma uyarlaması ve alt profil kuralı)

    private static async Task SeedFieldRulesAsync(DemoSeedContext context, CancellationToken ct)
    {
        if (!context.HasModule("logistics"))
        {
            return;
        }

        // Kurallar uyarıdır (kayıt engellemez): ağır yük ve yüksek değerli yük için hatırlatma.
        JsonObject heavy = Rule("firma.agir-yuk-uyarisi", "logistics.shipment.weightKg", "Warn", AutomationOperator.Gt, "24000",
            "24 tonun üstündeki yükler için özel izin ve güzergâh kontrolü yapın.");
        JsonNode? adaptation = await context.Api.GetAsync("/api/rules/adaptation", ct);
        await context.Api.PutAsync("/api/rules/adaptation", new
        {
            rules = new[] { heavy },
            disabledRuleKeys = Array.Empty<string>(),
            expectedRevision = adaptation!["revision"]!.GetValue<long>(),
        }, ct);

        // Firmanın ilk alt profiline (varsa) bir alan kuralı.
        JsonNode? profiles = await context.Api.GetAsync("/api/customization/sub-profiles", ct);
        if (profiles!.AsArray().FirstOrDefault() is { } profile)
        {
            await context.Api.PostAsync($"/api/customization/sub-profiles/{profile["id"]!.GetValue<Guid>()}/rules", new
            {
                name = "Hafif yükte parsiyel önerisi",
                rule = Rule("altprofil.hafif-yuk-uyarisi", "logistics.shipment.weightKg", "Warn", AutomationOperator.Lt, "500",
                    "500 kg altındaki yükleri parsiyel sevkiyatla birleştirmeyi değerlendirin."),
            }, ct);
        }
    }

    private static JsonObject Rule(string key, string field, string effect, AutomationOperator op, string value, string message) => new()
    {
        ["key"] = key,
        ["field"] = field,
        ["effect"] = effect,
        ["condition"] = JsonSerializer.SerializeToNode<ConditionNode>(new ConditionLeaf(field, op, [value]), AutomationJson.Options),
        ["message"] = message,
        ["locked"] = false,
    };

    // ---- Tarihe bağlı otomasyon kuralı (tarama)

    private static async Task SeedAutomationAsync(DemoSeedContext context, CancellationToken ct)
    {
        if (!context.HasModule("logistics"))
        {
            return;
        }

        // Lojistiğin hazır şablonları taslak açar; bildirimin alıcısı seçilip yayımlanır. Tarihe bağlı kurallar günlük taramayla çalışır.
        DemoUser planner = context.Users[^1];
        foreach (string template in new[] { "logistics.trip-overdue-notify", "logistics.shipment-overdue-notify", "logistics.expense-pending-reminder" })
        {
            JsonNode detail = (await context.Api.PostAsync($"/api/automation/templates/{template}/use", null, ct))!;
            Guid ruleId = detail["rule"]!["id"]!.GetValue<Guid>();
            JsonNode draft = detail["draft"]!;
            JsonNode definition = draft["definition"]!.DeepClone();
            definition["actions"]![0]!["parameters"]!["recipientId"] = planner.UserId.ToString();
            detail = (await context.Api.PutAsync($"/api/automation/rules/{ruleId}", new
            {
                name = draft["name"]!.GetValue<string>(),
                description = draft["description"]?.GetValue<string>(),
                priority = draft["priority"]!.GetValue<int>(),
                stopProcessing = false,
                definition,
                expectedVersion = detail["rule"]!["version"]!.GetValue<long>(),
            }, ct))!;
            await context.Api.PostAsync($"/api/automation/rules/{ruleId}/publish", new { activate = true, expectedVersion = detail["rule"]!["version"]!.GetValue<long>() }, ct);
        }

        // Kural işleyicisi seed'de kapalıdır; bir tur elle koşturulur (tarama imleçleri, çalışmalar ve bildirimler işin yazdığıdır).
        AutomationRunner runner = context.Services.GetRequiredService<AutomationRunner>();
        for (int round = 0; round < 5; round++)
        {
            (AutomationRound? result, _) = await runner.RunTenantAsync(context.Tenant.Id, ct);
            if (result is not { } r || r.Evaluated + r.StepsRun + r.Scanned == 0)
            {
                break;
            }
        }
    }
}
