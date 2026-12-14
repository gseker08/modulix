using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Sipariş modülünün örnek verisi: kabul edilmiş tekliften sipariş, onay, değişiklik talebi, satış devri, operasyon işleri,
/// teslimatlar ve hizmet başlangıçları. Her adım o işi yapan demo üyesinin oturumuyla modül uçlarından geçer
/// (satış: sipariş sahibi; onay: genel müdür ya da mali işler; operasyon: burak ve elif).
/// </summary>
public sealed partial class OrdersDemoPart : IDemoSeedPart
{
    private const string Base = "/api/orders";
    private const string Ops = "burak";
    private const string Planner = "elif";

    public string Name => "Siparişler (devir, operasyon işleri, teslimat)";

    public string? ModuleKey => "orders";

    public int Order => 30;

    public bool AppliesTo(DemoSeedContext context) => true;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync("orders.order", cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        if (!context.HasModule("crm"))
        {
            // Sipariş yalnızca kabul edilmiş tekliften oluşur; CRM kapalıysa yazılacak veri yoktur.
            return;
        }

        foreach (DemoOrder order in context.Profile == DemoProfiles.Petrochemical ? BoyssOrders : Orders)
        {
            await SeedOrderAsync(context, order, cancellationToken);
        }
    }

    private static async Task SeedOrderAsync(DemoSeedContext context, DemoOrder spec, CancellationToken ct)
    {
        DemoApi sales = await context.AsAsync(spec.OwnerKey);
        // Onayı sahibi dışındaki yönetici verir: genel müdürün siparişini mali işler, diğerlerini genel müdür.
        string approverKey = context.User(spec.OwnerKey).Is("ayse") ? "deniz" : "ayse";
        bool petrochemical = context.Profile == DemoProfiles.Petrochemical;
        DemoApi approver = await context.AsAsync(approverKey);
        DateOnly today = context.Today;

        Guid quoteId = await DemoAcceptedQuotes.CreateAsync(
            context, spec.OwnerKey, spec.Customer, spec.Title, spec.Currency, spec.Lines,
            petrochemical ? BoyssPaymentTerms : PaymentTerms, petrochemical ? BoyssDeliveryTerms : DeliveryTerms, ct);
        Guid orderId = await CreateOrderAsync(sales, quoteId, spec, today, ct);
        if (spec.Stage == DemoOrderStage.Draft)
        {
            return;
        }

        if (spec.Stage == DemoOrderStage.CancelledDraft)
        {
            await OrderActionAsync(approver, orderId, "cancel", spec.StageNote, ct);
            return;
        }

        await OrderActionAsync(sales, orderId, "submit-for-approval", null, ct);
        if (spec.Stage == DemoOrderStage.PendingApproval)
        {
            return;
        }

        if (spec.Stage == DemoOrderStage.ReturnedToDraft)
        {
            await OrderActionAsync(approver, orderId, "return-to-draft", spec.StageNote, ct);
            return;
        }

        await OrderActionAsync(approver, orderId, "approve", null, ct);
        foreach (DemoChange change in spec.Changes)
        {
            await ChangeRequestAsync(sales, approver, orderId, change, today, ct);
        }

        if (spec.Stage == DemoOrderStage.Approved)
        {
            return;
        }

        if (!await HandoverAsync(context, sales, orderId, spec, ct))
        {
            return;
        }

        if (spec.Stage == DemoOrderStage.InOperation)
        {
            await OperateAsync(context, orderId, spec, ct);
        }

        if (spec.Final is { } final)
        {
            string action = final switch { "Close" => "close", "ForceClose" => "force-close", _ => "cancel" };
            await OrderActionAsync(await context.AsAsync("ayse"), orderId, action, spec.FinalReason, ct);
        }
    }

