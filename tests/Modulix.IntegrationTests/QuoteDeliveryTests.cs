using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Account;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>ADR-0019 dilim 5: müşteri bağlantı e-postası, kuyruk tabanlı gönderim durumu ve dürüst durum adlandırması.</summary>
[Collection("EmailDispatch")]
public class QuoteDeliveryTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly string[] RepPermissions = [QuotesRead, QuotesWrite, CompaniesRead];

    [Fact]
    public async Task Sending_needs_a_recipient_and_the_share_permission()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        using var rep = await LoginAsync(factory, s.Rep);
        var quote = await PresentedQuoteAsync(admin, s.CompanyId);

        var noAddress = await admin.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/share-links", new CreateQuoteShareLinkRequest(SendEmail: true));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noAddress.StatusCode);
        var bad = await admin.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/share-links", new CreateQuoteShareLinkRequest(RecipientEmail: "gecersiz", SendEmail: true));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<List<QuoteShareLinkDto>>($"/api/crm/quotes/{quote.Id}/share-links"))!);

        var denied = await rep.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/share-links", new CreateQuoteShareLinkRequest(RecipientEmail: "ali@musteri.test", SendEmail: true));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task The_email_is_queued_pending_then_provider_accepted_and_the_quote_status_follows()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var quote = await PresentedQuoteAsync(admin, s.CompanyId);
        var address = $"musteri-{Guid.NewGuid():N}@test.modulix";

        var response = await admin.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/share-links",
            new CreateQuoteShareLinkRequest(RecipientName: "Ali <b>Veli</b>", RecipientEmail: address, SendEmail: true));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var created = (await response.Content.ReadFromJsonAsync<QuoteShareLinkCreatedDto>())!;

        // Kuyruğa yazıldı, henüz gönderilmedi: dürüst durum "Pending"; teklif başlığı da aynı.
        Assert.Equal("Pending", created.Link.DeliveryStatus);
        Assert.Equal("Pending", (await GetQuoteAsync(admin, quote.Id)).DeliveryStatus);
        var queued = await QueuedAsync(address);
        Assert.Equal(EmailStatus.Pending, queued.Status);
        Assert.Equal($"crm.quote-link:{created.Link.Id:N}", queued.Reference);
        Assert.Equal(s.TenantId, queued.TenantId);
        Assert.DoesNotContain('\n', queued.Subject);

        // Müşteri bağlantısı gövdede ve düz metinde var; kullanıcı girdisi HTML'e kodlanmış.
        Assert.Contains($"/{created.Path}", queued.TextBody);
        Assert.Contains("#t=" + created.Token, queued.HtmlBody);
        Assert.DoesNotContain("<b>Veli</b>", queued.HtmlBody);
        Assert.Contains("&lt;b&gt;Veli&lt;/b&gt;", queued.HtmlBody);
        // İç not ve maliyet e-postada yok.
        Assert.DoesNotContain("GIZLI", queued.HtmlBody + queued.TextBody);

        // Gönderici çalışınca (yerel Mailpit) "sağlayıcı kabul etti"; listeleme teklif başlığını da eşitler.
        await DrainAsync(factory.Services);
        var links = (await admin.GetFromJsonAsync<List<QuoteShareLinkDto>>($"/api/crm/quotes/{quote.Id}/share-links"))!;
        var link = Assert.Single(links);
        Assert.Equal("Succeeded", link.DeliveryStatus);
        Assert.NotNull(link.ProviderAcceptedAt);
        Assert.Equal("Succeeded", (await GetQuoteAsync(admin, quote.Id)).DeliveryStatus);
        var history = (await admin.GetFromJsonAsync<List<QuoteHistoryDto>>($"/api/crm/quotes/{quote.Id}/history"))!;
        Assert.Contains(history, h => h.Kind == "DeliveryUpdated");

        // Müşteri e-postadaki bağlantıyla teklifi görür.
        using var anonymous = factory.CreateClient();
        var view = await anonymous.PostAsJsonAsync($"/api/public/quotes/{s.Slug}/view", new PublicQuoteTokenRequest(created.Token));
        Assert.Equal(HttpStatusCode.OK, view.StatusCode);
    }

    [Fact]
    public async Task A_link_without_email_stays_not_sent_and_a_permanent_failure_is_reported_as_failed()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var quote = await PresentedQuoteAsync(admin, s.CompanyId);

        // E-postasız bağlantı: durum "NotSent", teklif başlığı değişmez.
        var plain = await admin.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/share-links", new CreateQuoteShareLinkRequest());
        Assert.Equal("NotSent", (await plain.Content.ReadFromJsonAsync<QuoteShareLinkCreatedDto>())!.Link.DeliveryStatus);
        Assert.Equal("NotSent", (await GetQuoteAsync(admin, quote.Id)).DeliveryStatus);

        // Alıcı reddedilirse kuyruk kalıcı hata verir; durum "Failed", hata kısa gösterilir, bağlantı yine de çalışır.
        var address = $"red-{Guid.NewGuid():N}@test.modulix";
        var created = (await (await admin.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/share-links",
            new CreateQuoteShareLinkRequest(RecipientEmail: address, SendEmail: true))).Content.ReadFromJsonAsync<QuoteShareLinkCreatedDto>())!;
        await FailPermanentlyAsync(address);

        var link = (await admin.GetFromJsonAsync<List<QuoteShareLinkDto>>($"/api/crm/quotes/{quote.Id}/share-links"))!.Single(l => l.Id == created.Link.Id);
        Assert.Equal("Failed", link.DeliveryStatus);
        Assert.Contains("reddetti", link.DeliveryError);
        Assert.Null(link.ProviderAcceptedAt);
        Assert.Equal("Failed", (await GetQuoteAsync(admin, quote.Id)).DeliveryStatus);

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsJsonAsync($"/api/public/quotes/{s.Slug}/view", new PublicQuoteTokenRequest(created.Token))).StatusCode);
    }

    [Fact]
    public async Task The_customer_email_uses_the_tenants_default_language_not_the_senders_and_not_another_tenants()
    {
        // ADR-0034 §6, dilim 18b: müşterinin hesabı yoktur; e-posta firmanın varsayılan dilindedir. Gönderenin kendi tercihi (az) ve başka
        // firmanın varsayılanı karışmaz.
        var english = await SetUpAsync();
        var plain = await SetUpAsync();
        using var admin = await LoginAsync(factory, english.Admin);
        using var other = await LoginAsync(factory, plain.Admin);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/account/language", new UpdateLanguageRequest("az"))).StatusCode);
        var saved = await admin.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [SettingKeys.Language] = new("en", 0) }));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var toEnglish = $"musteri-{Guid.NewGuid():N}@test.modulix";
        var toTurkish = $"musteri-{Guid.NewGuid():N}@test.modulix";
        await SendLinkAsync(admin, (await PresentedQuoteAsync(admin, english.CompanyId)).Id, toEnglish);
        await SendLinkAsync(other, (await PresentedQuoteAsync(other, plain.CompanyId)).Id, toTurkish);

        var inEnglish = await QueuedAsync(toEnglish);
        Assert.Equal("en", inEnglish.Language);
        Assert.StartsWith("Quote ", inEnglish.Subject);
        Assert.StartsWith("Hello Ayşe,", inEnglish.TextBody);
        Assert.Contains("View the quote", inEnglish.HtmlBody);
        Assert.Contains("View the quote: ", inEnglish.TextBody);

        var inTurkish = await QueuedAsync(toTurkish);
        Assert.Equal("tr", inTurkish.Language);
        Assert.StartsWith("Teklif ", inTurkish.Subject);
        Assert.StartsWith("Merhaba Ayşe,", inTurkish.TextBody);
        // HTML gövdesinde Türkçe harfler sayısal varlık olarak kodlanır; düz metinde aranır.
        Assert.Contains("Teklifi görüntüle: ", inTurkish.TextBody);
    }

    [Fact]
    public async Task The_customer_email_and_document_use_the_companys_correspondence_language_before_the_tenant_default()
    {
        // ADR-0034 §6, dilim 22c: teklifin firmasının yazışma dili (az) tenant varsayılanından (tr) önce gelir; belge de bu dilde üretilir.
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var company = await PostAsync<CompanyDto>(admin, "/api/crm/companies", new SaveCompanyRequest("Baku Logistics", PreferredLanguage: "az"));
        var quote = await PresentedQuoteAsync(admin, company.Id);
        var to = $"musteri-{Guid.NewGuid():N}@test.modulix";
        await SendLinkAsync(admin, quote.Id, to);

        var queued = await QueuedAsync(to);
        Assert.Equal("az", queued.Language);
        Assert.DoesNotContain("Merhaba", queued.TextBody);

        var document = (await admin.GetFromJsonAsync<List<QuoteDocumentDto>>($"/api/crm/quotes/{quote.Id}/documents"))!.Single();
        var pdf = await admin.GetByteArrayAsync($"/api/crm/quotes/{quote.Id}/documents/{document.Id}/file");
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(pdf, 0, 5));
    }

    private static async Task SendLinkAsync(HttpClient client, Guid quoteId, string address)
    {
        var response = await client.PostAsJsonAsync($"/api/crm/quotes/{quoteId}/share-links",
            new CreateQuoteShareLinkRequest(RecipientName: "Ayşe", RecipientEmail: address, SendEmail: true));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    // ---- yardımcılar

    /// <summary>Alıcının sunucuca reddedilmesini (kalıcı hata) kuyruk satırında oluşturur; ortak kuyruğu başka testlerden çalmamak için gönderici çalıştırılmaz.</summary>
    private async Task FailPermanentlyAsync(string address)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var email = await db.EmailMessages.SingleAsync(e => e.ToAddress == address);
        email.MarkAttemptFailed("Sunucu alıcıyı reddetti.", permanent: true, DateTimeOffset.UtcNow, maxAttempts: 5);
        await db.SaveChangesAsync();
    }

    private async Task<QueuedEmail> QueuedAsync(string address)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking().SingleAsync(e => e.ToAddress == address);
    }

    private static async Task DrainAsync(IServiceProvider services)
    {
        for (var i = 0; i < 50; i++)
        {
            using var scope = services.CreateScope();
            if (await scope.ServiceProvider.GetRequiredService<EmailDispatcher>().DispatchPendingAsync(CancellationToken.None) == 0)
            {
                return;
            }
        }
    }

    private static async Task<QuoteDto> PresentedQuoteAsync(HttpClient client, Guid companyId)
    {
        var quote = await PostAsync<QuoteDto>(client, "/api/crm/quotes",
            new SaveQuoteRequest("Teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30), InternalNotes: "GIZLI iç not"));
        await PostAsync<QuoteLineDto>(client, "/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Kalem", "Free", null, 2m, 1000m, null, "None", 0m, 20m, null, "Standard", UnitCost: 700m));
        var response = await client.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/present", new QuoteTransitionRequest((await GetQuoteAsync(client, quote.Id)).Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    private static async Task<QuoteDto> GetQuoteAsync(HttpClient client, Guid id) => (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{id}"))!;

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<(ModulixUser Admin, ModulixUser Rep, Guid CompanyId, string Slug, Guid TenantId)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var rep = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, RepPermissions, Scope.All, rep);
        using var client = await LoginAsync(factory, admin);
        var company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        return (admin, rep, company.Id, tenant.Slug, tenant.Id);
    }

    private static async Task<HttpClient> LoginAsync(WebApplicationFactory<Program> host, ModulixUser user)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
