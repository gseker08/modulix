using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Tenancy;
using Modulix.Core.Modules;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing;
using Modulix.Shared.Auth;
using Modulix.Shared.Communication;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using Modulix.Shared.Records;
using Modulix.Shared.Reporting;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kampanya etkinliğini dağıtma (dilim 6b): dondurulmuş hedef kitlenin her uygun hedefi için CRM aktivitesi. Mutlu yol, idempotency, doğrulama,
/// tenant izolasyonu ve yetki.
/// </summary>
public class CampaignActivityDistributionTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Campaigns = "/api/marketing/campaigns";
    private const string Activities = "/api/marketing/campaign-activities";

    private static readonly string[] Crm =
        [CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.CompaniesWrite, CrmModule.Permissions.ContactsRead, CrmModule.Permissions.ContactsWrite];

    private static readonly string[] CrmActivities = [CrmModule.Permissions.ActivitiesRead, CrmModule.Permissions.ActivitiesWrite];

    private static readonly string[] Manager =
    [
        SegmentsRead, SegmentsWrite, SegmentsPublish, RecipientsRead, CampaignsRead, CampaignsWrite, CampaignsAudience,
        CampaignActivitiesRead, CampaignActivitiesWrite,
    ];

    private sealed record World(Core.Platform.Tenant Tenant, HttpClient Client, CampaignDto Campaign, CampaignActivityDto Activity, IReadOnlyList<Guid> CompanyIds);

    [Fact]
    public async Task Distribute_creates_one_call_activity_per_eligible_target_linked_to_the_crm_company_and_is_idempotent()
    {
        var w = await WorldAsync(3);

        var first = await DistributeAsync(w.Client, w.Activity.Id);
        Assert.True(first.Created == 3, string.Join(";", first.Errors));

        Assert.Equal(3, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities] WHERE [Type] = 'Call' AND [Subject] LIKE 'Kampanya:%'"));
        Assert.Equal(3, await factory.ScalarAsync<int>(w.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[ActivityLinks] WHERE [EntityKey] = 'crm.company' AND [RecordId] IN (SELECT [Id] FROM [crm].[Companies])"));

        var after = (await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!;
        Assert.NotNull(after.DistributedAt);
        Assert.Equal(3, after.DistributedCount);

        // Tekrar çağrı yeni aktivite açmaz.
        var second = await DistributeAsync(w.Client, w.Activity.Id);
        Assert.Equal((0, 3), (second.Created, second.AlreadyExisted));
        Assert.Equal(3, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities] WHERE [Subject] LIKE 'Kampanya:%'"));
    }

    [Fact]
    public async Task Distribute_is_rejected_without_snapshot_for_archived_campaign_and_closed_activity_and_writes_nothing()
    {
        var tenant = await TenantAsync();
        var client = await UserClientAsync(tenant, [.. Manager, .. Crm, .. CrmActivities]);
        var campaign = await CampaignAsync(client, "dag-ns", null);
        var activity = await ActivityAsync(client, campaign.Id, "PhoneRound");

        // Dondurulmuş kitle yok.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{Activities}/{activity.Id}/distribute", null)).StatusCode);

        // Kapanmış etkinlik.
        var done = await client.PutAsJsonAsync($"{Activities}/{activity.Id}", Save(activity.Version, campaign.Id, "Telefon", status: "Done"));
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{Activities}/{activity.Id}/distribute", null)).StatusCode);

        // Arşivli kampanya.
        var open = await ActivityAsync(client, campaign.Id, "Mail");
        var archived = await client.PostAsJsonAsync($"{Campaigns}/{campaign.Id}/archive", new SegmentActionRequest(campaign.Version));
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{Activities}/{open.Id}/distribute", null)).StatusCode);

        Assert.Equal(0, await factory.ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"{Activities}/{Guid.NewGuid()}/distribute", null)).StatusCode);
    }

    [Theory]
    [InlineData("Suspended")]
    [InlineData("Completed")]
    [InlineData("Cancelled")]
    public async Task Distribute_is_rejected_for_a_closed_campaign_and_works_after_reopening(string status)
    {
        var w = await WorldAsync(2);
        await SetStatusAsync(w.Client, w.Campaign.Id, status);

        Assert.Equal(HttpStatusCode.Conflict, (await w.Client.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Null((await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!.DistributedAt);

        await SetStatusAsync(w.Client, w.Campaign.Id, "Launched");
        Assert.Equal(2, (await DistributeAsync(w.Client, w.Activity.Id)).Created);
    }

    [Fact]
    public async Task Distribute_rejects_more_than_200_targets_and_creates_no_activity()
    {
        var w = await WorldAsync(2);
        // Dondurulmuş kitleyi 201 uygun hedefe şişir (sınırı denemek için gövde doğrudan yazılır).
        var rows = string.Join(',', Enumerable.Range(0, 201).Select(_ => $"{{\"t\":\"{Guid.NewGuid()}\",\"s\":\"E\"}}"));
        Assert.Equal(1, await factory.ScalarAsync<int>(w.Tenant.Id,
            "UPDATE [marketing].[AudienceSnapshots] SET [Recipients] = @r; SELECT @@ROWCOUNT", ("@r", $"[{rows}]")));
        var letter = await CreateActivityAsync(w.Client, new SaveCampaignActivityRequest(CampaignId: w.Campaign.Id, Subject: "Mektup", Channel: "Letter"));

        var preview = await PreviewAsync(w.Client, letter.Id);
        Assert.Equal((201, "too-many"), (preview.NewTargets, preview.BlockCode));
        var response = await w.Client.PostAsync($"{Activities}/{letter.Id}/distribute", null);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task Another_tenant_cannot_distribute_the_activity()
    {
        var w = await WorldAsync(1);
        var other = await TenantAsync();
        var client = await UserClientAsync(other, [.. Manager, .. Crm]);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Equal(0, await factory.ScalarAsync<int>(other.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task Distribute_needs_write_and_recipients_read_and_activity_scope_and_system_fields_are_read_only()
    {
        var w = await WorldAsync(2);

        var reader = await UserClientAsync(w.Tenant, [CampaignsRead, CampaignActivitiesRead, RecipientsRead, .. Crm]);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);

        var noRecipients = await UserClientAsync(w.Tenant, [CampaignsRead, CampaignActivitiesRead, CampaignActivitiesWrite, .. Crm]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRecipients.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));

        // Yalnızca kendi kayıtları kapsamındaki kullanıcı başkasının etkinliğini göremez, dağıtamaz.
        var own = await UserClientAsync(w.Tenant, [.. Manager, .. Crm], RecordScope.Own);
        Assert.NotEqual(HttpStatusCode.OK, (await own.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));

        // Aktivite kayıt boru hattından açılır: CRM aktivite yazma izni olmayan kullanıcıda hiçbir aktivite açılmaz (hedef başına hata), etkinlik işaretlenmez.
        var noCrmWrite = await UserClientAsync(w.Tenant, [.. Manager, .. Crm]);
        var denied = await DistributeAsync(noCrmWrite, w.Activity.Id);
        Assert.Equal((0, 2), (denied.Created, denied.Failed));
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Null((await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!.DistributedAt);

        Assert.Equal(HttpStatusCode.OK, (await w.Client.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);

        // DistributedAt istemciden yazılamaz.
        var current = (await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!;
        var forged = DateTimeOffset.UtcNow.AddYears(-3);
        var put = await w.Client.PutAsJsonAsync($"{Activities}/{w.Activity.Id}", new
        {
            version = current.Version, campaignId = w.Campaign.Id, subject = current.Subject, distributedAt = forged, distributedCount = 99,
        });
        var after = (await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!;
        Assert.Equal(current.DistributedAt, after.DistributedAt);
        Assert.Equal(2, after.DistributedCount);
        Assert.True(put.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Preview_writes_nothing_matches_the_distribution_and_results_list_one_row_per_target()
    {
        var w = await WorldAsync(3);
        await ConsentAsync(w.Client, "Phone", Phone(0), "Denied");
        Assert.Equal(1, await factory.ScalarAsync<int>(w.Tenant.Id,
            "DELETE FROM [crm].[ContactPoints] WHERE [Value] LIKE '%5320000001'; SELECT @@ROWCOUNT"));

        var preview = await PreviewAsync(w.Client, w.Activity.Id);
        Assert.Equal((1, 0, (string?)null), (preview.NewTargets, preview.AlreadyOpen, preview.BlockCode));
        Assert.Equal(1, preview.Skipped["opted-out"]);
        Assert.Equal(1, preview.Skipped["no-contact"]);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [marketing].[CampaignActivityResults]"));

        var result = await DistributeAsync(w.Client, w.Activity.Id);
        Assert.Equal((preview.NewTargets, 0, 2, 0), (result.Created, result.AlreadyExisted, result.Skipped, result.Failed));

        var again = await DistributeAsync(w.Client, w.Activity.Id);
        Assert.Equal((0, 1, 2), (again.Created, again.AlreadyExisted, again.Skipped));

        var page = (await w.Client.GetFromJsonAsync<CampaignActivityResultsPageDto>($"{Activities}/{w.Activity.Id}/results"))!;
        Assert.Equal(3, page.TotalCount);
        var created = Assert.Single(page.Items, r => r.Outcome == "Created");
        Assert.NotNull(created.CrmActivityId);
        Assert.StartsWith("Dağıtım", created.Label);
        Assert.Equal(["no-contact", "opted-out"], page.Items.Where(r => r.Outcome == "Skipped").Select(r => r.ReasonCode!).Order());

        // Sonuç satırı olmayan eski dağıtım da "zaten açık" sayılır.
        await factory.ScalarAsync<int>(w.Tenant.Id, "DELETE FROM [marketing].[CampaignActivityResults]; SELECT @@ROWCOUNT");
        Assert.Equal((0, 1), ((await PreviewAsync(w.Client, w.Activity.Id)).NewTargets, (await PreviewAsync(w.Client, w.Activity.Id)).AlreadyOpen));
    }

    [Fact]
    public async Task Recently_contacted_targets_are_skipped_only_when_the_day_limit_is_set()
    {
        var w = await WorldAsync(2);
        Assert.Equal(2, (await DistributeAsync(w.Client, w.Activity.Id)).Created);

        var limited = await CreateActivityAsync(w.Client, new SaveCampaignActivityRequest(
            CampaignId: w.Campaign.Id, Subject: "İkinci tur", Channel: "Appointment", ExcludeContactedWithinDays: 30));
        var preview = await PreviewAsync(w.Client, limited.Id);
        Assert.Equal((0, 2), (preview.NewTargets, preview.Skipped["recently-contacted"]));

        var unlimited = await CreateActivityAsync(w.Client, new SaveCampaignActivityRequest(CampaignId: w.Campaign.Id, Subject: "Üçüncü tur", Channel: "Appointment"));
        Assert.Equal(2, (await PreviewAsync(w.Client, unlimited.Id)).NewTargets);
    }

    [Theory]
    [InlineData("LinkedRecordOwner")]
    [InlineData("Me")]
    [InlineData("User")]
    public async Task Owner_mode_decides_who_gets_the_activity(string mode)
    {
        var w = await WorldAsync(1);
        var recordOwner = await factory.CreateUserAsync(w.Tenant);
        var selected = await factory.CreateUserAsync(w.Tenant);
        var me = (await factory.CreateUserAsync(w.Tenant)).Id;
        Assert.Equal(1, await factory.ScalarAsync<int>(w.Tenant.Id, "UPDATE [crm].[Companies] SET [OwnerId] = @o; SELECT @@ROWCOUNT", ("@o", recordOwner.Id)));
        var caller = await factory.CreateUserAsync(w.Tenant);
        await factory.CreateRoleAsync(w.Tenant.Id, [.. Manager, .. Crm, .. CrmActivities], RecordScope.All, caller);
        var client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(caller.Email!, ModulixApiFactory.Password))).StatusCode);
        me = caller.Id;

        var request = new DistributeRequest(mode, mode == "User" ? selected.Id : null);
        var response = await client.PostAsJsonAsync($"{Activities}/{w.Activity.Id}/distribute", request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        var expected = mode switch { "Me" => me, "User" => selected.Id, _ => recordOwner.Id };
        Assert.Equal(expected, await factory.ScalarAsync<Guid>(w.Tenant.Id, "SELECT [OwnerId] FROM [crm].[Activities]"));
    }

    [Theory]
    [InlineData("User")]
    [InlineData("Herkes")]
    public async Task Invalid_owner_choice_is_rejected_and_writes_nothing(string mode)
    {
        var w = await WorldAsync(1);

        var response = await w.Client.PostAsJsonAsync($"{Activities}/{w.Activity.Id}/distribute", new DistributeRequest(mode, Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task Closing_asks_for_confirmation_while_activities_are_open_and_blocks_further_distribution()
    {
        var w = await WorldAsync(2);
        await DistributeAsync(w.Client, w.Activity.Id);
        var close = $"{Activities}/{w.Activity.Id}/close";

        var preview = await w.Client.PostAsync($"{close}/preview", null);
        Assert.Equal(2, (await preview.Content.ReadFromJsonAsync<CloseCampaignActivityPreviewDto>())!.OpenCount);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Client.PostAsJsonAsync(close, new CloseCampaignActivityRequest())).StatusCode);

        // Maliyet girişi financials.read ister.
        var cost = await w.Client.PostAsJsonAsync(close, new CloseCampaignActivityRequest(ActualCost: 10, ConfirmOpenActivities: true));
        Assert.Equal(HttpStatusCode.Forbidden, cost.StatusCode);

        var response = await w.Client.PostAsJsonAsync(close, new CloseCampaignActivityRequest(ConfirmOpenActivities: true));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var closed = (await response.Content.ReadFromJsonAsync<CampaignActivityDto>())!;
        Assert.Equal("Done", closed.Status);
        Assert.NotNull(closed.ActualEnd);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Client.PostAsJsonAsync(close, new CloseCampaignActivityRequest(ConfirmOpenActivities: true))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Client.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_and_users_without_permission_cannot_preview_read_results_or_close()
    {
        var w = await WorldAsync(1);
        await DistributeAsync(w.Client, w.Activity.Id);
        var url = $"{Activities}/{w.Activity.Id}";

        var other = await TenantAsync();
        var foreign = await UserClientAsync(other, [.. Manager, .. Crm]);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsync($"{url}/distribute/preview", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync($"{url}/results")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsync($"{url}/close/preview", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsJsonAsync($"{url}/close", new CloseCampaignActivityRequest(ConfirmOpenActivities: true))).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(other.Id, "SELECT COUNT(*) FROM [marketing].[CampaignActivityResults]"));

        var reader = await UserClientAsync(w.Tenant, [CampaignsRead, CampaignActivitiesRead, .. Crm]);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{url}/distribute/preview", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{url}/results")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{url}/close/preview", null)).StatusCode);
    }

    [Fact]
    public async Task Tenant_export_includes_the_results_and_tenant_delete_removes_them()
    {
        var w = await WorldAsync(1);
        await DistributeAsync(w.Client, w.Activity.Id);
        var directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var scope = factory.Services.CreateScope();
            var transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            var export = await transfer.ExportAsync(w.Tenant.Id, directory, CancellationToken.None);
            Assert.Contains(export.Tables, t => t is { Schema: "marketing", Table: "CampaignActivityResults", Rows: 1 });

            var deleted = await transfer.DeleteAsync(w.Tenant.Id, CancellationToken.None);
            Assert.Contains(deleted.Tables, t => t is { Schema: "marketing", Table: "CampaignActivityResults" });
            Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [marketing].[CampaignActivityResults]"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Record_owner_outside_the_callers_activity_scope_falls_back_instead_of_failing()
    {
        var w = await WorldAsync(2);
        var recordOwner = await factory.CreateUserAsync(w.Tenant);
        Assert.Equal(2, await factory.ScalarAsync<int>(w.Tenant.Id, "UPDATE [crm].[Companies] SET [OwnerId] = @o; SELECT @@ROWCOUNT", ("@o", recordOwner.Id)));

        // Kapsam tümü; yalnızca aktivite kayıt türünde kendi kayıtları.
        var caller = await factory.CreateUserAsync(w.Tenant);
        using (var scope = factory.OpenScope(w.Tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var role = await roles.CreateAsync("Kısıtlı aktivite", [.. Manager, .. Crm, .. CrmActivities], CancellationToken.None,
                scopeOverrides: new Dictionary<string, RecordScope> { [CrmModule.Entities.Activity] = RecordScope.Own });
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(caller.Id, w.Tenant.Id), [role.Id], CancellationToken.None));
        }

        var client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(caller.Email!, ModulixApiFactory.Password))).StatusCode);

        var result = await DistributeAsync(client, w.Activity.Id);

        Assert.True(result is { Created: 2, Failed: 0 }, string.Join(";", result.Errors));
        Assert.Equal(2, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Equal(2, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities] WHERE [OwnerId] = @o", ("@o", caller.Id)));
    }

    [Fact]
    public async Task Read_only_license_allows_previews_but_blocks_distribute_and_close()
    {
        var w = await WorldAsync(1);
        await factory.SetEntitlementEndAsync(w.Tenant.Id, MarketingModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-90));
        var url = $"{Activities}/{w.Activity.Id}";

        Assert.Equal(1, (await PreviewAsync(w.Client, w.Activity.Id)).NewTargets);
        Assert.Equal(HttpStatusCode.OK, (await w.Client.PostAsync($"{url}/close/preview", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Client.PostAsync($"{url}/distribute", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Client.PostAsJsonAsync($"{url}/close", new CloseCampaignActivityRequest(ConfirmOpenActivities: true))).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Theory]
    [InlineData("Accepted", 5, true, true)]
    [InlineData("Accepted", 5, false, true)]
    [InlineData("Failed", 5, true, false)]
    [InlineData("Accepted", 45, true, false)]
    public async Task Recent_deliveries_count_only_when_sent_within_the_window_and_match_target_or_person(
        string status, int daysAgo, bool byTarget, bool skipped)
    {
        var w = await WorldAsync(1);
        var personId = await factory.ScalarAsync<Guid>(w.Tenant.Id, "SELECT [PersonId] FROM [crm].[Contacts]");
        var partyId = await factory.ScalarAsync<Guid>(w.Tenant.Id, "SELECT [PartyId] FROM [crm].[Companies]");
        var runId = Guid.CreateVersion7();
        var at = DateTimeOffset.UtcNow.AddDays(-daysAgo);
        await factory.ScalarAsync<int>(w.Tenant.Id,
            "INSERT INTO [marketing].[CampaignRuns] ([Id], [TenantId], [CampaignId], [Status], [CreatedAt], [UpdatedAt], [Version]) "
            + "VALUES (@run, @tenant, @campaign, 'Completed', @at, @at, 1); SELECT @@ROWCOUNT",
            ("@run", runId), ("@tenant", w.Tenant.Id), ("@campaign", w.Campaign.Id), ("@at", at));
        await factory.ScalarAsync<int>(w.Tenant.Id,
            "INSERT INTO [marketing].[CampaignDeliveries] ([Id], [TenantId], [RunId], [TargetId], [PersonId], [IdempotencyKey], [Status], [Attempts], [CreatedAt], [UpdatedAt]) "
            + "VALUES (NEWID(), @tenant, @run, @target, @person, 'k', @status, 1, @at, @at); SELECT @@ROWCOUNT",
            ("@tenant", w.Tenant.Id), ("@run", runId), ("@target", byTarget ? partyId : Guid.NewGuid()),
            ("@person", byTarget ? Guid.NewGuid() : personId), ("@status", status), ("@at", at));
        var limited = await CreateActivityAsync(w.Client, new SaveCampaignActivityRequest(
            CampaignId: w.Campaign.Id, Subject: "Sınırlı tur", Channel: "Appointment", ExcludeContactedWithinDays: 30));

        var preview = await PreviewAsync(w.Client, limited.Id);

        Assert.Equal(skipped ? 0 : 1, preview.NewTargets);
        Assert.Equal(skipped ? 1 : 0, preview.Skipped.GetValueOrDefault("recently-contacted"));
    }

    [Fact]
    public async Task Letter_channel_opens_task_activities()
    {
        var w = await WorldAsync(2);
        var letter = await CreateActivityAsync(w.Client, new SaveCampaignActivityRequest(CampaignId: w.Campaign.Id, Subject: "Mektup", Channel: "Letter"));

        var result = await DistributeAsync(w.Client, letter.Id);

        Assert.True(result is { Created: 2, Failed: 0 }, string.Join(";", result.Errors));
        Assert.Equal(2, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities] WHERE [Type] = 'Task'"));
    }

    [Fact]
    public async Task Email_channel_checks_contact_and_consent_and_skips_targets_without_permission()
    {
        var w = await WorldAsync(2);
        await ConsentAsync(w.Client, "Email", "kisi0@dag.test", "Denied");
        var mail = await CreateActivityAsync(w.Client, new SaveCampaignActivityRequest(CampaignId: w.Campaign.Id, Subject: "E-posta turu", Channel: "Email"));

        var result = await DistributeAsync(w.Client, mail.Id);

        Assert.True(result is { Created: 1, Skipped: 1, Failed: 0 }, string.Join(";", result.Errors));
        Assert.Equal(1, result.SkippedByReason!["opted-out"]);
        Assert.Equal(1, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities] WHERE [Type] = 'Email'"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Out_of_scope_record_owner_falls_back_to_the_activity_owner_then_to_the_caller(bool activityOwnerInScope)
    {
        var w = await WorldAsync(1);
        var recordOwner = await factory.CreateUserAsync(w.Tenant);
        var activityOwner = await factory.CreateUserAsync(w.Tenant);
        var caller = await factory.CreateUserAsync(w.Tenant);

        // Sorumlu yok / kapsam dışı: etkinlik sorumlusu kapsamdaysa kayıt sorumlusu dolu, değilse kayıt sorumlusuz.
        if (activityOwnerInScope)
        {
            Assert.Equal(1, await factory.ScalarAsync<int>(w.Tenant.Id, "UPDATE [crm].[Companies] SET [OwnerId] = @o; SELECT @@ROWCOUNT", ("@o", recordOwner.Id)));
        }
        else
        {
            Assert.Equal(1, await factory.ScalarAsync<int>(w.Tenant.Id, "UPDATE [crm].[Companies] SET [OwnerId] = NULL; SELECT @@ROWCOUNT"));
        }

        Assert.Equal(1, await factory.ScalarAsync<int>(w.Tenant.Id,
            "UPDATE [marketing].[CampaignActivities] SET [OwnerId] = @o; SELECT @@ROWCOUNT", ("@o", activityOwner.Id)));

        using (var scope = factory.OpenScope(w.Tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var role = await roles.CreateAsync("Ekip aktivitesi", [.. Manager, .. Crm, .. CrmActivities], CancellationToken.None,
                scopeOverrides: new Dictionary<string, RecordScope> { [CrmModule.Entities.Activity] = RecordScope.Team });
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(caller.Id, w.Tenant.Id), [role.Id], CancellationToken.None));

            var teams = scope.ServiceProvider.GetRequiredService<Core.Teams.ITeamService>();
            var team = await teams.CreateAsync("Arama ekibi", null, CancellationToken.None);
            var members = new List<Guid> { await factory.GetMembershipIdAsync(caller.Id, w.Tenant.Id) };
            if (activityOwnerInScope)
            {
                members.Add(await factory.GetMembershipIdAsync(activityOwner.Id, w.Tenant.Id));
            }

            Assert.NotNull(await teams.SetMembersAsync(team.Id, [.. members], CancellationToken.None));
        }

        var client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(caller.Email!, ModulixApiFactory.Password))).StatusCode);

        var result = await DistributeAsync(client, w.Activity.Id);

        Assert.True(result is { Created: 1, Failed: 0 }, string.Join(";", result.Errors));
        Assert.Equal(activityOwnerInScope ? activityOwner.Id : caller.Id,
            await factory.ScalarAsync<Guid>(w.Tenant.Id, "SELECT [OwnerId] FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task Failed_targets_are_retried_and_keep_a_single_result_row()
    {
        var w = await WorldAsync(2);
        var noCrmWrite = await UserClientAsync(w.Tenant, [.. Manager, .. Crm]);
        Assert.Equal(2, (await DistributeAsync(noCrmWrite, w.Activity.Id)).Failed);
        Assert.Equal(2, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [marketing].[CampaignActivityResults] WHERE [Outcome] = 'Failed'"));

        Assert.Equal(2, (await DistributeAsync(w.Client, w.Activity.Id)).Created);

        Assert.Equal(2, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [marketing].[CampaignActivityResults]"));
        Assert.Equal(2, await factory.ScalarAsync<int>(w.Tenant.Id,
            "SELECT COUNT(*) FROM [marketing].[CampaignActivityResults] WHERE [Outcome] = 'Created' AND [CrmActivityId] IS NOT NULL"));
    }

    [Fact]
    public async Task Financial_user_closes_with_cost_that_is_added_to_the_campaign_total_and_bad_dates_are_rejected()
    {
        var w = await WorldAsync(1);
        var client = await UserClientAsync(w.Tenant, [.. Manager, FinancialsRead, .. Crm]);
        var activity = await CreateActivityAsync(client, new SaveCampaignActivityRequest(
            CampaignId: w.Campaign.Id, Subject: "Maliyetli", Channel: "Appointment", ActualStart: DateTimeOffset.UtcNow.AddDays(10),
            ExcludeContactedWithinDays: 9999));
        var close = $"{Activities}/{activity.Id}/close";

        // Bitiş verilmezse "şimdi" kullanılır; gelecekteki başlangıçtan önce kalır ve reddedilir. Açık bitiş de başlangıçtan önce olamaz.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(close, new CloseCampaignActivityRequest(ActualCost: 250))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync(close, new CloseCampaignActivityRequest(ActualCost: 250, ActualEnd: DateTimeOffset.UtcNow.AddDays(9)))).StatusCode);
        Assert.NotEqual("Done", (await client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{activity.Id}"))!.Status);

        var response = await client.PostAsJsonAsync(close, new CloseCampaignActivityRequest(ActualCost: 250, ActualEnd: DateTimeOffset.UtcNow.AddDays(11)));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var closed = (await response.Content.ReadFromJsonAsync<CampaignActivityDto>())!;
        Assert.Equal(("Done", (decimal?)250m), (closed.Status, closed.ActualCost));
        Assert.Equal(250m, (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{w.Campaign.Id}"))!.ActualCost);
    }

    [Fact]
    public async Task A_reader_without_write_permission_cannot_close_the_activity()
    {
        var w = await WorldAsync(1);
        var reader = await UserClientAsync(w.Tenant, [CampaignsRead, CampaignActivitiesRead, RecipientsRead, FinancialsRead, .. Crm]);

        var response = await reader.PostAsJsonAsync($"{Activities}/{w.Activity.Id}/close", new CloseCampaignActivityRequest(ConfirmOpenActivities: true));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.NotEqual("Done", (await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!.Status);
    }

    [Fact]
    public async Task Activity_report_dataset_counts_by_channel_and_respects_tenant_permission_and_financials()
    {
        const string dataset = "marketing.campaign-activities";
        var w = await WorldAsync(1);
        var spec = new ReportSpecDto { Dataset = dataset, Groups = [new() { Field = "channel" }], Measures = [new() { Aggregation = "count" }] };
        var viewer = await UserClientAsync(w.Tenant, [CoreModule.Permissions.ReadReports, CampaignsRead, CampaignActivitiesRead]);

        var run = await OrgSetup.RunAsync(viewer, spec);
        Assert.Equal("ok", run.Status);
        Assert.Equal(1m, OrgSetup.Cell(Assert.Single(run.Rows), 1));
        var catalog = await OrgSetup.ReadAsync<ReportCatalogDto>(await viewer.GetAsync("/api/reports/catalog"));
        Assert.DoesNotContain(catalog.Datasets.Single(d => d.Key == dataset).Columns, c => c.Field is "budget" or "actualCost");
        Assert.Equal("forbidden", (await OrgSetup.RunAsync(viewer, new ReportSpecDto { Dataset = dataset, Columns = ["subject", "actualCost"] })).Status);

        var outsider = await UserClientAsync(w.Tenant, [CoreModule.Permissions.ReadReports, CampaignsRead]);
        Assert.Equal("forbidden", (await OrgSetup.RunAsync(outsider, spec)).Status);

        var other = await TenantAsync();
        var foreign = await UserClientAsync(other, [CoreModule.Permissions.ReadReports, CampaignsRead, CampaignActivitiesRead]);
        Assert.Empty((await OrgSetup.RunAsync(foreign, spec)).Rows);
    }

    // ---- Yardımcılar ----

    private static async Task SetStatusAsync(HttpClient client, Guid campaignId, string status)
    {
        var current = (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaignId}"))!;
        var response = await client.PostAsJsonAsync($"{Campaigns}/{campaignId}/status", new CampaignStatusRequest(current.Version, status));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<DistributeResult> DistributeAsync(HttpClient client, Guid activityId)
    {
        var response = await client.PostAsync($"{Activities}/{activityId}/distribute", null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<DistributeResult>())!;
    }

    private async Task<World> WorldAsync(int companies)
    {
        var tenant = await TenantAsync();
        var client = await UserClientAsync(tenant, [.. Manager, .. Crm, .. CrmActivities, .. new[] { CoreModule.Permissions.ReadCommunication, CoreModule.Permissions.ManageCommunication }]);
        var ids = new List<Guid>();
        for (var i = 0; i < companies; i++)
        {
            var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Dağıtım {i}", Industry: "Tekstil ve hazır giyim"));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var company = (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
            ids.Add(company.Id);

            var contactResponse = await client.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest($"Kişi{i}", "Soyad"));
            var contact = (await contactResponse.Content.ReadFromJsonAsync<ContactDto>())!;
            await OkAsync(client, "/api/crm/company-contacts", new SaveCompanyContactRequest(company.Id, contact.Id, IsPrimary: true));
            await OkAsync(client, "/api/crm/person-contact-points", new SavePersonContactPointRequest(contact.Id, $"kisi{i}@dag.test", "Email"));
            await ConsentAsync(client, "Email", $"kisi{i}@dag.test", "Granted");
            await OkAsync(client, "/api/crm/person-contact-points", new SavePersonContactPointRequest(contact.Id, Phone(i), "Phone"));
            await ConsentAsync(client, "Phone", Phone(i), "Granted");
        }

        var segmentResponse = await client.PostAsJsonAsync("/api/marketing/segments", new SaveSegmentRequest(
            Code: "dag", Name: "Dağıtım", Target: "Company", Kind: "Dynamic",
            Draft: new JsonObject { ["field"] = "crm.company.industry", ["operator"] = "eq", ["values"] = new JsonArray("Tekstil ve hazır giyim") }.ToJsonString()));
        Assert.Equal(HttpStatusCode.Created, segmentResponse.StatusCode);
        var segment = (await segmentResponse.Content.ReadFromJsonAsync<SegmentDto>())!;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/marketing/segments/{segment.Id}/publish", new SegmentActionRequest())).StatusCode);

        var campaign = await CampaignAsync(client, "dag-1", segment.Id);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"{Campaigns}/{campaign.Id}/audience/snapshot", null)).StatusCode);
        var activity = await ActivityAsync(client, campaign.Id, "PhoneRound");
        return new World(tenant, client, campaign, activity, ids);
    }

    private static string Phone(int i) => $"+90532000{i:D4}";

    private static async Task ConsentAsync(HttpClient client, string channel, string address, string status)
    {
        var consent = new SaveConsentRequest(channel, address, "Marketing", status, "manual", "test-kaniti", null, null, null);
        var response = await client.PutAsJsonAsync("/api/communication/preferences", consent);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<DistributePreviewDto> PreviewAsync(HttpClient client, Guid activityId, DistributeRequest? request = null)
    {
        var response = await client.PostAsJsonAsync($"{Activities}/{activityId}/distribute/preview", request ?? new DistributeRequest());
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<DistributePreviewDto>())!;
    }

    private static async Task<CampaignActivityDto> CreateActivityAsync(HttpClient client, SaveCampaignActivityRequest request)
    {
        var response = await client.PostAsJsonAsync(Activities, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CampaignActivityDto>())!;
    }

    private static async Task OkAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode, $"{url}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<CampaignDto> CampaignAsync(HttpClient client, string code, Guid? segmentId)
    {
        var response = await client.PostAsJsonAsync(Campaigns, new SaveCampaignRequest(
            Code: code, Name: $"Kampanya {code}", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var campaign = (await response.Content.ReadFromJsonAsync<CampaignDto>())!;
        if (segmentId is { } id)
        {
            var entry = await client.PostAsJsonAsync("/api/marketing/campaign-audience", new SaveCampaignAudienceEntryRequest(CampaignId: campaign.Id, Mode: "Include", SegmentId: id));
            Assert.Equal(HttpStatusCode.Created, entry.StatusCode);
        }

        return campaign;
    }

    private static SaveCampaignActivityRequest Save(long version, Guid campaignId, string subject, string? type = null, string? status = null) =>
        new(Version: version, CampaignId: campaignId, Subject: subject, Type: type, Status: status);

    private static async Task<CampaignActivityDto> ActivityAsync(HttpClient client, Guid campaignId, string type)
    {
        var response = await client.PostAsJsonAsync(Activities, Save(0, campaignId, "Telefon", type));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CampaignActivityDto>())!;
    }

    private async Task<Core.Platform.Tenant> TenantAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        return tenant;
    }

    private async Task<HttpClient> UserClientAsync(Core.Platform.Tenant tenant, string[] permissions, RecordScope scope = RecordScope.All)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, scope, user);
        var client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        return client;
    }
}