    private static async Task<Guid> CreateOrderAsync(DemoApi sales, Guid quoteId, DemoOrder spec, DateOnly today, CancellationToken ct)
    {
        List<object>? partial = null;
        if (spec.Partial is { } wanted)
        {
            // Kısmi dönüşüm: teklifin yalnızca seçilen kalem ve miktarları siparişe alınır; kalanı teklifte bekler.
            JsonArray source = (await sales.GetAsync($"{Base}/from-quote/{quoteId}", ct))!["lines"]!.AsArray();
            partial = [.. wanted.Select(w => (object)new { lineKey = Find(source, "name", w.Line)["stableKey"]!.GetValue<Guid>(), quantity = w.Quantity })];
        }

        return await sales.CreateAsync($"{Base}/from-quote/{quoteId}", new
        {
            mode = partial is null ? "Full" : "Partial",
            lines = partial,
            deliveryAddress = spec.Address,
            location = spec.Location,
            plannedStartDate = today.AddDays(spec.StartDay),
            plannedDeliveryDate = today.AddDays(spec.DeliveryDay),
            commitments = spec.Priority is "High" or "Urgent"
                ? "Sevkiyat randevularına ±30 dakika içinde uyulacak; gecikme anında müşteriye bildirilecek."
                : "Sevkiyat planı her hafta cuma günü müşteriyle paylaşılacak.",
            operationsNotes = spec.Risks,
        }, ct);
    }

    // ---- Değişiklik talebi

    private static async Task ChangeRequestAsync(DemoApi sales, DemoApi approver, Guid orderId, DemoChange change, DateOnly today, CancellationToken ct)
    {
        Dictionary<string, string?> header = change.Header.ToDictionary(
            h => h.Field, h => (string?)(h.Value.StartsWith('+') ? OperationsDemoHelper.Iso(today.AddDays(int.Parse(h.Value[1..]))) : h.Value));
        List<object> lines = [];
        if (change.LineQuantity is { } quantity)
        {
            JsonArray orderLines = (await sales.GetAsync($"{Base}/order-lines?orderId={orderId}&pageSize=50", ct))!["items"]!.AsArray();
            lines.Add(new { lineId = Id(Find(orderLines, "name", quantity.Line)), quantity = quantity.Quantity });
        }

        JsonNode request = (await sales.PostAsync($"{Base}/orders/{orderId}/change-requests", new { reason = change.Reason, header, lines }, ct))!;
        object decision = new { version = Version(request), note = change.DecisionNote };
        switch (change.State)
        {
            case "Approved":
                await approver.PostAsync($"{Base}/change-requests/{Id(request)}/approve", decision, ct);
                break;
            case "Rejected":
                await approver.PostAsync($"{Base}/change-requests/{Id(request)}/reject", decision, ct);
                break;
            case "Withdrawn":
                await sales.PostAsync($"{Base}/change-requests/{Id(request)}/withdraw", decision, ct);
                break;
        }
    }

    // ---- Satış devri

