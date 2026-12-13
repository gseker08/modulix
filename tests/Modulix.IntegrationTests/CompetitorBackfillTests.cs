using Modulix.Modules.Crm.Domain;
using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;

namespace Modulix.IntegrationTests;

/// <summary>
/// AddCrmCompetitors veri taşıma betiği (<see cref="CompetitorBackfillSql.Script"/>): fırsat rakibi satırlarının adından tenant başına rakip ana kaydı
/// açılır ve satırlar bağlanır; ad varyantları (harf/boşluk) tek rakip olur, boş ad bağlanmaz, satırın kendi alanları değişmez,
/// başka tenant etkilenmez ve ikinci çalıştırma değişiklik yapmaz.
/// </summary>
public class CompetitorBackfillTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task Name_variants_become_one_competitor_per_tenant_and_blank_names_stay_unlinked()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        var oppA = await InsertOpportunityAsync(a);
        var oppB = await InsertOpportunityAsync(b);
        await InsertRowAsync(a.Id, oppA, "Acme  Yazılım", "Fiyat", 1);
        await InsertRowAsync(a.Id, oppA, "ACME yazılım ", "Hız", 2);
        await InsertRowAsync(a.Id, oppA, "Başka Rakip", null, 3);
        await InsertRowAsync(a.Id, oppA, "   ", "Boş ad", 4);
        await InsertRowAsync(b.Id, oppB, "acme yazılım", null, 1);

        await RunScriptAsync();

        Assert.Equal(2, await ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[Competitors]"));
        // Ad = en eski satırın boşlukları toplanmış adı.
        Assert.Equal("Acme Yazılım", await ScalarAsync<string>(a.Id, "SELECT [Name] FROM [crm].[Competitors] WHERE [NormalizedName] = N'ACME YAZILIM'"));
        Assert.Equal(2, await ScalarAsync<int>(a.Id,
            "SELECT COUNT(*) FROM [crm].[OpportunityCompetitors] oc JOIN [crm].[Competitors] c ON c.[Id] = oc.[CompetitorId] AND c.[TenantId] = oc.[TenantId] WHERE c.[NormalizedName] = N'ACME YAZILIM'"));
        Assert.Equal(1, await ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[OpportunityCompetitors] WHERE [CompetitorId] IS NULL AND [Notes] = N'4'"));
        // Satırın kendi alanları değişmez.
        Assert.Equal(1, await ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[OpportunityCompetitors] WHERE [Name] = N'ACME yazılım ' AND [Strengths] = N'Hız'"));
        // Ana kayıtta güçlü/zayıf yön boş.
        Assert.Equal(0, await ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[Competitors] WHERE [Strengths] IS NOT NULL OR [Weaknesses] IS NOT NULL"));

        // Başka tenant kendi rakibini alır.
        Assert.Equal(1, await ScalarAsync<int>(b.Id, "SELECT COUNT(*) FROM [crm].[Competitors]"));
        Assert.Equal(1, await ScalarAsync<int>(b.Id, "SELECT COUNT(*) FROM [crm].[OpportunityCompetitors] WHERE [CompetitorId] IS NOT NULL"));
    }

    [Fact]
    public async Task Turkish_dotted_and_dotless_i_variants_match_the_csharp_normalization()
    {
        var a = await factory.CreateTenantAsync();
        var opp = await InsertOpportunityAsync(a);
        await InsertRowAsync(a.Id, opp, "Işık Lojistik", null, 1);
        await InsertRowAsync(a.Id, opp, "IŞIK LOJİSTİK", null, 2);
        await InsertRowAsync(a.Id, opp, "ışık lojistik", null, 3);

        await RunScriptAsync();

        Assert.Equal(1, await ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[Competitors]"));
        Assert.Equal(CompetitorRules.Normalize("Işık Lojistik"), await ScalarAsync<string>(a.Id, "SELECT [NormalizedName] FROM [crm].[Competitors]"));
        Assert.Equal(3, await ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[OpportunityCompetitors] WHERE [CompetitorId] IS NOT NULL"));
    }

    [Fact]
    public async Task Running_the_script_again_changes_nothing()
    {
        var tenant = await factory.CreateTenantAsync();
        var opp = await InsertOpportunityAsync(tenant);
        await InsertRowAsync(tenant.Id, opp, "Tekrar Rakip", "x", 1);
        await InsertRowAsync(tenant.Id, opp, "tekrar  rakip", "y", 2);
        await RunScriptAsync();
        const string state = "SELECT CHECKSUM_AGG(CHECKSUM([Id], [CompetitorId], [Name], [Strengths], [Version])) FROM [crm].[OpportunityCompetitors]";
        int before = await ScalarAsync<int>(tenant.Id, state);
        int competitors = await ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [crm].[Competitors]");
        Assert.Equal(1, competitors);

        await RunScriptAsync();

        Assert.Equal(before, await ScalarAsync<int>(tenant.Id, state));
        Assert.Equal(competitors, await ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [crm].[Competitors]"));
    }

    [Fact]
    public async Task An_existing_competitor_with_the_same_normalized_name_is_reused()
    {
        var tenant = await factory.CreateTenantAsync();
        var opp = await InsertOpportunityAsync(tenant);
        await ScalarAsync<int>(tenant.Id,
            "INSERT INTO [crm].[Competitors] ([Id],[TenantId],[Name],[NormalizedName],[IsActive],[CreatedAt],[UpdatedAt],[Version]) " +
            "VALUES (NEWID(), @t, N'Var Olan', N'VAR OLAN', 1, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1); SELECT 1;", ("@t", tenant.Id));
        await InsertRowAsync(tenant.Id, opp, "var  olan", null, 1);

        await RunScriptAsync();

        Assert.Equal(1, await ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [crm].[Competitors]"));
        Assert.Equal(1, await ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [crm].[OpportunityCompetitors] WHERE [CompetitorId] IS NOT NULL"));
    }

    private Task RunScriptAsync() => factory.ScalarAsync<int>(null, CompetitorBackfillSql.Script + "\nSELECT 1;");

    private async Task<T> ScalarAsync<T>(Guid tenantId, string sql, params (string Name, object Value)[] parameters) =>
        (await factory.ScalarAsync<T>(tenantId, sql, parameters))!;

    // Satır yazmak için fırsat gerekir; tenant'ın yöneticisi API ile bir fırsat açar.
    private async Task<Guid> InsertOpportunityAsync(Core.Platform.Tenant tenant)
    {
        Guid tenantId = tenant.Id;
        await factory.SetModuleAsync(tenantId, "crm", enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenantId, user);
        using var client = factory.CreateBrowserClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var company = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14]));
        Assert.Equal(HttpStatusCode.Created, company.StatusCode);
        var companyId = (await company.Content.ReadFromJsonAsync<CompanyDto>())!.Id;
        var opp = await client.PostAsJsonAsync("/api/crm/opportunities", new SaveOpportunityRequest("Taşıma fırsatı", companyId));
        Assert.Equal(HttpStatusCode.Created, opp.StatusCode);
        return (await opp.Content.ReadFromJsonAsync<OpportunityDto>())!.Id;
    }

    private Task InsertRowAsync(Guid tenantId, Guid opportunityId, string name, string? strengths, int sort) =>
        ScalarAsync<int>(tenantId,
            "INSERT INTO [crm].[OpportunityCompetitors] ([Id],[TenantId],[OpportunityId],[Name],[Strengths],[Notes],[CreatedAt],[UpdatedAt],[Version]) " +
            // Oluşturma zamanı sıra numarasıyla ayrıştırılır: aynı ana düşen iki satırda "en eski satır" rastgele kimliğe kalmasın.
            "VALUES (NEWID(), @t, @o, @n, @s, @i, DATEADD(second, CAST(@i AS int), SYSDATETIMEOFFSET()), SYSDATETIMEOFFSET(), 1); SELECT 1;",
            ("@t", tenantId), ("@o", opportunityId), ("@n", name), ("@s", (object?)strengths ?? DBNull.Value), ("@i", sort.ToString()));
}
