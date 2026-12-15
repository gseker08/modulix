using System.Text.Json.Nodes;
using Modulix.Api.Jobs;
using Modulix.Infrastructure.Automation;
using static Modulix.Api.Development.Demo.SupportMarketingDemoTools;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Pazarlama modülünün örnek verisi: iletişim izinleri ve konuları, segmentler (kural tabanlı ve elle üyeli), kampanyalar (taslak, onayda,
/// zamanlanmış, duraklatılmış, tamamlanmış, arşivli), hedef kitle ve anlık görüntüler, içerik sürümleri, deneme gönderimleri, çalıştırmalar ve
/// teslimatlar, kampanya yanıtları ve yolculuklar. Hazırlayan satış sorumlusu (can), onaylayan ve gönderen genel müdürdür (ayse): görev
/// ayrılığı kuralı aynı kişinin hem hazırlayıp hem onaylamasına izin vermez. Gönderim "test sağlayıcısı" ile yapılır; ileti hiçbir yere gitmez.
/// </summary>
public sealed partial class MarketingDemoPart : IDemoSeedPart
{
    private const string Api = "/api/marketing";

    private SegmentSpec[] segmentSpecs = Segments;
    private CampaignSpec[] campaignSpecs = Campaigns;
    private (string Campaign, ResponseSpec[] Specs)[] responseSpecs = Responses;
    private JourneySpec[] journeySpecs = Journeys;
    private readonly Dictionary<string, Guid> segments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> campaigns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> contents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> snapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> runs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> parties = new(StringComparer.Ordinal);

    public string Name => "Pazarlama (segmentler, kampanyalar, gönderimler, yanıtlar, yolculuklar)";

    public bool AppliesTo(DemoSeedContext context) => true;

    public string? ModuleKey => "marketing";

    public int Order => 42;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync("marketing.campaign", cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        if (context.Profile == DemoProfiles.Petrochemical)
        {
            segmentSpecs = BoyssSegments;
            campaignSpecs = BoyssCampaigns;
            responseSpecs = BoyssResponses;
            journeySpecs = BoyssJourneys;
        }

        EnsurePublicUrl(context);
        await SetSettingAsync(context.Api, "marketing.provider", "fake", cancellationToken);
        await SetSettingAsync(context.Api, "marketing.frequency.daily-limit", "3", cancellationToken);

        await EnsurePrimaryContactsAsync(context, cancellationToken);
        await SeedCommunicationAsync(context, cancellationToken);
        await SeedSegmentsAsync(context, cancellationToken);
        await SeedCampaignsAsync(context, cancellationToken);
        await SeedRunsAsync(context, cancellationToken);
        await SeedResponsesAsync(context, cancellationToken);
        await SeedJourneysAsync(context, cancellationToken);
    }

    /// <summary>
    /// "Birincil kişi" alıcı kuralı firmanın birincil irtibat kişisini arar. Ana veri kişileri firmaya birincil işaretlemeden bağlar; birincil
    /// kişisi olmayan firmada ilk irtibat kişisi CRM ucundan birincil yapılır (CRM bölümü zaten işaretlediyse dokunulmaz).
    /// </summary>
    private static async Task EnsurePrimaryContactsAsync(DemoSeedContext context, CancellationToken ct)
    {
        JsonArray links = (await context.Api.GetAsync("/api/crm/company-contacts?pageSize=200", ct))!["items"]!.AsArray();
        foreach (IGrouping<Guid, JsonNode?> company in links.GroupBy(l => Id(l, "companyId")))
        {
            if (company.Any(l => l!["isPrimary"]!.GetValue<bool>()))
            {
                continue;
            }

            JsonObject first = company.First()!.DeepClone().AsObject();
            first["isPrimary"] = true;
            await context.Api.PutAsync($"/api/crm/company-contacts/{Id(first)}", first, ct);
        }
    }

    // ---- İletişim izinleri ve konuları (core.Communication*): pazarlama iletisi izinsiz adrese gitmez

    private static async Task SeedCommunicationAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi api = context.Api;
        foreach ((string key, string name) in Topics)
        {
            await api.PutAsync("/api/communication/topics", new { key, name, isActive = true }, ct);
        }

        bool petrochemical = context.Profile == DemoProfiles.Petrochemical;
        string deniedAddress = petrochemical ? BoyssDeniedAddress : DeniedAddress;
        foreach (DemoCompany company in petrochemical ? DemoMasterData.For(context.Tenant.Slug) : DemoMasterData.Acme)
        {
            foreach (DemoPerson person in company.People)
            {
                bool denied = person.Email == deniedAddress;
                await api.PutAsync("/api/communication/preferences", new
                {
                    channel = "Email",
                    address = person.Email,
                    purpose = "Marketing",
                    status = denied ? "Denied" : "Granted",
                    source = "manual",
                    evidenceRef = denied ? "Telefon görüşmesi notu" : "Hizmet sözleşmesi eki: ticari elektronik ileti onay formu",
                    reason = denied ? "Müşteri ticari ileti almak istemediğini bildirdi." : null,
                }, ct);
            }
        }

        // Konu tercihi yalnızca daraltır: kişi pazarlama iznini korur ama anket iletilerini istemez.
        await api.PutAsync("/api/communication/topic-preferences", new { channel = "Email", address = petrochemical ? BoyssSurveyOptOutAddress : SurveyOptOutAddress, topicKey = TopicSurveys, optedOut = true, source = "manual" }, ct);
    }

    // ---- Segmentler

    private async Task SeedSegmentsAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi can = await context.AsAsync("can");
        foreach (SegmentSpec spec in segmentSpecs)
        {
            Guid id = await can.CreateAsync($"{Api}/segments", new
            {
                code = spec.Code,
                name = spec.Name,
                description = spec.Description,
                target = spec.Target,
                kind = spec.Condition is null ? "Static" : "Dynamic",
                purpose = spec.Purpose,
                ownerId = context.User("can").UserId,
                draft = spec.Condition?.ToJsonString(),
            }, ct);
            segments[spec.Code] = id;

            foreach ((string member, bool include, string reason) in spec.Members)
            {
                Guid targetId = spec.Target == "Person"
                    ? await context.Api.RequireRecordAsync("core.person", member, ct)
                    : await PartyAsync(context, member, ct);
                await can.PostAsync($"{Api}/segment-members", new { segmentId = id, targetId, kind = include ? "Include" : "Exclude", reason }, ct);
            }

            if (spec.State != SegmentState.Draft)
            {
                await can.PostAsync($"{Api}/segments/{id}/publish", new { }, ct);
            }

            if (spec.Revision is not null)
            {
                // Kural değişir ve yeniden yayınlanır: ikinci segment sürümü oluşur.
                JsonNode? current = await can.GetAsync($"{Api}/segments/{id}", ct);
                JsonObject body = current!.AsObject().DeepClone().AsObject();
                body["draft"] = spec.Revision.ToJsonString();
                await can.PutAsync($"{Api}/segments/{id}", body, ct);
                await can.PostAsync($"{Api}/segments/{id}/publish", new { }, ct);
            }

            if (spec.State == SegmentState.Archived)
            {
                await can.PostAsync($"{Api}/segments/{id}/archive", new { }, ct);
            }
        }
    }

    // ---- Kampanyalar: hedef kitle, içerik, deneme gönderimi, anlık görüntü

    private async Task SeedCampaignsAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi can = await context.AsAsync("can");
        foreach (CampaignSpec spec in campaignSpecs)
        {
            Guid id = await can.CreateAsync($"{Api}/campaigns", new
            {
                code = spec.Code,
                name = spec.Name,
                description = spec.Description,
                purpose = spec.Purpose,
                target = spec.Target,
                channel = "Email",
                recipientRule = spec.Target == "Company" ? spec.RecipientRule : null,
                startsOn = context.Today.AddDays(spec.StartsInDays).ToString("yyyy-MM-dd"),
                endsOn = context.Today.AddDays(spec.StartsInDays + spec.DurationDays).ToString("yyyy-MM-dd"),
                ownerId = context.User("can").UserId,
                utmSource = "eposta",
                utmMedium = "email",
                utmCampaign = spec.Code,
                budget = spec.Budget,
                actualCost = spec.ActualCost,
                costCurrency = spec.Budget is null ? null : "TRY",
                topic = spec.Topic,
            }, ct);
            campaigns[spec.Code] = id;

            foreach (string segment in spec.Segments)
            {
                await can.PostAsync($"{Api}/campaign-audience", new { campaignId = id, mode = "Include", segmentId = segments[segment] }, ct);
            }

            foreach ((string company, bool include, string reason) in spec.Targets)
            {
                await can.PostAsync($"{Api}/campaign-audience", new { campaignId = id, mode = include ? "Include" : "Exclude", targetId = await PartyAsync(context, company, ct), reason }, ct);
            }

            for (int i = 0; i < spec.Contents.Length; i++)
            {
                (string subject, string body) = spec.Contents[i];
                Guid contentId = await can.CreateAsync($"{Api}/campaign-contents", new { campaignId = id, subject, body }, ct);
                contents[$"{spec.Code}:{i + 1}"] = contentId;
                if (spec.TestSend)
                {
                    await can.PostAsync($"{Api}/campaign-contents/{contentId}/test-send", null, ct);
                }
            }

            if (spec.Segments.Length + spec.Targets.Length > 0 && spec.Stage != RunStage.None)
            {
                await can.PostAsync($"{Api}/campaigns/{id}/audience/preview", null, ct);
                snapshots[spec.Code] = await can.CreateAsync($"{Api}/campaigns/{id}/audience/snapshot", null, ct);
            }

            if (spec.Archive)
            {
                await can.PostAsync($"{Api}/campaigns/{id}/archive", new { }, ct);
            }
        }
    }

    // ---- Çalıştırmalar ve teslimatlar

    private async Task SeedRunsAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi can = await context.AsAsync("can");
        DemoApi ayse = context.Api;
        foreach (CampaignSpec spec in campaignSpecs.Where(c => c.Stage != RunStage.None))
        {
            Guid runId = await can.CreateAsync($"{Api}/campaign-runs", new
            {
                campaignId = campaigns[spec.Code],
                snapshotId = snapshots[spec.Code],
                contentId = contents[$"{spec.Code}:{spec.Contents.Length}"],
                scheduledAt = spec.Stage == RunStage.Scheduled ? context.Now.AddDays(spec.StartsInDays).ToString("O") : null,
                ownerId = context.User("can").UserId,
            }, ct);
            runs[spec.Code] = runId;
            string url = $"{Api}/campaign-runs/{runId}";
            if (spec.Stage == RunStage.Draft)
            {
                continue;
            }

            await can.PostAsync($"{url}/submit", new { }, ct);
            if (spec.Stage == RunStage.PendingApproval)
            {
                continue;
            }

            if (spec.Stage == RunStage.Rejected)
            {
                await ayse.PostAsync($"{url}/reject", new { reason = "Konu satırı kampanya dönemini belirtmiyor; içerik güncellenip yeniden gönderilsin." }, ct);
                continue;
            }

            await ayse.PostAsync($"{url}/approve", new { }, ct);
            if (spec.Stage == RunStage.Scheduled)
            {
                continue;
            }

            await ayse.PostAsync($"{url}/start", new { }, ct);
            switch (spec.Stage)
            {
                case RunStage.Paused:
                    await ayse.PostAsync($"{url}/process?batchSize=1", null, ct);
                    await ayse.PostAsync($"{url}/pause", new { reason = "Sefer takvimi kesinleşene kadar gönderim durduruldu." }, ct);
                    break;

                case RunStage.Cancelled:
                    await ayse.PostAsync($"{url}/process?batchSize=1", null, ct);
                    await ayse.PostAsync($"{url}/cancel", new { reason = "Fiyat listesi değişti; kampanya yeni fiyatlarla yeniden hazırlanacak." }, ct);
                    break;

                case RunStage.CompletedByJob:
                    // Zamanlanmış gönderim işi (marketing.send) çalışan çalıştırmaların kuyruğunu işler; seed'de zamanlayıcı kapalı olduğu için elle koşturulur.
                    ModuleJobRunner jobs = context.Services.GetRequiredService<ModuleJobRunner>();
                    for (int round = 0; round < 10 && Text(await ayse.GetAsync($"{url}/summary", ct), "status") == "Running"; round++)
                    {
                        await jobs.RunTenantAsync("marketing.send", context.Tenant.Id, ct);
                    }

                    break;

                default:
                    for (int round = 0; round < 10 && Text(await ayse.GetAsync($"{url}/summary", ct), "status") == "Running"; round++)
                    {
                        await ayse.PostAsync($"{url}/process?batchSize=50", null, ct);
                    }

                    break;
            }
        }
    }

    // ---- Yanıtlar: kabul edilen iletilere müşterilerden gelen dönüşler

    private async Task SeedResponsesAsync(DemoSeedContext context, CancellationToken ct)
    {
        foreach ((string campaign, ResponseSpec[] specs) in responseSpecs)
        {
            JsonArray accepted = (await context.Api.GetAsync($"{Api}/campaign-runs/{runs[campaign]}/deliveries?status=Accepted&pageSize=50", ct))!["items"]!.AsArray();
            for (int i = 0; i < specs.Length && i < accepted.Count; i++)
            {
                ResponseSpec spec = specs[i];
                DemoApi api = await context.AsAsync(spec.Owner);
                Guid id = await api.CreateAsync($"{Api}/campaign-responses", new { deliveryId = Id(accepted[i]), kind = spec.Kind, note = spec.Note }, ct);
                foreach (string action in spec.Actions)
                {
                    await api.PostAsync($"{Api}/campaign-responses/{id}/{action}", new { reason = action is "close" ? spec.CloseReason : null }, ct);
                }
            }
        }
    }

    // ---- Yolculuklar

    /// <summary>
    /// Yolculuk iletileri kural motorunun aksiyonlarıdır (<c>marketing.journey.send</c>). Olay tetikleyicili kural yeni girişlerde uygulama
    /// çalışırken kendiliğinden işler; seed sırasında olay dağıtıcısı kapalı olduğu için aynı adımlar elle çalıştırılan kurallarla atılır
    /// (aynı adım kimliği ikinci kez ileti göndermez).
    /// </summary>
    private async Task SeedJourneysAsync(DemoSeedContext context, CancellationToken ct)
    {
        DemoApi can = await context.AsAsync("can");
        DemoApi ayse = context.Api;
        Dictionary<string, Guid> journeys = new(StringComparer.Ordinal);
        foreach (JourneySpec spec in journeySpecs)
        {
            Guid id = await can.CreateAsync($"{Api}/journeys", new
            {
                code = spec.Code, name = spec.Name, description = spec.Description, target = "Company", segmentId = segments[spec.Segment],
                reentryPolicy = spec.Reentry, ownerId = context.User("can").UserId,
            }, ct);
            journeys[spec.Code] = id;
            if (spec.State != JourneyState.Draft)
            {
                await ayse.PostAsync($"{Api}/journeys/{id}/publish", new { }, ct);
            }
        }

        // Giriş işi: yayındaki yolculukların segmentindeki hedefleri yolculuğa kaydeder.
        await context.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("marketing.journey-entry", context.Tenant.Id, ct);

        Guid welcome = journeys[WelcomeJourney];
        Guid first = contents[$"{WelcomeCampaign}:1"];
        Guid second = contents[$"{WelcomeCampaign}:2"];
        await RuleAsync(ayse, "Karşılama yolculuğu: girişte hoş geldiniz iletisi", "Yolculuğa giren her firmaya ilk iletiyi gönderir.",
            new JsonObject { ["type"] = "domainEvent", ["eventKey"] = "marketing.journey.entered" }, welcome, [SendStep("hos-geldiniz", first)], ct);
        Guid startRule = await RuleAsync(ayse, "Karşılama yolculuğu: hoş geldiniz iletisini elle gönder", "Yolculuktaki bir firma için ilk iletiyi elle başlatır.",
            new JsonObject { ["type"] = "manual" }, welcome, [SendStep("hos-geldiniz", first)], ct);
        Guid finishRule = await RuleAsync(ayse, "Karşılama yolculuğu: hizmet tanıtımı ve kapanış", "İkinci iletiyi gönderir ve yolculuğu tamamlar.",
            new JsonObject { ["type"] = "manual" }, welcome,
            [SendStep("hizmet-tanitimi", second), new JsonObject { ["id"] = "tamamla", ["action"] = "marketing.journey.complete", ["parameters"] = new JsonObject() }], ct);

        JsonArray enrollments = (await ayse.GetAsync($"{Api}/journey-enrollments?journeyId={welcome}&pageSize=100", ct))!["items"]!.AsArray();
        for (int i = 0; i < enrollments.Count; i++)
        {
            Guid enrollment = Id(enrollments[i]);
            await ayse.PostAsync($"/api/automation/rules/{startRule}/run", new { recordId = enrollment }, ct);
            if (i % 3 == 0)
            {
                await ayse.PostAsync($"/api/automation/rules/{finishRule}/run", new { recordId = enrollment }, ct);
            }
        }

        AutomationRunner runner = context.Services.GetRequiredService<AutomationRunner>();
        for (int round = 0; round < 5; round++)
        {
            await runner.RunTenantAsync(context.Tenant.Id, ct);
        }

        // Yolculukta kalanlardan biri yanıt verir, biri elle çıkarılır.
        JsonArray active = [.. (await ayse.GetAsync($"{Api}/journey-enrollments?journeyId={welcome}&pageSize=100", ct))!["items"]!.AsArray()
            .Where(e => Text(e, "status") == "Active").Select(e => e!.DeepClone())];
        if (active.Count > 0)
        {
            await can.PostAsync($"{Api}/journey-enrollments/{Id(active[0])}/response", new { kind = "Interested" }, ct);
        }

        if (active.Count > 1)
        {
            await can.PostAsync($"{Api}/journey-enrollments/{Id(active[1])}/exit", new { reason = "Müşteri temsilcisi firmayla doğrudan görüşüyor; otomatik iletiler durduruldu." }, ct);
        }

        foreach (JourneySpec spec in journeySpecs.Where(j => j.State == JourneyState.Paused))
        {
            await ayse.PostAsync($"{Api}/journeys/{journeys[spec.Code]}/pause", new { }, ct);
        }
    }

    private static JsonObject SendStep(string id, Guid contentId) => new()
    {
        ["id"] = id, ["action"] = "marketing.journey.send", ["parameters"] = new JsonObject { ["contentId"] = contentId.ToString() },
    };

    /// <summary>Yolculuk kaydı (<c>marketing.journey-enrollment</c>) üzerinde, verilen yolculukla sınırlı bir kural oluşturur ve yayınlar.</summary>
    private static async Task<Guid> RuleAsync(DemoApi api, string name, string description, JsonObject trigger, Guid journeyId, JsonObject[] actions, CancellationToken ct)
    {
        JsonObject definition = new()
        {
            ["trigger"] = trigger,
            ["condition"] = new JsonObject
            {
                ["type"] = "leaf", ["field"] = "marketing.journey-enrollment.journeyId", ["operator"] = "eq", ["values"] = new JsonArray(journeyId.ToString()),
            },
            ["actions"] = new JsonArray([.. actions]),
        };
        JsonNode? created = await api.PostAsync("/api/automation/rules", new JsonObject
        {
            ["moduleKey"] = "marketing", ["entityKey"] = "marketing.journey-enrollment", ["name"] = name, ["description"] = description,
            ["priority"] = 100, ["stopProcessing"] = false, ["definition"] = definition,
        }, ct);
        Guid ruleId = Id(created!["rule"]);
        await api.PostAsync($"/api/automation/rules/{ruleId}/publish", new { activate = true, expectedVersion = (long?)null }, ct);
        return ruleId;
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
