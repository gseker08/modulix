using System.Data.Common;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Api.Development.Demo.Volume;

/// <summary>
/// Şeker Lojistik'te öteki bölümlerin hiç kayıt yazmadığı tablolara gerçek uçlardan birkaç başlangıç kaydı yazar (rakip, indirim
/// listesi, mükerrer kuralı, aday atama kuralı, satış sırası, satış belgesi, hızlı kampanya, pozisyon, e-posta/belge şablonu,
/// imza, ekip rolü, sistem duyurusu…). Hacim bölümü (<see cref="VolumeDemoPart"/>) bu kayıtları kalıp alıp çoğaltır. Her adım
/// yalnızca tablosu boşsa çalışır; bir adımın hatası ötekileri durdurmaz, günlüğe yazılır.
/// </summary>
public sealed class VolumeStartersDemoPart : IDemoSeedPart
{
    private const string Record = "/api/records";

    public string Name => "Hacim başlangıç kayıtları (boş tablolar)";

    public string? ModuleKey => null;

    public int Order => 95;

    public bool AppliesTo(DemoSeedContext context) => new VolumeDemoPart().AppliesTo(context);

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) => Task.FromResult(false);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        Run run = new(context, cancellationToken, await CountsAsync(context, cancellationToken));
        await run.StepAsync("crm.Competitors", CompetitorsAsync);
        await run.StepAsync("crm.DiscountLists", DiscountListsAsync);
        await run.StepAsync("crm.DuplicateRules", DuplicateRulesAsync);
        await run.StepAsync("crm.LeadAssignmentRules", LeadAssignmentAsync);
        await run.StepAsync("crm.OpportunityLines", OpportunityLinesAsync);
        await run.StepAsync("crm.ProductRelationships", ProductRelationshipsAsync);
        await run.StepAsync("crm.SalesDocuments", SalesDocumentsAsync);
        await run.StepAsync("crm.SalesSequences", SalesSequencesAsync);
        await run.StepAsync("crm.QuickCampaigns", QuickCampaignsAsync);
        await run.StepAsync("marketing.CampaignActivities", CampaignPlanningAsync);
        await run.StepAsync("core.Positions", PositionsAsync);
        await run.StepAsync("core.MembershipManagers", ManagersAsync);
        await run.StepAsync("core.EmailTemplates", EmailTemplatesAsync);
        await run.StepAsync("core.EmailTemplateAttachments", TemplateAttachmentsAsync);
        await run.StepAsync("core.DocumentTemplates", DocumentTemplatesAsync);
        await run.StepAsync("core.EmailSignatures", SignaturesAsync);
        await run.StepAsync("core.TeamRoles", TeamRolesAsync);
        await run.StepAsync("core.RecordShares", RecordSharesAsync);
        await run.StepAsync("crm.SalesSequenceEnrollments", EnrollmentsAsync);
        await run.StepAsync("crm.BulkDeleteJobs", BulkDeletesAsync);
        await run.StepAsync("core.InboundMailboxes", MailboxesAsync);
        await run.StepAsync("core.WebhookDeliveries", WebhookTestsAsync);
        await run.StepAsync("core.SystemAnnouncementReads", AnnouncementsAsync);
    }

    private static async Task CompetitorsAsync(Run run)
    {
        (string Name, string City, string Strengths, string Weaknesses)[] rows =
        [
            ("Hızır Nakliyat A.Ş.", "İstanbul", "Geniş öz mal filo, yaygın şube ağı", "Antrepo hizmeti yok; fiyatlar yüksek"),
            ("Kuzey Hat Lojistik Ltd. Şti.", "Samsun", "Karadeniz hattında güçlü taşeron ağı", "Yurt dışı taşıma deneyimi sınırlı"),
            ("Marmara Antrepo ve Depolama A.Ş.", "Kocaeli", "Limana yakın gümrüklü antrepo", "Taşıma hizmetini dışarıdan alıyor"),
        ];
        foreach ((string name, string city, string strengths, string weaknesses) in rows)
        {
            await run.Api.CreateRecordAsync("crm.competitor", new JsonObject
            {
                ["name"] = name,
                ["city"] = city,
                ["country"] = "Türkiye",
                ["website"] = $"https://www.{DemoFilesSlug(name)}.example",
                ["strengths"] = strengths,
                ["weaknesses"] = weaknesses,
            }, run.Ct);
        }
    }

    private static async Task DiscountListsAsync(Run run)
    {
        Guid percent = await run.Api.CreateRecordAsync("crm.discount-list", new JsonObject { ["name"] = "Palet adedine göre hacim indirimi", ["kind"] = "Percent" }, run.Ct);
        (decimal Begin, decimal? End, decimal Value)[] ranges = [(10m, 49.99m, 3m), (50m, 199.99m, 5m), (200m, null, 8m)];
        foreach ((decimal begin, decimal? end, decimal value) in ranges)
        {
            await run.Api.CreateRecordAsync("crm.discount-list-range", new JsonObject
            {
                ["discountListId"] = percent.ToString(),
                ["beginQuantity"] = begin,
                ["endQuantity"] = end,
                ["value"] = value,
            }, run.Ct);
        }

        Guid amount = await run.Api.CreateRecordAsync(
            "crm.discount-list", new JsonObject { ["name"] = "Sefer adedine göre tutar indirimi", ["kind"] = "Amount", ["currency"] = "TRY" }, run.Ct);
        await run.Api.CreateRecordAsync("crm.discount-list-range", new JsonObject
        {
            ["discountListId"] = amount.ToString(),
            ["beginQuantity"] = 5m,
            ["value"] = 250m,
        }, run.Ct);
    }

    private static async Task DuplicateRulesAsync(Run run)
    {
        (string Name, string Entity, string Field)[] rules = [("Aynı e-posta (kişi)", "contact", "email"), ("Aynı ad (firma)", "company", "name")];
        foreach ((string name, string entity, string field) in rules)
        {
            Guid rule = await run.Api.CreateRecordAsync("crm.duplicate-rule", new JsonObject { ["name"] = name, ["entityType"] = entity }, run.Ct);
            await run.Api.CreateRecordAsync("crm.duplicate-rule-condition", new JsonObject { ["ruleId"] = rule.ToString(), ["field"] = field, ["mode"] = "Exact" }, run.Ct);
            JsonNode? current = await run.Api.GetAsync($"{Record}/crm.duplicate-rule/{rule}", run.Ct);
            await run.Api.PostAsync($"/api/crm/duplicate-rules/{rule}/publish", new { version = current!["version"]!.GetValue<long>() }, run.Ct);
        }

        await run.Api.PostAsync("/api/crm/duplicate-scans", new { entityType = "contact" }, run.Ct);
        await run.Api.PostAsync("/api/crm/duplicate-scans", new { entityType = "company" }, run.Ct);
    }

    private static async Task LeadAssignmentAsync(Run run)
    {
        JsonArray teams = (await run.Api.GetAsync("/api/teams", run.Ct))!.AsArray();
        (string Name, string? City, string Distribution)[] rules = [("İstanbul adayları", "İstanbul", "RoundRobin"), ("Öteki iller", null, "RoundRobin")];
        for (int i = 0; i < rules.Length; i++)
        {
            Guid rule = await run.Api.CreateRecordAsync("crm.lead-assignment-rule", new JsonObject
            {
                ["name"] = rules[i].Name,
                ["city"] = rules[i].City,
                ["distribution"] = rules[i].Distribution,
                ["position"] = i,
            }, run.Ct);
            await run.Api.CreateRecordAsync("crm.lead-assignment-rule-member", new JsonObject
            {
                ["ruleId"] = rule.ToString(),
                ["userId"] = run.Context.UserOrAdmin("can").UserId.ToString(),
                ["position"] = 0,
            }, run.Ct);
            // Her ekip havuza eklenemez (departmanın varsayılan ekibi gibi); eklenebilen ilk ekip alınır.
            foreach (JsonNode? team in teams)
            {
                try
                {
                    await run.Api.CreateRecordAsync("crm.lead-assignment-rule-team", new JsonObject
                    {
                        ["ruleId"] = rule.ToString(),
                        ["teamId"] = team!["id"]!.GetValue<string>(),
                        ["position"] = 0,
                    }, run.Ct);
                    break;
                }
                catch (DemoSeedException)
                {
                    // Sıradaki ekip denenir.
                }
            }
        }
    }

    private static async Task OpportunityLinesAsync(Run run)
    {
        JsonArray products = await run.ListAsync("crm.product", 5);
        JsonArray opportunities = await run.ListAsync("crm.opportunity", 100);
        int written = 0;
        foreach (JsonNode? opportunity in opportunities)
        {
            if (written >= 6 || opportunity!["values"]?["status"]?.GetValue<string>() is not ("Open" or null))
            {
                continue;
            }

            try
            {
                await run.Api.CreateRecordAsync("crm.opportunity-line", new JsonObject
                {
                    ["opportunityId"] = opportunity["id"]!.GetValue<string>(),
                    ["productId"] = products[written % products.Count]!["id"]!.GetValue<string>(),
                    ["quantity"] = 2 + written,
                    ["unitPrice"] = 1500m + (written * 250m),
                }, run.Ct);
                written++;
            }
            catch (DemoSeedException) when (written > 0)
            {
                // Kapanmış fırsat satır kabul etmez; sıradaki denenir.
            }
        }
    }

    private static async Task ProductRelationshipsAsync(Run run)
    {
        JsonArray products = await run.ListAsync("crm.product", 6);
        string[] types = ["CrossSell", "UpSell", "Accessory", "Substitute"];
        for (int i = 0; i + 1 < products.Count && i < types.Length; i++)
        {
            await run.Api.CreateRecordAsync("crm.product-relationship", new JsonObject
            {
                ["productId"] = products[i]!["id"]!.GetValue<string>(),
                ["relatedProductId"] = products[i + 1]!["id"]!.GetValue<string>(),
                ["type"] = types[i],
                ["direction"] = i % 2 == 0 ? "TwoWay" : "OneWay",
            }, run.Ct);
        }
    }

    private static async Task SalesDocumentsAsync(Run run)
    {
        JsonArray products = await run.ListAsync("crm.product", 3);
        JsonArray competitors = await run.ListAsync("crm.competitor", 3);
        (string Name, string Type)[] rows =
        [
            ("Kurumsal tanıtım broşürü", "Brochure"), ("2026 karayolu taşıma fiyat föyü", "PriceSheet"), ("Antrepo hizmetleri sunumu", "Presentation"),
            ("Rakip karşılaştırma tablosu", "CompetitorComparison"),
        ];
        for (int i = 0; i < rows.Length; i++)
        {
            Guid document = await run.Api.CreateRecordAsync("crm.sales-document", new JsonObject { ["name"] = rows[i].Name, ["documentType"] = rows[i].Type }, run.Ct);
            bool competitor = rows[i].Type == "CompetitorComparison" && competitors.Count > 0;
            JsonArray targets = competitor ? competitors : products;
            if (targets.Count > 0)
            {
                await run.Api.CreateRecordAsync("crm.sales-document-link", new JsonObject
                {
                    ["salesDocumentId"] = document.ToString(),
                    ["linkType"] = competitor ? "Competitor" : "Product",
                    ["targetId"] = targets[i % targets.Count]!["id"]!.GetValue<string>(),
                }, run.Ct);
            }
        }
    }

    private static async Task SalesSequencesAsync(Run run)
    {
        (string Name, string Target, (string Title, string Kind, int Wait)[] Steps)[] rows =
        [
            ("Yeni aday karşılama", "lead", [("İlk arama", "call", 0), ("Tanıtım e-postası", "email", 2), ("Takip görevi", "task", 5)]),
            ("Teklif sonrası takip", "opportunity", [("Teklif alındı mı araması", "call", 1), ("Karar toplantısı hazırlığı", "task", 4)]),
        ];
        foreach ((string name, string target, (string Title, string Kind, int Wait)[] steps) in rows)
        {
            Guid sequence = await run.Api.CreateRecordAsync("crm.sales-sequence", new JsonObject { ["name"] = name, ["targetType"] = target }, run.Ct);
            foreach ((string title, string kind, int wait) in steps)
            {
                await run.Api.CreateRecordAsync("crm.sales-sequence-step", new JsonObject
                {
                    ["sequenceId"] = sequence.ToString(),
                    ["title"] = title,
                    ["kind"] = kind,
                    ["waitDays"] = wait,
                }, run.Ct);
            }
        }
    }

    private static async Task QuickCampaignsAsync(Run run)
    {
        JsonArray companies = await run.ListAsync("crm.company", 4);
        await run.Api.PostAsync("/api/crm/quick-campaigns", new
        {
            name = "Yıl sonu teşekkür araması",
            type = "call",
            ownerMode = "me",
            subject = "Yıl sonu teşekkür araması",
            targetType = "company",
            targetIds = companies.Select(c => c!["id"]!.GetValue<Guid>()).ToArray(),
        }, run.Ct);
    }

    private static async Task CampaignPlanningAsync(Run run)
    {
        JsonArray campaigns = await run.ListAsync("marketing.campaign", 100);
        JsonNode? campaign = campaigns.FirstOrDefault(c => c!["values"]?["status"]?.GetValue<string>() != "Archived");
        if (campaign is null)
        {
            return;
        }

        string id = campaign["id"]!.GetValue<string>();
        foreach ((string subject, string channel) in new[] { ("Fuar standı hazırlığı", "Other"), ("Müşteri ziyaret turu", "Appointment") })
        {
            await run.Api.CreateRecordAsync("marketing.campaign-activity", new JsonObject { ["campaignId"] = id, ["subject"] = subject, ["channel"] = channel }, run.Ct);
        }

        foreach (string subject in new[] { "Davetiye listesini hazırla", "Broşür baskısını onayla" })
        {
            await run.Api.CreateRecordAsync("marketing.campaign-task", new JsonObject { ["campaignId"] = id, ["subject"] = subject }, run.Ct);
        }
    }

    private static async Task PositionsAsync(Run run)
    {
        async Task<Guid> CreateAsync(string name, Guid? parent)
        {
            JsonNode? created = await run.Api.PostAsync("/api/positions", new { name, parentPositionId = parent, isActive = true, version = 0 }, run.Ct);
            return created!["id"]!.GetValue<Guid>();
        }

        Guid top = await CreateAsync("Genel Müdür", null);
        Guid sales = await CreateAsync("Satış Müdürü", top);
        Guid operations = await CreateAsync("Operasyon Müdürü", top);
        Guid finance = await CreateAsync("Mali İşler Müdürü", top);
        await CreateAsync("Satış Temsilcisi", sales);
        await CreateAsync("Sevkiyat Planlama Uzmanı", operations);

        (string User, Guid Position)[] members = [("ayse", top), ("can", sales), ("burak", operations), ("deniz", finance)];
        foreach ((string user, Guid position) in members)
        {
            await run.Api.PutAsync($"/api/users/{run.Context.UserOrAdmin(user).MembershipId}/position", new { positionId = position }, run.Ct);
        }
    }

    private static async Task ManagersAsync(Run run)
    {
        Guid manager = run.Context.Users[0].MembershipId;
        foreach (DemoUser user in run.Context.Users.Skip(1))
        {
            await run.Api.PutAsync($"/api/users/{user.MembershipId}/manager", new { managerMembershipId = manager }, run.Ct);
        }
    }

    private static async Task EmailTemplatesAsync(Run run)
    {
        (string Name, string? Entity, string Usage, string Subject, string Body)[] rows =
        [
            ("Teklif takip e-postası", "crm.quote", "Teklif", "Teklifimiz hakkında", "<p>Merhaba,</p><p>Gönderdiğimiz teklifle ilgili sorularınızı yanıtlamaktan memnuniyet duyarız.</p>"),
            ("Tanışma e-postası", "crm.lead", "Müşteri adayı", "Şeker Lojistik ile tanışın", "<p>Merhaba,</p><p>Taşıma ve depolama ihtiyaçlarınız için kısa bir görüşme planlayalım.</p>"),
            ("Genel bilgilendirme", null, "Genel", "Bilgilendirme", "<p>Merhaba,</p><p>Bilginize sunarız.</p>"),
        ];
        foreach ((string name, string? entity, string usage, string subject, string body) in rows)
        {
            await run.Api.PostAsync("/api/templates", new
            {
                name,
                entityKey = entity,
                usageLabel = usage,
                scope = "Organization",
                status = "Active",
                texts = new[] { new { language = "tr", subject, bodyHtml = body } },
            }, run.Ct);
        }
    }

    /// <summary>Var olan e-posta şablonlarına küçük bir metin eki yükler (dosya gerçekten depoya yazılır).</summary>
    private static async Task TemplateAttachmentsAsync(Run run)
    {
        byte[] content = System.Text.Encoding.UTF8.GetBytes("Şeker Lojistik\nGenel taşıma ve depolama koşulları (örnek belge).\n");
        foreach (JsonNode? template in (await run.Api.GetAsync("/api/templates", run.Ct))!.AsArray().Take(5))
        {
            await run.Api.UploadAsync(
                $"/api/templates/{template!["id"]!.GetValue<Guid>()}/attachments", "genel-kosullar.txt", "text/plain", content,
                new Dictionary<string, string> { ["version"] = template["version"]!.GetValue<long>().ToString(System.Globalization.CultureInfo.InvariantCulture) },
                ct: run.Ct);
        }
    }

    private static async Task DocumentTemplatesAsync(Run run)
    {
        (string Name, string Entity, string Body)[] rows =
        [
            ("Teklif kapak yazısı", "crm.quote", "<p>Sayın yetkili,</p><p>Talebiniz üzerine hazırladığımız teklif ektedir.</p>"),
            ("Teklif teşekkür yazısı", "crm.quote", "<p>Sayın yetkili,</p><p>Teklifimizi değerlendirdiğiniz için teşekkür ederiz.</p>"),
        ];
        foreach ((string name, string entity, string body) in rows)
        {
            await run.Api.PostAsync("/api/templates/documents", new
            {
                name,
                entityKey = entity,
                scope = "Organization",
                status = "Active",
                texts = new[] { new { language = "tr", headerText = "Şeker Lojistik", footerText = "www.sekerlojistik.example", bodyHtml = body } },
            }, run.Ct);
        }
    }

    private static async Task SignaturesAsync(Run run)
    {
        await run.Api.PutAsync("/api/templates/signatures/organization", new { name = "Kurumsal imza", bodyHtml = "<p>Şeker Lojistik ve Depolama Hizmetleri A.Ş.</p>" }, run.Ct);
        foreach (DemoUser user in run.Context.Users)
        {
            DemoApi api = await run.Context.AsAsync(user.Key);
            await api.PostAsync("/api/templates/signatures/mine", new { name = "Kişisel imza", bodyHtml = $"<p>{user.DisplayName}<br>{user.JobTitle}</p>", isDefault = true }, run.Ct);
        }
    }

    /// <summary>Ekibe atanabilen, işlem başına kapsam istisnası olan bir rol kurar ve elle kurulmuş ekiplere atar.</summary>
    private static async Task TeamRolesAsync(Run run)
    {
        JsonNode? role = await run.Api.PostAsync("/api/roles", new
        {
            name = "Ekip rolü (firma ve kişi okuma)",
            permissions = new[] { "crm.companies.read", "crm.contacts.read" },
            scope = 2,
            assignLevel = 7,
            operationScopes = new[]
            {
                new { entityKey = "crm.company", operation = "update", scope = 3 },
                new { entityKey = "crm.contact", operation = "update", scope = 3 },
            },
        }, run.Ct);
        Guid roleId = role!["id"]!.GetValue<Guid>();

        // Departmanın varsayılan ekibine rol atanamaz; atanabilen ekipler denenerek bulunur.
        JsonArray teams = (await run.Api.GetAsync("/api/teams", run.Ct))!.AsArray();
        int assigned = 0;
        foreach (JsonNode? team in teams)
        {
            try
            {
                await run.Api.PutAsync($"/api/teams/{team!["id"]!.GetValue<Guid>()}/roles", new { roleIds = new[] { roleId } }, run.Ct);
                assigned++;
            }
            catch (DemoSeedException)
            {
                // Sıradaki ekip denenir.
            }

            if (assigned >= 4)
            {
                return;
            }
        }
    }

    private static async Task RecordSharesAsync(Run run)
    {
        JsonArray companies = await run.ListAsync("crm.company", 4);
        DemoUser[] targets = [.. run.Context.Users.Skip(1).Take(2)];
        foreach (JsonNode? company in companies)
        {
            foreach (DemoUser target in targets)
            {
                // targetKind 1: kullanıcı; rights 1: okuma.
                await run.Api.PutAsync($"/api/crm/companies/{company!["id"]!.GetValue<Guid>()}/shares", new { targetKind = 1, targetId = target.UserId, rights = 1 }, run.Ct);
            }
        }
    }

    private static async Task EnrollmentsAsync(Run run)
    {
        JsonArray sequences = await run.ListAsync("crm.sales-sequence", 100);
        JsonNode? sequence = sequences.FirstOrDefault(q => q!["values"]!["targetType"]!.GetValue<string>() == "lead");
        if (sequence is null)
        {
            return;
        }

        Guid id = sequence["id"]!.GetValue<Guid>();
        if (sequence["values"]!["status"]!.GetValue<string>() != "Active")
        {
            await run.Api.UpdateRecordAsync("crm.sales-sequence", id, new JsonObject { ["status"] = "Active" }, run.Ct);
        }

        int enrolled = 0;
        foreach (JsonNode? lead in await run.ListAsync("crm.lead", 30))
        {
            try
            {
                await run.Api.PostAsync("/api/crm/sequence-enrollments", new { sequenceId = id, leadId = lead!["id"]!.GetValue<Guid>() }, run.Ct);
                enrolled++;
            }
            catch (DemoSeedException) when (enrolled > 0)
            {
                // Dönüştürülmüş ya da kapanmış aday sıraya alınamaz; sıradaki denenir.
            }

            if (enrolled >= 4)
            {
                return;
            }
        }
    }

    /// <summary>Zamanlanmış bir toplu silme işi (iki yıldan eski aktiviteler); çalıştırılmaz, yalnızca tanım olarak durur.</summary>
    private static async Task BulkDeletesAsync(Run run)
    {
        JsonNode? preview = await run.Api.PostAsync("/api/crm/bulk-deletes/preview", new { entityType = "activity", criteria = (string?)null, ageMonths = 24 }, run.Ct);
        await run.Api.PostAsync("/api/crm/bulk-deletes", new
        {
            name = "İki yıldan eski aktiviteler",
            entityType = "activity",
            criteria = preview!["criteria"]?.GetValue<string>(),
            ageMonths = 24,
            maxPerRun = 200,
            confirmedCount = 200, // zamanlı işte onay, çalışma başına sınırın yazılmasıdır
            criteriaHash = preview["criteriaHash"]!.GetValue<string>(),
            notifyOwner = false,
            mode = "Scheduled",
            recurrence = "Monthly",
            firstRunAt = run.Context.Now.AddDays(30),
        }, run.Ct);
    }

    private static async Task MailboxesAsync(Run run)
    {
        JsonNode? targets = await run.Api.GetAsync("/api/email/mailboxes/targets", run.Ct);
        string? target = targets?.AsArray().FirstOrDefault()?["key"]?.GetValue<string>();
        if (target is null)
        {
            return;
        }

        await run.Api.PostAsync("/api/email/mailboxes", new
        {
            name = "Destek posta kutusu",
            address = $"destek@{run.Context.Domain}.demo",
            imapHost = "imap.sekerlojistik.example",
            imapPort = 993,
            security = "Ssl",
            userName = $"destek@{run.Context.Domain}.demo",
            password = "Ornek.Sifre1",
            targetKey = target,
            responsibleMembershipId = run.Context.UserOrAdmin("elif").MembershipId,
            version = 0,
        }, run.Ct);
    }

    private static async Task WebhookTestsAsync(Run run)
    {
        JsonArray endpoints = (await run.Api.GetAsync("/api/webhooks", run.Ct))!.AsArray();
        foreach (JsonNode? endpoint in endpoints.Take(2))
        {
            await run.Api.PostAsync($"/api/webhooks/{endpoint!["id"]!.GetValue<Guid>()}/test", new { }, run.Ct);
        }
    }

    private static async Task AnnouncementsAsync(Run run)
    {
        DemoApi platform = await run.Context.PlatformAsync();
        (string Title, string Body)[] rows =
        [
            ("Planlı bakım çalışması", "Cumartesi 02.00 – 04.00 arasında planlı bakım yapılacaktır; bu sürede kısa kesintiler olabilir."),
            ("Yeni sürüm: liste ekranlarında kişisel görünümler", "Liste ekranlarında sütun seçiminizi ve süzgeçlerinizi görünüm olarak kaydedebilirsiniz."),
        ];
        foreach ((string title, string body) in rows)
        {
            JsonNode? created = await platform.PostAsync("/api/platform/system-announcements", new
            {
                title,
                body,
                kind = 1,
                targetKind = 2,
                moduleKey = (string?)null,
                targetTenantIds = new[] { run.Context.Tenant.Id },
                audience = 1,
            }, run.Ct);
            Guid id = created!["id"]!.GetValue<Guid>();
            await platform.PostAsync($"/api/platform/system-announcements/{id}/publish", new { version = created["version"]!.GetValue<long>() }, run.Ct);
            foreach (DemoUser user in run.Context.Users)
            {
                DemoApi api = await run.Context.AsAsync(user.Key);
                await api.PostAsync($"/api/system-announcements/{id}/read", new { }, run.Ct);
            }
        }
    }

    private static string DemoFilesSlug(string name) =>
        new([.. name.ToLowerInvariant().Replace('ı', 'i').Replace('ş', 's').Replace('ğ', 'g').Replace('ü', 'u').Replace('ö', 'o').Replace('ç', 'c').Where(char.IsAsciiLetter)]);

    /// <summary>Firmanın boş olmayan tabloları ("şema.tablo" → satır sayısı).</summary>
    internal static async Task<Dictionary<string, int>> CountsAsync(DemoSeedContext context, CancellationToken ct)
    {
        using IServiceScope scope = context.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = new TenantContext(context.Tenant.Id, Guid.Empty, Guid.Empty);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.Database.OpenConnectionAsync(ct);
        DbConnection connection = db.Database.GetDbConnection();

        List<string> names = [];
        await VolumeSchema.ReadAsync(connection, """
            SELECT s.name + '.' + t.name
            FROM sys.tables t
            JOIN sys.schemas s ON s.schema_id = t.schema_id
            JOIN sys.columns c ON c.object_id = t.object_id AND c.name = 'TenantId'
            """, reader => names.Add(reader.GetString(0)), ct);

        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            string[] parts = name.Split('.');
            await VolumeSchema.ReadAsync(
                connection, $"SELECT COUNT(*) FROM [{parts[0]}].[{parts[1]}] WHERE TenantId = '{context.Tenant.Id}'", reader => counts[name] = reader.GetInt32(0), ct);
        }

        return counts;
    }

    private sealed class Run(DemoSeedContext context, CancellationToken ct, Dictionary<string, int> counts)
    {
        public DemoSeedContext Context => context;

        public DemoApi Api => context.Api;

        public CancellationToken Ct => ct;

        /// <summary>Adımı, adını verdiği tablo boşsa çalıştırır.</summary>
        public async Task StepAsync(string table, Func<Run, Task> step)
        {
            if (counts.GetValueOrDefault(table) > 0)
            {
                return;
            }

            try
            {
                await step(this);
            }
            catch (DemoSeedException error)
            {
                Console.WriteLine($"    {table}: başlangıç kaydı yazılamadı ({string.Join(' ', error.Message.Split('\n').Select(l => l.Trim()))[..Math.Min(error.Message.Length, 420)]})");
            }
        }

        public async Task<JsonArray> ListAsync(string entityKey, int take) =>
            (await Api.GetAsync($"{Record}/{entityKey}?pageSize={take}", ct))!["items"]!.AsArray();
    }
}