    /// <summary>Devri sipariş aşamasının gerektirdiği yere kadar yürütür; operasyon kabul ettiyse true döner.</summary>
    private static async Task<bool> HandoverAsync(DemoSeedContext context, DemoApi sales, Guid orderId, DemoOrder spec, CancellationToken ct)
    {
        DemoApi ops = await context.AsAsync(Ops);
        DemoPerson contact = DemoMasterData.For(context.Tenant.Slug).First(c => c.Name == spec.Customer).People[0];
        JsonNode detail = (await sales.PostAsync($"{Base}/orders/{orderId}/handover", new { }, ct))!;
        Guid handoverId = Id(detail["handover"]!);
        bool preparing = spec.Stage == DemoOrderStage.HandoverPreparing;

        await sales.PutAsync($"{Base}/handovers/{handoverId}", new
        {
            version = Version(detail["handover"]!),
            scope = spec.Scope,
            outOfScope = "Gümrük vergileri, liman ardiye ücretleri ve müşteri deposundaki istifleme kapsam dışıdır.",
            deliverables = string.Join("; ", spec.Lines.Select(l => $"{l.Quantity:0.##} {l.Unit.ToLowerInvariant()} {l.Name}")),
            commitments = "Randevulu teslimat; her sevkiyat sonrası teslim tutanağı aynı gün müşteriyle paylaşılır.",
            location = spec.Location,
            contactName = $"{contact.FirstName} {contact.LastName}",
            contactPhone = contact.Phone,
            contactEmail = contact.Email,
            targetStartDate = context.Today.AddDays(spec.StartDay),
            targetEndDate = context.Today.AddDays(spec.DeliveryDay),
            priority = spec.Priority,
            requiredDocuments = preparing ? null : "Sevk irsaliyesi, taşıma sözleşmesi, sigorta poliçesi; ADR'li yükte taşıma evrakı ve güvenlik bilgi formu.",
            customerPrerequisites = preparing ? null : "Yükleme rampası ve forklift müşteri tarafından hazır bulundurulacak; araç giriş listesi bir gün önce iletilecek.",
            paymentConditions = PaymentTerms,
            risks = spec.Risks,
            specialRequests = spec.Priority == "Urgent" ? "Müşteri 7/24 ulaşılabilir operasyon sorumlusu istiyor." : null,
            dependencies = spec.ServiceAfterDelivery ? "Taşıma kasaları teslim edilmeden toplama turları başlayamaz." : null,
            responsibleUserId = spec.Team is null ? context.User(Ops).UserId : (Guid?)null,
            responsibleTeam = spec.Team,
            completionCriteria = preparing ? null : "Bütün sevkiyatlar teslim tutanağıyla kapatıldı, hasar ve eksik kaydı yok.",
            acceptanceCriteria = preparing ? null : "Müşteri yetkilisi teslim tutanaklarını imzaladı ve dönem mutabakatını onayladı.",
        }, ct);

        // Kontrol listesi: hazırlanan devirde ilk üç madde, diğerlerinde tamamı işaretlenir.
        JsonArray items = (await sales.GetAsync($"{Base}/orders/{orderId}/handover", ct))!["items"]!.AsArray();
        foreach (JsonNode? item in preparing ? items.Take(3) : items)
        {
            await sales.PutAsync($"{Base}/handover-items/{Id(item!)}", new
            {
                handoverId, text = item!["text"]!.GetValue<string>(), isDone = true, version = Version(item),
            }, ct);
        }

        if (preparing)
        {
            return false;
        }

        if (spec.Priority != "Normal")
        {
            Guid extra = await sales.CreateAsync($"{Base}/handover-items", new { handoverId, text = "Müşteri tesisine araç giriş izinleri alındı" }, ct);
            JsonNode added = Find((await sales.GetAsync($"{Base}/orders/{orderId}/handover", ct))!["items"]!.AsArray(), "id", extra.ToString());
            await sales.PutAsync($"{Base}/handover-items/{extra}", new
            {
                handoverId, text = added["text"]!.GetValue<string>(), isDone = true, note = "Plaka listesi güvenliğe iletildi.", version = Version(added),
            }, ct);
        }

        if (spec.Stage == DemoOrderStage.HandoverReady)
        {
            return false;
        }

        await HandoverActionAsync(sales, orderId, handoverId, "send", null, null, ct);
        if (spec.Stage == DemoOrderStage.HandoverSent)
        {
            return false;
        }

        if (spec.Stage == DemoOrderStage.HandoverInfoRequested || spec.InfoRound)
        {
            await HandoverActionAsync(ops, orderId, handoverId, "request-info",
                spec.StageNote ?? "Boşaltma noktasındaki rampa yüksekliği ve araç kabul saatleri nedir?", null, ct);
            if (spec.Stage == DemoOrderStage.HandoverInfoRequested)
            {
                return false;
            }

            await HandoverActionAsync(sales, orderId, handoverId, "send", "Rampa 1,20 m; araç kabulü hafta içi 08.00–17.00. Bilgi müşteri ön koşullarına eklendi.", null, ct);
        }

        await HandoverActionAsync(ops, orderId, handoverId, "accept", "Kapsam ve tarihler uygun; planlamaya alındı.",
            spec.Team is null ? context.User(Ops).UserId : null, ct);
        return true;
    }

