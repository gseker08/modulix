using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modulix.Api.Jobs;
using Modulix.Infrastructure.Persistence;
using static Modulix.Api.Development.Demo.SupportMarketingDemoTools;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Destek modülünün örnek verisi: kuyruklar, hiyerarşik kategoriler, SLA takvimleri ve politikaları, öncelik matrisi, yönlendirme kuralları ve
/// yaşam döngüsünün her aşamasında talepler (mesaj, iç not, ek, alt iş, düzeltici aksiyon, birleştirme, ilişkili talep, memnuniyet anketi).
/// Her şey modülün uçlarından, işi yapan demo üyesinin oturumuyla yazılır. SLA ihlali ve eskalasyon kayıtları zamanlanmış işin
/// (<c>support.jobs</c>) elle koşturulmasıyla oluşur; bunun için "kritik" politikanın hedefleri önce bir dakika tutulur, iş koştuktan sonra
/// gerçekçi değerlere çekilir (talepteki SLA örneği açıldığı andaki politika sürümünü taşır).
/// </summary>
public sealed partial class SupportDemoPart : IDemoSeedPart
{
    private const string Api = "/api/support";
    private const string JobKey = "support.jobs";
    private static readonly TimeSpan CriticalTarget = TimeSpan.FromSeconds(70);
    private static readonly Regex SurveyLink = new(@"anket/(?<tenant>[0-9a-f]{32})#t=(?<token>[A-Za-z0-9_-]+)", RegexOptions.Compiled);

    private readonly Dictionary<string, Guid> queues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> categories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> tickets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> parties = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, Guid> lastMessage = [];

    public string Name => "Destek (kuyruklar, SLA, yönlendirme, talepler, anketler)";

    public string? ModuleKey => "support";

    public int Order => 40;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync("support.ticket", cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        EnsurePublicUrl(context);
        await ConfigureAsync(context, cancellationToken);

        // Kritik talepler en başta açılır: bir dakikalık hedefleri bölümün geri kalanı yazılırken dolar.
        DateTimeOffset criticalOpenedAt = DateTimeOffset.UtcNow;
        await CreateTicketAsync(context, CriticalUnanswered, cancellationToken);
        await CreateTicketAsync(context, CriticalLate, cancellationToken);

        foreach (TicketSpec spec in Tickets)
        {
            await CreateTicketAsync(context, spec, cancellationToken);
        }

        await IngestInboundAsync(context, cancellationToken);
        await MergeDuplicateAsync(context, cancellationToken);
        await LinkRecordsAsync(context, cancellationToken);

        await BreachCriticalAsync(context, criticalOpenedAt, cancellationToken);
        await AnswerSurveysAsync(context, cancellationToken);
    }

    // ---- Yapılandırma: ayarlar, kuyruk, kategori, SLA, matris, yönlendirme

    private async Task ConfigureAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi api = context.Api;
        await SetSettingAsync(api, "support.survey.enabled", "true", ct);
        await SetSettingAsync(api, "support.survey.reminder-days", "3", ct);
        await SetSettingAsync(api, "support.acknowledgement.enabled", "true", ct);
        await SetSettingAsync(api, "support.auto-close-days", "7", ct);

        foreach ((string name, string description, bool isDefault) in Queues)
        {
            queues[name] = await api.CreateAsync($"{Api}/queues", new { name, description, isDefault, isActive = true }, ct);
        }

        int position = 0;
        foreach ((string name, string? parent, string? queue, string? requiredFields) in Categories)
        {
            categories[name] = await api.CreateAsync($"{Api}/categories", new
            {
                name,
                parentId = parent is null ? (Guid?)null : categories[parent],
                defaultQueueId = queue is null ? (Guid?)null : queues[queue],
                isActive = true,
                position = position += 10,
                requiredFields,
            }, ct);
        }

        // Takvimler: mesai takvimi firmanın resmi tatil listesini de kullanır (Firma kurulumu bölümü yazar).
        JsonArray week = [];
        for (int day = 1; day <= 5; day++)
        {
            week.Add(new JsonObject { ["day"] = day, ["start"] = "08:30", ["end"] = "18:00" });
        }

