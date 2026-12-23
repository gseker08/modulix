using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Currency;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Accounting;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using Xunit.Abstractions;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Muhasebe: iadeden doğan para iadesi (müşteriye ve tedarikçiden). Mutlu yol (tam ve kısmi iade, bakiye ve ekstre, fiş ve kur farkı, seri),
/// doğrulama (sınır, ödenmemiş fatura, bağlama, tür/cari/şirket/tarih, 409 engelleri, numara harcanmaz), tenant izolasyonu ve yetki (izin,
/// kapalı bölüm, veri kapsamı, salt okunur lisans, para iadesi izni olmayan rolün bakiyesi).
/// </summary>
public class AccountingRefundTests(ModulixApiFactory factory, ITestOutputHelper output) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string Purchases = "/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey;
    private const string SalesReturns = "/api/records/" + AccountingAccess.SalesReturnEntityKey;
    private const string PurchaseReturns = "/api/records/" + AccountingAccess.PurchaseReturnEntityKey;
    private const string Receipts = "/api/records/" + AccountingAccess.ReceiptEntityKey;
    private const string Disbursements = "/api/records/" + AccountingAccess.DisbursementEntityKey;
    private const string SalesRefunds = "/api/records/" + AccountingAccess.SalesRefundEntityKey;
    private const string PurchaseRefunds = "/api/records/" + AccountingAccess.PurchaseRefundEntityKey;
    private const string Journal = "/api/records/" + AccountingAccess.JournalEntryEntityKey;
    private const string Rates = "/api/records/" + CurrencyEntities.ExchangeRate;

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Year => Today.Year.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_customer_refund_in_parts_settles_the_balance_posts_entries_and_blocks_the_records_it_depends_on()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareLedgerAsync(admin);
        RecordResponse account = await CreateAccountAsync(admin, "Para İadesi Müşterisi");
        Sold sold = await SellAndReturnAsync(admin, account.Id, paid: 1200m, returnedUnits: 1);

        Assert.Equal((0m, 300m), await RefundStateAsync(admin, SalesReturns, sold.Return.Id));
        Assert.Equal(-300m, await BalanceAsync(admin, account.Id));

        // Sınır aşımı kayıt ve fiş bırakmaz, numara harcamaz.
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(account.Id, 301m, (sold.Return.Id, 301m)))))).Errors.ContainsKey("allocations"));
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(SalesRefunds))!.Items);

        RecordResponse first = await PostAsync(admin, SalesRefunds, RefundValues(account.Id, 100m, (sold.Return.Id, 100m)));
        Assert.Equal($"MI-{Year}-00001", first.Values["number"]!.GetValue<string>());
        Assert.Equal((100m, 0m), (first.Values["allocatedAmount"]!.GetValue<decimal>(), first.Values["unallocatedAmount"]!.GetValue<decimal>()));
        Assert.Equal((100m, 200m), await RefundStateAsync(admin, SalesReturns, sold.Return.Id));
        Assert.Equal(-200m, await BalanceAsync(admin, account.Id));
        Assert.Equal([("120", 100m, 0m), ("102", 0m, 100m)], await EntryLinesAsync(admin, first.Id));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(account.Id, 201m, (sold.Return.Id, 201m)))))).Errors.ContainsKey("allocations"));

        // Çekle iade verilen çekler hesabına yazılır.
        RecordResponse second = await PostAsync(admin, SalesRefunds, RefundValues(account.Id, 200m, "check", (sold.Return.Id, 200m)));
        Assert.Equal($"MI-{Year}-00002", second.Values["number"]!.GetValue<string>());
        Assert.Equal([("120", 200m, 0m), ("103", 0m, 200m)], await EntryLinesAsync(admin, second.Id));
        Assert.Equal((300m, 0m), await RefundStateAsync(admin, SalesReturns, sold.Return.Id));
        Assert.Equal(0m, await BalanceAsync(admin, account.Id));

        AccountStatementDto statement = await StatementAsync(admin, account.Id);
        Assert.Equal(0m, statement.ClosingBalance);
        Assert.Empty(statement.ExcludedTypes);
        Assert.Equal([(100m, 0m), (200m, 0m)], statement.Lines.Where(l => l.DocumentType == "sales-refund").OrderBy(l => l.Debit).Select(l => (l.Debit, l.Credit)));

        // Tahsilat toplamları para iadesini saymaz.
        Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>(Receipts))!.Items);
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(Disbursements))!.Items);

        // Para iadesi yapılmış iade ve ona dayanan tahsilat iptal edilemez.
        Assert.Equal(HttpStatusCode.Conflict, await CancelInvoiceAsync(admin, "sales-returns", SalesReturns, sold.Return.Id));
        Assert.Equal(HttpStatusCode.Conflict, await CancelPaymentAsync(admin, "receipts", Receipts, sold.Payment!.Id));

        // Para iadeleri iptal edilince tutar geri açılır, numara kalır, fiş tersine döner.
        Assert.Equal(HttpStatusCode.OK, await CancelPaymentAsync(admin, "sales-refunds", SalesRefunds, first.Id));
        Assert.Equal(HttpStatusCode.OK, await CancelPaymentAsync(admin, "sales-refunds", SalesRefunds, second.Id));
        Assert.Equal((0m, 300m), await RefundStateAsync(admin, SalesReturns, sold.Return.Id));
        Assert.Equal(-300m, await BalanceAsync(admin, account.Id));
        Assert.Equal($"MI-{Year}-00002", (await GetAsync(admin, $"{SalesRefunds}/{second.Id}")).Values["number"]!.GetValue<string>());
        Assert.Equal(2, (await admin.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={second.Id}"))!.Items.Count);
        Assert.Equal(HttpStatusCode.OK, await CancelPaymentAsync(admin, "receipts", Receipts, sold.Payment.Id));
        Assert.Equal(HttpStatusCode.OK, await CancelInvoiceAsync(admin, "sales-returns", SalesReturns, sold.Return.Id));
    }

    [Fact]
    public async Task A_supplier_refund_mirrors_the_customer_refund()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareLedgerAsync(admin);
        RecordResponse supplier = await CreateAccountAsync(admin, "Para İadesi Tedarikçisi", customer: false, supplier: true);
        Sold bought = await BuyAndReturnAsync(admin, supplier.Id, paid: 1200m, returnedUnits: 1);
        Assert.Equal(300m, await BalanceAsync(admin, supplier.Id));

        RecordResponse partial = await PostAsync(admin, PurchaseRefunds, RefundValues(supplier.Id, 100m, (bought.Return.Id, 100m)));
        Assert.Equal($"TI-{Year}-00001", partial.Values["number"]!.GetValue<string>());
        Assert.Equal([("102", 100m, 0m), ("320", 0m, 100m)], await EntryLinesAsync(admin, partial.Id));
        RecordResponse rest = await PostAsync(admin, PurchaseRefunds, RefundValues(supplier.Id, 200m, "check", (bought.Return.Id, 200m)));
        Assert.Equal([("101", 200m, 0m), ("320", 0m, 200m)], await EntryLinesAsync(admin, rest.Id));
        Assert.Equal((300m, 0m), await RefundStateAsync(admin, PurchaseReturns, bought.Return.Id));
        Assert.Equal(0m, await BalanceAsync(admin, supplier.Id));
        AccountStatementDto statement = await StatementAsync(admin, supplier.Id);
        Assert.Equal(0m, statement.ClosingBalance);
        Assert.Equal(300m, statement.Lines.Where(l => l.DocumentType == "purchase-refund").Sum(l => l.Credit));

        Assert.Equal(HttpStatusCode.Conflict, await CancelInvoiceAsync(admin, "purchase-returns", PurchaseReturns, bought.Return.Id));
        Assert.Equal(HttpStatusCode.Conflict, await CancelPaymentAsync(admin, "disbursements", Disbursements, bought.Payment!.Id));
        Assert.Equal(HttpStatusCode.OK, await CancelPaymentAsync(admin, "purchase-refunds", PurchaseRefunds, partial.Id));
        Assert.Equal(HttpStatusCode.OK, await CancelPaymentAsync(admin, "purchase-refunds", PurchaseRefunds, rest.Id));
        Assert.Equal(300m, await BalanceAsync(admin, supplier.Id));
        Assert.Equal(HttpStatusCode.OK, await CancelPaymentAsync(admin, "disbursements", Disbursements, bought.Payment.Id));
        Assert.Equal(HttpStatusCode.OK, await CancelInvoiceAsync(admin, "purchase-returns", PurchaseReturns, bought.Return.Id));
    }

    [Fact]
    public async Task Sibling_returns_share_the_surplus_and_invalid_links_are_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "Kısmi Ödeyen");
        RecordResponse other = await CreateAccountAsync(admin, "Başka Cari");

        // 1200'lük faturanın 1000'i ödendi; 300'lük iadeden yalnız 100 geri ödenebilir.
        Sold sold = await SellAndReturnAsync(admin, account.Id, paid: 1000m, returnedUnits: 1);
        Assert.Equal((0m, 100m), await RefundStateAsync(admin, SalesReturns, sold.Return.Id));

        // İkinci iadeyle havuz 400 olur; iki iade havuzu paylaşır.
        RecordResponse sibling = await ReturnAsync(admin, "sales-returns", SalesReturns, sold.Original.Id, 1, "MIA-2");
        Assert.Equal((0m, 300m), await RefundStateAsync(admin, SalesReturns, sold.Return.Id));
        ValidationProblemDetails shared = await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(account.Id, 401m, (sold.Return.Id, 300m), (sibling.Id, 101m)))));
        Assert.True(shared.Errors.ContainsKey("allocations"));

        // Bağlama zorunludur ve toplamı tutara eşittir.
        JsonObject unlinked = RefundValues(account.Id, 50m);
        unlinked.Remove("allocations");
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds, new RecordWriteRequest(unlinked)))).Errors.ContainsKey("allocations"));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(account.Id, 50m))))).Errors.ContainsKey("allocations"));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(account.Id, 60m, (sold.Return.Id, 50m)))))).Errors.ContainsKey("allocations"));

        // Başka cari, asıl fatura, yanlış tür ve iade tarihinden önceki tarih reddedilir.
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(other.Id, 50m, (sold.Return.Id, 50m)))))).Errors.ContainsKey("allocations"));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(account.Id, 50m, (sold.Original.Id, 50m)))))).Errors.ContainsKey("allocations"));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(PurchaseRefunds,
            new RecordWriteRequest(RefundValues(account.Id, 50m, (sold.Return.Id, 50m)))))).Errors.ContainsKey("allocations"));
        JsonObject early = RefundValues(account.Id, 50m, (sold.Return.Id, 50m));
        early["paymentDate"] = Iso(Today.AddDays(-1));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds, new RecordWriteRequest(early)))).Errors.ContainsKey("paymentDate"));
        JsonObject future = RefundValues(account.Id, 50m, (sold.Return.Id, 50m));
        future["paymentDate"] = Iso(Today.AddDays(1));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds, new RecordWriteRequest(future)))).Errors.ContainsKey("paymentDate"));

        // Başka şirketin carisiyle bu şirketin iadesi bağlanamaz.
        using HttpClient branch = await LoginAsync(s.SecondCompanyUser);
        RecordResponse branchAccount = await CreateAccountAsync(branch, "Şube Carisi");
        Assert.True((await ValidationProblemAsync(await branch.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(branchAccount.Id, 50m, (sold.Return.Id, 50m)))))).Errors.ContainsKey("allocations"));

        // Kardeş iadeden karşılanan para iadesi, iadesi olmayan diğer iadenin iptalini de engeller.
        RecordResponse refund = await PostAsync(admin, SalesRefunds, RefundValues(account.Id, 300m, (sold.Return.Id, 300m)));
        Assert.Equal($"MI-{Year}-00001", refund.Values["number"]!.GetValue<string>());
        Assert.Equal((0m, 100m), await RefundStateAsync(admin, SalesReturns, sibling.Id));
        Assert.Equal(HttpStatusCode.Conflict, await CancelInvoiceAsync(admin, "sales-returns", SalesReturns, sibling.Id));
        Assert.Equal(HttpStatusCode.OK, await CancelPaymentAsync(admin, "sales-refunds", SalesRefunds, refund.Id));
        Assert.Equal(HttpStatusCode.OK, await CancelInvoiceAsync(admin, "sales-returns", SalesReturns, sibling.Id));

        // Hiç ödenmemiş faturanın iadesinden para iadesi yapılmaz; pasif caride fazla ödeme geri verilebilir.
        Sold unpaid = await SellAndReturnAsync(admin, other.Id, paid: 0m, returnedUnits: 1, documentNo: "MIA-U");
        Assert.Equal((0m, 0m), await RefundStateAsync(admin, SalesReturns, unpaid.Return.Id));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(other.Id, 1m, (unpaid.Return.Id, 1m)))))).Errors.ContainsKey("allocations"));
        RecordResponse current = await GetAsync(admin, $"{Accounts}/{account.Id}");
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Accounts}/{account.Id}",
            new RecordWriteRequest(new JsonObject { ["status"] = "passive" }, current.Version))).StatusCode);
        await PostAsync(admin, SalesRefunds, RefundValues(account.Id, 100m, (sold.Return.Id, 100m)));
    }

    [Fact]
    public async Task Foreign_currency_refunds_close_at_the_return_rate_and_book_the_difference()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareLedgerAsync(admin);
        RecordResponse oldRate = await RateAsync(admin, Today.AddDays(-10), 30m);
        RecordResponse customer = await CreateAccountAsync(admin, "Dövizli Müşteri", "USD");
        RecordResponse supplier = await CreateAccountAsync(admin, "Dövizli Tedarikçi", "USD", customer: false, supplier: true);
        Sold sold = await SellAndReturnAsync(admin, customer.Id, paid: 1200m, returnedUnits: 1, date: Today.AddDays(-5));
        Sold bought = await BuyAndReturnAsync(admin, supplier.Id, paid: 1200m, returnedUnits: 1, date: Today.AddDays(-5));

        // Kur yokken (otomatik fiş açık) kayıt durur ve numara harcanmaz.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Rates}/{oldRate.Id}?version={oldRate.Version}")).StatusCode);
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(customer.Id, 300m, (sold.Return.Id, 300m)))))).Errors.ContainsKey("journal"));
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(SalesRefunds))!.Items);
        Assert.Equal((0m, 300m), await RefundStateAsync(admin, SalesReturns, sold.Return.Id));

        await RateAsync(admin, Today.AddDays(-1), 32m);
        RecordResponse toCustomer = await PostAsync(admin, SalesRefunds, RefundValues(customer.Id, 300m, (sold.Return.Id, 300m)));
        Assert.Equal($"MI-{Year}-00001", toCustomer.Values["number"]!.GetValue<string>());
        Assert.Equal(-600m, toCustomer.Values["fxDifferenceLocal"]!.GetValue<decimal>());
        Assert.Equal([("120", 9000m, 0m), ("102", 0m, 9600m), ("656", 600m, 0m)], await EntryLinesAsync(admin, toCustomer.Id));

        RecordResponse fromSupplier = await PostAsync(admin, PurchaseRefunds, RefundValues(supplier.Id, 300m, (bought.Return.Id, 300m)));
        Assert.Equal(600m, fromSupplier.Values["fxDifferenceLocal"]!.GetValue<decimal>());
        Assert.Equal([("102", 9600m, 0m), ("320", 0m, 9000m), ("646", 0m, 600m)], await EntryLinesAsync(admin, fromSupplier.Id));
    }

    [Fact]
    public async Task Another_tenant_cannot_list_read_cancel_or_link_the_refunds_of_this_tenant()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        RecordResponse customer = await CreateAccountAsync(adminA, "A Müşterisi");
        RecordResponse supplier = await CreateAccountAsync(adminA, "A Tedarikçisi", customer: false, supplier: true);
        Sold sold = await SellAndReturnAsync(adminA, customer.Id, paid: 1200m, returnedUnits: 1);
        Sold bought = await BuyAndReturnAsync(adminA, supplier.Id, paid: 1200m, returnedUnits: 1);
        RecordResponse toCustomer = await PostAsync(adminA, SalesRefunds, RefundValues(customer.Id, 100m, (sold.Return.Id, 100m)));
        RecordResponse fromSupplier = await PostAsync(adminA, PurchaseRefunds, RefundValues(supplier.Id, 100m, (bought.Return.Id, 100m)));
        RecordResponse accountB = await CreateAccountAsync(adminB, "B Carisi", supplier: true);

        foreach ((string url, string action, RecordResponse refund, Guid returnId) in new[]
        {
            (SalesRefunds, "sales-refunds", toCustomer, sold.Return.Id), (PurchaseRefunds, "purchase-refunds", fromSupplier, bought.Return.Id),
        })
        {
            Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>(url))!.Items);
            Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{url}/{refund.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"/api/accounting/{action}/{refund.Id}/cancel",
                new CancelPaymentRequest(refund.Version, "Yabancı iptal"))).StatusCode);
            Assert.True((await ValidationProblemAsync(await adminB.PostAsJsonAsync(url,
                new RecordWriteRequest(RefundValues(accountB.Id, 10m, (returnId, 10m)))))).Errors.ContainsKey("allocations"));
        }
    }

    [Fact]
    public async Task Refunds_need_their_permissions_section_data_scope_and_a_writable_licence()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse customer = await CreateAccountAsync(admin, "Yetki Müşterisi");
        Sold sold = await SellAndReturnAsync(admin, customer.Id, paid: 1200m, returnedUnits: 1);
        JsonObject Values() => RefundValues(customer.Id, 50m, (sold.Return.Id, 50m));

        // Para iadesi izni olmayan eski rol: kayıt yokken bakiye görünür, ekstre eksik sayılmaz.
        using HttpClient legacy = await LoginAsync(s.Legacy);
        Assert.Equal(-300m, await BalanceAsync(legacy, customer.Id));
        Assert.Empty((await StatementAsync(legacy, customer.Id)).ExcludedTypes);
        Assert.Equal(HttpStatusCode.Forbidden, (await legacy.GetAsync(SalesRefunds)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await legacy.GetAsync(PurchaseRefunds)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await legacy.PostAsJsonAsync(SalesRefunds, new RecordWriteRequest(Values()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await legacy.PostAsJsonAsync(PurchaseRefunds, new RecordWriteRequest(Values()))).StatusCode);

        // Kaydeden iptal edemez.
        using HttpClient clerk = await LoginAsync(s.Clerk);
        RecordResponse refund = await PostAsync(clerk, SalesRefunds, Values());
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PostAsJsonAsync($"/api/accounting/sales-refunds/{refund.Id}/cancel",
            new CancelPaymentRequest(refund.Version, "Yetkisiz"))).StatusCode);

        // Kayıt oluşunca izinsiz rol bakiyeyi göremez, ekstre kısmidir.
        Assert.Null((await GetAsync(legacy, $"{Accounts}/{customer.Id}")).Values["balance"]);
        Assert.Contains("sales-refund", (await StatementAsync(legacy, customer.Id)).ExcludedTypes);

        // Veri kapsamı: kendi kayıtlarını gören kullanıcı başkasının iadesine bağlayamaz.
        using HttpClient own = await LoginAsync(s.OwnScope);
        Assert.True((await ValidationProblemAsync(await own.PostAsJsonAsync(SalesRefunds, new RecordWriteRequest(Values())))).Errors.ContainsKey("allocations"));

        // Bölüm kapalıyken 403.
        await SetSettingAsync(admin, "accounting.features.disabled", "accounting.sales-returns");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(SalesRefunds)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(SalesRefunds, new RecordWriteRequest(Values()))).StatusCode);
        await SetSettingAsync(admin, "accounting.features.disabled", string.Empty);

        // Salt okunur lisansta yazma 403, okuma açık.
        await factory.SetEntitlementEndAsync(s.TenantId, AccountingAccess.ModuleKey, DateTimeOffset.UtcNow.AddDays(-90));
        using HttpClient expired = await LoginAsync(s.Admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await expired.PostAsJsonAsync(SalesRefunds, new RecordWriteRequest(Values()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await expired.PostAsJsonAsync($"/api/accounting/sales-refunds/{refund.Id}/cancel",
            new CancelPaymentRequest(refund.Version, "Salt okunur"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await expired.GetAsync($"{SalesRefunds}/{refund.Id}")).StatusCode);
    }

    [Fact]
    public async Task Parallel_refunds_on_the_same_return_or_sibling_returns_never_exceed_the_surplus()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareLedgerAsync(admin);

        // Aynı iade: geri ödenebilir 300, iki eşzamanlı 200.
        RecordResponse account = await CreateAccountAsync(admin, "Yarış Müşterisi");
        Sold sold = await SellAndReturnAsync(admin, account.Id, paid: 1200m, returnedUnits: 1);
        await RaceAsync(account.Id, sold.Return.Id, sold.Return.Id, 200m);
        Assert.Equal((200m, 100m), await RefundStateAsync(admin, SalesReturns, sold.Return.Id));
        Assert.Equal(-100m, await BalanceAsync(admin, account.Id));

        // Kardeş iadeler: 1000 ödendi, iki 300'lük iade, ortak fazla ödeme 400; iki eşzamanlı 300.
        RecordResponse other = await CreateAccountAsync(admin, "Kardeş Yarışı");
        Sold shared = await SellAndReturnAsync(admin, other.Id, paid: 1000m, returnedUnits: 1, documentNo: "MIA-Y1");
        RecordResponse sibling = await ReturnAsync(admin, "sales-returns", SalesReturns, shared.Original.Id, 1, "MIA-Y2");
        await RaceAsync(other.Id, shared.Return.Id, sibling.Id, 300m);
        Assert.Equal(300m, (await RefundStateAsync(admin, SalesReturns, shared.Return.Id)).Refunded
            + (await RefundStateAsync(admin, SalesReturns, sibling.Id)).Refunded);
        Assert.Equal(-100m, await BalanceAsync(admin, other.Id));

        // Yarıştan sonraki numara: 00003 değilse kaybeden kayıt numara harcamıştır (bilinen Core sınırı, doğrulanmaz).
        Guid open = (await RefundStateAsync(admin, SalesReturns, shared.Return.Id)).Refunded == 0m ? shared.Return.Id : sibling.Id;
        RecordResponse next = await PostAsync(admin, SalesRefunds, RefundValues(other.Id, 100m, (open, 100m)));
        output.WriteLine($"yarışlardan sonraki numara: {next.Values["number"]!.GetValue<string>()}");

        async Task RaceAsync(Guid accountId, Guid firstReturn, Guid secondReturn, decimal amount)
        {
            int before = (await admin.GetFromJsonAsync<RecordPageResponse>(SalesRefunds))!.Items.Count;
            HttpResponseMessage[] race = await Task.WhenAll(
                admin.PostAsJsonAsync(SalesRefunds, new RecordWriteRequest(RefundValues(accountId, amount, (firstReturn, amount)))),
                admin.PostAsJsonAsync(SalesRefunds, new RecordWriteRequest(RefundValues(accountId, amount, (secondReturn, amount)))));
            string statuses = string.Join(", ", race.Select(r => (int)r.StatusCode));
            HttpResponseMessage winner = Assert.Single(race, r => r.StatusCode == HttpStatusCode.Created);
            Assert.Single(race, r => r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity);

            // Kaybeden kayıt ve fiş bırakmaz.
            Assert.Equal(before + 1, (await admin.GetFromJsonAsync<RecordPageResponse>(SalesRefunds))!.Items.Count);
            RecordResponse created = (await winner.Content.ReadFromJsonAsync<RecordResponse>())!;
            Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={created.Id}"))!.Items);

            // Numara boşluğu bilinen Core sınırıdır: doğrulanmaz, yalnızca kaydedilir.
            string numbers = string.Join(", ", (await admin.GetFromJsonAsync<RecordPageResponse>(SalesRefunds))!.Items
                .Select(i => i.Values["number"]!.GetValue<string>()).Order());
            output.WriteLine($"yarış durumları: {statuses}; numaralar: {numbers}");
        }
    }

    [Fact]
    public async Task A_return_in_another_currency_than_the_account_cannot_be_refunded()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "Para Birimi Müşterisi");
        Sold sold = await SellAndReturnAsync(admin, account.Id, paid: 1200m, returnedUnits: 1);

        // Carinin para birimi belge varken kilitlidir; uyuşmazlık API'den kurulamadığı için iade doğrudan veride değiştirilir.
        Assert.Equal(1, await factory.ScalarAsync<int>(s.TenantId,
            "UPDATE accounting.Invoices SET Currency = 'USD' WHERE Id = @id; SELECT @@ROWCOUNT;", ("@id", sold.Return.Id)));

        ValidationProblemDetails problem = await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesRefunds,
            new RecordWriteRequest(RefundValues(account.Id, 100m, (sold.Return.Id, 100m)))));
        Assert.Contains("para birimi", Assert.Single(problem.Errors["allocations"]), StringComparison.Ordinal);
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(SalesRefunds))!.Items);
    }

    [Fact]
    public async Task Purchase_refunds_are_limited_to_the_surplus_and_need_cancel_permission_section_and_a_writable_licence()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse supplier = await CreateAccountAsync(admin, "Kısmi Ödenen Tedarikçi", customer: false, supplier: true);
        RecordResponse unpaidSupplier = await CreateAccountAsync(admin, "Ödenmemiş Tedarikçi", customer: false, supplier: true);
        Sold bought = await BuyAndReturnAsync(admin, supplier.Id, paid: 1000m, returnedUnits: 1);
        Sold unpaid = await BuyAndReturnAsync(admin, unpaidSupplier.Id, paid: 0m, returnedUnits: 1);
        JsonObject Values(decimal amount = 50m) => RefundValues(supplier.Id, amount, (bought.Return.Id, amount));

        // Sınır: 1000 ödenen 1200'lük faturanın 300'lük iadesinden 100; ödenmemişten hiç.
        Assert.Equal((0m, 100m), await RefundStateAsync(admin, PurchaseReturns, bought.Return.Id));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(PurchaseRefunds,
            new RecordWriteRequest(Values(101m))))).Errors.ContainsKey("allocations"));
        Assert.Equal((0m, 0m), await RefundStateAsync(admin, PurchaseReturns, unpaid.Return.Id));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(PurchaseRefunds,
            new RecordWriteRequest(RefundValues(unpaidSupplier.Id, 1m, (unpaid.Return.Id, 1m)))))).Errors.ContainsKey("allocations"));

        // Kaydeden iptal edemez.
        using HttpClient clerk = await LoginAsync(s.Clerk);
        RecordResponse refund = await PostAsync(clerk, PurchaseRefunds, Values());
        string cancel = $"/api/accounting/purchase-refunds/{refund.Id}/cancel";
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PostAsJsonAsync(cancel, new CancelPaymentRequest(refund.Version, "Yetkisiz"))).StatusCode);
        Assert.Equal("recorded", (await GetAsync(admin, $"{PurchaseRefunds}/{refund.Id}")).Values["status"]!.GetValue<string>());

        // Bölüm kapalıyken 403.
        await SetSettingAsync(admin, "accounting.features.disabled", "accounting.purchase-returns");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(PurchaseRefunds)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(PurchaseRefunds, new RecordWriteRequest(Values()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(cancel, new CancelPaymentRequest(refund.Version, "Kapalı"))).StatusCode);
        await SetSettingAsync(admin, "accounting.features.disabled", string.Empty);

        // Salt okunur lisansta yazma 403, okuma açık.
        await factory.SetEntitlementEndAsync(s.TenantId, AccountingAccess.ModuleKey, DateTimeOffset.UtcNow.AddDays(-90));
        using HttpClient expired = await LoginAsync(s.Admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await expired.PostAsJsonAsync(PurchaseRefunds, new RecordWriteRequest(Values()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await expired.PostAsJsonAsync(cancel, new CancelPaymentRequest(refund.Version, "Salt okunur"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await expired.GetAsync($"{PurchaseRefunds}/{refund.Id}")).StatusCode);
    }

    [Fact]
    public async Task Creating_and_cancelling_a_refund_is_audited()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse customer = await CreateAccountAsync(admin, "Denetim Müşterisi");
        RecordResponse supplier = await CreateAccountAsync(admin, "Denetim Tedarikçisi", customer: false, supplier: true);
        Sold sold = await SellAndReturnAsync(admin, customer.Id, paid: 1200m, returnedUnits: 1);
        Sold bought = await BuyAndReturnAsync(admin, supplier.Id, paid: 1200m, returnedUnits: 1);

        foreach ((string url, string action, string entityKey, Guid accountId, Guid returnId) in new[]
        {
            (SalesRefunds, "sales-refunds", AccountingAccess.SalesRefundEntityKey, customer.Id, sold.Return.Id),
            (PurchaseRefunds, "purchase-refunds", AccountingAccess.PurchaseRefundEntityKey, supplier.Id, bought.Return.Id),
        })
        {
            RecordResponse refund = await PostAsync(admin, url, RefundValues(accountId, 100m, (returnId, 100m)));
            AuditEntryDto created = Assert.Single(await AuditAsync(entityKey), e => e.RecordId == refund.Id);
            Assert.Equal(HttpStatusCode.OK, await CancelPaymentAsync(admin, action, url, refund.Id));
            List<AuditEntryDto> entries = [.. (await AuditAsync(entityKey)).Where(e => e.RecordId == refund.Id)];
            Assert.Equal(2, entries.Count);
            Assert.Contains(entries, e => e.Id != created.Id && e.Changes.Any(c => c.Field == "status"));
        }

        async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string entityKey) =>
            (await admin.GetFromJsonAsync<AuditPageResponse>($"/api/audit?entityKey={entityKey}"))!.Items;
    }

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Legacy, ModulixUser Clerk, ModulixUser OwnScope, ModulixUser SecondCompanyUser);

    private sealed record Sold(RecordResponse Original, RecordResponse Return, RecordResponse? Payment);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var second = await factory.CreateCompanyAsync(tenant.Id, "İkinci Şirket");
        var admin = await factory.CreateUserAsync(tenant);
        var legacy = await factory.CreateUserAsync(tenant);
        var clerk = await factory.CreateUserAsync(tenant);
        var own = await factory.CreateUserAsync(tenant);
        var branch = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        foreach (var user in new[] { legacy, clerk, own })
        {
            await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(user.Id, tenant.Id), company.Id);
        }

        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(branch.Id, tenant.Id), second.Id);
        string[] beforeRefunds =
        [
            AccountsRead, SalesInvoicesRead, PurchaseInvoicesRead, ReceiptsRead, DisbursementsRead, SalesReturnsRead, PurchaseReturnsRead,
        ];
        await factory.CreateRoleAsync(tenant.Id, beforeRefunds, legacy);
        await factory.CreateRoleAsync(tenant.Id, [.. beforeRefunds, SalesRefundsRead, SalesRefundsWrite, PurchaseRefundsRead, PurchaseRefundsWrite], clerk);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesReturnsRead, SalesRefundsRead, SalesRefundsWrite], RecordScope.Own, own);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, AccountsWrite, SalesReturnsRead, SalesRefundsRead, SalesRefundsWrite], branch);
        return new Setup(tenant.Id, admin, legacy, clerk, own, branch);
    }

    private static JsonObject Line(decimal quantity, decimal price, decimal taxRate) =>
        new() { ["name"] = "Ürün", ["quantity"] = quantity, ["unitPrice"] = price, ["taxRatePercent"] = taxRate };

    // 4 x 250 (+%20) = 1200; her iade edilen birim 300.
    private static async Task<Sold> SellAndReturnAsync(
        HttpClient client, Guid accountId, decimal paid, int returnedUnits, string documentNo = "MIA-1", DateOnly? date = null)
    {
        RecordResponse invoice = await IssueAsync(client, "sales-invoices", await PostAsync(client, Sales, new JsonObject
        {
            ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(date ?? Today), ["lines"] = new JsonArray(Line(4m, 250m, 20m)),
        }));
        RecordResponse? payment = paid > 0m ? await PostAsync(client, Receipts, PaymentValues(accountId, paid, invoice.Id, date ?? Today)) : null;
        return new Sold(invoice, await ReturnAsync(client, "sales-returns", SalesReturns, invoice.Id, returnedUnits, documentNo), payment);
    }

    private static async Task<Sold> BuyAndReturnAsync(HttpClient client, Guid accountId, decimal paid, int returnedUnits, DateOnly? date = null)
    {
        RecordResponse invoice = await IssueAsync(client, "purchase-invoices", await PostAsync(client, Purchases, new JsonObject
        {
            ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(date ?? Today), ["supplierDocumentNo"] = "ALIS-1",
            ["lines"] = new JsonArray(Line(4m, 250m, 20m)),
        }));
        RecordResponse? payment = paid > 0m ? await PostAsync(client, Disbursements, PaymentValues(accountId, paid, invoice.Id, date ?? Today)) : null;
        return new Sold(invoice, await ReturnAsync(client, "purchase-returns", PurchaseReturns, invoice.Id, returnedUnits, null), payment);
    }

    private static async Task<RecordResponse> ReturnAsync(HttpClient client, string action, string url, Guid originalId, int units, string? documentNo)
    {
        ReturnableLinesDto returnable = (await client.GetFromJsonAsync<ReturnableLinesDto>(
            $"/api/accounting/{(url == SalesReturns ? "sales-invoices" : "purchase-invoices")}/{originalId}/returnable-lines"))!;
        JsonObject values = new()
        {
            ["originalInvoiceId"] = originalId.ToString(), ["invoiceDate"] = Iso(Today),
            ["lines"] = new JsonArray(new JsonObject { ["originalLineId"] = returnable.Lines[0].LineId.ToString(), ["quantity"] = units }),
        };
        if (documentNo is not null)
        {
            values["supplierDocumentNo"] = documentNo;
        }

        return await IssueAsync(client, action, await PostAsync(client, url, values));
    }

    private static JsonObject PaymentValues(Guid accountId, decimal amount, Guid invoiceId, DateOnly date) => new()
    {
        ["accountId"] = accountId.ToString(), ["paymentDate"] = Iso(date), ["amount"] = amount, ["method"] = "bank",
        ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = invoiceId.ToString(), ["amount"] = amount }),
    };

    private static JsonObject RefundValues(Guid accountId, decimal amount, params (Guid Return, decimal Amount)[] allocations) =>
        RefundValues(accountId, amount, "bank", allocations);

    private static JsonObject RefundValues(Guid accountId, decimal amount, string method, params (Guid Return, decimal Amount)[] allocations) => new()
    {
        ["accountId"] = accountId.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = amount, ["method"] = method,
        ["allocations"] = new JsonArray([.. allocations.Select(a => (JsonNode)new JsonObject { ["invoiceId"] = a.Return.ToString(), ["amount"] = a.Amount })]),
    };

    private static async Task<(decimal Refunded, decimal Refundable)> RefundStateAsync(HttpClient client, string url, Guid returnId)
    {
        RecordResponse document = await GetAsync(client, $"{url}/{returnId}");
        return (document.Values["paidAmount"]!.GetValue<decimal>(), document.Values["refundableAmount"]!.GetValue<decimal>());
    }

    private static async Task<HttpStatusCode> CancelPaymentAsync(HttpClient client, string action, string url, Guid id) =>
        (await client.PostAsJsonAsync($"/api/accounting/{action}/{id}/cancel",
            new CancelPaymentRequest((await GetAsync(client, $"{url}/{id}")).Version, "İptal denemesi"))).StatusCode;

    private static async Task<HttpStatusCode> CancelInvoiceAsync(HttpClient client, string action, string url, Guid id) =>
        (await client.PostAsJsonAsync($"/api/accounting/{action}/{id}/cancel",
            new CancelInvoiceRequest((await GetAsync(client, $"{url}/{id}")).Version, "İptal denemesi"))).StatusCode;

    private static async Task<decimal> BalanceAsync(HttpClient client, Guid accountId) =>
        (await GetAsync(client, $"{Accounts}/{accountId}")).Values["balance"]!.GetValue<decimal>();

    private static async Task<AccountStatementDto> StatementAsync(HttpClient client, Guid accountId) =>
        (await client.GetFromJsonAsync<AccountStatementDto>($"/api/accounting/accounts/{accountId}/statement"))!;

    private static async Task<(string, decimal, decimal)[]> EntryLinesAsync(HttpClient client, Guid sourceId)
    {
        RecordResponse entry = Assert.Single((await client.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={sourceId}"))!.Items);
        return [.. entry.Values["lines"]!.AsArray()
            .Select(l => (l!["ledgerCode"]!.GetValue<string>(), l["debit"]!.GetValue<decimal>(), l["credit"]!.GetValue<decimal>()))];
    }

    private static async Task PrepareLedgerAsync(HttpClient admin)
    {
        HttpResponseMessage load = await admin.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(null));
        Assert.True(load.StatusCode == HttpStatusCode.OK, await load.Content.ReadAsStringAsync());
        await SetSettingAsync(admin, "accounting.journal.auto-post", "true");
    }

    private static Task<RecordResponse> RateAsync(HttpClient admin, DateOnly day, decimal rate) => PostAsync(admin, Rates, new JsonObject
    {
        ["fromCurrency"] = "USD", ["toCurrency"] = "TRY", ["rate"] = rate, ["validOn"] = Iso(day), ["source"] = ExchangeRateSources.Manual,
    });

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

    private static async Task<RecordResponse> CreateAccountAsync(
        HttpClient client, string name, string currency = "TRY", bool customer = true, bool supplier = false)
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