    private static async Task HandoverActionAsync(DemoApi api, Guid orderId, Guid handoverId, string action, string? note, Guid? responsibleUserId, CancellationToken ct)
    {
        JsonNode handover = (await api.GetAsync($"{Base}/orders/{orderId}/handover", ct))!["handover"]!;
        await api.PostAsync($"{Base}/handovers/{handoverId}/{action}", new { version = Version(handover), note, responsibleUserId }, ct);
    }

    // ---- Operasyon: işler, teslimatlar, hizmet başlangıçları

    private static async Task OperateAsync(DemoSeedContext context, Guid orderId, DemoOrder spec, CancellationToken ct)
    {
        DemoApi ops = await context.AsAsync(Ops);
        DemoApi planner = await context.AsAsync(Planner);
        DateOnly today = context.Today;
        JsonArray jobs = (await ops.GetAsync($"{Base}/operation-jobs?orderId={orderId}&pageSize=50", ct))!["items"]!.AsArray();
        Guid? deliveryJob = JobOf(jobs, orderId, "Delivery");
        Guid? serviceJob = JobOf(jobs, orderId, "Service");

        if (spec.ManualServiceJob && serviceJob is { } generated)
        {
            // Üretilen hizmet işi iptal edilip kalemleri için elle iş açılır.
            JsonNode old = await JobAsync(ops, generated, ct);
            await JobActionAsync(ops, generated, "cancel", new { reason = "Dağıtım bölge bazında yeniden planlanacak; iş elle açıldı." }, ct);
            JsonNode manual = (await ops.PostAsync($"{Base}/orders/{orderId}/jobs", new
            {
                lineIds = old["lines"]!.AsArray().Select(l => l!["orderLineId"]!.GetValue<Guid>()).ToList(),
                title = $"Marmara bölgesi dağıtım planı — {old["orderNumber"]!.GetValue<string>()}",
                priority = "High",
                teamName = "Dağıtım planlama",
                plannedStartDate = today.AddDays(spec.StartDay),
                plannedEndDate = today.AddDays(spec.DeliveryDay),
                location = spec.Location,
                notes = "Mağaza teslim pencereleri bölge müdürlükleriyle teyit edilecek.",
            }, ct))!;
            serviceJob = Id(manual["job"]!);
        }

        if (serviceJob is { } assignee)
        {
            await JobActionAsync(planner, assignee, "assign", new { responsibleUserId = context.User(Planner).UserId, teamName = "Operasyon planlama" }, ct);
            await ops.PostAsync($"{Base}/operation-tasks", new { jobId = assignee, title = "Araç ve sürücü ataması müşteriye bildirildi" }, ct);
        }

        if (spec.ServiceAfterDelivery && serviceJob is { } dependent && deliveryJob is { } first)
        {
            await ops.PostAsync($"{Base}/operation-jobs/{dependent}/dependencies", new { dependsOnJobId = first }, ct);
        }

        JsonNode fulfillment = (await ops.GetAsync($"{Base}/orders/{orderId}/fulfillment", ct))!;
        JsonArray products = fulfillment["products"]!.AsArray();
        JsonArray services = fulfillment["services"]!.AsArray();
        Guid LineId(JsonArray source, string name) => Find(source, "name", name)["lineId"]!.GetValue<Guid>();

        // Hizmet başlangıçları planlanır; başlayanlar için önce işin ön koşul görevleri tamamlanıp iş başlatılır.
        bool serviceRuns = spec.Jobs == "Auto" && spec.Services.Any(s => s.State != "Planned");
        if (serviceRuns && serviceJob is { } running)
        {
            await CompleteTasksAsync(planner, running, 3, ct);
            await JobActionAsync(planner, running, "start", new { }, ct);
        }

        foreach (DemoService service in spec.Services)
        {
            Guid lineId = LineId(services, service.Line);
            JsonNode line = (await ops.PostAsync($"{Base}/orders/{orderId}/service-starts", new { orderLineId = lineId, plannedStartDate = today.AddDays(service.Day) }, ct))!;
            if (service.State == "Planned" || spec.Jobs != "Auto")
            {
                continue;
            }

            line = await ServiceActionAsync(planner, line, "start", new { }, ct);
            if (service.ConfirmedBy is { } confirmedBy)
            {
                line = await ServiceActionAsync(planner, line, "confirm", new { confirmedBy, note = "Başlangıç müşteriyle telefonda teyit edildi." }, ct);
            }

            if (service.State == "Completed")
            {
                await ServiceActionAsync(planner, line, "complete", new { }, ct);
            }
        }

        if (serviceRuns && serviceJob is { } finished && spec.Services.All(s => s.State == "Completed"))
        {
            await CompleteTasksAsync(planner, finished, int.MaxValue, ct);
            await JobActionAsync(planner, finished, "complete", new { }, ct);
        }

        // Teslimatlar: plan, teslim (kanıtla), başarısız teslim ve yeniden planlama, iptal.
        bool deliveryRuns = spec.Jobs == "Auto" && spec.Deliveries.Any(d => d.Outcome != "Planned");
        if (deliveryRuns && deliveryJob is { } started)
        {
            await CompleteTasksAsync(ops, started, 2, ct);
            await JobActionAsync(ops, started, "start", new { }, ct);
        }

        foreach (DemoDelivery delivery in spec.Deliveries)
        {
            var lines = delivery.Lines.Select(l => new { lineId = LineId(products, l.Line), quantity = l.Quantity }).ToList();
            bool past = delivery.Day < 0;
            JsonNode planned = (await ops.PostAsync($"{Base}/orders/{orderId}/deliveries", new
            {
                plannedDate = today.AddDays(delivery.Day), lines, jobId = deliveryJob, notes = delivery.Outcome == "Planned" ? delivery.Note : null,
            }, ct))!;
            string url = $"{Base}/deliveries/{Id(planned)}";
            switch (delivery.Outcome)
            {
                case "Delivered":
                    await ops.PostAsync($"{url}/deliver", new
                    {
                        version = Version(planned), receiverName = delivery.Receiver, receiverNote = delivery.Note,
                        actualDate = past ? today.AddDays(delivery.Day) : (DateOnly?)null, lines,
                    }, ct);
                    if (delivery.Evidence)
                    {
                        await EvidenceAsync(ops, Id(planned), planned["number"]!.GetValue<string>(), ct);
                    }

                    break;
                case "Failed" or "Rescheduled":
                    JsonNode failed = (await ops.PostAsync($"{url}/fail", new { version = Version(planned), reason = delivery.Note }, ct))!;
                    if (delivery.Outcome == "Rescheduled")
                    {
                        await ops.PostAsync($"{url}/reschedule", new
                        {
                            version = Version(failed), reason = "Müşteriyle yeni teslim tarihi teyit edildi.", plannedDate = today.AddDays(Math.Max(2, delivery.Day + 7)),
                        }, ct);
                    }

                    break;
                case "Cancelled":
                    await ops.PostAsync($"{url}/cancel", new { version = Version(planned), reason = delivery.Note }, ct);
                    break;
            }
        }

        JsonArray remaining = (await ops.GetAsync($"{Base}/orders/{orderId}/fulfillment", ct))!["products"]!.AsArray();
        if (deliveryRuns && deliveryJob is { } done && remaining.All(p => p!["remaining"]!.GetValue<decimal>() == 0m))
        {
            await CompleteTasksAsync(ops, done, int.MaxValue, ct);
            await JobActionAsync(ops, done, "complete", new { }, ct);
        }
    }