        week.Add(new JsonObject { ["day"] = 6, ["start"] = "09:00", ["end"] = "13:00" });
        Guid business = await api.CreateAsync($"{Api}/sla-calendars", new
        {
            name = CalendarBusiness, timeZoneId = "Europe/Istanbul", isAlwaysOpen = false, weeklyHours = week.ToJsonString(), useTenantHolidays = true, isActive = true,
        }, ct);
        Guid always = await api.CreateAsync($"{Api}/sla-calendars", new
        {
            name = CalendarAlways, timeZoneId = "Europe/Istanbul", isAlwaysOpen = true, useTenantHolidays = false, isActive = true,
        }, ct);

        Guid manager = context.User("ayse").UserId;
        await api.CreateAsync($"{Api}/sla-policies", new
        {
            name = "Standart destek", description = "Özel bir politika eşleşmeyen bütün talepler", isDefault = true, precedence = 100,
            firstResponseMinutes = 240, resolutionMinutes = 1440, calendarId = business, pauseOnWaitingCustomer = true, pauseOnWaitingInternal = false,
            escalationRules = Rules(Rule("cozum-uyari", "Resolution", 80, "NotifyOwner")),
        }, ct);
        await api.CreateAsync($"{Api}/sla-policies", new
        {
            name = "Yüksek öncelik", description = "Yüksek öncelikli talepler: bir saatte ilk yanıt, bir iş gününde çözüm", precedence = 50, priority = "High",
            firstResponseMinutes = 60, resolutionMinutes = 570, calendarId = business, pauseOnWaitingCustomer = true, pauseOnWaitingInternal = false,
            escalationRules = Rules(Rule("yanit-uyari", "FirstResponse", 80, "NotifyOwner"), Rule("cozum-yonetici", "Resolution", 100, "NotifyUser", manager)),
        }, ct);
        await api.CreateAsync($"{Api}/sla-policies", new
        {
            name = "Şikâyet", description = "Şikâyet türündeki talepler", precedence = 60, typeKey = "Complaint",
            firstResponseMinutes = 120, resolutionMinutes = 1140, calendarId = business, pauseOnWaitingCustomer = true, pauseOnWaitingInternal = false,
            escalationRules = Rules(Rule("cozum-yonetici", "Resolution", 90, "NotifyUser", manager)),
        }, ct);
        await api.CreateAsync($"{Api}/sla-policies", new
        {
            name = "Anka Gıda (öncelikli müşteri)", description = "Soğuk zincir müşterisi için sözleşmeyle verilen hızlı yanıt taahhüdü", precedence = 40,
            partyId = await PartyAsync(context, DemoMasterData.AnkaGida, ct),
            firstResponseMinutes = 30, resolutionMinutes = 480, calendarId = business, pauseOnWaitingCustomer = true, pauseOnWaitingInternal = false,
        }, ct);

        // Kritik politika önce bir dakikalık hedeflerle yazılır (bkz. BreachCriticalAsync); eskalasyon: uyarı, yöneticiye bildirim, kuyruğa devir.
        await api.CreateAsync($"{Api}/sla-policies", CriticalPolicy(always, manager, firstResponse: 1, resolution: 1, version: 0), ct);

        await api.PutAsync($"{Api}/priority-matrix", new
        {
            cells = PriorityMatrix.Select(c => new { impact = c.Impact, urgency = c.Urgency, priority = c.Priority }).ToArray(),
        }, ct);

