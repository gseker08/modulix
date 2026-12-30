using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modulix.Api.Jobs;
using Modulix.Api.Sanctions;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Sanctions;
using Modulix.Core.Platform;
using Modulix.Core.Sanctions;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Sanctions;
using Modulix.Shared.Auth;
using Modulix.Shared.Sanctions;

namespace Modulix.IntegrationTests;

/// <summary>Testte uydurulan liste kaydı (gerçek kişi ya da kuruluş adı kullanılmaz).</summary>
internal sealed record FakeEntry(string Uid, string Name, string? TaxId = null, string? Alias = null);

/// <summary>Dış ağa çıkmayan indirici: adres başına testin verdiği içeriği ya da hatayı döndürür.</summary>
internal sealed class FakeSanctionsDownloader : ISanctionsListDownloader
{
    private readonly ConcurrentDictionary<string, byte[]> contents = new(StringComparer.Ordinal);

    private int calls;

    public int Calls => calls;

    public void Set(string url, byte[] content) => contents[url] = content;

    public void Fail(string url) => contents.TryRemove(url, out _);

    public Task<byte[]> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref calls);
        return contents.TryGetValue(url, out byte[]? content)
            ? Task.FromResult(content)
            : Task.FromException<byte[]>(new HttpRequestException("indirilemedi"));
    }
}

/// <summary>
/// Yaptırım testlerinin ortak yardımcıları. Liste tabloları platform genelidir: üç sınıf aynı xUnit koleksiyonundadır (sırayla koşar) ve her test
/// listeyi <see cref="ResetAsync"/> ile boşaltıp kendi verisini yükler.
/// </summary>
internal static class SanctionsTestData
{
    public const string Collection = "Sanctions";

    public const string OfacUrl = "https://liste.invalid/ofac";

    public const string MasakUrlPrefix = "https://liste.invalid/masak/";

    public static readonly string[] MasakPrograms = ["6415-md6", "6415-md7", "7262-md3"];

    public static WebApplicationFactory<Program> Host(ModulixApiFactory factory) => factory.SharedHost("sanctions", builder =>
    {
        builder.UseSetting("Sanctions:Sources:ofac:Url", OfacUrl);
        foreach (string program in MasakPrograms)
        {
            builder.UseSetting($"Sanctions:Sources:masak:Files:{program}", MasakUrlPrefix + program);
        }

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISanctionsListDownloader>();
            services.AddSingleton<ISanctionsListDownloader>(new FakeSanctionsDownloader());
        });
    });

    public static FakeSanctionsDownloader Downloader(ModulixApiFactory factory) =>
        (FakeSanctionsDownloader)Host(factory).Services.GetRequiredService<ISanctionsListDownloader>();

    public static async Task ResetAsync(ModulixApiFactory factory)
    {
        using IServiceScope scope = factory.OpenScope(null);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.Set<SanctionsSourceState>().ExecuteDeleteAsync();
        await db.Set<SanctionsListEntry>().ExecuteDeleteAsync();
        await db.Set<SanctionsListVersion>().ExecuteDeleteAsync();
    }

    public static byte[] Ofac(params FakeEntry[] entries)
    {
        StringBuilder xml = new("<sdnList>");
        foreach (FakeEntry entry in entries)
        {
            xml.Append($"<sdnEntry><uid>{entry.Uid}</uid><lastName>{SecurityElement.Escape(entry.Name)}</lastName><sdnType>Entity</sdnType>");
            if (entry.Alias is not null)
            {
                xml.Append($"<akaList><aka><lastName>{SecurityElement.Escape(entry.Alias)}</lastName></aka></akaList>");
            }

            if (entry.TaxId is not null)
            {
                xml.Append($"<idList><id><idType>Tax ID No.</idType><idNumber>{entry.TaxId}</idNumber></id></idList>");
            }

            xml.Append("</sdnEntry>");
        }

        return Encoding.UTF8.GetBytes(xml.Append("</sdnList>").ToString());
    }

    public static async Task<SanctionsRefreshResult> RefreshAsync(ModulixApiFactory factory, SanctionsSource source)
    {
        using IServiceScope scope = Host(factory).Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<SanctionsListRefresh>().RefreshAsync(source, CancellationToken.None);
    }

    /// <summary>OFAC listesini verilen kayıtlarla yükler ve yeni sürüm açıldığını doğrular.</summary>
    public static async Task LoadAsync(ModulixApiFactory factory, params FakeEntry[] entries)
    {
        Downloader(factory).Set(OfacUrl, Ofac(entries));
        SanctionsRefreshResult result = await RefreshAsync(factory, SanctionsSource.Ofac);
        Assert.Equal(SanctionsRefreshOutcome.Updated, result.Outcome);
    }

    public static async Task<ModuleJobRun> RunJobAsync(ModulixApiFactory factory, Guid tenantId)
    {
        ModuleJobRun run = await factory.Services.GetRequiredService<ModuleJobRunner>()
            .RunTenantAsync(SanctionsScreeningJob.JobKey, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        return run;
    }

    public static async Task<HttpClient> LoginAsync(ModulixApiFactory factory, ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    public static async Task<HttpClient> UserAsync(
        ModulixApiFactory factory, Tenant tenant, string[] permissions, RecordScope scope = RecordScope.All)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, scope, user);
        return await LoginAsync(factory, user);
    }

    public static async Task<(Tenant Tenant, HttpClient Admin)> TenantAsync(ModulixApiFactory factory)
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", true);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        return (tenant, await LoginAsync(factory, user));
    }

    public static async Task<IReadOnlyList<SanctionsMatchDto>> MatchesAsync(HttpClient client, Guid? partyId = null)
    {
        string query = partyId is null ? string.Empty : $"&partyId={partyId}";
        return (await client.GetFromJsonAsync<SanctionsMatchPageDto>($"/api/sanctions/matches?pageSize=100{query}"))!.Items;
    }
}

