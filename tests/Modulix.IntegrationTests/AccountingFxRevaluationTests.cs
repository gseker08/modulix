using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Currency;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Accounting;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Muhasebe: dönem sonu kur değerlemesi. Mutlu yol (değerleme ve ertesi gün tersi, mizan, kısmi ödeme ve iade, kapsam dışı kalemler, iptal ve yeniden
/// değerleme, denetim kaydı), doğrulama (tarih, kur, hesap, sıfır fark, çift ve eşzamanlı onay, elle ters kayıt), tenant izolasyonu ve yetki
/// (izin, şirket, kapalı bölüm, salt okunur lisans).
/// </summary>
public class AccountingFxRevaluationTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string Purchases = "/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey;
    private const string SalesReturns = "/api/records/" + AccountingAccess.SalesReturnEntityKey;
    private const string Receipts = "/api/records/" + AccountingAccess.ReceiptEntityKey;
    private const string Ledger = "/api/records/" + AccountingAccess.LedgerAccountEntityKey;
    private const string Journal = "/api/records/" + AccountingAccess.JournalEntryEntityKey;
    private const string Rates = "/api/records/" + CurrencyEntities.ExchangeRate;
    private const string Url = "/api/accounting/fx-revaluations";

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static DateOnly Day => Today.AddDays(-3);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(32, "646", 2000, 0)]
    [InlineData(28, "656", 0, 2000)]
    public async Task A_receivable_is_revalued_at_the_date_reversed_next_day_and_audited(int rate, string fxCode, int debit, int credit)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin);
        RecordResponse customer = await CreateAccountAsync(admin, "Değerlenen Müşteri", "USD");
        RecordResponse invoice = await InvoiceAsync(admin, customer.Id, 1000m);

        FxRevaluationPreviewDto preview = await PreviewAsync(admin, Request(rate));
        FxRevaluationRowDto row = Assert.Single(preview.Rows);
        Assert.Equal((1000m, 30000m, rate * 1000m, (rate - 30m) * 1000m), (row.OpenAmount, row.BookValue, row.ValuedAmount!.Value, row.Difference!.Value));
        Assert.Equal(32m, Assert.Single(preview.Rates).QuoteRate);
        Assert.True(preview.HasDifference);
        Assert.Null(preview.ActiveRun);
        Assert.Single(await EntriesAsync(admin));

        FxRevaluationResultDto result = await ConfirmAsync(admin, Request(rate));
        RecordResponse entry = await GetAsync(admin, Assert.Single(result.EntryIds));
        RecordResponse reversal = await GetAsync(admin, Assert.Single(result.ReversalEntryIds));
        Assert.Equal(("posted", "fx-revaluation", Iso(Day)), (Text(entry, "status"), Text(entry, "source"), Text(entry, "entryDate")));
        Assert.Equal(("posted", "fx-revaluation-reversal", Iso(Day.AddDays(1))), (Text(reversal, "status"), Text(reversal, "source"), Text(reversal, "entryDate")));
        Assert.Equal((result.RunId.ToString(), Iso(Day)), (Text(reversal, "sourceId"), Text(entry, "sourceNumber")));
        // Fatura fişi 1, değerleme 2, tersi 3 (önizleme numara harcamaz).
        Assert.EndsWith("00002", Text(entry, "number"), StringComparison.Ordinal);
        Assert.EndsWith("00003", Text(reversal, "number"), StringComparison.Ordinal);
        Assert.Equal([("120", (decimal)debit, (decimal)credit), (fxCode, (decimal)credit, (decimal)debit)], Lines(entry));
        Assert.Equal([("120", (decimal)credit, (decimal)debit), (fxCode, (decimal)debit, (decimal)credit)], Lines(reversal));

        Assert.Equal(rate * 1000m, await BalanceAsync(admin, "120", Day));
        Assert.Equal(30000m, await BalanceAsync(admin, "120", Day.AddDays(1)));
        Assert.Equal(0m, await BalanceAsync(admin, fxCode, Day.AddDays(1)));

        // Sonraki tahsilatın realize kur farkı değerlemeden etkilenmez.
        RecordResponse receipt = await PostAsync(admin, Receipts, ReceiptValues(customer.Id, 1000m, Today, (invoice.Id, 1000m)));
        Assert.Equal(2000m, receipt.Values["fxDifferenceLocal"]!.GetValue<decimal>());

        AuditPageResponse audit = (await admin.GetFromJsonAsync<AuditPageResponse>($"/api/audit?entityKey={AccountingAccess.JournalEntryEntityKey}"))!;
        Assert.Single(audit.Items, e => e.RecordId == entry.Id);
        Assert.Single(audit.Items, e => e.RecordId == reversal.Id);
        await CancelAsync(admin, result.RunId);
        audit = (await admin.GetFromJsonAsync<AuditPageResponse>($"/api/audit?entityKey={AccountingAccess.JournalEntryEntityKey}"))!;
        Assert.Equal(2, audit.Items.Count(e => e.RecordId == entry.Id));
        Assert.Equal(2, audit.Items.Count(e => e.RecordId == reversal.Id));
    }

    [Fact]
    public async Task Open_amounts_follow_documents_up_to_the_date_and_other_items_are_listed_as_excluded()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);

        // Otomatik fiş açılmadan kesilen faturanın fişi yoktur.
        await PrepareAsync(admin, autoPost: false);
        RecordResponse unbooked = await CreateAccountAsync(admin, "Fişsiz", "USD");
        await InvoiceAsync(admin, unbooked.Id, 50m);
        await SetSettingAsync(admin, "accounting.journal.auto-post", "true");

        RecordResponse before = await CreateAccountAsync(admin, "A Önce Ödeyen", "USD");
        RecordResponse first = await InvoiceAsync(admin, before.Id, 1000m);
        await PostAsync(admin, Receipts, ReceiptValues(before.Id, 400m, Day.AddDays(-1), (first.Id, 400m)));

        RecordResponse after = await CreateAccountAsync(admin, "B Sonra Ödeyen", "USD");
        RecordResponse second = await InvoiceAsync(admin, after.Id, 1000m);
        await PostAsync(admin, Receipts, ReceiptValues(after.Id, 1000m, Today, (second.Id, 1000m)));

        RecordResponse returning = await CreateAccountAsync(admin, "C İade Eden", "USD");
        await ReturnAsync(admin, (await InvoiceAsync(admin, returning.Id, 200m, quantity: 5)).Id, 1, "IADE-1");

        RecordResponse surplus = await CreateAccountAsync(admin, "D İade Fazlası", "USD");
        RecordResponse paid = await InvoiceAsync(admin, surplus.Id, 100m, quantity: 2);
        await PostAsync(admin, Receipts, ReceiptValues(surplus.Id, 200m, Day.AddDays(-1), (paid.Id, 200m)));
        await ReturnAsync(admin, paid.Id, 1, "IADE-2");
        await PostAsync(admin, Receipts, ReceiptValues(surplus.Id, 70m, Day.AddDays(-1)));

        RecordResponse supplier = await CreateAccountAsync(admin, "E Tedarikçi", "USD", customer: false, supplier: true);
        await IssueAsync(admin, "purchase-invoices", await DraftAsync(admin, Purchases, supplier.Id, 1000m, Today.AddDays(-10), "TED-1"));

        FxRevaluationPreviewDto preview = await PreviewAsync(admin, Request(32m));
        Assert.Equal(
            [("receivable", "A Önce Ödeyen", 600m), ("receivable", "B Sonra Ödeyen", 1000m), ("receivable", "C İade Eden", 800m), ("payable", "E Tedarikçi", 1000m)],
            preview.Rows.Select(r => (r.Side, r.AccountName!, r.OpenAmount)));
        Assert.Equal(
            [("advance", "D İade Fazlası", 70m), ("no-journal", "Fişsiz", 50m), ("return-surplus", "D İade Fazlası", 100m)],
            preview.Excluded.Select(e => (e.Reason, e.AccountName!, e.Amount)));
        Assert.Equal((4800m, 2000m), (preview.TotalGain, preview.TotalLoss));

        FxRevaluationResultDto result = await ConfirmAsync(admin, Request(32m));
        Assert.Equal(
            [("120", 1200m, 0m), ("120", 2000m, 0m), ("120", 1600m, 0m), ("320", 0m, 2000m), ("646", 0m, 4800m), ("656", 2000m, 0m)],
            Lines(await GetAsync(admin, Assert.Single(result.EntryIds))));
    }

    [Fact]
    public async Task A_second_run_conflicts_until_cancelled_and_entries_cannot_be_reversed_by_hand()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin);
        RecordResponse customer = await CreateAccountAsync(admin, "Yarış Müşterisi", "USD");
        await InvoiceAsync(admin, customer.Id, 1000m);

        HttpResponseMessage[] race = await Task.WhenAll(admin.PostAsJsonAsync(Url, Request(32m)), admin.PostAsJsonAsync(Url, Request(32m)));
        HttpResponseMessage winner = Assert.Single(race, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(race, r => r.StatusCode == HttpStatusCode.Conflict);
        FxRevaluationResultDto run = (await winner.Content.ReadFromJsonAsync<FxRevaluationResultDto>())!;
        Assert.Equal(3, (await EntriesAsync(admin)).Count);
        Assert.Equal(run.RunId, (await PreviewAsync(admin, Request(32m))).ActiveRun!.RunId);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(Url, Request(33m))).StatusCode);

        foreach (Guid id in run.EntryIds.Concat(run.ReversalEntryIds))
        {
            RecordResponse entry = await GetAsync(admin, id);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/journal-entries/{id}/reverse",
                new ReverseJournalRequest(entry.Version, "Elle deneme"))).StatusCode);
        }

        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync($"{Url}/{run.RunId}/cancel", new CancelFxRevaluationRequest("x"))))
            .Errors.ContainsKey("reason"));
        await CancelAsync(admin, run.RunId);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Url}/{run.RunId}/cancel", new CancelFxRevaluationRequest("Tekrar"))).StatusCode);

        // Ters kayıtlar asıl fişlerin tarihindedir; yeniden değerlemede yalnız yeni değerleme sayılır.
        Assert.Equal(30000m, await BalanceAsync(admin, "120", Day));
        Assert.Equal(
            [Iso(Day), Iso(Day.AddDays(1))],
            (await EntriesAsync(admin)).Where(e => Text(e, "source") == "reversal").Select(e => Text(e, "entryDate")).Order());
        await ConfirmAsync(admin, Request(33m));
        Assert.Equal(33000m, await BalanceAsync(admin, "120", Day));
        Assert.Equal(30000m, await BalanceAsync(admin, "120", Day.AddDays(1)));
    }

    [Fact]
    public async Task Invalid_requests_write_nothing_and_use_no_number()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin);
        RecordResponse customer = await CreateAccountAsync(admin, "Doğrulama Müşterisi", "USD");
        await InvoiceAsync(admin, customer.Id, 1000m);

        foreach (DateOnly day in new[] { Today, Today.AddDays(1) })
        {
            Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Url + "/preview", Request(32m, day)))).Errors.ContainsKey("date"));
            Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Url, Request(32m, day)))).Errors.ContainsKey("date"));
        }

        foreach (IReadOnlyList<FxRateInput> rates in new IReadOnlyList<FxRateInput>[] { [], [new("USD", 0m)], [new("USD", -1m)], [new("USD", 1.123456789m)] })
        {
            Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Url, new FxRevaluationRequest(null, Day, rates)))).Errors.ContainsKey("rates"));
        }

        // Fark yok: fatura kuruyla değerleme.
        Assert.False((await PreviewAsync(admin, Request(30m))).HasDifference);
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Url, Request(30m)))).Errors.ContainsKey("date"));

        await SetSettingAsync(admin, "accounting.journal.map.fx-gain", "999");
        Assert.Equal(["999"], (await PreviewAsync(admin, Request(32m))).MissingAccounts);
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Url, Request(32m)))).Errors.ContainsKey("journal"));
        await SetSettingAsync(admin, "accounting.journal.map.fx-gain", "646");

        Assert.Single(await EntriesAsync(admin));
        FxRevaluationResultDto run = await ConfirmAsync(admin, Request(32m));
        Assert.EndsWith("00002", Text(await GetAsync(admin, run.EntryIds[0]), "number"), StringComparison.Ordinal);

        // Genel kayıt ucu kaynak belirleyemez: yalnız elle taslak açılır; elle ters kayıt yine bugünün tarihini alır.
        List<(string Code, Guid Id)> ledger = [.. (await admin.GetFromJsonAsync<RecordPageResponse>($"{Ledger}?pageSize=200"))!.Items
            .Select(i => (Text(i, "code"), i.Id))];
        JsonObject manual = new()
        {
            ["entryDate"] = Iso(Day), ["source"] = "fx-revaluation", ["sourceId"] = run.RunId.ToString(),
            ["lines"] = new JsonArray(
                new JsonObject { ["ledgerAccountId"] = ledger.Single(l => l.Code == "100").Id.ToString(), ["debit"] = 1m },
                new JsonObject { ["ledgerAccountId"] = ledger.Single(l => l.Code == "102").Id.ToString(), ["credit"] = 1m }),
        };
        RecordResponse draft = await PostAsync(admin, Journal, manual);
        Assert.Equal(("draft", "manual", string.Empty), (Text(draft, "status"), Text(draft, "source"), Text(draft, "sourceId")));
        HttpResponseMessage posted = await admin.PostAsJsonAsync($"/api/accounting/journal-entries/{draft.Id}/post", new PostJournalRequest(draft.Version));
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        HttpResponseMessage reversed = await admin.PostAsJsonAsync($"/api/accounting/journal-entries/{draft.Id}/reverse",
            new ReverseJournalRequest((await posted.Content.ReadFromJsonAsync<RecordResponse>())!.Version, "Elle ters"));
        Assert.Equal(HttpStatusCode.OK, reversed.StatusCode);
        Guid reversalId = Guid.Parse(Text((await reversed.Content.ReadFromJsonAsync<RecordResponse>())!, "reversedById"));
        Assert.Equal(Iso(Today), Text(await GetAsync(admin, reversalId), "entryDate"));
    }

    [Fact]
    public async Task Another_tenant_cannot_preview_confirm_or_cancel_and_never_sees_the_items()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        await PrepareAsync(adminA);
        await PrepareAsync(adminB);
        RecordResponse customer = await CreateAccountAsync(adminA, "A Müşterisi", "USD");
        await InvoiceAsync(adminA, customer.Id, 1000m);
        FxRevaluationResultDto run = await ConfirmAsync(adminA, Request(32m));

        FxRevaluationRequest foreign = Request(32m) with { CompanyId = a.CompanyId };
        Assert.Equal(HttpStatusCode.Forbidden, (await adminB.PostAsJsonAsync(Url + "/preview", foreign)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await adminB.PostAsJsonAsync(Url, foreign)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"{Url}/{run.RunId}/cancel", new CancelFxRevaluationRequest("Yabancı"))).StatusCode);
        FxRevaluationPreviewDto own = await PreviewAsync(adminB, Request(32m));
        Assert.Empty(own.Rows);
        Assert.Empty(own.Excluded);
        Assert.Null(own.ActiveRun);
        Assert.Equal("posted", Text(await GetAsync(adminA, run.EntryIds[0]), "status"));
    }

    [Fact]
    public async Task Permissions_company_access_section_and_licence_are_enforced()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin);
        RecordResponse customer = await CreateAccountAsync(admin, "Yetki Müşterisi", "USD");
        await InvoiceAsync(admin, customer.Id, 1000m);
        FxRevaluationRequest request = Request(32m) with { CompanyId = s.CompanyId };

        using HttpClient reader = await LoginAsync(s.Reader);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Url + "/preview", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Url, request)).StatusCode);

        using HttpClient branch = await LoginAsync(s.SecondCompanyPoster);
        Assert.Equal(HttpStatusCode.Forbidden, (await branch.PostAsJsonAsync(Url + "/preview", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await branch.PostAsJsonAsync(Url, request)).StatusCode);

        // Kesinleştirme izni yeter; elle taslak açma (yazma) ve iptal (ters kayıt) ayrı izinlerdir.
        using HttpClient poster = await LoginAsync(s.Poster);
        FxRevaluationResultDto run = await ConfirmAsync(poster, request);
        Assert.Equal(HttpStatusCode.Forbidden, (await poster.PostAsJsonAsync(Journal, new RecordWriteRequest(new JsonObject { ["entryDate"] = Iso(Day) }))).StatusCode);
        CancelFxRevaluationRequest cancel = new("Yetkisiz");
        Assert.Equal(HttpStatusCode.Forbidden, (await poster.PostAsJsonAsync($"{Url}/{run.RunId}/cancel", cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{Url}/{run.RunId}/cancel", cancel)).StatusCode);

        await SetSettingAsync(admin, "accounting.features.disabled", "accounting.general-ledger");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(Url + "/preview", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(Url, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"{Url}/{run.RunId}/cancel", cancel)).StatusCode);
        await SetSettingAsync(admin, "accounting.features.disabled", string.Empty);

        await factory.SetEntitlementEndAsync(s.TenantId, AccountingAccess.ModuleKey, DateTimeOffset.UtcNow.AddDays(-90));
        using HttpClient expired = await LoginAsync(s.Admin);
        Assert.Equal(HttpStatusCode.OK, (await expired.PostAsJsonAsync(Url + "/preview", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await expired.PostAsJsonAsync(Url, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await expired.PostAsJsonAsync($"{Url}/{run.RunId}/cancel", cancel)).StatusCode);
    }

    [Fact]
    public async Task A_payable_is_revalued_down_as_dr_320_cr_646_and_reversed_next_day()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin);
        RecordResponse supplier = await CreateAccountAsync(admin, "Düşen Tedarikçi", "USD", customer: false, supplier: true);
        await IssueAsync(admin, "purchase-invoices", await DraftAsync(admin, Purchases, supplier.Id, 1000m, Today.AddDays(-10), "TED-DOWN"));

        FxRevaluationPreviewDto preview = await PreviewAsync(admin, Request(28m));
        FxRevaluationRowDto row = Assert.Single(preview.Rows);
        Assert.Equal(("payable", 30000m, 28000m, -2000m), (row.Side, row.BookValue, row.ValuedAmount!.Value, row.Difference!.Value));
        Assert.Equal((2000m, 0m), (preview.TotalGain, preview.TotalLoss));

        FxRevaluationResultDto result = await ConfirmAsync(admin, Request(28m));
        RecordResponse entry = await GetAsync(admin, Assert.Single(result.EntryIds));
        RecordResponse reversal = await GetAsync(admin, Assert.Single(result.ReversalEntryIds));
        Assert.Equal(("fx-revaluation", Iso(Day)), (Text(entry, "source"), Text(entry, "entryDate")));
        Assert.Equal(("fx-revaluation-reversal", Iso(Day.AddDays(1))), (Text(reversal, "source"), Text(reversal, "entryDate")));
        Assert.Equal([("320", 2000m, 0m), ("646", 0m, 2000m)], Lines(entry));
        Assert.Equal([("320", 0m, 2000m), ("646", 2000m, 0m)], Lines(reversal));
        Assert.Equal(0m, await BalanceAsync(admin, "646", Day.AddDays(1)));
    }

    [Fact]
    public async Task An_invoice_without_a_stored_rate_is_excluded_with_the_no_rate_reason()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin);
        RecordResponse customer = await CreateAccountAsync(admin, "Kuru Boş Müşteri", "USD");
        RecordResponse invoice = await InvoiceAsync(admin, customer.Id, 1000m);

        // Uygulama kesimde kuru zorunlu kılar; "kuru olmayan fatura" durumu yalnızca doğrudan SQL ile kurulabilir.
        using (IServiceScope scope = factory.OpenScope(s.TenantId))
        {
            int changed = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE [accounting].[Invoices] SET [ExchangeRate] = NULL WHERE [Id] = {invoice.Id}");
            Assert.Equal(1, changed);
        }

        FxRevaluationPreviewDto preview = await PreviewAsync(admin, Request(32m));
        Assert.Empty(preview.Rows);
        FxExcludedDto excluded = Assert.Single(preview.Excluded);
        Assert.Equal(("no-rate", 1000m), (excluded.Reason, excluded.Amount));
        Assert.False(preview.HasDifference);

        // Kalem dışarıda kaldığı için değerlenecek bir şey yoktur: onay yazmaz ve numara harcamaz.
        await ValidationProblemAsync(await admin.PostAsJsonAsync(Url, Request(32m)));
        Assert.Single(await EntriesAsync(admin));
    }

    private sealed record Setup(
        Guid TenantId, Guid CompanyId, ModulixUser Admin, ModulixUser Reader, ModulixUser Poster, ModulixUser SecondCompanyPoster);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var second = await factory.CreateCompanyAsync(tenant.Id, "İkinci Şirket");
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var poster = await factory.CreateUserAsync(tenant);
        var branch = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(reader.Id, tenant.Id), company.Id);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(poster.Id, tenant.Id), company.Id);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(branch.Id, tenant.Id), second.Id);
        await factory.CreateRoleAsync(tenant.Id, [JournalRead], reader);
        await factory.CreateRoleAsync(tenant.Id, [JournalPost], poster, branch);
        return new Setup(tenant.Id, company.Id, admin, reader, poster, branch);
    }

    /// <summary>Hesap planı, otomatik fiş ve kurlar: faturalar 30 ile kesilir, değerleme tarihinin kayıtlı kuru 32'dir.</summary>
    private static async Task PrepareAsync(HttpClient admin, bool autoPost = true)
    {
        HttpResponseMessage load = await admin.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(null));
        Assert.True(load.StatusCode == HttpStatusCode.OK, await load.Content.ReadAsStringAsync());
        await SetSettingAsync(admin, "accounting.journal.auto-post", autoPost ? "true" : "false");
        foreach ((DateOnly day, decimal rate) in new[] { (Today.AddDays(-20), 30m), (Day, 32m) })
        {
            await PostAsync(admin, Rates, new JsonObject { ["fromCurrency"] = "USD", ["toCurrency"] = "TRY", ["rate"] = rate, ["validOn"] = Iso(day), ["source"] = ExchangeRateSources.Manual });
        }
    }

    private static FxRevaluationRequest Request(decimal rate, DateOnly? day = null) => new(null, day ?? Day, [new FxRateInput("USD", rate)]);

    private static async Task<FxRevaluationPreviewDto> PreviewAsync(HttpClient client, FxRevaluationRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Url + "/preview", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<FxRevaluationPreviewDto>())!;
    }

    private static async Task<FxRevaluationResultDto> ConfirmAsync(HttpClient client, FxRevaluationRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Url, request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<FxRevaluationResultDto>())!;
    }

    private static async Task CancelAsync(HttpClient client, Guid runId)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"{Url}/{runId}/cancel", new CancelFxRevaluationRequest("Yanlış kur"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static string Text(RecordResponse record, string field) => record.Values[field]?.ToString() ?? string.Empty;

    private static (string, decimal, decimal)[] Lines(RecordResponse entry) => [.. entry.Values["lines"]!.AsArray().Select(Line)];

    private static async Task<RecordResponse> GetAsync(HttpClient client, Guid entryId) =>
        (await client.GetFromJsonAsync<RecordResponse>($"{Journal}/{entryId}"))!;

    private static async Task<List<RecordResponse>> EntriesAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<RecordPageResponse>($"{Journal}?pageSize=200"))!.Items];

    private static async Task<decimal> BalanceAsync(HttpClient client, string code, DateOnly to) =>
        (await client.GetFromJsonAsync<TrialBalanceDto>($"/api/accounting/trial-balance?to={Iso(to)}"))!
            .Rows.SingleOrDefault(r => r.Code == code)?.ClosingBalance ?? 0m;

    private static async Task<RecordResponse> InvoiceAsync(HttpClient client, Guid accountId, decimal unitPrice, int quantity = 1) =>
        await IssueAsync(client, "sales-invoices", await PostAsync(client, Sales, new JsonObject
        {
            ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(Today.AddDays(-10)),
            ["lines"] = new JsonArray(new JsonObject { ["name"] = "Hizmet", ["quantity"] = quantity, ["unitPrice"] = unitPrice, ["taxRatePercent"] = 0m }),
        }));

    private static async Task ReturnAsync(HttpClient client, Guid originalId, int units, string documentNo)
    {
        ReturnableLinesDto returnable = (await client.GetFromJsonAsync<ReturnableLinesDto>($"/api/accounting/sales-invoices/{originalId}/returnable-lines"))!;
        await IssueAsync(client, "sales-returns", await PostAsync(client, SalesReturns, new JsonObject
        {
            ["originalInvoiceId"] = originalId.ToString(), ["invoiceDate"] = Iso(Day.AddDays(-1)), ["supplierDocumentNo"] = documentNo,
            ["lines"] = new JsonArray(new JsonObject { ["originalLineId"] = returnable.Lines[0].LineId.ToString(), ["quantity"] = units }),
        }));
    }

    private static (string, decimal, decimal) Line(JsonNode? l) =>
        (l!["ledgerCode"]!.GetValue<string>(), l["debit"]!.GetValue<decimal>(), l["credit"]!.GetValue<decimal>());

    private static JsonObject ReceiptValues(Guid accountId, decimal amount, DateOnly date, params (Guid Invoice, decimal Amount)[] allocations) => new()
    {
        ["accountId"] = accountId.ToString(), ["paymentDate"] = Iso(date), ["amount"] = amount, ["method"] = "bank",
        ["allocations"] = new JsonArray([.. allocations.Select(a => (JsonNode)new JsonObject { ["invoiceId"] = a.Invoice.ToString(), ["amount"] = a.Amount })]),
    };

    private static async Task<List<RecordResponse>> EntriesForAsync(HttpClient client, Guid sourceId) =>
        [.. (await client.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={sourceId}"))!.Items];

    private static async Task<RecordResponse> DraftAsync(HttpClient client, string url, Guid accountId, decimal net, DateOnly date, string? supplierDocumentNo = null)
    {
        JsonObject values = new()
        {
            ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(date),
            ["lines"] = new JsonArray(new JsonObject { ["name"] = "Hizmet", ["quantity"] = 1m, ["unitPrice"] = net, ["taxRatePercent"] = 0m }),
        };
        if (supplierDocumentNo is not null)
        {
            values["supplierDocumentNo"] = supplierDocumentNo;
        }

        return await PostAsync(client, url, values);
    }

    private static async Task<RecordResponse> IssueAsync(HttpClient client, string kind, RecordResponse invoice)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/accounting/{kind}/{invoice.Id}/issue", new IssueInvoiceRequest(invoice.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> CreateAccountAsync(HttpClient client, string name, string currency, bool customer = true, bool supplier = false)
    {
        RecordResponse party = await PostAsync(client, Parties, new JsonObject { ["name"] = name });
        return await PostAsync(client, Accounts, new JsonObject
        {
            ["partyId"] = party.Id.ToString(), ["isCustomer"] = customer, ["isSupplier"] = supplier, ["currency"] = currency,
        });
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        HttpResponseMessage response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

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
