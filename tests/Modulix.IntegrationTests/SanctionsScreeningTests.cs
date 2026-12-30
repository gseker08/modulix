using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Sanctions;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using Modulix.Shared.Sanctions;

namespace Modulix.IntegrationTests;

/// <summary>Taraf taraması ve karar kuralları (ADR-0085): tetik SQL farkıdır, tekrar çalıştırma çoğaltmaz, karar parmak izi değişene dek korunur.</summary>
[Collection(SanctionsTestData.Collection)]
public sealed class SanctionsScreeningTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Companies = "/api/crm/companies";
    private const string Listed = "Zorvan Kelmar Dastu";

    private static readonly FakeEntry Target = new("100", Listed);

    // Küçülme kuralına takılmadan kayıt çıkarıp ekleyebilmek için sabit kayıtlar.
    private static readonly FakeEntry[] Fillers =
    [
        new("901", "Pirlan Vosko Termid"), new("902", "Belkan Orvi Suntar"), new("903", "Nesvik Altor Grun"),
    ];

    [Fact]
    public async Task Listedeki_adla_taraf_tek_bekleyen_eslesme_uretir_ve_is_tekrarinda_cogalmaz()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync(Target);
        RecordResponse listed = await CreatePartyAsync(admin, Listed);
        RecordResponse other = await CreatePartyAsync(admin, "Alakasız Kuru Temizleme");

        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);

        SanctionsMatchDto match = Assert.Single(await SanctionsTestData.MatchesAsync(admin));
        Assert.Equal(listed.Id, match.PartyId);
        Assert.Equal((SanctionsMatchStatuses.Pending, "ofac", "100", "name"), (match.Status, match.Source, match.EntryKey, match.MatchKind));
        Assert.Empty(await SanctionsTestData.MatchesAsync(admin, other.Id));
        Assert.Equal(2, await CountAsync<SanctionsScreeningState>(tenant.Id));
        Assert.Equal(1, await CountAsync<SanctionsMatch>(tenant.Id));
    }

    [Fact]
    public async Task Ad_degisikligi_genel_kayit_ucundan_ve_crm_firma_ucundan_eslesme_uretir()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync(Target);
        RecordResponse party = await CreatePartyAsync(admin, "Sıradan Ambalaj");
        HttpResponseMessage created = await admin.PostAsJsonAsync(Companies, new SaveCompanyRequest("Olağan Mobilya"));
        CompanyDto company = await ReadAsync<CompanyDto>(created);
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        Assert.Empty(await SanctionsTestData.MatchesAsync(admin));

        await RenamePartyAsync(admin, party, Listed);
        await ReadAsync<CompanyDto>(await admin.PutAsJsonAsync($"{Companies}/{company.Id}", new SaveCompanyRequest(Listed, Version: company.Version)));
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);

        IReadOnlyList<SanctionsMatchDto> matches = await SanctionsTestData.MatchesAsync(admin);
        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, m => m.PartyId == party.Id);
        Assert.Contains(matches, m => m.PartyId == company.PartyId);
    }

    [Fact]
    public async Task Yeni_surumde_eklenen_kayit_mevcut_tarafta_eslesme_uretir_listeden_cikan_delisted_olur()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync();
        RecordResponse party = await CreatePartyAsync(admin, Listed);
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        Assert.Empty(await SanctionsTestData.MatchesAsync(admin));

        await SanctionsTestData.LoadAsync(factory, [Target, .. Fillers]);
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        SanctionsMatchDto match = Assert.Single(await SanctionsTestData.MatchesAsync(admin, party.Id));
        Assert.Equal(SanctionsMatchStatuses.Pending, match.Status);

        await SanctionsTestData.LoadAsync(factory, Fillers);
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        Assert.Equal(SanctionsMatchStatuses.Delisted, Assert.Single(await SanctionsTestData.MatchesAsync(admin, party.Id)).Status);
    }

    [Fact]
    public async Task Yanlis_eslesme_karari_degismedikce_korunur_ad_ya_da_liste_kaydi_degisince_yeniden_bekler()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync(Target);
        RecordResponse party = await CreatePartyAsync(admin, Listed);
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        SanctionsMatchDto match = Assert.Single(await SanctionsTestData.MatchesAsync(admin));
        await DecideAsync(admin, match, SanctionsMatchStatuses.FalsePositive, "Farklı kuruluş");

        // Kayıt değişmeyen yeni sürüm: karar kalır.
        await SanctionsTestData.LoadAsync(factory, [Target, .. Fillers, new FakeEntry("904", "Marsik Deltun Ovra")]);
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        Assert.Equal(SanctionsMatchStatuses.FalsePositive, Assert.Single(await SanctionsTestData.MatchesAsync(admin)).Status);

        // Liste kaydı değişir (yeni takma ad): yeniden bekler, eski karar geçmişte durur.
        await SanctionsTestData.LoadAsync(factory, [Target with { Alias = "Ovra Kelmar Ticaret" }, .. Fillers]);
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        SanctionsMatchDetailDto reopened = await DetailAsync(admin, match.Id);
        Assert.Equal(SanctionsMatchStatuses.Pending, reopened.Match.Status);
        Assert.Equal(SanctionsMatchStatuses.FalsePositive, Assert.Single(reopened.Decisions).Decision);

        // Taraf adı değişir (hâlâ eşleşir): karar yine yeniden istenir.
        await DecideAsync(admin, reopened.Match, SanctionsMatchStatuses.FalsePositive, "Yine farklı");
        party = await ReadAsync<RecordResponse>(await admin.GetAsync($"{Parties}/{party.Id}"));
        await RenamePartyAsync(admin, party, Listed + " Ltd.");
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        SanctionsMatchDetailDto renamed = await DetailAsync(admin, match.Id);
        Assert.Equal(SanctionsMatchStatuses.Pending, renamed.Match.Status);
        Assert.Equal(2, renamed.Decisions.Count);
    }

    [Fact]
    public async Task Eslesmeli_taraf_silinebilir_gecmis_kalir_bekleyen_gecersiz_olur()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync(Target);
        RecordResponse confirmed = await CreatePartyAsync(admin, Listed);
        RecordResponse pending = await CreatePartyAsync(admin, "Dastu Zorvan Kelmar");
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        SanctionsMatchDto first = Assert.Single(await SanctionsTestData.MatchesAsync(admin, confirmed.Id));
        SanctionsMatchDto second = Assert.Single(await SanctionsTestData.MatchesAsync(admin, pending.Id));
        await DecideAsync(admin, first, SanctionsMatchStatuses.Confirmed, "Aynı kuruluş");

        foreach (RecordResponse party in new[] { confirmed, pending })
        {
            HttpResponseMessage deleted = await admin.DeleteAsync($"{Parties}/{party.Id}?version={party.Version}");
            Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync());
        }

        await SanctionsTestData.RunJobAsync(factory, tenant.Id);

        SanctionsMatchDetailDto kept = await DetailAsync(admin, first.Id);
        Assert.Equal(SanctionsMatchStatuses.Confirmed, kept.Match.Status);
        Assert.Single(kept.Decisions);
        Assert.Equal(SanctionsMatchStatuses.Obsolete, (await DetailAsync(admin, second.Id)).Match.Status);
        Assert.Equal(0, await CountAsync<SanctionsScreeningState>(tenant.Id));
    }

    [Fact]
    public async Task Eslesmeli_firma_crm_birlestirmesiyle_kaldirilabilir()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync(Target);
        CompanyDto target = await ReadAsync<CompanyDto>(await admin.PostAsJsonAsync(Companies, new SaveCompanyRequest("Temiz Hedef Sanayi")));
        CompanyDto source = await ReadAsync<CompanyDto>(await admin.PostAsJsonAsync(Companies, new SaveCompanyRequest(Listed)));
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);
        SanctionsMatchDto match = Assert.Single(await SanctionsTestData.MatchesAsync(admin, source.PartyId));

        HttpResponseMessage merged = await admin.PostAsJsonAsync(
            $"{Companies}/{target.Id}/merge", new MergeRecordsRequest(source.Id, source.Version, target.Version, []));
        Assert.True(merged.IsSuccessStatusCode, await merged.Content.ReadAsStringAsync());
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);

        SanctionsMatchDetailDto detail = await DetailAsync(admin, match.Id);
        Assert.Equal(SanctionsMatchStatuses.Obsolete, detail.Match.Status);
        Assert.Equal(Listed, detail.SubjectName);
    }

    [Fact]
    public async Task Vergi_numarasi_tam_eslesirse_ad_farkli_olsa_da_eslesme_uretir()
    {
        (Tenant tenant, HttpClient admin) = await SetUpAsync(new FakeEntry("200", "Marsik Deltun Ovra", TaxId: "7788990011"));
        RecordResponse party = await CreatePartyAsync(admin, "Bambaşka Gıda", "7788990011");

        await SanctionsTestData.RunJobAsync(factory, tenant.Id);

        SanctionsMatchDto match = Assert.Single(await SanctionsTestData.MatchesAsync(admin, party.Id));
        Assert.Equal(("taxNumber", "200"), (match.MatchKind, match.EntryKey));
        Assert.Equal("7788990011", (await DetailAsync(admin, match.Id)).SubjectTaxNumber);
    }

    [Fact]
    public async Task Liste_yokken_sonuc_temiz_degil_yapilamadidir_ve_is_bir_sey_yazmaz()
    {
        await SanctionsTestData.ResetAsync(factory);
        (Tenant tenant, HttpClient admin) = await SanctionsTestData.TenantAsync(factory);
        RecordResponse party = await CreatePartyAsync(admin, Listed);

        SanctionsScreenResponse free = await ReadAsync<SanctionsScreenResponse>(
            await admin.PostAsJsonAsync("/api/sanctions/screen", new SanctionsScreenRequest(Listed, null, null, null)));
        SanctionsScreenResponse byParty = await ReadAsync<SanctionsScreenResponse>(
            await admin.PostAsync($"/api/sanctions/parties/{party.Id}/screen", null));
        await SanctionsTestData.RunJobAsync(factory, tenant.Id);

        Assert.Equal("unavailable", free.Status);
        Assert.Equal("unavailable", byParty.Status);
        Assert.Empty(free.ListVersions);
        Assert.Equal(0, await CountAsync<SanctionsScreeningState>(tenant.Id));
        Assert.Equal(0, await CountAsync<SanctionsMatch>(tenant.Id));
    }

    private async Task<(Tenant Tenant, HttpClient Admin)> SetUpAsync(params FakeEntry[] listed)
    {
        await SanctionsTestData.ResetAsync(factory);
        await SanctionsTestData.LoadAsync(factory, [.. listed, .. Fillers]);
        return await SanctionsTestData.TenantAsync(factory);
    }

    private async Task<int> CountAsync<T>(Guid tenantId)
        where T : class
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Set<T>().CountAsync();
    }

    private static async Task<RecordResponse> CreatePartyAsync(HttpClient client, string name, string? taxNumber = null)
    {
        JsonObject values = new() { ["name"] = name };
        if (taxNumber is not null)
        {
            values["taxNumber"] = taxNumber;
        }

        return await ReadAsync<RecordResponse>(await client.PostAsJsonAsync(Parties, new RecordWriteRequest(values)));
    }

    private static async Task RenamePartyAsync(HttpClient client, RecordResponse party, string name) =>
        await ReadAsync<RecordResponse>(await client.PutAsJsonAsync(
            $"{Parties}/{party.Id}", new RecordWriteRequest(new JsonObject { ["name"] = name }, party.Version)));

    private static async Task DecideAsync(HttpClient client, SanctionsMatchDto match, string decision, string reason)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            $"/api/sanctions/matches/{match.Id}/decision", new SanctionsDecisionRequest(decision, reason, match.Version));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<SanctionsMatchDetailDto> DetailAsync(HttpClient client, Guid id) =>
        await ReadAsync<SanctionsMatchDetailDto>(await client.GetAsync($"/api/sanctions/matches/{id}"));

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