/// <summary>Resmi listelerin alınması (ADR-0085): sürümleme, hatalı alımda eski sürümün korunması, MASAK XLSX yolu ve varsayılan kapalılık.</summary>
[Collection(SanctionsTestData.Collection)]
public sealed class SanctionsListRefreshTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly FakeEntry[] Base =
    [
        new("1", "Zorvan Kelmar Dastu"), new("2", "Pirlan Vosko Termid"), new("3", "Belkan Orvi Suntar"), new("4", "Nesvik Altor Grun"),
    ];

    [Fact]
    public async Task Liste_surumlenir_ayni_icerik_yeni_surum_acmaz_degisen_icerik_acar()
    {
        await SanctionsTestData.ResetAsync(factory);
        await SanctionsTestData.LoadAsync(factory, Base);
        SanctionsListStatusDto first = await StatusAsync("ofac");
        Assert.Equal(4, first.EntryCount);
        Assert.NotNull(first.VersionId);
        Assert.Null(first.LastErrorCode);

        SanctionsRefreshResult again = await SanctionsTestData.RefreshAsync(factory, SanctionsSource.Ofac);
        Assert.Equal(SanctionsRefreshOutcome.Unchanged, again.Outcome);
        SanctionsListStatusDto unchanged = await StatusAsync("ofac");
        Assert.Equal(first.VersionId, unchanged.VersionId);
        Assert.True(unchanged.LastSuccessAt >= first.LastSuccessAt);
        Assert.Equal(1, await VersionCountAsync("ofac"));

        await SanctionsTestData.LoadAsync(factory, [.. Base, new FakeEntry("5", "Marsik Deltun Ovra")]);
        SanctionsListStatusDto second = await StatusAsync("ofac");
        Assert.NotEqual(first.VersionId, second.VersionId);
        Assert.Equal(5, second.EntryCount);
        Assert.Equal(2, await VersionCountAsync("ofac"));
    }

    [Theory]
    [InlineData("indirme", "download-failed")]
    [InlineData("bozuk", "invalid-format")]
    [InlineData("bos", "empty-list")]
    [InlineData("kucuk", "suspicious-shrink")]
    public async Task Hatali_alimda_eski_surum_ve_kayitlar_aynen_kalir(string scenario, string errorCode)
    {
        await SanctionsTestData.ResetAsync(factory);
        await SanctionsTestData.LoadAsync(factory, Base);
        SanctionsListStatusDto before = await StatusAsync("ofac");
        List<(string Key, string Name, Guid? Removed)> entries = await EntriesAsync("ofac");

        FakeSanctionsDownloader downloader = SanctionsTestData.Downloader(factory);
        switch (scenario)
        {
            case "indirme":
                downloader.Fail(SanctionsTestData.OfacUrl);
                break;
            case "bozuk":
                downloader.Set(SanctionsTestData.OfacUrl, Encoding.UTF8.GetBytes("<sdnList><sdnEntry><uid>1"));
                break;
            case "bos":
                downloader.Set(SanctionsTestData.OfacUrl, SanctionsTestData.Ofac());
                break;
            default:
                downloader.Set(SanctionsTestData.OfacUrl, SanctionsTestData.Ofac(Base[0]));
                break;
        }

        SanctionsRefreshResult result = await SanctionsTestData.RefreshAsync(factory, SanctionsSource.Ofac);

        Assert.Equal(SanctionsRefreshOutcome.Failed, result.Outcome);
        Assert.Equal(errorCode, result.ErrorCode);
        SanctionsListStatusDto after = await StatusAsync("ofac");
        Assert.Equal(errorCode, after.LastErrorCode);
        Assert.Equal(before.VersionId, after.VersionId);
        Assert.Equal(before.EntryCount, after.EntryCount);
        Assert.Equal(before.LastSuccessAt, after.LastSuccessAt);
        Assert.True(after.LastAttemptAt > before.LastAttemptAt);
        Assert.Equal(entries, await EntriesAsync("ofac"));
    }

    [Fact]
    public async Task Masak_xlsx_dosyalari_tek_surumde_birlesir_ve_biri_bozuksa_tumu_reddedilir()
    {
        await SanctionsTestData.ResetAsync(factory);
        FakeSanctionsDownloader downloader = SanctionsTestData.Downloader(factory);
        string[] programs = SanctionsTestData.MasakPrograms;
        for (int i = 0; i < programs.Length; i++)
        {
            downloader.Set(SanctionsTestData.MasakUrlPrefix + programs[i], Workbook($"Zorvan Kelmar {i}", $"990000001{i}"));
        }

        SanctionsRefreshResult result = await SanctionsTestData.RefreshAsync(factory, SanctionsSource.Masak);
        Assert.Equal(SanctionsRefreshOutcome.Updated, result.Outcome);
        SanctionsListStatusDto loaded = await StatusAsync("masak");
        Assert.Equal(3, loaded.EntryCount);
        List<(string Key, string Name, Guid? Removed)> entries = await EntriesAsync("masak");
        Assert.Equal(["Zorvan Kelmar 0", "Zorvan Kelmar 1", "Zorvan Kelmar 2"], entries.Select(e => e.Name).Order(StringComparer.Ordinal));

        // İkinci dosya bozuk, öteki ikisi değişmiş: hiçbiri uygulanmaz.
        downloader.Set(SanctionsTestData.MasakUrlPrefix + programs[0], Workbook("Pirlan Vosko Yeni", "9900000020"));
        downloader.Set(SanctionsTestData.MasakUrlPrefix + programs[1], Encoding.UTF8.GetBytes("bu bir calisma kitabi degil"));
        SanctionsRefreshResult failed = await SanctionsTestData.RefreshAsync(factory, SanctionsSource.Masak);

        Assert.Equal(SanctionsRefreshOutcome.Failed, failed.Outcome);
        SanctionsListStatusDto after = await StatusAsync("masak");
        Assert.Equal(failed.ErrorCode, after.LastErrorCode);
        Assert.Equal("invalid-format", after.LastErrorCode);
        Assert.Equal(loaded.VersionId, after.VersionId);
        Assert.Equal(entries, await EntriesAsync("masak"));
    }

    [Fact]
    public async Task Varsayilan_yapilandirmada_isci_dis_aga_cikmaz()
    {
        FakeSanctionsDownloader downloader = new();
        await using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISanctionsListDownloader>();
            services.AddSingleton<ISanctionsListDownloader>(downloader);
        }));

        Assert.False(host.Services.GetRequiredService<IConfiguration>().GetValue("Sanctions:Enabled", false));
        SanctionsListWorker worker = Assert.Single(host.Services.GetServices<IHostedService>().OfType<SanctionsListWorker>());
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, downloader.Calls);
    }

    private static byte[] Workbook(string name, string identity)
    {
        using MemoryStream stream = new();
        MiniExcelLibs.MiniExcel.SaveAs(stream, new[]
        {
            new Dictionary<string, object?> { ["Adı Soyadı / Unvanı"] = name, ["Diğer Adları"] = "-", ["TCKN/VKN"] = identity },
        });
        return stream.ToArray();
    }

    private async Task<SanctionsListStatusDto> StatusAsync(string source)
    {
        (_, HttpClient admin) = await SanctionsTestData.TenantAsync(factory);
        using (admin)
        {
            List<SanctionsListStatusDto> lists = (await admin.GetFromJsonAsync<List<SanctionsListStatusDto>>("/api/sanctions/lists"))!;
            return Assert.Single(lists, l => l.Source == source);
        }
    }

    private async Task<int> VersionCountAsync(string source)
    {
        using IServiceScope scope = factory.OpenScope(null);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Set<SanctionsListVersion>().CountAsync(v => v.Source == source);
    }

    private async Task<List<(string Key, string Name, Guid? Removed)>> EntriesAsync(string source)
    {
        using IServiceScope scope = factory.OpenScope(null);
        var rows = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Set<SanctionsListEntry>().AsNoTracking()
            .Where(e => e.Source == source)
            .OrderBy(e => e.ExternalKey)
            .Select(e => new { e.ExternalKey, e.PrimaryName, e.RemovedVersionId })
            .ToListAsync();
        return [.. rows.Select(r => (r.ExternalKey, r.PrimaryName, r.RemovedVersionId))];
    }
}
