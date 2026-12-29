using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Marketing;
using Modulix.Shared.Records;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kampanya planlaması (görev ve etkinlik, dilim 6a): mutlu yol, doğrulama, arşiv kilidi, tenant izolasyonu, yetki ve finans alanları.
/// </summary>
public class CampaignPlanningTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Campaigns = "/api/marketing/campaigns";
    private const string Tasks = "/api/marketing/campaign-tasks";
    private const string Activities = "/api/marketing/campaign-activities";

    private static readonly string[] Full =
    [
        CampaignsRead, CampaignsWrite, CampaignsAudience, CampaignTasksRead, CampaignTasksWrite, CampaignActivitiesRead, CampaignActivitiesWrite, FinancialsRead,
    ];

    [Fact]
    public async Task Tasks_and_activities_can_be_created_updated_listed_and_deleted_and_completion_follows_status()
    {
        var (tenant, client, user) = await SetUpAsync();
        var campaign = await CreateCampaignAsync(client, "plan-1");

        var created = await client.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "Liste hazırla", assignee: user.Id));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var task = (await created.Content.ReadFromJsonAsync<CampaignTaskDto>())!;
        Assert.Equal("Open", task.Status);
        Assert.Null(task.CompletedAt);

        var done = await client.PutAsJsonAsync($"{Tasks}/{task.Id}", TaskSave(task.Version, campaign.Id, "Liste hazırla", status: "Done"));
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var doneDto = (await done.Content.ReadFromJsonAsync<CampaignTaskDto>())!;
        Assert.NotNull(doneDto.CompletedAt);

        var reopened = await client.PutAsJsonAsync($"{Tasks}/{task.Id}", TaskSave(doneDto.Version, campaign.Id, "Liste hazırla", status: "Open"));
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        var reopenedDto = (await reopened.Content.ReadFromJsonAsync<CampaignTaskDto>())!;
        Assert.Null(reopenedDto.CompletedAt);

        var activityResponse = await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "Telefon turu", budget: 100m, cost: 40m));
        Assert.Equal(HttpStatusCode.Created, activityResponse.StatusCode);
        var activity = (await activityResponse.Content.ReadFromJsonAsync<CampaignActivityDto>())!;
        var updated = await client.PutAsJsonAsync($"{Activities}/{activity.Id}", ActivitySave(activity.Version, campaign.Id, "Telefon turu 2", status: "Pending", budget: 150m, cost: 40m));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedDto = (await updated.Content.ReadFromJsonAsync<CampaignActivityDto>())!;
        Assert.Equal(("Telefon turu 2", "Pending", 150m), (updatedDto.Subject, updatedDto.Status, updatedDto.Budget));

        // Başka kampanyanın kayıtları süzgeçte görünmez; toplam doğru gelir.
        var other = await CreateCampaignAsync(client, "plan-2");
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(Tasks, TaskSave(0, other.Id, "Diğer"))).StatusCode);
        var list = (await client.GetFromJsonAsync<PagedResult<CampaignTaskDto>>($"{Tasks}?campaignId={campaign.Id}"))!;
        Assert.Equal(1, list.TotalCount);
        Assert.Equal(task.Id, Assert.Single(list.Items).Id);
        var activities = (await client.GetFromJsonAsync<PagedResult<CampaignActivityDto>>($"{Activities}?campaignId={campaign.Id}"))!;
        Assert.Equal(1, activities.TotalCount);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Tasks}/{task.Id}?version={reopenedDto.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Activities}/{activity.Id}?version={updatedDto.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Tasks}/{task.Id}")).StatusCode);
        Assert.NotEqual(Guid.Empty, tenant.Id);
    }

    [Fact]
    public async Task Invalid_input_is_rejected_and_system_fields_cannot_be_written()
    {
        var (tenant, client, user) = await SetUpAsync();
        var campaign = await CreateCampaignAsync(client, "plan-v");
        var other = await CreateCampaignAsync(client, "plan-v2");
        var now = DateTimeOffset.UtcNow;

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, ""))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "x", status: "Bilinmez"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, ""))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "x", type: "Bilinmez"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "x", start: now, end: now.AddDays(-1)))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "x", budget: -1m))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "x", cost: -1m))).StatusCode);

        // Olmayan kampanya.
        Assert.True((await client.PostAsJsonAsync(Tasks, TaskSave(0, Guid.NewGuid(), "x"))).StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity);
        Assert.True((await client.PostAsJsonAsync(Activities, ActivitySave(0, Guid.NewGuid(), "x"))).StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity);

        // Destek ve pasif üye sorumlu olamaz; etkin üye olabilir.
        var support = await factory.CreateUserAsync(tenant);
        var disabled = await factory.CreateUserAsync(tenant);
        await SetMembershipStatusAsync(support, tenant, MembershipStatus.Support);
        await SetMembershipStatusAsync(disabled, tenant, MembershipStatus.Disabled);
        foreach (var bad in new[] { support, disabled })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "x", assignee: bad.Id))).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "x", owner: bad.Id))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "ok", assignee: user.Id))).StatusCode);

        // completedAt gövdeden yazılamaz.
        var raw = await client.PostAsJsonAsync(Tasks, new { campaignId = campaign.Id, subject = "sahte", completedAt = DateTimeOffset.UtcNow.AddYears(-1) });
        if (raw.StatusCode == HttpStatusCode.Created)
        {
            Assert.Null((await raw.Content.ReadFromJsonAsync<CampaignTaskDto>())!.CompletedAt);
        }
        else
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, raw.StatusCode);
        }

        // campaignId güncellemede değişmez.
        var task = (await (await client.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "sabit"))).Content.ReadFromJsonAsync<CampaignTaskDto>())!;
        var moved = await client.PutAsJsonAsync($"{Tasks}/{task.Id}", TaskSave(task.Version, other.Id, "sabit"));
        if (moved.IsSuccessStatusCode)
        {
            Assert.Equal(campaign.Id, (await moved.Content.ReadFromJsonAsync<CampaignTaskDto>())!.CampaignId);
        }

        Assert.Equal(campaign.Id, (await client.GetFromJsonAsync<CampaignTaskDto>($"{Tasks}/{task.Id}"))!.CampaignId);
    }

    [Fact]
    public async Task Archived_campaign_locks_planning_and_campaign_with_children_cannot_be_deleted()
    {
        var (_, client, _) = await SetUpAsync();
        var campaign = await CreateCampaignAsync(client, "plan-a");
        var task = (await (await client.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "t"))).Content.ReadFromJsonAsync<CampaignTaskDto>())!;
        var activity = (await (await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "a"))).Content.ReadFromJsonAsync<CampaignActivityDto>())!;

        // Çocuk varken kampanya silinemez.
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Campaigns}/{campaign.Id}?version={campaign.Version}")).StatusCode);

        var archive = await client.PostAsJsonAsync($"{Campaigns}/{campaign.Id}/archive", new SegmentActionRequest(campaign.Version));
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "yeni"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "yeni"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Tasks}/{task.Id}", TaskSave(task.Version, campaign.Id, "değişti"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Activities}/{activity.Id}", ActivitySave(activity.Version, campaign.Id, "değişti"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Tasks}/{task.Id}?version={task.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Activities}/{activity.Id}?version={activity.Version}")).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_or_touch_planning_records()
    {
        var (_, clientA, _) = await SetUpAsync();
        var (_, clientB, _) = await SetUpAsync();
        var campaign = await CreateCampaignAsync(clientA, "plan-iso");
        var task = (await (await clientA.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "t"))).Content.ReadFromJsonAsync<CampaignTaskDto>())!;
        var activity = (await (await clientA.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "a"))).Content.ReadFromJsonAsync<CampaignActivityDto>())!;

        Assert.Empty((await clientB.GetFromJsonAsync<PagedResult<CampaignTaskDto>>(Tasks))!.Items);
        Assert.Empty((await clientB.GetFromJsonAsync<PagedResult<CampaignActivityDto>>(Activities))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Tasks}/{task.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"{Tasks}/{task.Id}", TaskSave(task.Version, campaign.Id, "ele geçirildi"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"{Tasks}/{task.Id}?version={task.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Activities}/{activity.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"{Activities}/{activity.Id}", ActivitySave(activity.Version, campaign.Id, "ele geçirildi"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"{Activities}/{activity.Id}?version={activity.Version}")).StatusCode);

        // A'nın kampanya kimliğiyle B'de kayıt açılamaz.
        Assert.True((await clientB.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "x"))).StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity);
        Assert.True((await clientB.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "x"))).StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity);
        Assert.Equal(1, (await clientA.GetFromJsonAsync<PagedResult<CampaignTaskDto>>(Tasks))!.TotalCount);
    }

    [Fact]
    public async Task Permissions_and_campaign_scope_are_enforced()
    {
        var (tenant, writer, _) = await SetUpAsync();
        var campaign = await CreateCampaignAsync(writer, "plan-p");
        var task = (await (await writer.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "t"))).Content.ReadFromJsonAsync<CampaignTaskDto>())!;
        var activity = (await (await writer.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "a"))).Content.ReadFromJsonAsync<CampaignActivityDto>())!;

        var none = await UserClientAsync(tenant, [CampaignsRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync(Tasks)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync(Activities)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Tasks}/{task.Id}")).StatusCode);

        var reader = await UserClientAsync(tenant, [CampaignsRead, CampaignTasksRead, CampaignActivitiesRead]);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(Tasks)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Tasks, TaskSave(0, campaign.Id, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Tasks}/{task.Id}", TaskSave(task.Version, campaign.Id, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Tasks}/{task.Id}?version={task.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Activities}/{activity.Id}", ActivitySave(activity.Version, campaign.Id, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Activities}/{activity.Id}?version={activity.Version}")).StatusCode);

        // Kampanya kapsamı: "Own" kapsamlı kullanıcı başkasının kampanyasının görevini göremez.
        var own = await UserClientAsync(tenant, [CampaignsRead, CampaignTasksRead, CampaignActivitiesRead], RecordScope.Own);
        Assert.Empty((await own.GetFromJsonAsync<PagedResult<CampaignTaskDto>>(Tasks))!.Items);
        Assert.Empty((await own.GetFromJsonAsync<PagedResult<CampaignActivityDto>>(Activities))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Tasks}/{task.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Activities}/{activity.Id}")).StatusCode);
    }

    [Fact]
    public async Task Activity_amounts_need_the_financial_permission()
    {
        var (tenant, writer, _) = await SetUpAsync();
        var campaign = await CreateCampaignAsync(writer, "plan-f");
        var activity = (await (await writer.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "a", budget: 5000.75m, cost: 1234.25m))).Content.ReadFromJsonAsync<CampaignActivityDto>())!;
        var editor = await UserClientAsync(tenant, [CampaignsRead, CampaignActivitiesRead, CampaignActivitiesWrite]);

        var seen = (await editor.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{activity.Id}"))!;
        Assert.Null(seen.Budget);
        Assert.Null(seen.ActualCost);
        var item = Assert.Single((await editor.GetFromJsonAsync<PagedResult<CampaignActivityDto>>(Activities))!.Items);
        Assert.Null(item.Budget);
        Assert.Null(item.ActualCost);
        var raw = await editor.GetStringAsync($"/api/records/marketing.campaign-activity/{activity.Id}");
        // Kesirli tutar aranır: yalnız rakamdan oluşan değer kaydın rastgele kimliğinin içinde de geçebilir.
        Assert.DoesNotContain("5000.75", raw);
        Assert.DoesNotContain("1234.25", raw);

        // Boş gönderim kayıttakini silmez; değer vermek yasaktır.
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsJsonAsync($"{Activities}/{activity.Id}", ActivitySave(seen.Version, campaign.Id, "yeni ad"))).StatusCode);
        var after = (await writer.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{activity.Id}"))!;
        Assert.Equal(("yeni ad", 5000.75m, 1234.25m), (after.Subject, after.Budget, after.ActualCost));
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync($"{Activities}/{activity.Id}", ActivitySave(after.Version, campaign.Id, "yeni ad", budget: 1m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "y", cost: 2m))).StatusCode);
    }

    [Fact]
    public async Task Activity_dynamics_fields_are_saved_validated_and_old_clients_keep_working()
    {
        var (_, client, _) = await SetUpAsync();
        var campaign = await CreateCampaignAsync(client, "plan-d");
        var start = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        var full = new SaveCampaignActivityRequest(
            CampaignId: campaign.Id, Subject: "E-posta gönderimi", Channel: "Email", ActivityType: "ContentDistribution", Priority: "High",
            ActualStart: start, ActualEnd: start.AddHours(2), ExcludeContactedWithinDays: 30);

        var response = await client.PostAsJsonAsync(Activities, full);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<CampaignActivityDto>())!;
        Assert.Equal(("Email", "Mail", "ContentDistribution", "High", 30),
            (created.Channel, created.Type, created.ActivityType, created.Priority, created.ExcludeContactedWithinDays));
        Assert.Equal((start, start.AddHours(2)), (created.ActualStart, created.ActualEnd));

        // Doğrulama.
        SaveCampaignActivityRequest[] invalid =
        [
            full with { Channel = "Fax" }, full with { ActivityType = "Bilinmez" }, full with { Priority = "Urgent" },
            full with { ActualEnd = start.AddMinutes(-1) }, full with { ExcludeContactedWithinDays = -1 }, full with { ExcludeContactedWithinDays = 10000 },
        ];
        foreach (var bad in invalid)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Activities, bad)).StatusCode);
        }

        // Eski istemci yalnız tür gönderir: aynı tür e-posta kanalını korur, farklı tür kanalı değiştirir.
        var kept = await PutAsync(client, created.Id, ActivitySave(created.Version, campaign.Id, "a", type: "Mail"));
        Assert.Equal(("Email", "Mail", "High"), (kept.Channel, kept.Type, kept.Priority));
        Assert.Null(kept.ActivityType);
        var changed = await PutAsync(client, created.Id, ActivitySave(kept.Version, campaign.Id, "a", type: "PhoneRound"));
        Assert.Equal(("Phone", "PhoneRound"), (changed.Channel, changed.Type));

        var oldCreated = (await (await client.PostAsJsonAsync(Activities, ActivitySave(0, campaign.Id, "eski", type: "Event"))).Content.ReadFromJsonAsync<CampaignActivityDto>())!;
        Assert.Equal(("Appointment", "Normal"), (oldCreated.Channel, oldCreated.Priority));

        // Kanal süzgeci.
        var phones = (await client.GetFromJsonAsync<PagedResult<CampaignActivityDto>>($"{Activities}?campaignId={campaign.Id}&channel=Phone&sort=channel"))!;
        Assert.Equal(created.Id, Assert.Single(phones.Items).Id);
    }

    private static async Task<CampaignActivityDto> PutAsync(HttpClient client, Guid id, SaveCampaignActivityRequest request)
    {
        var response = await client.PutAsJsonAsync($"{Activities}/{id}", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CampaignActivityDto>())!;
    }

    private static SaveCampaignTaskRequest TaskSave(long version, Guid campaignId, string subject, Guid? assignee = null, string? status = null) =>
        new(Version: version, CampaignId: campaignId, Subject: subject, AssigneeId: assignee, Status: status);

    private static SaveCampaignActivityRequest ActivitySave(
        long version, Guid campaignId, string subject, string? type = null, DateTimeOffset? start = null, DateTimeOffset? end = null,
        decimal? budget = null, decimal? cost = null, Guid? owner = null, string? status = null) =>
        new(Version: version, CampaignId: campaignId, Subject: subject, Type: type, PlannedStart: start, PlannedEnd: end, Budget: budget, ActualCost: cost, OwnerId: owner, Status: status);

    private static async Task<CampaignDto> CreateCampaignAsync(HttpClient client, string code)
    {
        var response = await client.PostAsJsonAsync(Campaigns, new SaveCampaignRequest(
            Code: code, Name: $"Kampanya {code}", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact", CostCurrency: "EUR"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CampaignDto>())!;
    }

    private async Task SetMembershipStatusAsync(ModulixUser user, Tenant tenant, MembershipStatus status)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.Memberships.Where(m => m.UserId == user.Id && m.TenantId == tenant.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, status));
    }

    private async Task<(Tenant Tenant, HttpClient Client, ModulixUser User)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, Modulix.Modules.Crm.CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, Modulix.Modules.Marketing.MarketingModule.ModuleKey, enabled: true);
        var (client, user) = await LoginAsync(tenant, Full, RecordScope.All);
        return (tenant, client, user);
    }

    private async Task<HttpClient> UserClientAsync(Tenant tenant, string[] permissions, RecordScope scope = RecordScope.All) =>
        (await LoginAsync(tenant, permissions, scope)).Client;

    private async Task<(HttpClient Client, ModulixUser User)> LoginAsync(Tenant tenant, string[] permissions, RecordScope scope)
    {
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, scope, user);
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (client, user);
    }
}
