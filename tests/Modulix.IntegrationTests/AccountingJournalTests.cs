using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Muhasebe dilim 3: hesap planı, yevmiye fişi, mizan ve otomatik fiş. Mutlu yol (Tekdüzen şablonu tekrar yüklenebilir, taslak → kesinleştir →
/// ters kayıt, mizan), doğrulama (denklik, satır biçimi, kesinleşmiş fiş değişmez, kullanılmış hesap silinmez, eşlenen hesap yoksa kesim durur),
/// otomatik fiş (satış, alış, tahsilat; iptalde ters kayıt), tenant izolasyonu ve şirket kapsamı (fiş, hesap ve mizan görünmez, RLS, başka şirketin
/// hesabı kullanılamaz, seri şirket başına) ve yetki (okuyan yazamaz, taslak hazırlayan kesinleştiremez, bölüm kapalıyken 403 ve otomatik fiş yok).
/// </summary>
public class AccountingJournalTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string Purchases = "/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey;
    private const string Receipts = "/api/records/" + AccountingAccess.ReceiptEntityKey;
    private const string Ledger = "/api/records/" + AccountingAccess.LedgerAccountEntityKey;
    private const string Journal = "/api/records/" + AccountingAccess.JournalEntryEntityKey;
    private const string TrialBalanceUrl = "/api/accounting/trial-balance";

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Year => Today.Year.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public async Task Template_loads_once_and_a_manual_entry_is_posted_reversed_and_shown_in_the_trial_balance()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);

        LoadLedgerTemplateResponse loaded = await LoadTemplateAsync(admin);
        Assert.Equal((LedgerTemplate.Tdhp.Count, 0), (loaded.Added, loaded.Skipped));
        LoadLedgerTemplateResponse again = await LoadTemplateAsync(admin);
        Assert.Equal((0, LedgerTemplate.Tdhp.Count), (again.Added, again.Skipped));
        Dictionary<string, Guid> codes = await CodesAsync(admin);
        Assert.Equal("Bankalar", (await GetAsync(admin, $"{Ledger}/{codes["102"]}")).Values["name"]!.GetValue<string>());

        // Alt hesap açılır; aynı kod ikinci kez açılmaz, biçimsiz kod reddedilir.
        RecordResponse sub = await PostAsync(admin, Ledger, new JsonObject { ["code"] = "102.01", ["name"] = "Ziraat Bankası" });
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Ledger, new RecordWriteRequest(new JsonObject
        {
            ["code"] = "102.01", ["name"] = "Tekrar",
        })))).Errors.ContainsKey("code"));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Ledger, new RecordWriteRequest(new JsonObject
        {
            ["code"] = "12A", ["name"] = "Bozuk",
        })))).Errors.ContainsKey("code"));

        // Taslak düzenlenir; kesinleştirmede numara alır.
        RecordResponse draft = await PostAsync(admin, Journal, new JsonObject
        {
            ["entryDate"] = Iso(Today), ["description"] = "Sermaye girişi",
            ["lines"] = Lines((sub.Id, 1000m, 0m), (codes["500"], 0m, 900m)),
        });
        Assert.Equal(("draft", "manual"), (draft.Values["status"]!.GetValue<string>(), draft.Values["source"]!.GetValue<string>()));
        Assert.Null(draft.Values["number"]);
        Assert.Equal(("102.01", "Ziraat Bankası"), (draft.Values["lines"]![0]!["ledgerCode"]!.GetValue<string>(), draft.Values["lines"]![0]!["ledgerName"]!.GetValue<string>()));

        // Denk olmayan fiş kesinleşmez.
        ValidationProblemDetails unbalanced = await ValidationProblemAsync(await admin.PostAsJsonAsync(
            $"/api/accounting/journal-entries/{draft.Id}/post", new PostJournalRequest(draft.Version)));
        Assert.True(unbalanced.Errors.ContainsKey("lines"));

        HttpResponseMessage edited = await admin.PutAsJsonAsync($"{Journal}/{draft.Id}", new RecordWriteRequest(new JsonObject
        {
            ["lines"] = Lines((sub.Id, 1000m, 0m), (codes["500"], 0m, 1000m)),
        }, draft.Version));
        Assert.True(edited.StatusCode == HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
        draft = (await edited.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal((1000m, 1000m), (draft.Values["totalDebit"]!.GetValue<decimal>(), draft.Values["totalCredit"]!.GetValue<decimal>()));

        RecordResponse posted = await PostJournalAsync(admin, draft);
        Assert.Equal(("posted", $"YF-{Year}-00001"), (posted.Values["status"]!.GetValue<string>(), posted.Values["number"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/journal-entries/{posted.Id}/post",
            new PostJournalRequest(posted.Version))).StatusCode);

        // Kesinleşmiş fiş değişmez ve silinmez; kullanılmış hesap silinmez.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"{Journal}/{posted.Id}", new RecordWriteRequest(new JsonObject
        {
            ["description"] = "Değişti",
        }, posted.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Journal}/{posted.Id}?version={posted.Version}")).StatusCode);
        RecordResponse usedAccount = await GetAsync(admin, $"{Ledger}/{sub.Id}");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Ledger}/{sub.Id}?version={usedAccount.Version}")).StatusCode);

        TrialBalanceDto trial = (await admin.GetFromJsonAsync<TrialBalanceDto>(TrialBalanceUrl))!;
        Assert.Equal(s.DefaultCompanyId, trial.CompanyId);
        Assert.Equal([("102.01", 1000m), ("500", -1000m)], trial.Rows.Select(r => (r.Code, r.ClosingBalance)));
        Assert.Equal((1000m, 1000m), (trial.TotalDebit, trial.TotalCredit));
        TrialBalanceDto later = (await admin.GetFromJsonAsync<TrialBalanceDto>($"{TrialBalanceUrl}?from={Iso(Today.AddDays(1))}"))!;
        Assert.Equal((1000m, 0m, 1000m), (later.Rows[0].OpeningBalance, later.Rows[0].PeriodDebit, later.Rows[0].ClosingBalance));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.GetAsync($"{TrialBalanceUrl}?from=2026-13-01")).StatusCode);

        // Ters kayıt gerekçe ister; satırları ters çevirip yeni fiş yazar, mizan sıfırlanır; ters kaydın ters kaydı alınmaz.
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync($"/api/accounting/journal-entries/{posted.Id}/reverse",
            new ReverseJournalRequest(posted.Version, "")))).Errors.ContainsKey("reason"));
        HttpResponseMessage reverse = await admin.PostAsJsonAsync($"/api/accounting/journal-entries/{posted.Id}/reverse",
            new ReverseJournalRequest(posted.Version, "Yanlış tutar"));
        Assert.True(reverse.StatusCode == HttpStatusCode.OK, await reverse.Content.ReadAsStringAsync());
        RecordResponse reversed = (await reverse.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal("reversed", reversed.Values["status"]!.GetValue<string>());
        RecordResponse mirror = await GetAsync(admin, $"{Journal}/{reversed.Values["reversedById"]!.GetValue<string>()}");
        Assert.Equal(("posted", "reversal", $"YF-{Year}-00002"), (mirror.Values["status"]!.GetValue<string>(), mirror.Values["source"]!.GetValue<string>(),
            mirror.Values["number"]!.GetValue<string>()));
        Assert.Equal((0m, 1000m), (mirror.Values["lines"]![0]!["debit"]!.GetValue<decimal>(), mirror.Values["lines"]![0]!["credit"]!.GetValue<decimal>()));
        Assert.All((await admin.GetFromJsonAsync<TrialBalanceDto>(TrialBalanceUrl))!.Rows, r => Assert.Equal(0m, r.ClosingBalance));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/journal-entries/{mirror.Id}/reverse",
            new ReverseJournalRequest(mirror.Version, "Geri al"))).StatusCode);

        // Taslak silinir.
        RecordResponse scrap = await PostAsync(admin, Journal, new JsonObject { ["entryDate"] = Iso(Today), ["lines"] = Lines((codes["100"], 5m, 0m)) });
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Journal}/{scrap.Id}?version={scrap.Version}")).StatusCode);
    }

    [Fact]
    public async Task Auto_posting_writes_entries_for_invoices_and_payments_and_reverses_them_on_cancel()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await SetSettingAsync(admin, "accounting.journal.auto-post", "true");
        RecordResponse customer = await CreateAccountAsync(admin, "Otomatik Müşteri");
        RecordResponse supplier = await CreateAccountAsync(admin, "Otomatik Tedarikçi", customer: false, supplier: true);

        // Hesap planı yüklenmemiş şirkette otomatik fiş yazılmaz; kesim engellenmez.
        RecordResponse before = await IssueAsync(admin, "sales-invoices", await DraftAsync(admin, Sales, customer.Id, 50m));
        Assert.Empty(await EntriesForAsync(admin, before.Id));

        await LoadTemplateAsync(admin);
        Dictionary<string, Guid> codes = await CodesAsync(admin);

        // Satış faturası: 120 borç (genel toplam, cari bağlı) / 600 alacak (net) / 391 alacak (KDV).
        RecordResponse sale = await IssueAsync(admin, "sales-invoices", await DraftAsync(admin, Sales, customer.Id, 100m));
        RecordResponse saleEntry = Assert.Single(await EntriesForAsync(admin, sale.Id));
        Assert.Equal(("posted", "sales-invoice", sale.Values["number"]!.GetValue<string>()), (saleEntry.Values["status"]!.GetValue<string>(),
            saleEntry.Values["source"]!.GetValue<string>(), saleEntry.Values["sourceNumber"]!.GetValue<string>()));
        Assert.Equal(
            [("120", 120m, 0m, customer.Id.ToString()), ("600", 0m, 100m, null), ("391", 0m, 20m, null)],
            saleEntry.Values["lines"]!.AsArray().Select(l => (l!["ledgerCode"]!.GetValue<string>(), l["debit"]!.GetValue<decimal>(), l["credit"]!.GetValue<decimal>(),
                l["accountId"]?.GetValue<string>())));

        // Alış faturası: 153 + 191 borç / 320 alacak.
        RecordResponse purchaseDraft = await DraftAsync(admin, Purchases, supplier.Id, 200m, supplierDocumentNo: "ALIS-1");
        RecordResponse purchase = await IssueAsync(admin, "purchase-invoices", purchaseDraft);
        Assert.Equal(
            [("153", 200m, 0m), ("191", 40m, 0m), ("320", 0m, 240m)],
            Assert.Single(await EntriesForAsync(admin, purchase.Id)).Values["lines"]!.AsArray()
                .Select(l => (l!["ledgerCode"]!.GetValue<string>(), l["debit"]!.GetValue<decimal>(), l["credit"]!.GetValue<decimal>())));

        // Tahsilat (havale): 102 borç / 120 alacak; iptal edilince fiş ters kayıtla sıfırlanır.
        RecordResponse receipt = await PostAsync(admin, Receipts, new JsonObject
        {
            ["accountId"] = customer.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 120m, ["method"] = "bank",
            ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = sale.Id.ToString(), ["amount"] = 120m }),
        });
        Assert.Equal([("102", 120m, 0m), ("120", 0m, 120m)], Assert.Single(await EntriesForAsync(admin, receipt.Id)).Values["lines"]!.AsArray()
            .Select(l => (l!["ledgerCode"]!.GetValue<string>(), l["debit"]!.GetValue<decimal>(), l["credit"]!.GetValue<decimal>())));
        HttpResponseMessage cancelReceipt = await admin.PostAsJsonAsync($"/api/accounting/receipts/{receipt.Id}/cancel",
            new CancelPaymentRequest(receipt.Version, "Mükerrer"));
        Assert.True(cancelReceipt.StatusCode == HttpStatusCode.OK, await cancelReceipt.Content.ReadAsStringAsync());
        List<RecordResponse> receiptEntries = await EntriesForAsync(admin, receipt.Id);
        Assert.Equal(["reversal", "receipt"], receiptEntries.Select(e => e.Values["source"]!.GetValue<string>()).Order(StringComparer.Ordinal).Reverse());
        Assert.Contains(receiptEntries, e => e.Values["status"]!.GetValue<string>() == "reversed");

        // Faturanın iptali de kendi fişini ters kayıtla sıfırlar.
        RecordResponse saleNow = await GetAsync(admin, $"{Sales}/{sale.Id}");
        HttpResponseMessage cancelSale = await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{sale.Id}/cancel",
            new CancelInvoiceRequest(saleNow.Version, "Yanlış fatura"));
        Assert.True(cancelSale.StatusCode == HttpStatusCode.OK, await cancelSale.Content.ReadAsStringAsync());
        Assert.Equal(2, (await EntriesForAsync(admin, sale.Id)).Count);

        // Mizan: yalnızca alış faturasının etkisi kalır.
        TrialBalanceDto trial = (await admin.GetFromJsonAsync<TrialBalanceDto>(TrialBalanceUrl))!;
        Assert.Equal(
            [("153", 200m), ("191", 40m), ("320", -240m)],
            trial.Rows.Where(r => r.ClosingBalance != 0m).Select(r => (r.Code, r.ClosingBalance)));
        Assert.Equal(trial.TotalDebit, trial.TotalCredit);

        // Eşlenen hesap planda yoksa kesim açık hatayla durur; fatura taslak kalır ve numara harcanmaz.
        await SetSettingAsync(admin, "accounting.journal.map.receivable", "129");
        RecordResponse blocked = await DraftAsync(admin, Sales, customer.Id, 10m);
        ValidationProblemDetails missing = await ValidationProblemAsync(await admin.PostAsJsonAsync(
            $"/api/accounting/sales-invoices/{blocked.Id}/issue", new IssueInvoiceRequest(blocked.Version)));
        Assert.True(missing.Errors.ContainsKey("journal"));
        Assert.Equal("draft", (await GetAsync(admin, $"{Sales}/{blocked.Id}")).Values["status"]!.GetValue<string>());
        await SetSettingAsync(admin, "accounting.journal.map.receivable", "120");
        RecordResponse unblocked = await IssueAsync(admin, "sales-invoices", await GetAsync(admin, $"{Sales}/{blocked.Id}"));
        Assert.Equal($"SF-{Year}-00003", unblocked.Values["number"]!.GetValue<string>());
    }

    [Fact]
    public async Task Another_tenant_and_another_company_cannot_see_or_use_the_ledger_and_journal()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        await LoadTemplateAsync(adminA);
        Dictionary<string, Guid> codesA = await CodesAsync(adminA);
        RecordResponse entry = await PostJournalAsync(adminA, await PostAsync(adminA, Journal, new JsonObject
        {
            ["entryDate"] = Iso(Today), ["lines"] = Lines((codesA["100"], 50m, 0m), (codesA["500"], 0m, 50m)),
        }));

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Journal}/{entry.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Ledger}/{codesA["100"]}")).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>(Journal))!.Items);
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>(Ledger))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"/api/accounting/journal-entries/{entry.Id}/reverse",
            new ReverseJournalRequest(entry.Version, "Yabancı"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await adminB.GetAsync($"{TrialBalanceUrl}?companyId={a.DefaultCompanyId}")).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<TrialBalanceDto>(TrialBalanceUrl))!.Rows);

        // B, A'nın hesabını fişe yazamaz.
        Assert.True((await ValidationProblemAsync(await adminB.PostAsJsonAsync(Journal, new RecordWriteRequest(new JsonObject
        {
            ["entryDate"] = Iso(Today), ["lines"] = Lines((codesA["100"], 5m, 0m), (codesA["500"], 0m, 5m)),
        })))).Errors.ContainsKey("lines"));

        using (IServiceScope scope = factory.OpenScope(b.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM accounting.LedgerAccounts").SingleAsync());
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM accounting.JournalEntries").SingleAsync());
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM accounting.JournalLines").SingleAsync());
        }

        // Şirket kapsamı: ikinci şirketin kullanıcısı ana şirketin fişini, hesabını ve mizanını görmez, hesabını kullanamaz; seri şirket başınadır.
        using HttpClient branch = await LoginAsync(a.SecondCompanyUser);
        Assert.Equal(HttpStatusCode.NotFound, (await branch.GetAsync($"{Journal}/{entry.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await branch.GetAsync($"{Ledger}/{codesA["100"]}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await branch.GetAsync($"{TrialBalanceUrl}?companyId={a.DefaultCompanyId}")).StatusCode);
        Assert.True((await ValidationProblemAsync(await branch.PostAsJsonAsync(Journal, new RecordWriteRequest(new JsonObject
        {
            ["entryDate"] = Iso(Today), ["lines"] = Lines((codesA["100"], 5m, 0m), (codesA["500"], 0m, 5m)),
        })))).Errors.ContainsKey("lines"));
        await LoadTemplateAsync(branch);
        Dictionary<string, Guid> branchCodes = await CodesAsync(branch);
        RecordResponse branchEntry = await PostJournalAsync(branch, await PostAsync(branch, Journal, new JsonObject
        {
            ["entryDate"] = Iso(Today), ["lines"] = Lines((branchCodes["100"], 5m, 0m), (branchCodes["500"], 0m, 5m)),
        }));
        Assert.Equal($"YF-{Year}-00001", branchEntry.Values["number"]!.GetValue<string>());
    }

    [Fact]
    public async Task Readers_cannot_write_drafters_cannot_post_and_a_closed_ledger_section_is_forbidden_and_skips_auto_posting()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin);
        Dictionary<string, Guid> codes = await CodesAsync(admin);
        JsonObject Values() => new() { ["entryDate"] = Iso(Today), ["lines"] = Lines((codes["100"], 10m, 0m), (codes["500"], 0m, 10m)) };

        using HttpClient reader = await LoginAsync(s.Reader);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(TrialBalanceUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Journal, new RecordWriteRequest(Values()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template",
            new LoadLedgerTemplateRequest(null))).StatusCode);

        using HttpClient clerk = await LoginAsync(s.Clerk);
        RecordResponse draft = await PostAsync(clerk, Journal, Values());
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PostAsJsonAsync($"/api/accounting/journal-entries/{draft.Id}/post",
            new PostJournalRequest(draft.Version))).StatusCode);
        RecordResponse posted = await PostJournalAsync(admin, draft);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PostAsJsonAsync($"/api/accounting/journal-entries/{posted.Id}/reverse",
            new ReverseJournalRequest(posted.Version, "Yetkisiz"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PostAsJsonAsync(Ledger, new RecordWriteRequest(new JsonObject
        {
            ["code"] = "100.01", ["name"] = "Yetkisiz",
        }))).StatusCode);

        using HttpClient outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Journal)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(TrialBalanceUrl)).StatusCode);

        // Genel muhasebe bölümü kapalı: fiş, hesap ve mizan 403; otomatik fiş açık olsa da yazılmaz, fatura kesilir.
        await SetSettingAsync(admin, "accounting.journal.auto-post", "true");
        await SetSettingAsync(admin, "accounting.features.disabled", "accounting.general-ledger");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Journal)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Ledger)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(TrialBalanceUrl)).StatusCode);
        RecordResponse customer = await CreateAccountAsync(admin, "Kapalı Bölüm Müşterisi");
        RecordResponse sale = await IssueAsync(admin, "sales-invoices", await DraftAsync(admin, Sales, customer.Id, 10m));
        using (IServiceScope scope = factory.OpenScope(s.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.False(await db.Set<JournalEntry>().AnyAsync(e => e.SourceId == sale.Id));
        }
    }

    private sealed record Setup(
        Guid TenantId, Guid DefaultCompanyId, ModulixUser Admin, ModulixUser Reader, ModulixUser Clerk, ModulixUser Outsider, ModulixUser SecondCompanyUser);

    [Fact]
    public async Task Posting_the_same_draft_twice_at_once_spends_one_number_and_leaves_no_gap()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin);
        Dictionary<string, Guid> codes = await CodesAsync(admin);
        Task<RecordResponse> DraftEntryAsync(string description) => PostAsync(admin, Journal, new JsonObject
        {
            ["entryDate"] = Iso(Today), ["description"] = description,
            ["lines"] = Lines((codes["102"], 100m, 0m), (codes["500"], 0m, 100m)),
        });
        static long Sequence(RecordResponse entry) =>
            long.Parse(entry.Values["number"]!.GetValue<string>().Split('-')[^1], System.Globalization.CultureInfo.InvariantCulture);

        // Aynı taslak aynı sürümle birkaç kez aynı anda kesinleştirilir: yalnızca biri başarır, kaybedenler numara harcamaz.
        long last = 0;
        for (int round = 0; round < 6; round++)
        {
            RecordResponse draft = await DraftEntryAsync($"Yarış {round}");
            HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                admin.PostAsJsonAsync($"/api/accounting/journal-entries/{draft.Id}/post", new PostJournalRequest(draft.Version))));
            HttpResponseMessage won = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.All(responses.Where(r => r != won), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
            long number = Sequence((await won.Content.ReadFromJsonAsync<RecordResponse>())!);
            Assert.Equal(last + 1, number);
            last = number;
        }
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var second = await factory.CreateCompanyAsync(tenant.Id, "İkinci Şirket");
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var clerk = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        var branch = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        foreach (var user in new[] { reader, clerk, outsider })
        {
            await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(user.Id, tenant.Id), company.Id);
        }

        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(branch.Id, tenant.Id), second.Id);
        await factory.CreateRoleAsync(tenant.Id, [LedgerRead, JournalRead], reader);
        await factory.CreateRoleAsync(tenant.Id, [LedgerRead, JournalRead, JournalWrite], clerk);
        await factory.CreateRoleAsync(tenant.Id, ["core.audit.read"], outsider);
        await factory.CreateRoleAsync(tenant.Id, [LedgerRead, LedgerWrite, JournalRead, JournalWrite, JournalPost], branch);
        return new Setup(tenant.Id, company.Id, admin, reader, clerk, outsider, branch);
    }

    private static JsonArray Lines(params (Guid Ledger, decimal Debit, decimal Credit)[] lines) =>
        new([.. lines.Select(l => (JsonNode)new JsonObject { ["ledgerAccountId"] = l.Ledger.ToString(), ["debit"] = l.Debit, ["credit"] = l.Credit })]);

    private static async Task<LoadLedgerTemplateResponse> LoadTemplateAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<LoadLedgerTemplateResponse>())!;
    }

    private static async Task<Dictionary<string, Guid>> CodesAsync(HttpClient client)
    {
        RecordPageResponse page = (await client.GetFromJsonAsync<RecordPageResponse>($"{Ledger}?pageSize=100"))!;
        return page.Items.ToDictionary(i => i.Values["code"]!.GetValue<string>(), i => i.Id);
    }

    private static async Task<List<RecordResponse>> EntriesForAsync(HttpClient client, Guid sourceId) =>
        [.. (await client.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={sourceId}"))!.Items];

    private static async Task<RecordResponse> PostJournalAsync(HttpClient client, RecordResponse draft)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/accounting/journal-entries/{draft.Id}/post", new PostJournalRequest(draft.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<RecordResponse> DraftAsync(HttpClient client, string url, Guid accountId, decimal net, string? supplierDocumentNo = null)
    {
        JsonObject values = new()
        {
            ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(Today),
            ["lines"] = new JsonArray(new JsonObject { ["name"] = "Hizmet", ["quantity"] = 1m, ["unitPrice"] = net, ["taxRatePercent"] = 20m }),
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

    private static async Task<RecordResponse> CreateAccountAsync(HttpClient client, string name, bool customer = true, bool supplier = false)
    {
        RecordResponse party = await PostAsync(client, Parties, new JsonObject { ["name"] = name });
        return await PostAsync(client, Accounts, new JsonObject
        {
            ["partyId"] = party.Id.ToString(), ["isCustomer"] = customer, ["isSupplier"] = supplier,
        });
    }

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
