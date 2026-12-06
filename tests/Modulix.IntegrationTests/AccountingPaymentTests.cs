using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Muhasebe dilim 2: tahsilat ve ödeme. Mutlu yol (otomatik eşleme en eski vadeden, kısmi/ödendi durumu, avans, makbuz numarası, cari bakiye
/// ve ekstre, iptal eşlemeyi geri alır, eşlenmiş fatura iptal edilemez), doğrulama (fazla eşleme, başka carinin faturası, müşteri olmayan cari,
/// ileri tarih, kayıttan sonra tutar değişmez, silinmez), tenant izolasyonu (başka tenant'ın tahsilatı ve ekstresi görünmez, RLS), şirket
/// kapsamı ve yetki (okuyan yazamaz, kaydeden iptal edemez, ekstre cari okuma ister, bölüm kapalıyken 403).
/// </summary>
public class AccountingPaymentTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string Purchases = "/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey;
    private const string Receipts = "/api/records/" + AccountingAccess.ReceiptEntityKey;
    private const string Disbursements = "/api/records/" + AccountingAccess.DisbursementEntityKey;

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Year => Today.Year.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public async Task Receipt_is_allocated_to_the_oldest_invoice_first_leaves_an_advance_and_cancel_reverses_it()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "Mavi Lojistik A.Ş.");

        // İki fatura (120 + 240); eski vadeli olan önce kapanır.
        RecordResponse older = await IssuedAsync(admin, account.Id, 100m, dueDate: Today);
        RecordResponse newer = await IssuedAsync(admin, account.Id, 200m, dueDate: Today.AddDays(30));

        RecordResponse receipt = await PostAsync(admin, Receipts, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 200m, ["method"] = "bank", ["reference"] = "DEK-1",
        });
        Assert.Equal($"TH-{Year}-00001", receipt.Values["number"]!.GetValue<string>());
        Assert.Equal(("recorded", "TRY", "Mavi Lojistik A.Ş."), (receipt.Values["status"]!.GetValue<string>(), receipt.Values["currency"]!.GetValue<string>(),
            receipt.Values["accountName"]!.GetValue<string>()));
        Assert.Equal(200m, receipt.Values["allocatedAmount"]!.GetValue<decimal>());
        JsonArray allocations = receipt.Values["allocations"]!.AsArray();
        Assert.Equal(2, allocations.Count);

        RecordResponse olderNow = await GetAsync(admin, $"{Sales}/{older.Id}");
        Assert.Equal(("paid", 0m), (olderNow.Values["paymentStatus"]!.GetValue<string>(), olderNow.Values["openAmount"]!.GetValue<decimal>()));
        RecordResponse newerNow = await GetAsync(admin, $"{Sales}/{newer.Id}");
        Assert.Equal(("partial", 80m, 160m), (newerNow.Values["paymentStatus"]!.GetValue<string>(), newerNow.Values["paidAmount"]!.GetValue<decimal>(),
            newerNow.Values["openAmount"]!.GetValue<decimal>()));

        // Açık faturadan fazla tahsilat avans olarak kalır.
        RecordResponse advance = await PostAsync(admin, Receipts, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 200m,
        });
        Assert.Equal($"TH-{Year}-00002", advance.Values["number"]!.GetValue<string>());
        Assert.Equal((160m, 40m), (advance.Values["allocatedAmount"]!.GetValue<decimal>(), advance.Values["unallocatedAmount"]!.GetValue<decimal>()));

        // Bakiye: 120 + 240 − 200 − 200 = −40 (biz cariye borçluyuz, avans).
        Assert.Equal(-40m, (await GetAsync(admin, $"{Accounts}/{account.Id}")).Values["balance"]!.GetValue<decimal>());
        AccountStatementDto statement = (await admin.GetFromJsonAsync<AccountStatementDto>($"/api/accounting/accounts/{account.Id}/statement"))!;
        Assert.Equal(4, statement.Lines.Count);
        Assert.Equal((360m, 400m, -40m), (statement.TotalDebit, statement.TotalCredit, statement.ClosingBalance));
        Assert.Equal(-40m, statement.Lines[^1].Balance);
        AccountStatementDto future = (await admin.GetFromJsonAsync<AccountStatementDto>(
            $"/api/accounting/accounts/{account.Id}/statement?from={Iso(Today.AddDays(1))}"))!;
        Assert.Equal((-40m, 0, -40m), (future.OpeningBalance, future.Lines.Count, future.ClosingBalance));

        // Ödenmiş faturalar süzülür; eşlenmiş fatura iptal edilemez.
        RecordPageResponse open = (await admin.GetFromJsonAsync<RecordPageResponse>($"{Sales}?paymentStatus=open"))!;
        Assert.Empty(open.Items);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{older.Id}/cancel",
            new CancelInvoiceRequest(olderNow.Version, "Yanlış fatura"))).StatusCode);

        // Kayıttan sonra yalnızca not/referans değişir; tutar değişmez, kayıt silinmez.
        ValidationProblemDetails locked = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Receipts}/{receipt.Id}",
            new RecordWriteRequest(new JsonObject { ["amount"] = 300m }, receipt.Version)));
        Assert.True(locked.Errors.ContainsKey("amount"));
        HttpResponseMessage noted = await admin.PutAsJsonAsync($"{Receipts}/{receipt.Id}",
            new RecordWriteRequest(new JsonObject { ["notes"] = "Kontrol edildi", ["reference"] = "DEK-1A" }, receipt.Version));
        Assert.True(noted.StatusCode == HttpStatusCode.OK, await noted.Content.ReadAsStringAsync());
        receipt = (await noted.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Receipts}/{receipt.Id}?version={receipt.Version}")).StatusCode);

        // İptal gerekçe ister; eşlemeleri geri alır, numara kalır.
        ValidationProblemDetails noReason = await ValidationProblemAsync(await admin.PostAsJsonAsync(
            $"/api/accounting/receipts/{receipt.Id}/cancel", new CancelPaymentRequest(receipt.Version, "")));
        Assert.True(noReason.Errors.ContainsKey("reason"));
        HttpResponseMessage cancel = await admin.PostAsJsonAsync($"/api/accounting/receipts/{receipt.Id}/cancel",
            new CancelPaymentRequest(receipt.Version, "Mükerrer kayıt"));
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        RecordResponse cancelled = (await cancel.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal(("cancelled", $"TH-{Year}-00001"), (cancelled.Values["status"]!.GetValue<string>(), cancelled.Values["number"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/receipts/{receipt.Id}/cancel",
            new CancelPaymentRequest(cancelled.Version, "Tekrar"))).StatusCode);

        // İlk tahsilat eski faturayı (120) kapatmıştı; iptalden sonra eski fatura yeniden açıktır, bakiye 360 − 200 = 160 olur.
        Assert.Equal(("unpaid", 120m), ((await GetAsync(admin, $"{Sales}/{older.Id}")).Values["paymentStatus"]!.GetValue<string>(),
            (await GetAsync(admin, $"{Sales}/{older.Id}")).Values["openAmount"]!.GetValue<decimal>()));
        Assert.Equal(160m, (await GetAsync(admin, $"{Accounts}/{account.Id}")).Values["balance"]!.GetValue<decimal>());

        // Tahsilatı olan cari silinmez.
        RecordResponse current = await GetAsync(admin, $"{Accounts}/{account.Id}");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Accounts}/{account.Id}?version={current.Version}")).StatusCode);
    }

    [Fact]
    public async Task Explicit_allocations_and_disbursements_are_validated()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "Kırmızı Ticaret");
        RecordResponse other = await CreateAccountAsync(admin, "Başka Müşteri");
        RecordResponse supplier = await CreateAccountAsync(admin, "Tedarik Ltd.", customer: false, supplier: true);
        RecordResponse invoice = await IssuedAsync(admin, account.Id, 100m);
        RecordResponse otherInvoice = await IssuedAsync(admin, other.Id, 100m);

        // Fatura açık tutarından fazla eşlenemez.
        ValidationProblemDetails exceeds = await ValidationProblemAsync(await admin.PostAsJsonAsync(Receipts, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 500m,
            ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = invoice.Id.ToString(), ["amount"] = 130m }),
        })));
        Assert.True(exceeds.Errors.ContainsKey("allocations"));

        // Eşleme toplamı tutarı aşamaz; başka carinin faturası eşlenemez.
        ValidationProblemDetails overAmount = await ValidationProblemAsync(await admin.PostAsJsonAsync(Receipts, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 50m,
            ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = invoice.Id.ToString(), ["amount"] = 60m }),
        })));
        Assert.True(overAmount.Errors.ContainsKey("allocations"));
        ValidationProblemDetails foreignInvoice = await ValidationProblemAsync(await admin.PostAsJsonAsync(Receipts, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 50m,
            ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = otherInvoice.Id.ToString(), ["amount"] = 50m }),
        })));
        Assert.True(foreignInvoice.Errors.ContainsKey("allocations"));

        // Tutar sıfır olamaz, ileri tarih olmaz, tedarikçiden tahsilat alınmaz, müşteriye ödeme yapılmaz.
        ValidationProblemDetails zero = await ValidationProblemAsync(await admin.PostAsJsonAsync(Receipts, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 0m,
        })));
        Assert.True(zero.Errors.ContainsKey("amount"));
        ValidationProblemDetails futureDate = await ValidationProblemAsync(await admin.PostAsJsonAsync(Receipts, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today.AddDays(2)), ["amount"] = 10m,
        })));
        Assert.True(futureDate.Errors.ContainsKey("paymentDate"));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Receipts, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = supplier.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 10m,
        })))).Errors.ContainsKey("accountId"));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Disbursements, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 10m,
        })))).Errors.ContainsKey("accountId"));

        // Başarısız denemeler numara harcamaz; açık eşleme kısmi ödeme yapar, boş eşleme avans bırakır.
        RecordResponse partial = await PostAsync(admin, Receipts, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 50m,
            ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = invoice.Id.ToString(), ["amount"] = 30m }),
        });
        Assert.Equal($"TH-{Year}-00001", partial.Values["number"]!.GetValue<string>());
        Assert.Equal((30m, 20m), (partial.Values["allocatedAmount"]!.GetValue<decimal>(), partial.Values["unallocatedAmount"]!.GetValue<decimal>()));
        RecordResponse unallocated = await PostAsync(admin, Receipts, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 10m, ["allocations"] = new JsonArray(),
        });
        Assert.Equal(0m, unallocated.Values["allocatedAmount"]!.GetValue<decimal>());
        Assert.Equal(90m, (await GetAsync(admin, $"{Sales}/{invoice.Id}")).Values["openAmount"]!.GetValue<decimal>());

        // Ödeme: tedarikçinin alış faturasına eşlenir, ayrı seriden numara alır; bakiye eksiden sıfıra döner.
        RecordResponse purchase = await PostAsync(admin, Purchases, new JsonObject
        {
            ["accountId"] = supplier.Id.ToString(), ["invoiceDate"] = Iso(Today), ["supplierDocumentNo"] = "TDR-1",
            ["lines"] = new JsonArray(Line(100m)),
        });
        purchase = await IssueAsync(admin, "purchase-invoices", purchase);
        Assert.Equal(-120m, (await GetAsync(admin, $"{Accounts}/{supplier.Id}")).Values["balance"]!.GetValue<decimal>());
        RecordResponse disbursement = await PostAsync(admin, Disbursements, new JsonObject
        {
            ["accountId"] = supplier.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 120m, ["method"] = "cash",
        });
        Assert.Equal($"OD-{Year}-00001", disbursement.Values["number"]!.GetValue<string>());
        Assert.Equal("TDR-1", disbursement.Values["allocations"]![0]!["invoiceNumber"]!.GetValue<string>());
        Assert.Equal("paid", (await GetAsync(admin, $"{Purchases}/{purchase.Id}")).Values["paymentStatus"]!.GetValue<string>());
        Assert.Equal(0m, (await GetAsync(admin, $"{Accounts}/{supplier.Id}")).Values["balance"]!.GetValue<decimal>());

        // Aynı faturaya eşzamanlı iki tam eşleme: biri kaydolur, diğeri 409 (sürüm) ya da 422 (açık tutar) alır; fatura fazla ödenmez.
        RecordResponse contested = await IssuedAsync(admin, account.Id, 50m);
        JsonObject Full() => new()
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 60m,
            ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = contested.Id.ToString(), ["amount"] = 60m }),
        };
        HttpResponseMessage[] race = await Task.WhenAll(
            admin.PostAsJsonAsync(Receipts, new RecordWriteRequest(Full())), admin.PostAsJsonAsync(Receipts, new RecordWriteRequest(Full())));
        Assert.Single(race, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(race, r => r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity);
        Assert.Equal(60m, (await GetAsync(admin, $"{Sales}/{contested.Id}")).Values["paidAmount"]!.GetValue<decimal>());

        // Tahsilat ve ödeme ayrı kayıt türleridir.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{Receipts}/{disbursement.Id}")).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_and_another_company_cannot_see_payments_or_statements()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        RecordResponse account = await CreateAccountAsync(adminA, "A Firması");
        RecordResponse invoice = await IssuedAsync(adminA, account.Id, 100m);
        RecordResponse receipt = await PostAsync(adminA, Receipts, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 50m,
        });

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Receipts}/{receipt.Id}")).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>(Receipts))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/accounting/accounts/{account.Id}/statement")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"/api/accounting/receipts/{receipt.Id}/cancel",
            new CancelPaymentRequest(receipt.Version, "Yabancı iptal"))).StatusCode);

        // B'nin carisine A'nın faturası eşlenemez.
        RecordResponse accountB = await CreateAccountAsync(adminB, "B Firması");
        Assert.True((await ValidationProblemAsync(await adminB.PostAsJsonAsync(Receipts, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = accountB.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 10m,
            ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = invoice.Id.ToString(), ["amount"] = 10m }),
        })))).Errors.ContainsKey("allocations"));

        using (IServiceScope scope = factory.OpenScope(b.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM accounting.Payments").SingleAsync());
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM accounting.PaymentAllocations").SingleAsync());
        }

        // Şirket kapsamı: ikinci şirketin kullanıcısı ana şirketin tahsilatını ve ekstresini görmez; makbuz serisi şirket başınadır.
        using HttpClient branch = await LoginAsync(a.SecondCompanyUser);
        Assert.Equal(HttpStatusCode.NotFound, (await branch.GetAsync($"{Receipts}/{receipt.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await branch.GetAsync($"/api/accounting/accounts/{account.Id}/statement")).StatusCode);
        RecordResponse branchAccount = await CreateAccountAsync(branch, "Şube Müşterisi");
        RecordResponse branchReceipt = await PostAsync(branch, Receipts, new JsonObject
        {
            ["accountId"] = branchAccount.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 10m,
        });
        Assert.Equal($"TH-{Year}-00001", branchReceipt.Values["number"]!.GetValue<string>());
    }

    [Fact]
    public async Task Readers_cannot_record_recorders_cannot_cancel_and_closed_sections_are_forbidden()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "Yetki Firması");
        RecordResponse receipt = await PostAsync(admin, Receipts, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 10m,
        });

        RecordResponse invoice = await IssuedAsync(admin, account.Id, 100m);

        // Tahsilat okuyucusu fatura okuyamaz: ekstrede yalnızca tahsilatlar görünür, okunamayan türler bildirilir; bakiye (bütün türler) gizlenir.
        using HttpClient reader = await LoginAsync(s.Reader);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Receipts}/{receipt.Id}")).StatusCode);
        AccountStatementDto partial = (await reader.GetFromJsonAsync<AccountStatementDto>($"/api/accounting/accounts/{account.Id}/statement"))!;
        Assert.All(partial.Lines, l => Assert.Equal("receipt", l.DocumentType));
        Assert.DoesNotContain(partial.Lines, l => l.DocumentId == invoice.Id);
        Assert.Equal(["sales-invoice", "purchase-invoice", "sales-return", "purchase-return", "disbursement"], partial.ExcludedTypes);
        Assert.Null((await GetAsync(reader, $"{Accounts}/{account.Id}")).Values["balance"]);
        AccountStatementDto full = (await admin.GetFromJsonAsync<AccountStatementDto>($"/api/accounting/accounts/{account.Id}/statement"))!;
        Assert.Empty(full.ExcludedTypes);
        Assert.Contains(full.Lines, l => l.DocumentId == invoice.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Receipts, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 10m,
        }))).StatusCode);

        using HttpClient clerk = await LoginAsync(s.Clerk);
        RecordResponse clerkReceipt = await PostAsync(clerk, Receipts, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 5m,
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PostAsJsonAsync($"/api/accounting/receipts/{clerkReceipt.Id}/cancel",
            new CancelPaymentRequest(clerkReceipt.Version, "Yetkisiz iptal"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync(Disbursements)).StatusCode);

        using HttpClient outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Receipts)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"/api/accounting/accounts/{account.Id}/statement")).StatusCode);

        // Satış bölümü kapalı: tahsilatlar da kapanır; cari ve ekstre açık kalır ama kapalı bölümün belgeleri ekstrede ve bakiyede görünmez.
        await CloseSectionAsync(admin, "accounting.e-documents,accounting.sales-invoices,accounting.sales-returns");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Receipts)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"/api/accounting/receipts/{receipt.Id}/cancel",
            new CancelPaymentRequest(receipt.Version, "Kapalı bölüm"))).StatusCode);
        AccountStatementDto closed = (await admin.GetFromJsonAsync<AccountStatementDto>($"/api/accounting/accounts/{account.Id}/statement"))!;
        Assert.Equal(["sales-invoice", "sales-return", "receipt"], closed.ExcludedTypes);
        Assert.Empty(closed.Lines);
        Assert.Null((await GetAsync(admin, $"{Accounts}/{account.Id}")).Values["balance"]);
    }

    private sealed record Setup(
        Guid TenantId, Guid DefaultCompanyId, ModulixUser Admin, ModulixUser Reader, ModulixUser Clerk, ModulixUser Outsider, ModulixUser SecondCompanyUser);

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
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, ReceiptsRead], reader);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, ReceiptsRead, ReceiptsWrite], clerk);
        await factory.CreateRoleAsync(tenant.Id, ["core.audit.read"], outsider);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, AccountsWrite, ReceiptsRead, ReceiptsWrite], branch);
        return new Setup(tenant.Id, company.Id, admin, reader, clerk, outsider, branch);
    }

    /// <summary>Kesilmiş satış faturası: tek kalem, %20 KDV (net 100 → genel toplam 120).</summary>
    private static async Task<RecordResponse> IssuedAsync(HttpClient client, Guid accountId, decimal net, DateOnly? dueDate = null)
    {
        JsonObject values = new() { ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(Today), ["lines"] = new JsonArray(Line(net)) };
        if (dueDate is { } due)
        {
            values["dueDate"] = Iso(due);
        }

        return await IssueAsync(client, "sales-invoices", await PostAsync(client, Sales, values));
    }

    private static JsonObject Line(decimal net) => new() { ["name"] = "Hizmet", ["quantity"] = 1m, ["unitPrice"] = net, ["taxRatePercent"] = 20m };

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
        HttpClient client, string name, string currency = "TRY", int paymentTermDays = 0, bool customer = true, bool supplier = false)
    {
        RecordResponse party = await PostAsync(client, Parties, new JsonObject { ["name"] = name });
        return await PostAsync(client, Accounts, new JsonObject
        {
            ["partyId"] = party.Id.ToString(), ["isCustomer"] = customer, ["isSupplier"] = supplier, ["currency"] = currency,
            ["paymentTermDays"] = paymentTermDays,
        });
    }

    private static async Task CloseSectionAsync(HttpClient client, string feature)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == "accounting.features.disabled");
        HttpResponseMessage response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { ["accounting.features.disabled"] = new(feature, setting.Version) }));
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