    private static Guid? JobOf(JsonArray jobs, Guid orderId, string kind) =>
        jobs.FirstOrDefault(j => j!["orderId"]!.GetValue<Guid>() == orderId && j["kind"]!.GetValue<string>() == kind && j["status"]!.GetValue<string>() != "Cancelled") is { } job
            ? Id(job)
            : null;

    private static async Task<JsonNode> JobAsync(DemoApi api, Guid jobId, CancellationToken ct) =>
        (await api.GetAsync($"{Base}/operation-jobs/{jobId}/detail", ct))!;

    /// <summary>İş eylemi (assign, start, complete, cancel); sürüm her seferinde yeniden okunur.</summary>
    private static async Task JobActionAsync(DemoApi api, Guid jobId, string action, object body, CancellationToken ct)
    {
        JsonObject request = JsonSerializer.SerializeToNode(body, Web)!.AsObject();
        request["version"] = Version((await JobAsync(api, jobId, ct))["job"]!);
        await api.PostAsync($"{Base}/operation-jobs/{jobId}/{action}", request, ct);
    }

    /// <summary>İşin ilk <paramref name="count"/> açık görevini tamamlar.</summary>
    private static async Task CompleteTasksAsync(DemoApi api, Guid jobId, int count, CancellationToken ct)
    {
        JsonArray tasks = (await JobAsync(api, jobId, ct))["tasks"]!.AsArray();
        foreach (JsonNode? task in tasks.OrderBy(t => t!["position"]!.GetValue<int>()).Take(count).Where(t => !t!["isDone"]!.GetValue<bool>()))
        {
            await api.PutAsync($"{Base}/operation-tasks/{Id(task!)}", new
            {
                jobId, title = task!["title"]!.GetValue<string>(), isDone = true, version = Version(task),
            }, ct);
        }
    }

