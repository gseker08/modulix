using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Tenancy;
using Modulix.Core.Automation;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Infrastructure.Automation;
using Modulix.Infrastructure.Events;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Hr.Automation;
using Modulix.Shared.Auth;
using Modulix.Shared.Automation;
using Modulix.Shared.Hr;
using Modulix.Shared.Notifications;
using Modulix.Shared.Records;
using static Modulix.Modules.Hr.HrModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0042 bölüm 18 ve 28: İK otomasyonu. Mutlu yol (görev atanınca sorumluya bildirim, son güne bir gün kala hatırlatma, çalışan ayrılınca işten çıkış
/// süreci, blog yazısı onaya gelince seçilen yönetene ve karar verilince yazara bildirim), doğrulama (bütün şablonlar gerçek yayın doğrulamasından geçer; açık süreç varken ikinci süreç açılmaz), tenant izolasyonu (kural yalnızca
/// kendi firmasında çalışır) ve yetki (süreç yönetimi izni olmayan şablonu kullanamaz). Gerçek veritabanı, olay dağıtımı ve kural çalıştırıcısıyla.
/// </summary>
public class HrAutomationTests(CrmAutomationFixture fixture) : IClassFixture<CrmAutomationFixture>
{
    private const string Employees = "/api/records/hr.employee";
    private const string People = "/api/records/core.person";
    private const string Templates = "/api/records/hr.checklist-template";
    private const string Items = "/api/records/hr.checklist-template-item";
    private const string Checklists = "/api/records/hr.employee-checklist";

    /// <summary>Tenant'ın bugünü (varsayılan saat dilimi İstanbul; tarih taraması tenant gününe göre çalışır, UTC gününe göre değil).</summary>
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(fixture.Time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Every_hr_template_passes_real_publish_validation()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        var listed = (await admin.GetFromJsonAsync<List<AutomationTemplateDto>>("/api/automation/templates"))!.Where(t => t.ModuleKey == "hr").ToList();
        Assert.Equal(HrAutomationTemplates.All.Select(t => t.Key), listed.Select(t => t.Key));
        Assert.All(listed, t => Assert.True(t.Available, string.Join(";", t.Issues.Select(i => i.Message))));

        foreach (var template in HrAutomationTemplates.All)
        {
            var rule = await UseAsync(admin, template.Key);
            if (template.ToComplete.Count > 0)
            {
                // Alıcısı kayıtta olmayan şablon (blog onayı): firma taslakta alıcıyı seçer.
                await ChooseRecipientAsync(admin, rule, s.Admin.Id);
            }

            var publish = await admin.PostAsJsonAsync($"/api/automation/rules/{rule}/publish", new PublishAutomationRuleRequest(false, null));
            Assert.True(publish.StatusCode == HttpStatusCode.OK, $"{template.Key}: {await publish.Content.ReadAsStringAsync()}");
        }
    }

    [Fact]
    public async Task Assigned_tasks_notify_their_assignee_and_remind_a_day_before_the_due_date_only_in_their_own_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var admin = await LoginAsync(a.Admin);
        using var staff = await LoginAsync(a.Staff);
        using var staffB = await LoginAsync(b.Staff);
        await PublishAsync(admin, HrAutomationTemplates.TaskAssigned);
        await PublishAsync(admin, HrAutomationTemplates.TaskDueTomorrow);

        // Çalışana yarın son günü olan bir görev, İK'ya (sorumlusuz) bir görev.
        var template = await TemplateAsync(admin, "onboarding", ("Hoş geldin eğitimi", "employee", 1), ("Bilgisayarı hazırla", "hr", 0));
        await StartAsync(admin, a.StaffEmployee, template, Today);
        await DeliverAndRunAsync(a.TenantId);

        var inbox = (await staff.GetFromJsonAsync<NotificationPageDto>("/api/notifications"))!.Items.Select(n => n.Title).ToList();
        Assert.Contains($"Yeni görev: Hoş geldin eğitimi (son gün {Today.AddDays(1).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)})", inbox);
        Assert.Contains("Yarın son gün: Hoş geldin eğitimi", inbox);
        Assert.Equal(2, inbox.Count); // İK görevi sorumlusuz: kimseye bildirim gitmez

        // Yeniden tarama ikinci hatırlatma yazmaz; B firmasında kural yok, bildirim yok.
        await DeliverAndRunAsync(a.TenantId);
        Assert.Equal(2, (await staff.GetFromJsonAsync<NotificationPageDto>("/api/notifications"))!.Items.Count);
        await DeliverAndRunAsync(b.TenantId);
        Assert.Empty((await staffB.GetFromJsonAsync<NotificationPageDto>("/api/notifications"))!.Items);
    }

    [Fact]
    public async Task Blog_review_notifies_the_chosen_reviewer_and_the_author_only_when_they_can_see_the_post_and_only_in_their_own_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var admin = await LoginAsync(a.Admin);
        var author = await fixture.Factory.CreateUserAsync(a.Tenant);
        var bystander = await fixture.Factory.CreateUserAsync(a.Tenant);
        await fixture.Factory.CreateRoleAsync(a.TenantId, [BlogRead, BlogWrite], Scope.Own, author, bystander);
        using var writer = await LoginAsync(author);
        using var other = await LoginAsync(bystander);

        // Onay bildirimi alıcısı taslakta seçilmeden yayınlanamaz; yöneten seçilir.
        var review = await UseAsync(admin, HrAutomationTemplates.BlogAwaitingReview);
        var early = await admin.PostAsJsonAsync($"/api/automation/rules/{review}/publish", new PublishAutomationRuleRequest(true, null));
        Assert.False(early.IsSuccessStatusCode, await early.Content.ReadAsStringAsync());
        await ChooseRecipientAsync(admin, review, a.Admin.Id);
        Assert.True((await admin.PostAsJsonAsync($"/api/automation/rules/{review}/publish", new PublishAutomationRuleRequest(true, null))).IsSuccessStatusCode);
        await PublishAsync(admin, HrAutomationTemplates.BlogReturned);
        await PublishAsync(admin, HrAutomationTemplates.BlogPublished);

        // Yetki: yazıyı göremeyen kişi alıcı seçilirse bildirim gönderilmez (ikinci kural, çalışan alıcı).
        var blind = await UseAsync(admin, HrAutomationTemplates.BlogAwaitingReview);
        await ChooseRecipientAsync(admin, blind, bystander.Id);
        Assert.True((await admin.PostAsJsonAsync($"/api/automation/rules/{blind}/publish", new PublishAutomationRuleRequest(true, null))).IsSuccessStatusCode);

        var post = await PostAsync(writer, "/api/records/hr.blog-post", new JsonObject { ["title"] = "Bahar şenliği", ["body"] = "Metin" });
        post = await BlogActAsync(writer, post, "submit");
        await DeliverAndRunAsync(a.TenantId);
        await AssertInboxContainsAsync(admin, admin, "Onay bekleyen blog yazısı: Bahar şenliği");
        Assert.Empty(await InboxAsync(other));

        post = await BlogActAsync(admin, post, "return", "Fotoğraf ekleyin.");
        await DeliverAndRunAsync(a.TenantId);
        Assert.Equal(["Yazınız düzeltme için geri çevrildi: Bahar şenliği"], await InboxAsync(writer));

        post = await BlogActAsync(writer, await GetAsync(writer, $"/api/records/hr.blog-post/{post.Id}"), "submit");
        await BlogActAsync(admin, post, "publish");
        await DeliverAndRunAsync(a.TenantId);
        await AssertInboxContainsAsync(writer, admin, "Yazınız yayınlandı: Bahar şenliği");
        Assert.Equal(2, (await InboxAsync(writer)).Count);

        // B firmasında kural yok: bildirim yok.
        await DeliverAndRunAsync(b.TenantId);
        using var adminB = await LoginAsync(b.Admin);
        Assert.Empty(await InboxAsync(adminB));
    }

    [Fact]
    public async Task Terminating_an_employee_starts_one_offboarding_process_from_the_first_active_template()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        await PublishAsync(admin, HrAutomationTemplates.OffboardingOnTermination);
        await TemplateAsync(admin, "offboarding", ("Zimmetleri teslim al", "hr", 0));
        var leaving = Today.AddDays(5);

        var current = await GetAsync(admin, $"{Employees}/{s.StaffEmployee}");
        var update = await admin.PutAsJsonAsync($"{Employees}/{s.StaffEmployee}", new RecordWriteRequest(
            new JsonObject { ["status"] = "terminated", ["terminationDate"] = Iso(leaving) }, current.Version));
        Assert.True(update.StatusCode == HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        await DeliverAndRunAsync(s.TenantId);

        var process = Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>($"{Checklists}?employeeId={s.StaffEmployee}"))!.Items);
        Assert.Equal(("offboarding", "open", Iso(leaving)),
            (process.Values["kind"]!.GetValue<string>(), process.Values["status"]!.GetValue<string>(), process.Values["startDate"]!.GetValue<string>()));

        // Kural yeniden tetiklense de (aktif → ayrıldı yeniden) açık süreç varken ikinci süreç açılmaz.
        var again = await GetAsync(admin, $"{Employees}/{s.StaffEmployee}");
        await admin.PutAsJsonAsync($"{Employees}/{s.StaffEmployee}", new RecordWriteRequest(new JsonObject { ["status"] = "active", ["terminationDate"] = null }, again.Version));
        var back = await GetAsync(admin, $"{Employees}/{s.StaffEmployee}");
        await admin.PutAsJsonAsync($"{Employees}/{s.StaffEmployee}", new RecordWriteRequest(
            new JsonObject { ["status"] = "terminated", ["terminationDate"] = Iso(leaving) }, back.Version));
        await DeliverAndRunAsync(s.TenantId);
        Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>($"{Checklists}?employeeId={s.StaffEmployee}"))!.Items);
    }

    [Fact]
    public async Task A_rule_manager_without_checklist_management_cannot_use_the_process_templates()
    {
        var s = await SetUpAsync();
        var ruleManager = await fixture.Factory.CreateUserAsync(s.Tenant);
        await fixture.Factory.CreateRoleAsync(s.TenantId,
            [Modulix.Core.Modules.CoreModule.Permissions.ReadAutomation, Modulix.Core.Modules.CoreModule.Permissions.ManageAutomation, EmployeesRead],
            Scope.All, ruleManager);
        using var client = await LoginAsync(ruleManager);

        var templates = (await client.GetFromJsonAsync<List<AutomationTemplateDto>>("/api/automation/templates"))!;
        var offboarding = Assert.Single(templates, t => t.Key == HrAutomationTemplates.OffboardingOnTermination);
        Assert.False(offboarding.Available);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsync($"/api/automation/templates/{HrAutomationTemplates.OffboardingOnTermination}/use", null)).StatusCode);
    }

    [Fact]
    public async Task A_rule_on_announcements_reads_draft_records_even_without_fields_and_needs_both_permissions_to_be_built()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var admin = await LoginAsync(a.Admin);

        // Alan kullanmayan kural (sabit ileti): kimliği kayıt türünün yönetim iznini ve deponun okuma iznini birlikte taşır (bölüm 29).
        var definition = new AutomationDefinition(
            new RecordCreatedTrigger(),
            null,
            [new AutomationActionStep("bildir", HrAutomation.NotifyAction, new JsonObject { ["recipientId"] = a.Admin.Id.ToString(), ["title"] = "Yeni duyuru hazırlandı" })]);
        var create = await admin.PostAsJsonAsync("/api/automation/rules", new CreateAutomationRuleRequest(
            "hr", "hr.announcement", "Duyuru bildirimi", null, 100, false, null, null, JsonSerializer.SerializeToElement(definition, AutomationJson.Options)));
        Assert.True(create.StatusCode == HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
        var rule = (await create.Content.ReadFromJsonAsync<AutomationRuleDetailDto>())!.Rule.Id;
        Assert.True((await admin.PostAsJsonAsync($"/api/automation/rules/{rule}/publish", new PublishAutomationRuleRequest(true, null))).IsSuccessStatusCode);

        // Yayında olmayan (taslak) duyuru: kural kaydı okur ve bildirim yazar; B firmasında kural yok.
        await PostAsync(admin, "/api/records/hr.announcement", new JsonObject { ["title"] = "Taslak duyuru", ["body"] = "Metin" });
        await DeliverAndRunAsync(a.TenantId);
        await AssertInboxContainsAsync(admin, admin, "Yeni duyuru hazırlandı");
        await DeliverAndRunAsync(b.TenantId);
        using var adminB = await LoginAsync(b.Admin);
        Assert.Empty(await InboxAsync(adminB));

        // Yetki: yönetim izni olup okuma izni olmayan kural yöneticisi duyuru üzerinde kural kuramaz.
        var ruleManager = await fixture.Factory.CreateUserAsync(a.Tenant);
        await fixture.Factory.CreateRoleAsync(a.TenantId,
            [Modulix.Core.Modules.CoreModule.Permissions.ReadAutomation, Modulix.Core.Modules.CoreModule.Permissions.ManageAutomation, AnnouncementsManage],
            Scope.All, ruleManager);
        using var manager = await LoginAsync(ruleManager);
        var denied = await manager.PostAsJsonAsync("/api/automation/rules", new CreateAutomationRuleRequest(
            "hr", "hr.announcement", "Yetkisiz", null, 100, false, null, null, JsonSerializer.SerializeToElement(definition, AutomationJson.Options)));
        if (denied.IsSuccessStatusCode)
        {
            // Taslak açılabilse de yayın reddedilir: kural, kuranın sahip olmadığı izinle çalışamaz.
            var draft = (await denied.Content.ReadFromJsonAsync<AutomationRuleDetailDto>())!.Rule.Id;
            Assert.False((await manager.PostAsJsonAsync($"/api/automation/rules/{draft}/publish", new PublishAutomationRuleRequest(true, null))).IsSuccessStatusCode);
        }
    }

    // --- yardımcılar ---

    private sealed record Setup(Modulix.Core.Platform.Tenant Tenant, Guid TenantId, ModulixUser Admin, ModulixUser Staff, Guid StaffEmployee);

    /// <summary>İK modülü açık firma: yönetici ve "kendi" kapsamında görev gören, kartı kullanıcısına bağlı çalışan.</summary>
    private async Task<Setup> SetUpAsync()
    {
        var tenant = await fixture.Factory.CreateTenantAsync();
        await fixture.Factory.SetModuleAsync(tenant.Id, "hr", enabled: true);
        var admin = await fixture.Factory.CreateUserAsync(tenant);
        var staff = await fixture.Factory.CreateUserAsync(tenant);
        await fixture.Factory.MakeAdministratorAsync(tenant.Id, admin);
        await fixture.Factory.CreateRoleAsync(tenant.Id, [EmployeesRead, ChecklistsRead], Scope.Own, staff);

        using var client = await LoginAsync(admin);
        var person = await PostAsync(client, People, new JsonObject { ["firstName"] = "Sinan", ["lastName"] = "Çalışır" });
        var employee = await PostAsync(client, Employees, new JsonObject
        {
            ["personId"] = person.Id.ToString(), ["hireDate"] = "2020-01-01", ["userId"] = staff.Id.ToString(),
        });
        return new Setup(tenant, tenant.Id, admin, staff, employee.Id);
    }

    private static async Task<Guid> UseAsync(HttpClient client, string templateKey)
    {
        var use = await client.PostAsync($"/api/automation/templates/{templateKey}/use", null);
        Assert.True(use.StatusCode == HttpStatusCode.Created, $"{templateKey}: {await use.Content.ReadAsStringAsync()}");
        return (await use.Content.ReadFromJsonAsync<AutomationRuleDetailDto>())!.Rule.Id;
    }

    private static async Task PublishAsync(HttpClient client, string templateKey)
    {
        var rule = await UseAsync(client, templateKey);
        var publish = await client.PostAsJsonAsync($"/api/automation/rules/{rule}/publish", new PublishAutomationRuleRequest(true, null));
        Assert.True(publish.IsSuccessStatusCode, await publish.Content.ReadAsStringAsync());
    }

    /// <summary>Firmanın taslakta yaptığı iş: bildirim adımının alıcısını seçip taslağı kaydeder.</summary>
    private static async Task ChooseRecipientAsync(HttpClient client, Guid ruleId, Guid recipient)
    {
        var rule = (await client.GetFromJsonAsync<AutomationRuleDetailDto>($"/api/automation/rules/{ruleId}"))!;
        var draft = rule.Draft!;
        var definition = draft.Definition.Deserialize<AutomationDefinition>(AutomationJson.Options)!;
        definition.Actions[0].Parameters["recipientId"] = recipient.ToString();
        var update = await client.PutAsJsonAsync($"/api/automation/rules/{ruleId}", new UpdateAutomationRuleRequest(
            draft.Name, draft.Description, draft.Priority, draft.StopProcessing, draft.ActiveFrom, draft.ActiveUntil,
            JsonSerializer.SerializeToElement(definition, AutomationJson.Options), rule.Rule.Version));
        Assert.True(update.IsSuccessStatusCode, await update.Content.ReadAsStringAsync());
    }

    // Bildirim beklenen yerde yoksa hata, o kiracının kural çalışmalarının dökümünü taşır. Bu test CI'da bir kez, kod değişmeden kırmızı çıkıp bir sonraki koşuda geçti
    // (Bildirim kutusu boştu); neden kayıtlı kalmadığı için bir sonraki oluşta kural çalışmasının durumu (bekleyen, başarısız, adımı atlanmış) hatanın içinde görünür.
    // Bekleme ya da yeniden deneme eklenmedi: bu, kararsızlığı gizlemez, yalnızca açıklar.
    private async Task AssertInboxContainsAsync(HttpClient owner, HttpClient admin, string title)
    {
        var inbox = await InboxAsync(owner);
        if (!inbox.Contains(title))
        {
            Assert.Fail($"Gelen kutusunda \"{title}\" yok. Gelen kutusu: [{string.Join(" | ", inbox)}]. Sahte saat: {fixture.Time.GetUtcNow():O}.\nKural çalışmaları:\n{await RunDumpAsync(admin)}");
        }
    }

    private static async Task<string> RunDumpAsync(HttpClient admin)
    {
        try
        {
            var page = await admin.GetFromJsonAsync<AutomationRunPageDto>("/api/automation/runs?pageSize=30");
            var lines = new List<string>();
            foreach (var run in page?.Items ?? [])
            {
                var detail = await admin.GetFromJsonAsync<AutomationRunDetailDto>($"/api/automation/runs/{run.Id}");
                var steps = string.Join("; ", (detail?.Steps ?? []).Select(s => $"{s.StepId}={s.Status} ({s.Summary})"));
                lines.Add($"- {run.RuleName} v{run.VersionNo}: {run.Status} {run.Note} [sonraki deneme {detail?.NextAttemptAt:O}] {steps}");
            }

            return lines.Count == 0 ? "(hiç çalışma yok: olay kurala ulaşmadı ya da kural tetiklenmedi)" : string.Join('\n', lines);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException)
        {
            return $"(döküm alınamadı: {exception.Message})";
        }
    }

    private static async Task<List<string>> InboxAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<NotificationPageDto>("/api/notifications"))!.Items.Select(n => n.Title)];

    private static async Task<RecordResponse> BlogActAsync(HttpClient client, RecordResponse post, string action, string? reason = null)
    {
        var response = await client.PostAsJsonAsync($"/api/hr/blog-posts/{post.Id}/actions", new RunHrActionRequest(action, post.Version, reason));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<Guid> TemplateAsync(HttpClient client, string kind, params (string Title, string Role, int Offset)[] steps)
    {
        var id = (await PostAsync(client, Templates, new JsonObject { ["name"] = $"{kind} şablonu", ["kind"] = kind })).Id;
        foreach (var step in steps)
        {
            await PostAsync(client, Items, new JsonObject
            {
                ["templateId"] = id.ToString(), ["title"] = step.Title, ["responsibleRole"] = step.Role, ["dueOffsetDays"] = step.Offset, ["taskType"] = "manual",
            });
        }

        return id;
    }

    private static async Task StartAsync(HttpClient client, Guid employeeId, Guid templateId, DateOnly day)
    {
        var response = await client.PostAsJsonAsync("/api/hr/employee-checklists/start", new StartChecklistRequest(employeeId, templateId, day));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Bekleyen olayları dağıtır (olay tetikleyicili kurallar çalışma açar), sonra kural turu çalışır (taramalar ve bekleyen çalışmalar). Dağıtım
    /// kural çalıştırıcısıyla aynı saatli sunucuda yapılır: çalışmanın "sonraki deneme" anı o saatle yazılır, yoksa çalıştırıcı onu henüz vadesi
    /// gelmemiş sayar.
    /// </summary>
    private async Task DeliverAndRunAsync(Guid tenantId)
    {
        for (var i = 0; i < 50; i++)
        {
            using var scope = fixture.Extended.Services.CreateScope();
            scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = new TenantContext(tenantId, Guid.NewGuid(), Guid.NewGuid());
            var round = await scope.ServiceProvider.GetRequiredService<EventDispatcher>().RunOnceAsync(CancellationToken.None);
            if (round.Dispatched == 0 && round.Delivered == 0)
            {
                break;
            }
        }

        var (_, skipped) = await fixture.Extended.Services.GetRequiredService<AutomationRunner>().RunTenantAsync(tenantId, CancellationToken.None);
        Assert.False(skipped);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = fixture.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
