using System.Net;
using System.Net.Http.Json;
using Modulix.Modules.Marketing;
using Modulix.Shared.Marketing;

namespace Modulix.IntegrationTests;

/// <summary>Kampanya durumu çalıştırmayı engeller: kapalı durumda onaya gönderme, onay, başlatma, işleme ve dondurma reddedilir; sıra silinmez.</summary>
public partial class CampaignRunTests
{
    [Fact]
    public async Task A_closed_campaign_blocks_runs_until_the_status_opens_again()
    {
        var w = await WorldAsync();
        await SetSettingAsync(w.Preparer, MarketingModule.SettingKeys.Provider, "fake");
        var run = await DraftRunAsync(w);

        await CampaignStatusAsync(w, "Suspended");
        await ActAsync(w.Preparer, run.Id, "submit", expectStatus: HttpStatusCode.Conflict);
        await CampaignStatusAsync(w, "Proposed");
        await ActAsync(w.Preparer, run.Id, "submit");

        await CampaignStatusAsync(w, "Cancelled");
        await ActAsync(w.Approver, run.Id, "approve", expectStatus: HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Preparer.PostAsync($"/api/marketing/campaigns/{w.Campaign.Id}/audience/snapshot", null)).StatusCode);
        await CampaignStatusAsync(w, "Launched");
        await ApproveAsync(w, run);

        await CampaignStatusAsync(w, "Completed");
        await ActAsync(w.Approver, run.Id, "start", expectStatus: HttpStatusCode.Conflict);
        await CampaignStatusAsync(w, "Launched");
        await ActAsync(w.Approver, run.Id, "start");

        await CampaignStatusAsync(w, "Suspended");
        Assert.Equal(HttpStatusCode.Conflict, (await w.Approver.PostAsync($"/api/marketing/campaign-runs/{run.Id}/process", null)).StatusCode);
        var waiting = await SummaryAsync(w.Approver, run.Id);

        await CampaignStatusAsync(w, "Launched");
        Assert.Equal(HttpStatusCode.OK, (await w.Approver.PostAsync($"/api/marketing/campaign-runs/{run.Id}/process", null)).StatusCode);
        Assert.Equal(waiting.Total, (await SummaryAsync(w.Approver, run.Id)).Total);
    }

    [Theory]
    [InlineData("Suspended")]
    [InlineData("Cancelled")]
    [InlineData("Completed")]
    public async Task A_closed_campaign_blocks_resuming_a_paused_run(string status)
    {
        var w = await WorldAsync();
        await SetSettingAsync(w.Preparer, MarketingModule.SettingKeys.Provider, "fake");
        var run = await PreparedRunAsync(w);
        await ApproveAsync(w, run);
        await ActAsync(w.Approver, run.Id, "start");
        await ActAsync(w.Approver, run.Id, "pause");

        await CampaignStatusAsync(w, status);
        Assert.Equal("Paused", (await ActAsync(w.Approver, run.Id, "resume", expectStatus: HttpStatusCode.Conflict)).Status);

        await CampaignStatusAsync(w, "Launched");
        Assert.Equal("Running", (await ActAsync(w.Approver, run.Id, "resume")).Status);
    }

    [Theory]
    [InlineData("Suspended")]
    [InlineData("Cancelled")]
    [InlineData("Completed")]
    public async Task The_worker_skips_the_running_run_of_a_closed_campaign_keeps_the_queue_and_sends_it_after_reopening(string status)
    {
        var w = await WorldAsync();
        await SetSettingAsync(w.Preparer, MarketingModule.SettingKeys.Provider, "fake");
        var run = await PreparedRunAsync(w);
        await ApproveAsync(w, run);
        await ActAsync(w.Approver, run.Id, "start");

        await CampaignStatusAsync(w, status);
        var (blocked, _) = await Worker.RunTenantAsync(w.Tenant.Id, CancellationToken.None);
        Assert.Empty(blocked);   // kapalı kampanyanın çalıştırması tura hiç alınmaz (hata da sayılmaz)
        var waiting = await SummaryAsync(w.Approver, run.Id);
        Assert.Equal(("Running", 5, 5), (waiting.Status, waiting.Total, waiting.Statuses["Queued"]));

        await CampaignStatusAsync(w, "Launched");
        var (processed, completed) = await WorkUntilDoneAsync(w.Tenant.Id);
        Assert.True(completed);
        Assert.True(processed >= 5);
        Assert.Equal("Completed", (await SummaryAsync(w.Approver, run.Id)).Status);
    }

    private static async Task CampaignStatusAsync(World w, string status)
    {
        var current = (await w.Preparer.GetFromJsonAsync<CampaignDto>($"/api/marketing/campaigns/{w.Campaign.Id}"))!;
        var response = await w.Preparer.PostAsJsonAsync($"/api/marketing/campaigns/{w.Campaign.Id}/status", new CampaignStatusRequest(current.Version, status));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