    private static async Task<JsonNode> ServiceActionAsync(DemoApi api, JsonNode line, string action, object body, CancellationToken ct)
    {
        JsonObject request = JsonSerializer.SerializeToNode(body, Web)!.AsObject();
        request["version"] = Version(line["start"]!);
        return (await api.PostAsync($"{Base}/service-starts/{Id(line["start"]!)}/{action}", request, ct))!;
    }

    /// <summary>Teslim kanıtı ham gövdeyle yüklenir (imzalı teslim tutanağı, PDF).</summary>
    private static async Task EvidenceAsync(DemoApi api, Guid deliveryId, string number, CancellationToken ct)
    {
        string url = $"{Base}/deliveries/{deliveryId}/evidence?fileName={Uri.EscapeDataString($"teslim-tutanagi-{number}.pdf")}"
            + $"&description={Uri.EscapeDataString("İmzalı teslim tutanağı")}";
        using ByteArrayContent body = new(DemoFiles.Pdf($"Teslim tutanagi {number}"));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using HttpResponseMessage response = await api.Http.PutAsync(url, body, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new DemoSeedException($"Örnek veri isteği başarısız: PUT {url} -> {(int)response.StatusCode}\n{await response.Content.ReadAsStringAsync(ct)}");
        }
    }

    // ---- Ortak

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static async Task OrderActionAsync(DemoApi api, Guid orderId, string action, string? reason, CancellationToken ct)
    {
        JsonNode order = (await api.GetAsync($"{Base}/orders/{orderId}", ct))!;
        await api.PostAsync($"{Base}/orders/{orderId}/{action}", new { version = Version(order), reason }, ct);
    }

    private static Guid Id(JsonNode node) => node["id"]!.GetValue<Guid>();

    private static long Version(JsonNode node) => node["version"]!.GetValue<long>();

    private static JsonNode Find(JsonArray items, string field, string value) =>
        items.FirstOrDefault(i => i![field]?.ToString() == value)
        ?? throw new DemoSeedException($"Örnek veri: '{value}' ({field}) yanıtta bulunamadı.");
}
