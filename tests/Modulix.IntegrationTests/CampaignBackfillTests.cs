using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Marketing;

namespace Modulix.IntegrationTests;

/// <summary>
/// AddCampaignDynamicsFields veri taşıma betiği (<see cref="CampaignBackfillSql.Script"/>): "Draft" → "Proposed", Amaç → boş Teklif, elle maliyet → boş
/// Diğer maliyet; her tenant'ta çalışır, dolu hedefe dokunmaz, sürüm artmaz ve ikinci çalıştırma değişiklik yapmaz.
/// </summary>
public class CampaignBackfillTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string State = "SELECT CONCAT([Status], N'|', [Offer], N'|', [MiscCost], N'|', [Purpose], N'|', [ActualCost], N'|', [Type]) FROM [marketing].[Campaigns] WHERE [Code] = @c";

    [Fact]
    public async Task Legacy_values_are_moved_for_every_tenant_without_overwriting_and_only_once()
    {
        var a = await CampaignsAsync("eski", "dolu", "arsiv");
        var b = await CampaignsAsync("eski");
        await LegacyAsync(a, "eski", "Draft", "Demo talebi", 150m, null, null);
        await LegacyAsync(a, "dolu", "Draft", "Eski amaç", 10m, "Yeni teklif", 99m);
        await LegacyAsync(a, "arsiv", "Archived", null, null, null, null);
        await LegacyAsync(b, "eski", "Draft", "B amacı", 20m, null, null);
        int version = await ScalarAsync<int>(a, "SELECT CAST(SUM([Version]) AS int) FROM [marketing].[Campaigns]");

        await RunScriptAsync();
        await RunScriptAsync();

        Assert.Equal("Proposed|Demo talebi|150.00|Demo talebi|150.00|Other", await StateAsync(a, "eski"));
        Assert.Equal("Proposed|Yeni teklif|99.00|Eski amaç|10.00|Other", await StateAsync(a, "dolu"));
        Assert.Equal("Archived|||||Other", await StateAsync(a, "arsiv"));
        Assert.Equal("Proposed|B amacı|20.00|B amacı|20.00|Other", await StateAsync(b, "eski"));
        Assert.Equal(version, await ScalarAsync<int>(a, "SELECT CAST(SUM([Version]) AS int) FROM [marketing].[Campaigns]"));
    }

    private Task RunScriptAsync() => factory.ScalarAsync<int>(null, CampaignBackfillSql.Script + "\nSELECT 1;");

    private async Task<T> ScalarAsync<T>(Guid tenantId, string sql, params (string Name, object Value)[] parameters) =>
        (await factory.ScalarAsync<T>(tenantId, sql, parameters))!;

    private Task<string> StateAsync(Guid tenantId, string code) => ScalarAsync<string>(tenantId, State, ("@c", code));

    private Task LegacyAsync(Guid tenantId, string code, string status, string? purpose, decimal? cost, string? offer, decimal? misc) =>
        ScalarAsync<int>(tenantId,
            "UPDATE [marketing].[Campaigns] SET [Status] = @s, [Purpose] = @p, [ActualCost] = @a, [Offer] = @o, [MiscCost] = @m WHERE [Code] = @c; SELECT 1;",
            ("@c", code), ("@s", status), ("@p", (object?)purpose ?? DBNull.Value), ("@a", (object?)cost ?? DBNull.Value),
            ("@o", (object?)offer ?? DBNull.Value), ("@m", (object?)misc ?? DBNull.Value));

    private async Task<Guid> CampaignsAsync(params string[] codes)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "marketing", enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        using var client = factory.CreateBrowserClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        foreach (string code in codes)
        {
            var created = await client.PostAsJsonAsync("/api/marketing/campaigns",
                new SaveCampaignRequest(Code: code, Name: code, Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact"));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        return tenant.Id;
    }
}