        Guid anka = await PartyAsync(context, DemoMasterData.AnkaGida, ct);
        await RoutingRuleAsync(api, "Kritik öncelik: operasyon sorumlusuna", 10, new { priority = "Critical", queueId = queues[QueueOperations], ownerId = context.User("burak").UserId }, ct);
        await RoutingRuleAsync(api, "Anka Gıda talepleri: müşteri temsilcisine", 20, new { partyId = anka, ownerId = context.User("elif").UserId }, ct);
        await RoutingRuleAsync(api, "Şikâyetler: Hasar ve Şikâyet kuyruğuna", 30, new { typeKey = "Complaint", queueId = queues[QueueClaims] }, ct);
        await RoutingRuleAsync(api, "E-posta ile gelen kategorisiz talepler", 80, new { channel = "Email", queueId = queues[QueueGeneral] }, ct);
        await RoutingRuleAsync(api, "Portal talepleri: operasyon kuyruğuna (pilot)", 90, new { channel = "Portal", queueId = queues[QueueOperations] }, ct, isActive: false);
    }

    private object CriticalPolicy(Guid calendarId, Guid managerId, int firstResponse, int resolution, long version) => new
    {
        version,
        name = PolicyCritical,
        description = "Kritik öncelikli talepler: 15 dakikada ilk yanıt, 4 saatte çözüm; hafta sonu ve tatil dahil",
        isActive = true,
        isDefault = false,
        precedence = 10,
        priority = "Critical",
        firstResponseMinutes = firstResponse,
        resolutionMinutes = resolution,
        calendarId,
        pauseOnWaitingCustomer = false,
        pauseOnWaitingInternal = false,
        escalationRules = Rules(
            Rule("yanit-uyari", "FirstResponse", 50, "NotifyOwner"),
            Rule("yanit-yonetici", "FirstResponse", 100, "NotifyUser", managerId),
            Rule("cozum-uyari", "Resolution", 75, "NotifyOwner"),
            Rule("cozum-devir", "Resolution", 100, "Reassign", managerId, queues[QueueOperations])),
    };

    private static JsonObject Rule(string id, string metric, int percent, string action, Guid? userId = null, Guid? queueId = null) => new()
    {
        ["id"] = id, ["metric"] = metric, ["percent"] = percent, ["action"] = action, ["userId"] = userId?.ToString(), ["queueId"] = queueId?.ToString(),
    };

    private static string Rules(params JsonObject[] rules) => new JsonArray([.. rules]).ToJsonString();

    private static async Task RoutingRuleAsync(DemoApi api, string name, int order, object match, CancellationToken ct, bool isActive = true)
    {
        JsonObject body = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(match))!.AsObject();
        body["name"] = name;
        body["order"] = order;
        body["isActive"] = isActive;
        await api.PostAsync($"{Api}/routing-rules", body, ct);
    }

    // ---- Talepler

    private async Task CreateTicketAsync(DemoSeedContext context, TicketSpec spec, CancellationToken ct)
    {
        DemoCompany company = Company(spec.Company);
        DemoPerson person = company.People[Math.Min(spec.Person, company.People.Count - 1)];
        DemoApi creator = await context.AsAsync(spec.Creator);
        JsonObject body = new()
        {
            ["subject"] = spec.Subject,
            ["description"] = spec.Description,
            ["typeKey"] = spec.Type,
            ["channel"] = spec.Channel,
            ["partyId"] = (await PartyAsync(context, spec.Company, ct)).ToString(),
            ["personId"] = (await context.Api.FindRecordAsync("core.person", person.Email, ct))?.ToString(),
            ["reporterName"] = $"{person.FirstName} {person.LastName}",
            ["reporterEmail"] = person.Email,
            ["reporterPhone"] = person.Phone,
            ["impact"] = spec.Impact,
            ["urgency"] = spec.Urgency,
            ["clientKey"] = $"demo-{spec.Key}",
            ["expectedOutcome"] = spec.ExpectedOutcome,
        };
        if (spec.Category is not null)
        {
            body["categoryId"] = categories[spec.Category].ToString();
        }

        if (spec.EventDaysAgo is { } daysAgo)
        {
            body["eventDate"] = context.Today.AddDays(-daysAgo).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (spec.ParentKey is not null)
        {
            body["parentTicketId"] = tickets[spec.ParentKey].ToString();
        }

        Guid id = await creator.CreateAsync($"{Api}/tickets", body, ct);
        tickets[spec.Key] = id;
        foreach (Step step in spec.Steps)
        {
            await RunStepAsync(context, id, step, ct);
        }
    }

    private async Task RunStepAsync(DemoSeedContext context, Guid ticketId, Step step, CancellationToken ct)
    {
        DemoApi api = await context.AsAsync(step.Actor);
        string url = $"{Api}/tickets/{ticketId}";
        switch (step.Op)
        {
            case "own":
                await EnsureOwnerAsync(context, ticketId, step.Actor, ct);
                break;

            case "reply" or "note" or "customer-message" or "customer-confirmation":
                lastMessage[ticketId] = Id(await api.PostAsync($"{url}/messages", new { kind = step.Op, body = step.Text }, ct));
                break;

            case "attach":
                await AttachAsync(api, ticketId, lastMessage[ticketId], step.Text!, ct);
                break;

            case "task":
                await api.PostAsync($"{url}/tasks", new { title = step.Text, assigneeId = context.User(step.A!).UserId, isBlocking = step.Flag }, ct);
                break;

            case "task-done":
            {
                JsonNode? task = (await api.GetAsync($"{url}/tasks", ct))!.AsArray().First(t => Text(t, "title") == step.Text);
                await api.PostAsync($"{url}/tasks/{Id(task)}/complete", null, ct);
                break;
            }

            case "corrective":
                await api.PostAsync($"{url}/corrective-actions", new
                {
                    title = step.Text,
                    ownerId = context.User(step.A!).UserId,
                    dueDate = context.Today.AddDays(int.Parse(step.B!, CultureInfo.InvariantCulture)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                }, ct);
                break;

            case "corrective-done":
            {
                JsonNode? action = (await api.GetAsync($"{url}/corrective-actions", ct))!.AsArray().First(a => Text(a, "title") == step.Text);
                await api.PostAsync($"{url}/corrective-actions/{Id(action)}/status", new { status = "Done", note = step.A }, ct);
                break;
            }

            case "transfer":
                await ActAsync(api, ticketId, "transfer", new JsonObject
                {
                    ["reason"] = step.Text, ["queueId"] = queues[step.A!].ToString(), ["ownerId"] = context.User(step.B!).UserId.ToString(),
                }, ct);
                break;

            case "resolve":
                await ActAsync(api, ticketId, "resolve", new JsonObject
                {
                    ["resolutionCode"] = step.A, ["resolutionNote"] = step.Text, ["rootCause"] = step.B, ["correctiveAction"] = step.C,
                }, ct);
                break;

            case "set-priority":
                await ActAsync(api, ticketId, "set-priority", new JsonObject { ["reason"] = step.Text, ["priority"] = step.A }, ct);
                break;

            default:
                // Gerekçeli ya da gerekçesiz düz geçişler: triage, start, wait-customer, wait-internal, resume, close, reopen, cancel.
                await ActAsync(api, ticketId, step.Op, new JsonObject { ["reason"] = step.Text }, ct);
                break;
        }
    }

    /// <summary>Eylem uçları talebin güncel sürümünü ister; sürüm her adımda yeniden okunur.</summary>
    private static async Task ActAsync(DemoApi api, Guid ticketId, string action, JsonObject input, CancellationToken ct)
    {
        JsonNode? current = await api.GetAsync($"{Api}/tickets/{ticketId}", ct);
        input["version"] = current!["version"]!.GetValue<long>();
        await api.PostAsync($"{Api}/tickets/{ticketId}/{action}", input, ct);
    }

    /// <summary>Talebi verilen üyeye getirir: sahipsizse üye üzerine alır, yönlendirme kuralı başkasına atadıysa yönetici gerekçeyle devreder.</summary>
    private async Task EnsureOwnerAsync(DemoSeedContext context, Guid ticketId, string userKey, CancellationToken ct)
    {
        DemoUser user = context.User(userKey);
        JsonNode? current = await context.Api.GetAsync($"{Api}/tickets/{ticketId}", ct);
        Guid? owner = OptionalId(current, "ownerId");
        if (owner == user.UserId)
        {
            return;
        }

        if (owner is null)
        {
            await ActAsync(await context.AsAsync(userKey), ticketId, "take", [], ct);
            return;
        }

        await ActAsync(context.Api, ticketId, "assign", new JsonObject
        {
            ["ownerId"] = user.UserId.ToString(), ["reason"] = $"Konu {user.DisplayName} sorumluluğunda; iş yükü dengelendi.",
        }, ct);
    }

    private static async Task AttachAsync(DemoApi api, Guid ticketId, Guid messageId, string fileName, CancellationToken ct)
    {
        bool isPdf = fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        byte[] content = isPdf ? DemoFiles.Pdf($"{api.Text?.Invoke("Acme Lojistik") ?? "Acme Lojistik"} - {Path.GetFileNameWithoutExtension(fileName)}") : DemoFiles.Png(320, 200, 196, 148, 96);
        using ByteArrayContent body = new(content);
        body.Headers.ContentType = new MediaTypeHeaderValue(isPdf ? "application/pdf" : "image/png");
        string url = $"{Api}/tickets/{ticketId}/messages/{messageId}/attachments?fileName={Uri.EscapeDataString(fileName)}";
        using HttpResponseMessage response = await api.Http.PostAsync(url, body, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new DemoSeedException($"Örnek veri isteği başarısız: POST {url} -> {(int)response.StatusCode}\n{await response.Content.ReadAsStringAsync(ct)}");
        }
    }

    // ---- Gelen kanal, birleştirme, ilişkili kayıtlar

    private async Task IngestInboundAsync(DemoSeedContext context, CancellationToken ct)
    {
        foreach ((string messageId, string from, string name, string subject, string body, string? replyToKey) in InboundEmails)
        {
            string finalSubject = subject;
            if (replyToKey is not null)
            {
                // Müşteri yanıtı konu etiketindeki talep numarasıyla eşleşir ve o talebe eklenir (bekleyen talep işleme döner).
                JsonNode? ticket = await context.Api.GetAsync($"{Api}/tickets/{tickets[replyToKey]}", ct);
                finalSubject = $"Re: [{Text(ticket, "number")}] {subject}";
            }

            await context.Api.PostAsync($"{Api}/inbound", new
            {
                channel = "Email", externalMessageId = messageId, fromAddress = from, fromName = name, subject = finalSubject, body,
            }, ct);
        }
    }

    /// <summary>Aynı müşterinin aynı konudaki ikinci talebi ilkine birleştirilir (kaynak "Birleştirildi" durumuna geçer).</summary>
    private async Task MergeDuplicateAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi elif = await context.AsAsync("elif");
        Guid source = tickets["bosfor-cikis-2"];
        JsonNode? current = await elif.GetAsync($"{Api}/tickets/{source}", ct);
        await elif.PostAsync($"{Api}/tickets/{source}/merge", new
        {
            targetId = tickets["bosfor-cikis"], version = current!["version"]!.GetValue<long>(), reason = "Aynı çıkış evrakı için müşteri hem telefonla hem e-postayla başvurmuş.",
        }, ct);
    }

    /// <summary>
    /// Talepleri müşterinin sözleşme ve siparişleriyle ilişkilendirir. Bu kayıtları başka bölümler yazar; o modül kapalıysa ya da bölümü
    /// daha sonra çalışıyorsa (henüz kayıt yoksa) ilişki kurulmaz.
    /// </summary>
    private async Task LinkRecordsAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi elif = await context.AsAsync("elif");
        foreach ((string module, string entityKey) in new[] { ("contracts", "contracts.contract"), ("orders", "orders.order") })
        {
            if (!context.HasModule(module))
            {
                continue;
            }

            JsonNode? page = await context.Api.GetAsync($"/api/records/{entityKey}?pageSize=100", ct);
            HashSet<Guid> linked = [];
            foreach (JsonNode? record in page!["items"]!.AsArray())
            {
                Guid? partyId = OptionalId(record!["values"], "partyId");
                string? ticketKey = parties.FirstOrDefault(p => p.Value == partyId).Key is { } company
                    ? Tickets.FirstOrDefault(t => t.Company == company && !t.Key.EndsWith("-2", StringComparison.Ordinal))?.Key
                    : null;
                if (ticketKey is null || !linked.Add(tickets[ticketKey]))
                {
                    continue;
                }

                try
                {
                    await elif.PostAsync($"{Api}/tickets/{tickets[ticketKey]}/links", new { entityKey, recordId = Id(record) }, ct);
                }
                catch (DemoSeedException)
                {
                    // Kapanmış ya da iptal edilmiş talebe kayıt bağlanamaz; ilişki isteğe bağlı zenginleştirmedir, bölümü durdurmaz.
                    linked.Remove(tickets[ticketKey]);
                }
            }
        }
    }

    // ---- SLA ihlali ve eskalasyon

    /// <summary>
    /// Kritik taleplerin bir dakikalık hedefleri dolunca zamanlanmış iş koşturulur: yanıtsız talepte ilk yanıt ve çözüm ihlali, eskalasyon
    /// bildirimleri ve kuyruğa devir oluşur; hızlı yanıtlanan talepte ilk yanıt hedefi tutmuş, çözüm hedefi aşılmıştır. Ardından politika
    /// gerçekçi hedeflere çekilir, talepler işlenmeye devam eder ve politika değişikliğinden sonra açılan kritik talep süresi içinde kalır.
    /// </summary>
    private async Task BreachCriticalAsync(DemoSeedContext context, DateTimeOffset openedAt, CancellationToken ct)
    {
        TimeSpan remaining = openedAt + CriticalTarget - DateTimeOffset.UtcNow;
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, ct);
        }

        ModuleJobRunner jobs = context.Services.GetRequiredService<ModuleJobRunner>();
        await jobs.RunTenantAsync(JobKey, context.Tenant.Id, ct);

        JsonNode? policy = (await context.Api.GetAsync($"{Api}/sla-policies?pageSize=50", ct))!["items"]!.AsArray().First(p => Text(p, "name") == PolicyCritical);
        await context.Api.PutAsync($"{Api}/sla-policies/{Id(policy)}",
            CriticalPolicy(Id(policy, "calendarId"), context.User("ayse").UserId, firstResponse: 15, resolution: 240, policy!["version"]!.GetValue<long>()), ct);

        // Yanıtsız kalan kritik talep: eskalasyonla yöneticiye devredildi; yönetici operasyon sorumlusuna geri atar ve müşteriye dönülür.
        Guid unanswered = tickets[CriticalUnanswered.Key];
        await EnsureOwnerAsync(context, unanswered, "burak", ct);
        await RunStepAsync(context, unanswered, Start("burak"), ct);
        await RunStepAsync(context, unanswered, Reply("burak",
            "Tolga Bey, geç dönüş için özür dileriz. Bolu'dan yedek çekici yola çıktı; yükün 03:30'da Gebze'de olması planlanıyor. Sürücü bilgilerini ayrıca iletiyoruz."), ct);

        // Geç çözülen kritik talep.
        Guid late = tickets[CriticalLate.Key];
        await EnsureOwnerAsync(context, late, "burak", ct);
        await RunStepAsync(context, late, Reply("burak", "Konteyner antrepoya alındı, boşaltma başladı. Bekleme ücreti tarafımızca karşılanacaktır."), ct);
        await RunStepAsync(context, late, Resolve("burak", "Resolved",
            "Sürücünün güncel ADR belgesi güvenliğe iletildi, konteyner antrepoya alındı. Bekleme ücreti müşteriye yansıtılmayacak."), ct);

        await CreateTicketAsync(context, new TicketSpec(
            "kritik-gumruk", "Gümrük sistemi kesintisi: 3 araç sınır kapısında bekliyor",
            "Kapıkule'de tescil sistemi kesintisi nedeniyle 3 ihracat aracımız transit beyannamesi alamıyor. Kesinti sürerse araçların teslim randevuları kaçacak.",
            "Support", "Phone", DemoMasterData.EgeTekstil, CatCustoms, "High", "High", "elif",
            [
                Start("burak"),
                Reply("burak", "Derya Hanım, Kapıkule'deki müşavirimizle görüşüyoruz. Sistem açıldığında araçlarınız öncelikli tescil sırasına alınacak; 30 dakikada bir bilgi vereceğiz."),
            ]), ct);

        // Ekleri dosya deposuna taşıyan ve yeni eşikleri değerlendiren ikinci tur.
        await jobs.RunTenantAsync(JobKey, context.Tenant.Id, ct);
    }

    // ---- Memnuniyet anketi

    /// <summary>
    /// Anket bağlantısı yalnızca müşteriye giden e-postadadır (veritabanında özeti saklanır). Belirteç kuyruktaki e-postadan okunur ve yanıt
    /// müşterinin kullandığı herkese açık uçtan verilir.
    /// </summary>
    private async Task AnswerSurveysAsync(DemoSeedContext context, CancellationToken ct)
    {
        using IServiceScope scope = context.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Guid tenantId = context.Tenant.Id;
        int answered = 0;
        foreach ((string ticketKey, int rating, string? comment) in SurveyAnswers)
        {
            JsonNode? survey = (await context.Api.GetAsync($"{Api}/tickets/{tickets[ticketKey]}/surveys", ct))!.AsArray().FirstOrDefault();
            if (survey is null)
            {
                continue;
            }

            string reference = $"support.survey:{Id(survey)}";
            string? text = await db.EmailMessages.AsNoTracking().Where(e => e.TenantId == tenantId && e.Reference == reference).Select(e => e.TextBody).FirstOrDefaultAsync(ct);
            Match link = SurveyLink.Match(text ?? string.Empty);
            if (!link.Success)
            {
                continue;
            }

            await context.Api.PostAsync($"/api/public/support-survey/{link.Groups["tenant"].Value}/answer", new { token = link.Groups["token"].Value, rating, comment }, ct);
            answered++;
        }

        if (answered == 0)
        {
            throw new DemoSeedException("Örnek veri: hiçbir memnuniyet anketi yanıtlanamadı (anket e-postası kuyrukta bulunamadı).");
        }
    }

    private async Task<Guid> PartyAsync(DemoSeedContext context, string company, CancellationToken ct)
    {
        if (!parties.TryGetValue(company, out Guid id))
        {
            id = await context.Api.RequireRecordAsync("core.party", company, ct);
            parties[company] = id;
        }

        return id;
    }
}
