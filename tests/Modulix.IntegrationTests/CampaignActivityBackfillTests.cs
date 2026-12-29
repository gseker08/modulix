using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Marketing;

namespace Modulix.IntegrationTests;

/// <summary>
/// AddCampaignActivityDynamics veri taşıma betiği (<see cref="CampaignActivityBackfillSql.Script"/>): eski tür kanala taşınır; her tenant'ta çalışır,
/// dolu kanala dokunmaz, tür ve sürüm değişmez, ikinci çalıştırma etkisizdir.
/// </summary>
public class CampaignActivityBackfillTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string State = "SELECT CONCAT([Channel], N'|', [Type], N'|', [Priority]) FROM [marketing].[CampaignActivities] WHERE [Subject] = @s";
    private const string Versions = "SELECT CAST(SUM([Version]) AS int) FROM [marketing].[CampaignActivities]";

    [Fact]
    public async Task Legacy_types_are_moved_to_channels_for_every_tenant_and_only_once()
    {
        var a = await ActivitiesAsync("tel", "etkinlik", "posta", "diger", "dolu");
        var b = await ActivitiesAsync("tel");
        await LegacyAsync(a, "tel", "PhoneRound", "Other");
        await LegacyAsync(a, "etkinlik", "Event", "Other");
        await LegacyAsync(a, "posta", "Mail", "Other");
        await LegacyAsync(a, "diger", "Other", "Other");
        await LegacyAsync(a, "dolu", "Mail", "Email");
        await LegacyAsync(b, "tel", "PhoneRound", "Other");
        int version = await ScalarAsync<int>(a, Versions);

        await RunScriptAsync();
        await RunScriptAsync();

        Assert.Equal("Phone|PhoneRound|Normal", await StateAsync(a, "tel"));
        Assert.Equal("Appointment|Event|Normal", await StateAsync(a, "etkinlik"));
        Assert.Equal("Letter|Mail|Normal", await StateAsync(a, "posta"));
        Assert.Equal("Other|Other|Normal", await StateAsync(a, "diger"));
        Assert.Equal("Email|Mail|Normal", await StateAsync(a, "dolu"));
        Assert.Equal("Phone|PhoneRound|Normal", await StateAsync(b, "tel"));
        Assert.Equal(version, await ScalarAsync<int>(a, Versions));
    }

    private Task RunScriptAsync() => factory.ScalarAsync<int>(null, CampaignActivityBackfillSql.Script + "\nSELECT 1;");

    private async Task<T> ScalarAsync<T>(Guid tenantId, string sql, params (string Name, object Value)[] parameters) =>
        (await factory.ScalarAsync<T>(tenantId, sql, parameters))!;

    private Task<string> StateAsync(Guid tenantId, string subject) => ScalarAsync<string>(tenantId, State, ("@s", subject));

    private Task LegacyAsync(Guid tenantId, string subject, string type, string channel) =>
        ScalarAsync<int>(tenantId,
            "UPDATE [marketing].[CampaignActivities] SET [Type] = @t, [Channel] = @c WHERE [Subject] = @s; SELECT 1;",
            ("@s", subject), ("@t", type), ("@c", channel));

    private async Task<Guid> ActivitiesAsync(params string[] subjects)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "marketing", enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        using var client = factory.CreateBrowserClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var created = await client.PostAsJsonAsync("/api/marketing/campaigns",
            new SaveCampaignRequest(Code: "tasima", Name: "Taşıma", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var campaign = (await created.Content.ReadFromJsonAsync<CampaignDto>())!;
        foreach (string subject in subjects)
        {
            var activity = await client.PostAsJsonAsync("/api/marketing/campaign-activities",
                new SaveCampaignActivityRequest(CampaignId: campaign.Id, Subject: subject));
            Assert.Equal(HttpStatusCode.Created, activity.StatusCode);
        }

        return tenant.Id;
    }
}
