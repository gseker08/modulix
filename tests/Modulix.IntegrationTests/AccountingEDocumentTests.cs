using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Accounting.EDocuments;
using Modulix.Shared.Accounting;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Muhasebe dilim 7: e-Fatura/e-Arşiv (simülasyon sağlayıcısıyla). Mutlu yol (belge türü seçimi, numara, UBL, kuyruk → gönderildi → GİB'e ulaştı →
/// kabul, durum geçmişi, e-Arşiv iptali, fatura iptal engeli), doğrulama (taslak fatura, ayarsız şirket, %0 KDV, vergi numarası, ikinci etkin belge,
/// salt okunur kayıt), belirsiz sonuçta kör yeniden gönderim olmaması, boşluksuz numara, tenant izolasyonu ve yetki (okuma/gönderme/iptal/ayar ayrımı).
/// </summary>
public class AccountingEDocumentTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string Documents = "/api/records/" + AccountingAccess.EDocumentEntityKey;
    private const string Profiles = "/api/records/" + AccountingAccess.EDocumentProfileEntityKey;
    private const string Api = "/api/accounting/e-documents";
    private const string JobKey = "accounting.e-documents";

    // Simülasyon kuralları (SimulationEDocumentProvider): 10 haneli ve son hanesi çift = e-Fatura kullanıcısı; 96 = GİB reddi; 98 = yanıtsız ama alındı; 99 = kesin ret.
    private const string EInvoiceUser = "1234567890";
    private const string ArchivePerson = "12345678901";
    private const string RejectedByGib = "1234567896";
    private const string TimedOutButReceived = "1234567898";
    private const string RefusedByProvider = "12345678999";

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Year => Today.Year.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public async Task E_archive_is_queued_numbered_sent_accepted_and_cancelled_and_the_invoice_cannot_be_cancelled_while_the_document_is_active()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await CreateProfileAsync(admin);
        RecordResponse invoice = await IssuedInvoiceAsync(admin, "Arşiv Alıcısı <&> A.Ş.", ArchivePerson, Line("Danışmanlık \"özel\"", 2m, 100m), Line("Bakım", 1m, 50.55m, discount: 10m));

        // Önizleme yazmaz: alıcı e-Fatura kullanıcısı olmadığı için e-Arşiv.
        EDocumentPreviewDto preview = await PreviewAsync(admin, invoice.Id);
        Assert.Equal(("e-archive", (string?)null, true), (preview.Kind, preview.Scenario, preview.IsSimulation));
        Assert.Empty(preview.Problems);
        Assert.Empty((await ListAsync(admin, invoice.Id)));

        RecordResponse document = await SendAsync(admin, invoice.Id);
        Assert.Equal("queued", Text(document, "status"));
        Assert.Equal("e-archive", Text(document, "kind"));
        Assert.Equal($"MAR{Year}000000001", Text(document, "number"));
        Assert.True(document.Values["isSimulation"]!.GetValue<bool>());
        Assert.True(Guid.TryParse(Text(document, "ettn"), out Guid ettn) && ettn != Guid.Empty);
        Assert.Equal(invoice.Values["grossTotal"]!.GetValue<decimal>(), document.Values["grossTotal"]!.GetValue<decimal>());
        Assert.False(document.Values.ContainsKey("xml"));

        // UBL: kimlikler, tutarlar faturayla aynı, kullanıcı girdisi kaçışlı.
        HttpResponseMessage xmlResponse = await admin.GetAsync($"{Api}/{document.Id}/xml");
        Assert.Equal(HttpStatusCode.OK, xmlResponse.StatusCode);
        string xml = await xmlResponse.Content.ReadAsStringAsync();
        System.Xml.Linq.XDocument parsed = System.Xml.Linq.XDocument.Parse(xml);
        System.Xml.Linq.XNamespace cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
        Assert.Equal("EARSIVFATURA", parsed.Root!.Element(cbc + "ProfileID")!.Value);
        Assert.Equal(Text(document, "number"), parsed.Root.Element(cbc + "ID")!.Value);
        Assert.Equal(ettn.ToString("D"), parsed.Root.Element(cbc + "UUID")!.Value);
        Assert.Contains("Arşiv Alıcısı &lt;&amp;&gt; A.Ş.", xml, StringComparison.Ordinal);
        Assert.Equal(
            invoice.Values["grossTotal"]!.GetValue<decimal>().ToString("0.00", CultureInfo.InvariantCulture),
            parsed.Root.Descendants(cbc + "PayableAmount").Single().Value);

        // Aynı faturaya ikinci etkin belge açılamaz; etkin belgesi olan fatura iptal edilemez.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(invoice.Id))).StatusCode);
        RecordResponse current = await GetAsync(admin, $"{Sales}/{invoice.Id}");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{invoice.Id}/cancel",
            new CancelInvoiceRequest(current.Version, "e-Belgesi var"))).StatusCode);

        // İş: kuyruk → gönderildi → GİB'e ulaştı → kabul; her geçiş geçmişte.
        Assert.Equal("sent", await RunJobAsync(s.TenantId, admin, document.Id));
        Assert.Equal("delivered", await RunJobAsync(s.TenantId, admin, document.Id));
        Assert.Equal("accepted", await RunJobAsync(s.TenantId, admin, document.Id));
        RecordResponse accepted = await GetAsync(admin, $"{Documents}/{document.Id}");
        Assert.Equal(["queued", "sending", "sent", "delivered", "accepted"], accepted.Values["events"]!.AsArray().Select(e => e!["toStatus"]!.GetValue<string>()));
        Assert.StartsWith("SIM-", Text(accepted, "providerReference"), StringComparison.Ordinal);
        Assert.Equal("accepted", await RunJobAsync(s.TenantId, admin, document.Id));

        // e-Arşiv iptali gerekçe ister; iptalden sonra fatura iptal edilebilir ve faturaya yeni belge açılabilir.
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync($"{Api}/{document.Id}/cancel", new CancelEDocumentRequest(accepted.Version, " ")))).Errors.ContainsKey("reason"));
        HttpResponseMessage cancel = await admin.PostAsJsonAsync($"{Api}/{document.Id}/cancel", new CancelEDocumentRequest(accepted.Version, "Yanlış alıcı"));
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        RecordResponse cancelled = (await cancel.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal(("cancelled", "Yanlış alıcı"), (Text(cancelled, "status"), Text(cancelled, "cancelReason")));

        RecordResponse second = await SendAsync(admin, invoice.Id);
        Assert.Equal($"MAR{Year}000000002", Text(second, "number"));
        HttpResponseMessage withdraw = await admin.PostAsJsonAsync($"{Api}/{second.Id}/cancel", new CancelEDocumentRequest(second.Version, "Gönderilmeden vazgeçildi"));
        Assert.True(withdraw.StatusCode == HttpStatusCode.OK, await withdraw.Content.ReadAsStringAsync());
        current = await GetAsync(admin, $"{Sales}/{invoice.Id}");
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{invoice.Id}/cancel",
            new CancelInvoiceRequest(current.Version, "e-Belge iptal edildi"))).StatusCode);

        // Denetim kaydı: e-belge oluşturma ve durum değişiklikleri yazılır.
        Assert.True((await admin.GetFromJsonAsync<AuditPageResponse>($"/api/audit?entityKey={AccountingAccess.EDocumentEntityKey}"))!.TotalCount >= 5);
    }

    [Fact]
    public async Task E_invoice_is_chosen_for_a_registered_recipient_and_cannot_be_cancelled_once_sent_and_a_rejected_document_can_be_replaced()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await CreateProfileAsync(admin);
        RecordResponse invoice = await IssuedInvoiceAsync(admin, "Mükellef Ltd.", EInvoiceUser, Line("Ürün", 3m, 10m));

        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(invoice.Id, "unknown")))).Errors.ContainsKey("scenario"));
        RecordResponse document = await SendAsync(admin, invoice.Id, "commercial");
        Assert.Equal(("e-invoice", "commercial", $"MFA{Year}000000001"), (Text(document, "kind"), Text(document, "scenario"), Text(document, "number")));
        Assert.StartsWith("urn:mail:", Text(document, "receiverAlias"), StringComparison.Ordinal);
        Assert.Contains("TICARIFATURA", await admin.GetStringAsync($"{Api}/{document.Id}/xml"), StringComparison.Ordinal);

        Assert.Equal("sent", await RunJobAsync(s.TenantId, admin, document.Id));
        RecordResponse sent = await GetAsync(admin, $"{Documents}/{document.Id}");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Api}/{document.Id}/cancel", new CancelEDocumentRequest(sent.Version, "İptal denemesi"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Api}/{document.Id}/retry", new EDocumentActionRequest(sent.Version))).StatusCode);

        // GİB'in reddettiği belgenin yerine yenisi açılır; e-Arşiv ve e-Fatura sayaçları ayrıdır.
        RecordResponse rejectedInvoice = await IssuedInvoiceAsync(admin, "Reddedilen Ltd.", RejectedByGib, Line("Ürün", 1m, 10m));
        RecordResponse rejected = await SendAsync(admin, rejectedInvoice.Id);
        Assert.Equal($"MFA{Year}000000002", Text(rejected, "number"));
        Assert.Equal("sent", await RunJobAsync(s.TenantId, admin, rejected.Id));
        Assert.Equal("delivered", await RunJobAsync(s.TenantId, admin, rejected.Id));
        Assert.Equal("rejected", await RunJobAsync(s.TenantId, admin, rejected.Id));
        Assert.NotNull(Text(await GetAsync(admin, $"{Documents}/{rejected.Id}"), "lastError"));
        RecordResponse replacement = await SendAsync(admin, rejectedInvoice.Id);
        Assert.Equal($"MFA{Year}000000003", Text(replacement, "number"));
        Assert.NotEqual(Text(rejected, "ettn"), Text(replacement, "ettn"));
    }

    [Fact]
    public async Task Sales_invoice_list_shows_the_e_document_status_only_to_those_who_may_see_it()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await CreateProfileAsync(admin);
        RecordResponse sent = await IssuedInvoiceAsync(admin, "Liste Müşterisi", ArchivePerson, Line("Ürün", 1m, 10m));
        RecordResponse none = await IssuedInvoiceAsync(admin, "Belgesiz Müşteri", "12345678903", Line("Ürün", 1m, 10m));
        RecordResponse document = await SendAsync(admin, sent.Id);

        async Task<Dictionary<Guid, RecordResponse>> ListSalesAsync(HttpClient client) =>
            (await client.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items.ToDictionary(i => i.Id);

        Dictionary<Guid, RecordResponse> list = await ListSalesAsync(admin);
        Assert.Equal("queued", Text(list[sent.Id], "eDocumentStatus"));
        Assert.True(list[none.Id].Values.ContainsKey("eDocumentStatus"));
        Assert.Null(list[none.Id].Values["eDocumentStatus"]);

        // İptal edilenin yerine yenisi açılınca etkin belgenin durumu görünür.
        HttpResponseMessage cancel = await admin.PostAsJsonAsync($"{Api}/{document.Id}/cancel", new CancelEDocumentRequest(document.Version, "Vazgeçildi"));
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        Assert.Equal("cancelled", Text((await ListSalesAsync(admin))[sent.Id], "eDocumentStatus"));
        await SendAsync(admin, sent.Id);
        Assert.Equal("queued", Text((await ListSalesAsync(admin))[sent.Id], "eDocumentStatus"));

        // Alış faturası listesinde alan yoktur.
        Assert.All((await admin.GetFromJsonAsync<RecordPageResponse>("/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey))!.Items,
            i => Assert.False(i.Values.ContainsKey("eDocumentStatus")));

        // Yetki: e-belge okuma izni olmayan durumu görmez.
        using HttpClient reader = await LoginAsync(s.Reader);
        Assert.Equal("queued", Text((await ListSalesAsync(reader))[sent.Id], "eDocumentStatus"));
        using HttpClient outsider = await LoginAsync(s.Outsider);
        Assert.All((await ListSalesAsync(outsider)).Values, i => Assert.False(i.Values.ContainsKey("eDocumentStatus")));

        // Tenant izolasyonu: başka firma ne faturayı ne durumunu görür.
        Setup b = await SetUpAsync();
        using HttpClient adminB = await LoginAsync(b.Admin);
        Assert.Empty((await ListSalesAsync(adminB)));

        // Bölüm kapalıyken alan hiç gelmez.
        await SetSettingAsync(admin, "accounting.features.disabled", AccountingAccess.EDocumentsFeature);
        Assert.All((await ListSalesAsync(admin)).Values, i => Assert.False(i.Values.ContainsKey("eDocumentStatus")));
    }

    [Fact]
    public async Task Invalid_requests_are_rejected_and_the_record_is_read_only()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "Doğrulama Müşterisi", ArchivePerson);
        RecordResponse draft = await PostAsync(admin, Sales, InvoiceValues(account.Id, Line("Ürün", 1m, 10m)));

        // Ayar yokken gönderilemez; önizleme eksikleri gösterir ve yazmaz.
        RecordResponse issued = await IssueAsync(admin, await PostAsync(admin, Sales, InvoiceValues(account.Id, Line("Ürün", 1m, 10m))));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(issued.Id)))).Errors.ContainsKey("companyId"));
        Assert.NotEmpty((await PreviewAsync(admin, issued.Id)).Problems);

        // Ayar doğrulaması: vergi numarası, ön ekler, gönderici etiketi, sağlayıcı; şirket başına tek ayar.
        ValidationProblemDetails badProfile = await ValidationProblemAsync(await admin.PostAsJsonAsync(Profiles, new RecordWriteRequest(ProfileValues(
            taxNumber: "12AB", invoicePrefix: "ab1", archivePrefix: "AB1", eInvoice: true, alias: null, provider: "yok"))));
        Assert.Equal(["archivePrefix", "provider", "senderAlias", "taxNumber"], badProfile.Errors.Keys.Order());
        await CreateProfileAsync(admin);
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Profiles, new RecordWriteRequest(ProfileValues())))).Errors.ContainsKey("companyId"));

        // Taslak fatura, %0 KDV'li kalem ve vergi numarası olmayan alıcı gönderilemez.
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(draft.Id)))).Errors.ContainsKey("invoiceId"));
        RecordResponse zeroTax = await IssueAsync(admin, await PostAsync(admin, Sales, InvoiceValues(account.Id, Line("İstisna", 1m, 10m, taxRate: 0m))));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(zeroTax.Id)))).Errors.ContainsKey("lines"));
        RecordResponse noTaxNumber = await IssuedInvoiceAsync(admin, "Numarasız Müşteri", null, Line("Ürün", 1m, 10m));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(noTaxNumber.Id)))).Errors.ContainsKey("taxNumber"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(Guid.NewGuid()))).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(Documents))!.Items);

        // e-belge genel kayıt uçlarından oluşturulamaz, düzenlenemez, silinemez.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(Documents, new RecordWriteRequest(new JsonObject { ["invoiceId"] = issued.Id.ToString() }))).StatusCode);
        RecordResponse document = await SendAsync(admin, issued.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"{Documents}/{document.Id}", new RecordWriteRequest(new JsonObject { ["status"] = "accepted" }, document.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Documents}/{document.Id}?version={document.Version}")).StatusCode);
        Assert.Equal("queued", Text(await GetAsync(admin, $"{Documents}/{document.Id}"), "status"));

        // Sürüm uyuşmazlığı 409; e-belge gönderilmiş şirketin ayarı silinemez.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Api}/{document.Id}/cancel", new CancelEDocumentRequest(document.Version + 5, "Eski sürüm"))).StatusCode);
        RecordResponse profile = (await admin.GetFromJsonAsync<RecordPageResponse>(Profiles))!.Items.Single();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Profiles}/{profile.Id}?version={profile.Version}")).StatusCode);
    }

    [Fact]
    public async Task An_inconclusive_send_is_not_repeated_blindly_and_a_refused_document_fails_and_can_be_retried()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await CreateProfileAsync(admin);

        // Yanıt gelmedi ama belge alınmış: belge "gönderiliyor" kalır, sonraki tur yeniden göndermez, durumu sorar.
        RecordResponse lost = await SendAsync(admin, (await IssuedInvoiceAsync(admin, "Yanıtsız Ltd.", TimedOutButReceived, Line("Ürün", 1m, 10m))).Id);
        Assert.Equal("sending", await RunJobAsync(s.TenantId, admin, lost.Id));
        RecordResponse waiting = await GetAsync(admin, $"{Documents}/{lost.Id}");
        Assert.Equal(1, waiting.Values["attempts"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Api}/{lost.Id}/cancel", new CancelEDocumentRequest(waiting.Version, "Bekleyen belge"))).StatusCode);
        Assert.Equal("delivered", await RunJobAsync(s.TenantId, admin, lost.Id));
        Assert.Equal("accepted", await RunJobAsync(s.TenantId, admin, lost.Id));
        RecordResponse done = await GetAsync(admin, $"{Documents}/{lost.Id}");
        Assert.Single(done.Values["events"]!.AsArray(), e => e!["toStatus"]!.GetValue<string>() == "sending");

        // Sağlayıcının kesin reddi: hata; yeniden deneme önce durumu sordurur (bulunamadı → kuyruk), sonra yeniden gönderir.
        RecordResponse refused = await SendAsync(admin, (await IssuedInvoiceAsync(admin, "Reddedilen Kişi", RefusedByProvider, Line("Ürün", 1m, 10m))).Id);
        Assert.Equal("failed", await RunJobAsync(s.TenantId, admin, refused.Id));
        RecordResponse failed = await GetAsync(admin, $"{Documents}/{refused.Id}");
        Assert.Contains("reddetti", Text(failed, "lastError"), StringComparison.Ordinal);
        HttpResponseMessage retry = await admin.PostAsJsonAsync($"{Api}/{refused.Id}/retry", new EDocumentActionRequest(failed.Version));
        Assert.True(retry.StatusCode == HttpStatusCode.OK, await retry.Content.ReadAsStringAsync());
        Assert.Equal("queued", await RunJobAsync(s.TenantId, admin, refused.Id));
        Assert.Equal("failed", await RunJobAsync(s.TenantId, admin, refused.Id));
        Assert.Equal(Text(refused, "number"), Text(await GetAsync(admin, $"{Documents}/{refused.Id}"), "number"));
    }

    [Fact]
    public async Task Parallel_sends_get_gapless_unique_numbers()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await CreateProfileAsync(admin);
        List<Guid> invoices = [];
        for (int i = 0; i < 8; i++)
        {
            invoices.Add((await IssuedInvoiceAsync(admin, $"Paralel Müşteri {i}", $"123456{i:D2}011", Line("Ürün", 1m, 10m))).Id);
        }

        HttpResponseMessage[] responses = await Task.WhenAll(invoices.Select(id => admin.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(id))));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        List<string> numbers = [.. (await admin.GetFromJsonAsync<RecordPageResponse>($"{Documents}?pageSize=50"))!.Items.Select(d => Text(d, "number")!).Order()];
        Assert.Equal(Enumerable.Range(1, 8).Select(i => $"MAR{Year}{i:D9}"), numbers);
    }

    [Fact]
    public async Task A_previous_year_invoice_gets_that_years_next_number_without_rewinding_the_counter()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await CreateProfileAsync(admin);
        string lastYear = (Today.Year - 1).ToString(CultureInfo.InvariantCulture);
        DateOnly oldDay = new(Today.Year - 1, 12, 30);

        // Fatura yalnızca içinde bulunulan yılın tarihiyle kesilebilir; geçen yıl kesilip bu yıl gönderilen fatura, tarihi geriye çekilerek kurulur.
        async Task<string> SendDatedAsync(string customer, string taxNumber, DateOnly day)
        {
            RecordResponse invoice = await IssuedInvoiceAsync(admin, customer, taxNumber, Line("Ürün", 1m, 10m));
            if (day != Today)
            {
                using IServiceScope scope = factory.OpenScope(s.TenantId);
                await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Set<Invoice>().Where(i => i.Id == invoice.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(i => i.InvoiceDate, day));
            }

            return Text(await SendAsync(admin, invoice.Id), "number")!;
        }

        Assert.Equal($"MAR{Year}000000001", await SendDatedAsync("Bu Yıl 1", "12345670011", Today));
        Assert.Equal($"MAR{lastYear}000000001", await SendDatedAsync("Geçen Yıl 1", "12345670021", oldDay));
        Assert.Equal($"MAR{lastYear}000000002", await SendDatedAsync("Geçen Yıl 2", "12345670031", oldDay));
        Assert.Equal($"MAR{Year}000000002", await SendDatedAsync("Bu Yıl 2", "12345670041", Today));
    }

    [Fact]
    public async Task Another_tenant_cannot_see_send_or_change_e_documents()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        await CreateProfileAsync(adminA);
        await CreateProfileAsync(adminB);
        RecordResponse invoice = await IssuedInvoiceAsync(adminA, "A Müşterisi", ArchivePerson, Line("Ürün", 1m, 10m));
        RecordResponse document = await SendAsync(adminA, invoice.Id);
        RecordResponse profileA = (await adminA.GetFromJsonAsync<RecordPageResponse>(Profiles))!.Items.Single();

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(invoice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"{Api}/send/preview", new SendEDocumentRequest(invoice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Documents}/{document.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Api}/{document.Id}/xml")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"{Api}/{document.Id}/cancel", new CancelEDocumentRequest(document.Version, "Başka tenant"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"{Api}/{document.Id}/retry", new EDocumentActionRequest(document.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Profiles}/{profileA.Id}")).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>(Documents))!.Items);
        Assert.Single((await adminB.GetFromJsonAsync<RecordPageResponse>(Profiles))!.Items);

        // B'nin gönderim işi A'nın belgesine dokunmaz; B'nin sayacı A'dan bağımsızdır.
        await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(JobKey, b.TenantId, CancellationToken.None);
        Assert.Equal("queued", Text(await GetAsync(adminA, $"{Documents}/{document.Id}"), "status"));
        RecordResponse own = await SendAsync(adminB, (await IssuedInvoiceAsync(adminB, "B Müşterisi", ArchivePerson, Line("Ürün", 1m, 10m))).Id);
        Assert.Equal(Text(document, "number"), Text(own, "number"));
    }

    [Fact]
    public async Task Reading_sending_cancelling_and_settings_are_separate_permissions_and_the_section_can_be_closed()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await CreateProfileAsync(admin);
        RecordResponse invoice = await IssuedInvoiceAsync(admin, "Yetki Müşterisi", ArchivePerson, Line("Ürün", 1m, 10m));
        RecordResponse other = await IssuedInvoiceAsync(admin, "Yetki Müşterisi 2", "12345678903", Line("Ürün", 1m, 10m));
        RecordResponse document = await SendAsync(admin, invoice.Id);
        RecordResponse profile = (await admin.GetFromJsonAsync<RecordPageResponse>(Profiles))!.Items.Single();

        // Okuyan görür ve indirir; gönderemez, iptal edemez, ayarı değiştiremez.
        using HttpClient reader = await LoginAsync(s.Reader);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Documents}/{document.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Api}/{document.Id}/xml")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Api}/providers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(other.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{Api}/send/preview", new SendEDocumentRequest(other.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{Api}/{document.Id}/cancel", new CancelEDocumentRequest(document.Version, "Yetkisiz"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Profiles}/{profile.Id}", new RecordWriteRequest(new JsonObject { ["city"] = "Ankara" }, profile.Version))).StatusCode);

        // Gönderen gönderir; iptal edemez ve ayarı değiştiremez.
        using HttpClient sender = await LoginAsync(s.Sender);
        RecordResponse sent = await SendAsync(sender, other.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await sender.PostAsJsonAsync($"{Api}/{sent.Id}/cancel", new CancelEDocumentRequest(sent.Version, "Yetkisiz"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sender.PutAsJsonAsync($"{Profiles}/{profile.Id}", new RecordWriteRequest(new JsonObject { ["city"] = "Ankara" }, profile.Version))).StatusCode);

        // e-belge izni olmayan (yalnız fatura okuyan) hiçbirini göremez.
        using HttpClient outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.OK, (await outsider.GetAsync($"{Sales}/{invoice.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Documents)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"{Api}/{document.Id}/xml")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Profiles)).StatusCode);

        // Bölüm kapalıyken yönetici de erişemez ve gönderim işi belgeyi ilerletmez; fatura bölümü açık kalır.
        await SetSettingAsync(admin, "accounting.features.disabled", AccountingAccess.EDocumentsFeature);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Documents)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(invoice.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(Sales)).StatusCode);
        await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(JobKey, s.TenantId, CancellationToken.None);
        await SetSettingAsync(admin, "accounting.features.disabled", string.Empty);
        Assert.Equal("queued", Text(await GetAsync(admin, $"{Documents}/{document.Id}"), "status"));
    }

    [Fact]
    public async Task A_user_of_another_company_in_the_same_tenant_cannot_see_download_or_retry_the_e_document()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await CreateProfileAsync(admin);
        RecordResponse document = await SendAsync(admin, (await IssuedInvoiceAsync(admin, "A Şirketi Müşterisi", ArchivePerson, Line("Ürün", 1m, 10m))).Id);

        // Yalnızca ikinci şirkete atanmış kullanıcı (fatura okuma + e-belge okuma + gönderme izinli) birinci şirketin belgesine erişemez.
        var companyB = await factory.CreateCompanyAsync(s.TenantId, "B Şirketi");
        var userB = await factory.CreateUserAsync(s.Tenant);
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(userB.Id, s.TenantId), companyB.Id);
        await factory.CreateRoleAsync(s.TenantId, [SalesInvoicesRead, EDocumentsRead, EDocumentsSend], userB);
        using HttpClient other = await LoginAsync(userB);

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Documents}/{document.Id}")).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<RecordPageResponse>(Documents))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Api}/{document.Id}/xml")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"{Api}/{document.Id}/retry", new EDocumentActionRequest(document.Version))).StatusCode);
        Assert.Equal("queued", Text(await GetAsync(admin, $"{Documents}/{document.Id}"), "status"));
    }

    [Fact]
    public async Task The_job_keeps_a_sending_document_the_provider_does_not_know_until_the_requeue_wait_has_passed()
    {
        // Fabrika bekleme süresini 0'a çeker; burada varsayılan (120 sn) geri gelir.
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("Jobs:accounting.e-documents:RequeueAfterSeconds", "120"));
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await CreateProfileAsync(admin);
        RecordResponse document = await SendAsync(admin, (await IssuedInvoiceAsync(admin, "Ulaşmayan Ltd.", "12345678997", Line("Ürün", 1m, 10m))).Id);
        ModuleJobRunner runner = host.Services.GetRequiredService<ModuleJobRunner>();

        // 97: yanıt yok ve belge alınmadı. İlk tur gönderir; sonraki turda sağlayıcı "bulunamadı" der ama bekleme dolmadığı için kuyruğa alınmaz.
        await runner.RunTenantAsync(JobKey, s.TenantId, CancellationToken.None);
        Assert.Equal("sending", Text(await GetAsync(admin, $"{Documents}/{document.Id}"), "status"));
        await runner.RunTenantAsync(JobKey, s.TenantId, CancellationToken.None);
        RecordResponse waiting = await GetAsync(admin, $"{Documents}/{document.Id}");
        Assert.Equal("sending", Text(waiting, "status"));
        Assert.Equal(1, waiting.Values["attempts"]!.GetValue<int>());
    }

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Reader, ModulixUser Sender, ModulixUser Outsider, Tenant Tenant);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var sender = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        foreach (var user in new[] { reader, sender, outsider })
        {
            await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(user.Id, tenant.Id), company.Id);
        }

        await factory.CreateRoleAsync(tenant.Id, [SalesInvoicesRead, EDocumentsRead], reader);
        await factory.CreateRoleAsync(tenant.Id, [SalesInvoicesRead, EDocumentsRead, EDocumentsSend], sender);
        await factory.CreateRoleAsync(tenant.Id, [SalesInvoicesRead], outsider);
        return new Setup(tenant.Id, admin, reader, sender, outsider, tenant);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    /// <summary>Gönderim işini tenant için bir tur çalıştırır ve belgenin yeni durumunu döndürür.</summary>
    private async Task<string> RunJobAsync(Guid tenantId, HttpClient client, Guid documentId)
    {
        ModuleJobRun run = await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(JobKey, tenantId, CancellationToken.None);
        Assert.True(run.Result?.Details is null or EDocumentSendRun, run.Status.ToString());
        return Text(await GetAsync(client, $"{Documents}/{documentId}"), "status")!;
    }

    private static string? Text(RecordResponse record, string field) => record.Values[field]?.GetValue<string>();

    private static JsonObject Line(string name, decimal quantity, decimal unitPrice, decimal taxRate = 20m, decimal discount = 0m) => new()
    {
        ["name"] = name, ["quantity"] = quantity, ["unitPrice"] = unitPrice, ["taxRatePercent"] = taxRate, ["discountPercent"] = discount,
    };

    private static JsonObject InvoiceValues(Guid accountId, params JsonObject[] lines) => new()
    {
        ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(Today), ["lines"] = new JsonArray([.. lines]),
    };

    private static JsonObject ProfileValues(
        string taxNumber = "9876543210", string invoicePrefix = "MFA", string archivePrefix = "MAR", bool eInvoice = true,
        string? alias = "urn:mail:defaultgb@ornek.com.tr", string provider = "simulation") => new()
    {
        ["sellerName"] = "Örnek Satıcı A.Ş.", ["taxNumber"] = taxNumber, ["taxOffice"] = "Kadıköy", ["address"] = "Örnek Cad. No: 1",
        ["district"] = "Kadıköy", ["city"] = "İstanbul", ["eInvoiceEnabled"] = eInvoice, ["senderAlias"] = alias,
        ["invoicePrefix"] = invoicePrefix, ["archivePrefix"] = archivePrefix, ["defaultScenario"] = "basic", ["provider"] = provider,
    };

    private static Task<RecordResponse> CreateProfileAsync(HttpClient client) => PostAsync(client, Profiles, ProfileValues());

    private static async Task<RecordResponse> CreateAccountAsync(HttpClient client, string name, string? taxNumber)
    {
        JsonObject party = new() { ["name"] = name, ["address"] = "Müşteri Sok. No: 2", ["city"] = "Ankara", ["taxOffice"] = "Çankaya" };
        if (taxNumber is not null)
        {
            party["taxNumber"] = taxNumber;
        }

        RecordResponse created = await PostAsync(client, Parties, party);
        return await PostAsync(client, Accounts, new JsonObject { ["partyId"] = created.Id.ToString(), ["isCustomer"] = true, ["currency"] = "TRY" });
    }

    private static async Task<RecordResponse> IssuedInvoiceAsync(HttpClient client, string customer, string? taxNumber, params JsonObject[] lines)
    {
        RecordResponse account = await CreateAccountAsync(client, customer, taxNumber);
        return await IssueAsync(client, await PostAsync(client, Sales, InvoiceValues(account.Id, lines)));
    }

    private static async Task<RecordResponse> IssueAsync(HttpClient client, RecordResponse invoice)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/accounting/sales-invoices/{invoice.Id}/issue", new IssueInvoiceRequest(invoice.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
    }

    private static async Task<RecordResponse> SendAsync(HttpClient client, Guid invoiceId, string? scenario = null)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"{Api}/send", new SendEDocumentRequest(invoiceId, scenario));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<EDocumentPreviewDto> PreviewAsync(HttpClient client, Guid invoiceId)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"{Api}/send/preview", new SendEDocumentRequest(invoiceId));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<EDocumentPreviewDto>())!;
    }

    private static async Task<IReadOnlyList<RecordResponse>> ListAsync(HttpClient client, Guid invoiceId) =>
        (await client.GetFromJsonAsync<RecordPageResponse>($"{Documents}?invoiceId={invoiceId}"))!.Items;

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        HttpResponseMessage response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
