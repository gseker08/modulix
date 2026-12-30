using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Persistence.Migrations;
using Modulix.Infrastructure.Sanctions;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using Modulix.Shared.Sanctions;

namespace Modulix.IntegrationTests;

/// <summary>Yaptırım uçlarında doğrulama, tenant izolasyonu, yetki, kayıt görünürlüğü ve denetim kaydı (ADR-0085).</summary>
[Collection(SanctionsTestData.Collection)]
public sealed class SanctionsAccessTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Listed = "Zorvan Kelmar Dastu";
    private const string Read = "core.sanctions.read";
    private const string Screen = "core.sanctions.screen";
    private const string Review = "core.sanctions.review";

    // core.party okuma izninin ayrı anahtarı yoktur: ortak kaydı kullanan modülün izninden gelir.
    private const string PartyRead = "crm.companies.read";

    [Fact]
    public async Task Gecersiz_karar_ve_ad_reddedilir_eski_surumle_karar_cakisir()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync();
        SanctionsMatchDto match = await MatchAsync(tenant, admin);

        foreach (SanctionsDecisionRequest invalid in new[]
        {
            new SanctionsDecisionRequest(SanctionsMatchStatuses.Confirmed, "  ", match.Version),
            new SanctionsDecisionRequest("bilinmeyen", "Gerekçe", match.Version),
            new SanctionsDecisionRequest(SanctionsMatchStatuses.Delisted, "Gerekçe", match.Version),
        })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await DecideAsync(admin, match.Id, invalid)).StatusCode);
        }

        SanctionsDecisionRequest valid = new(SanctionsMatchStatuses.Confirmed, "Aynı kuruluş", match.Version);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(admin, match.Id, valid)).StatusCode);
        HttpResponseMessage stale = await DecideAsync(admin, match.Id, valid);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("version-conflict", (await stale.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());

        foreach (string name in new[] { "", "   ", new string('a', 301) })
        {
            HttpResponseMessage response = await admin.PostAsJsonAsync("/api/sanctions/screen", new SanctionsScreenRequest(name, null, null, null));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }
    }

    [Fact]
    public async Task Bir_firma_otekinin_eslesmesini_goremez_ve_karar_veremez()
    {
        (Tenant a, HttpClient adminA) = await SetUpAsync();
        (Tenant b, HttpClient adminB) = await SanctionsTestData.TenantAsync(factory);
        RecordResponse partyA = await CreatePartyAsync(adminA, Listed);
        await CreatePartyAsync(adminB, Listed);

        await SanctionsTestData.RunJobAsync(factory, a.Id);
        Assert.Equal((1, 0), (await RowsAsync(a.Id), await RowsAsync(b.Id)));
        await SanctionsTestData.RunJobAsync(factory, b.Id);
        Assert.Equal((1, 1), (await RowsAsync(a.Id), await RowsAsync(b.Id)));

        SanctionsMatchDto matchA = Assert.Single(await SanctionsTestData.MatchesAsync(adminA));
        SanctionsMatchDto matchB = Assert.Single(await SanctionsTestData.MatchesAsync(adminB));
        Assert.NotEqual(matchA.Id, matchB.Id);
        Assert.Empty(await SanctionsTestData.MatchesAsync(adminB, partyA.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/sanctions/matches/{matchA.Id}")).StatusCode);
        SanctionsDecisionRequest decision = new(SanctionsMatchStatuses.FalsePositive, "Gerekçe", matchA.Version);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(adminB, matchA.Id, decision)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsync($"/api/sanctions/parties/{partyA.Id}/screen", null)).StatusCode);
        Assert.Equal(SanctionsMatchStatuses.Pending, Assert.Single(await SanctionsTestData.MatchesAsync(adminA)).Status);
    }

    [Fact]
    public async Task Izinsiz_kullanici_alti_uctan_403_alir_yalniz_okuyan_karar_veremez_ve_tarayamaz()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync();
        SanctionsMatchDto match = await MatchAsync(tenant, admin);
        SanctionsDecisionRequest decision = new(SanctionsMatchStatuses.Confirmed, "Gerekçe", match.Version);
        SanctionsScreenRequest screen = new(Listed, null, null, null);

        using HttpClient none = await SanctionsTestData.UserAsync(factory, tenant, [PartyRead]);
        HttpResponseMessage[] responses =
        [
            await none.GetAsync("/api/sanctions/lists"),
            await none.GetAsync("/api/sanctions/matches"),
            await none.GetAsync($"/api/sanctions/matches/{match.Id}"),
            await none.PostAsync($"/api/sanctions/parties/{match.PartyId}/screen", null),
            await none.PostAsJsonAsync("/api/sanctions/screen", screen),
            await DecideAsync(none, match.Id, decision),
        ];
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));

        using HttpClient reader = await SanctionsTestData.UserAsync(factory, tenant, [Read, PartyRead]);
        Assert.Single(await SanctionsTestData.MatchesAsync(reader));
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(reader, match.Id, decision)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/sanctions/parties/{match.PartyId}/screen", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/sanctions/screen", screen)).StatusCode);
    }

    [Fact]
    public async Task Liste_taraf_arama_ve_karar_verilenler_suzgeciyle_daralir_taraf_turu_doner()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync();
        SanctionsMatchDto match = await MatchAsync(tenant, admin);
        Assert.Equal("organization", match.PartyKind);

        async Task<int> CountAsync(string query) =>
            (await admin.GetFromJsonAsync<SanctionsMatchPageDto>($"/api/sanctions/matches?{query}"))!.TotalCount;

        Assert.Equal(1, await CountAsync($"partyId={match.PartyId}&search=kelmar"));
        Assert.Equal(0, await CountAsync("search=bulunmayanad"));
        Assert.Equal((1, 0), (await CountAsync("status=pending"), await CountAsync("status=decided")));
        SanctionsDecisionRequest decision = new(SanctionsMatchStatuses.FalsePositive, "Gerekçe", match.Version);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(admin, match.Id, decision)).StatusCode);
        Assert.Equal((0, 1), (await CountAsync("status=pending"), await CountAsync("status=decided")));
    }

    [Fact]
    public async Task Taraf_okuma_izni_olmayan_eslesmeyi_goremez()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync();
        SanctionsMatchDto match = await MatchAsync(tenant, admin);
        using HttpClient user = await SanctionsTestData.UserAsync(factory, tenant, [Read, Screen, Review]);

        SanctionsMatchPageDto page = (await user.GetFromJsonAsync<SanctionsMatchPageDto>("/api/sanctions/matches"))!;
        Assert.Equal((0, 0), (page.Items.Count, page.TotalCount));
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync($"/api/sanctions/matches/{match.Id}")).StatusCode);
        SanctionsDecisionRequest decision = new(SanctionsMatchStatuses.Confirmed, "Gerekçe", match.Version);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(user, match.Id, decision)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.PostAsync($"/api/sanctions/parties/{match.PartyId}/screen", null)).StatusCode);
    }

    [Fact]
    public async Task Kayit_kapsami_disindaki_tarafin_eslesmesi_listede_sayimda_ve_ayrintida_donmez()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync();
        HttpResponseMessage created = await admin.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(Listed));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        CompanyDto company = (await created.Content.ReadFromJsonAsync<CompanyDto>())!;
        RecordResponse open = await CreatePartyAsync(admin, "Dastu Zorvan Kelmar");
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        SanctionsMatchDto hidden = Assert.Single(await SanctionsTestData.MatchesAsync(admin, company.PartyId));

        using HttpClient own = await SanctionsTestData.UserAsync(
            factory, tenant, [Read, Screen, Review, PartyRead], RecordScope.Own);

        SanctionsMatchPageDto page = (await own.GetFromJsonAsync<SanctionsMatchPageDto>("/api/sanctions/matches"))!;
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(open.Id, Assert.Single(page.Items).PartyId);
        Assert.Empty(await SanctionsTestData.MatchesAsync(own, company.PartyId));
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/sanctions/matches/{hidden.Id}")).StatusCode);
        SanctionsDecisionRequest decision = new(SanctionsMatchStatuses.Confirmed, "Gerekçe", hidden.Version);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(own, hidden.Id, decision)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.PostAsync($"/api/sanctions/parties/{company.PartyId}/screen", null)).StatusCode);
    }

    [Fact]
    public async Task Karar_ve_elle_tarama_denetime_yazilir_karar_degerinde_taraf_adi_yoktur()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync();
        SanctionsMatchDto match = await MatchAsync(tenant, admin);
        SanctionsDecisionRequest decision = new(SanctionsMatchStatuses.Confirmed, "Belge incelendi", match.Version);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(admin, match.Id, decision)).StatusCode);
        Assert.True((await admin.PostAsync($"/api/sanctions/parties/{match.PartyId}/screen", null)).IsSuccessStatusCode);
        Assert.True((await admin.PostAsJsonAsync("/api/sanctions/screen", new SanctionsScreenRequest(Listed, null, null, null))).IsSuccessStatusCode);

        using IServiceScope scope = factory.OpenScope(tenant.Id);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var decided = Assert.Single(await db.AuditLog.AsNoTracking().Where(a => a.EntityKey == "core.sanctions-match").ToListAsync());
        Assert.Equal(match.Id, decided.RecordId);
        Assert.Contains("Belge incelendi", decided.Changes);
        Assert.DoesNotContain("Zorvan", decided.Changes);
        var screenings = await db.AuditLog.AsNoTracking().Where(a => a.EntityKey == "core.sanctions-screening").ToListAsync();
        Assert.Equal(2, screenings.Count);
        Assert.Contains(screenings, s => s.RecordId == match.PartyId);
    }

    [Fact]
    public async Task Migration_ayar_yonetimi_olan_role_uc_yaptirim_iznini_verir()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        var manager = await factory.CreateRoleAsync(tenant.Id, ["core.settings.manage"]);
        var other = await factory.CreateRoleAsync(tenant.Id, [PartyRead]);

        // Testler aynı veritabanını paylaştığı için migration SQL'i yalnızca bu testin tenant'ında çalıştırılır.
        const string source = "FROM [platform].[Tenants];";
        List<string> grants =
        [
            .. new CoreSanctionsScreening().UpOperations.OfType<SqlOperation>()
                .Select(o => o.Sql)
                .Where(sql => sql.Contains("core.sanctions.", StringComparison.Ordinal)),
        ];
        Assert.Equal(3, grants.Count);
        using (IServiceScope scope = factory.OpenScope(null))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            foreach (string grant in grants)
            {
                Assert.Contains(source, grant);
                await db.Database.ExecuteSqlRawAsync(grant.Replace(source, $"FROM [platform].[Tenants] WHERE [Id] = '{tenant.Id}';"));
            }
        }

        const string permissions = "SELECT [Permissions] FROM [core].[Roles] WHERE [Id] = @id";
        string granted = (await factory.ScalarAsync<string>(tenant.Id, permissions, ("@id", manager.Id)))!;
        Assert.All(new[] { Read, Screen, Review }, p => Assert.Contains(p, granted));
        Assert.DoesNotContain("core.sanctions.", await factory.ScalarAsync<string>(tenant.Id, permissions, ("@id", other.Id)));
    }

    private async Task<(Tenant Tenant, HttpClient Admin)> SetUpAsync()
    {
        await SanctionsTestData.ResetAsync(factory);
        await SanctionsTestData.LoadAsync(factory, new FakeEntry("100", Listed));
        return await SanctionsTestData.TenantAsync(factory);
    }

    /// <summary>Listedeki adla bir taraf açar, taramayı çalıştırır ve tek eşleşmeyi döndürür.</summary>
    private async Task<SanctionsMatchDto> MatchAsync(Tenant tenant, HttpClient admin)
    {
        await CreatePartyAsync(admin, Listed);
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        return Assert.Single(await SanctionsTestData.MatchesAsync(admin));
    }

    private async Task<int> RowsAsync(Guid tenantId)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        List<SanctionsMatch> matches = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Set<SanctionsMatch>().ToListAsync();
        Assert.All(matches, m => Assert.Equal(tenantId, m.TenantId));
        return matches.Count;
    }

    private static async Task<RecordResponse> CreatePartyAsync(HttpClient client, string name)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Parties, new RecordWriteRequest(new JsonObject { ["name"] = name }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static Task<HttpResponseMessage> DecideAsync(HttpClient client, Guid id, SanctionsDecisionRequest request) =>
        client.PostAsJsonAsync($"/api/sanctions/matches/{id}/decision", request);
}
