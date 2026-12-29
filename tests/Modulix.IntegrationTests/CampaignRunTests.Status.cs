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

    private static async Task CampaignStatusAsync(World w, string status)
    {
        var current = (await w.Preparer.GetFromJsonAsync<CampaignDto>($"/api/marketing/campaigns/{w.Campaign.Id}"))!;
        var response = await w.Preparer.PostAsJsonAsync($"/api/marketing/campaigns/{w.Campaign.Id}/status", new CampaignStatusRequest(current.Version, status));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
