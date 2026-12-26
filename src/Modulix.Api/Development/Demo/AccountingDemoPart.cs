using System.Text.Json.Nodes;
using Modulix.Shared.Records;
using static Modulix.Api.Development.Demo.OperationsDemoHelper;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Muhasebe örnek verisi: tekdüzen hesap planı, ana verideki müşteri ve tedarikçilerin cari hesapları, satış ve alış faturaları
/// (taslak, kesilmiş, iptal), satıştan iade, tahsilat ve ödemeler (faturaya eşlenmiş, kısmi ve avans), elle yevmiye fişleri
/// (kesinleşmiş, ters kayıtlı, taslak), siparişten fatura ve e-belge gönderimi (simülasyon sağlayıcısı). Otomatik fiş açık olduğundan
/// kesilen her belge yevmiyeye de düşer. Veri tabloları <c>AccountingDemoPart.Data.cs</c> dosyasındadır.
/// </summary>
public sealed partial class AccountingDemoPart : IDemoSeedPart
{
    private const string AccountKey = "accounting.account";
    private const string SalesKey = "accounting.sales-invoice";
    private const string PurchaseKey = "accounting.purchase-invoice";
    private const string SalesReturnKey = "accounting.sales-return";
    private const string ReceiptKey = "accounting.receipt";
    private const string DisbursementKey = "accounting.disbursement";
    private const string LedgerKey = "accounting.ledger-account";
    private const string JournalKey = "accounting.journal-entry";
    private const string ProfileKey = "accounting.e-document-profile";
    private const string Api = "/api/accounting";

    public string Name => "Muhasebe (hesap planı, cariler, faturalar, tahsilat/ödeme, yevmiye, e-belge)";

    public string? ModuleKey => "accounting";

    public int Order => 70;

    public bool AppliesTo(DemoSeedContext context) => true;

    public async Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        await context.Api.AnyRecordAsync(AccountKey, cancellationToken)
        && (await MissingOrderAccountsAsync(context, cancellationToken)).Count == 0;

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        // Muhasebe kayıtlarını mali işler sorumlusu girer.
        DemoApi finance = await context.AsAsync(context.UserOrAdmin("deniz").Key);
        CancellationToken ct = cancellationToken;
        if (await context.Api.AnyRecordAsync(AccountKey, ct))
        {
            // Muhasebe daha önce yazılmış (para birimi başına cari kuralından önceki demo): yalnızca dövizli siparişlerin eksik
            // carileri açılır ki sipariş faturaya dönüştürülebilsin; başka kayıt yazılmaz.
            foreach ((string partyId, string currency, string accountCompanyId) in await MissingOrderAccountsAsync(context, ct))
            {
                await WriteAsync(finance, AccountKey, new JsonObject
                {
                    ["partyId"] = partyId,
                    ["companyId"] = accountCompanyId,
                    ["currency"] = currency,
                    ["isCustomer"] = true,
                    ["paymentTermDays"] = 30,
                }, ct);
            }

            return;
        }

        DemoBooks books = BooksFor(context);

        await finance.PostAsync($"{Api}/ledger-accounts/load-template", new { companyId = (Guid?)null }, ct);
        await SupportMarketingDemoTools.SetSettingAsync(context.Api, "accounting.journal.auto-post", "true", ct);

        (Dictionary<string, Guid> accounts, Guid companyId) = await CreateAccountsAsync(context, finance, ct);
        Dictionary<string, JsonNode> sales = await CreateInvoicesAsync(context, finance, SalesKey, "sales-invoices", books.Sales, accounts, ct);
        Dictionary<string, JsonNode> purchases = await CreateInvoicesAsync(context, finance, PurchaseKey, "purchase-invoices", books.Purchases, accounts, ct);

        await CreateReturnAsync(context, finance, books, sales, ct);
        await CreatePaymentsAsync(context, finance, ReceiptKey, "receipts", books.Receipts, accounts, sales, ct);
        await CreatePaymentsAsync(context, finance, DisbursementKey, "disbursements", books.Disbursements, accounts, purchases, ct);
        await CreateJournalAsync(context, finance, books.Journal, ct);

        if (context.HasModule("orders"))
        {
            await InvoiceOrdersAsync(context, finance, companyId, ct);
        }

        await SendEDocumentsAsync(context, finance, books, sales, ct);
    }

    /// <summary>Ana verideki etkin firmalara cari açar: müşteri rolündekiler alıcı, tedarikçi/taşıyıcı/müşavir rolündekiler satıcı.</summary>
    private static async Task<(Dictionary<string, Guid> Accounts, Guid CompanyId)> CreateAccountsAsync(DemoSeedContext context, DemoApi api, CancellationToken ct)
    {
        Dictionary<string, Guid> accounts = new(StringComparer.Ordinal);
        Guid companyId = Guid.Empty;
        foreach (DemoCompany company in DemoMasterData.For(context.Tenant.Slug).Where(c => c.Status != "Prospect"))
        {
            Guid? partyId = await api.FindRecordAsync(PartyKey, company.Name, ct);
            if (partyId is null)
            {
                continue;
            }

            string[] roles = DemoMasterData.RolesOf(company);
            bool customer = roles.Any(r => r is "musteri" or "ithalatci-malik");
            JsonNode created = await WriteAsync(api, AccountKey, new JsonObject
            {
                ["partyId"] = partyId.Value.ToString(),
                ["isCustomer"] = customer,
                ["isSupplier"] = roles.Any(r => r is not ("musteri" or "ithalatci-malik")),
                ["paymentTermDays"] = customer ? 30 : 45,
            }, ct);
            accounts[company.Name] = created["id"]!.GetValue<Guid>();
            companyId = Guid.Parse(created["values"]!["companyId"]!.GetValue<string>());
        }

        return (accounts, companyId);
    }

    private static async Task<Dictionary<string, JsonNode>> CreateInvoicesAsync(
        DemoSeedContext context, DemoApi api, string entityKey, string route, DemoInvoice[] rows, Dictionary<string, Guid> accounts, CancellationToken ct)
    {
        Dictionary<string, JsonNode> created = new(StringComparer.Ordinal);
        foreach (DemoInvoice row in rows.OrderByDescending(r => r.DaysAgo))
        {
            if (!accounts.TryGetValue(row.Party, out Guid accountId))
            {
                continue;
            }

            JsonNode invoice = await WriteAsync(api, entityKey, WithoutNulls(new JsonObject
            {
                ["accountId"] = accountId.ToString(),
                ["invoiceDate"] = Iso(context.Today.AddDays(-row.DaysAgo)),
                ["supplierDocumentNo"] = row.DocumentNo,
                ["notes"] = row.Notes,
                ["lines"] = new JsonArray([.. row.Lines.Select(l => (JsonNode)new JsonObject
                {
                    ["name"] = l.Name, ["quantity"] = l.Quantity, ["unitPrice"] = l.UnitPrice, ["taxRatePercent"] = l.TaxRate, ["discountPercent"] = l.Discount,
                })]),
            }), ct);

            if (row.State != DemoInvoiceState.Draft)
            {
                JsonNode issued = (await api.PostAsync($"{Api}/{route}/{Id(invoice)}/issue", new { version = Version(invoice) }, ct))!["invoice"]!;
                invoice = issued;
                if (row.State == DemoInvoiceState.Cancelled)
                {
                    invoice = (await api.PostAsync($"{Api}/{route}/{Id(invoice)}/cancel", new { version = Version(invoice), reason = row.CancelReason }, ct))!;
                }
            }

            created[row.Key] = invoice;
        }

        return created;
    }

    /// <summary>Kesilmiş bir satış faturasının ilk kaleminden kısmi iade (hasarlı teslim edilen miktar).</summary>
    private static async Task CreateReturnAsync(DemoSeedContext context, DemoApi api, DemoBooks books, Dictionary<string, JsonNode> sales, CancellationToken ct)
    {
        if (!sales.TryGetValue(books.ReturnedInvoiceKey, out JsonNode? original))
        {
            return;
        }

        JsonNode returnable = (await api.GetAsync($"{Api}/sales-invoices/{Id(original)}/returnable-lines", ct))!;
        JsonNode line = returnable["lines"]!.AsArray()[0]!;
        JsonNode draft = await WriteAsync(api, SalesReturnKey, new JsonObject
        {
            ["originalInvoiceId"] = Id(original).ToString(),
            ["invoiceDate"] = Iso(context.Today.AddDays(-6)),
            ["supplierDocumentNo"] = books.ReturnDocumentNo,
            ["notes"] = books.ReturnNotes,
            ["lines"] = new JsonArray(new JsonObject { ["originalLineId"] = line["lineId"]!.GetValue<Guid>().ToString(), ["quantity"] = books.ReturnQuantity }),
        }, ct);
        await api.PostAsync($"{Api}/sales-returns/{Id(draft)}/issue", new { version = Version(draft) }, ct);
    }

    private static async Task CreatePaymentsAsync(
        DemoSeedContext context, DemoApi api, string entityKey, string route, DemoPayment[] rows, Dictionary<string, Guid> accounts,
        Dictionary<string, JsonNode> invoices, CancellationToken ct)
    {
        foreach (DemoPayment row in rows.OrderByDescending(r => r.DaysAgo))
        {
            if (!accounts.TryGetValue(row.Party, out Guid accountId))
            {
                continue;
            }

            JsonObject values = new()
            {
                ["accountId"] = accountId.ToString(),
                ["paymentDate"] = Iso(context.Today.AddDays(-row.DaysAgo)),
                ["method"] = row.Method,
                ["reference"] = row.Reference,
                ["notes"] = row.Notes,
            };

            // Tutar verilmemişse eşlenen faturanın tamamı (ya da oranı) ödenir; fatura verilmemişse en eski vadeden otomatik eşlenir.
            decimal amount = row.Amount ?? 0m;
            if (row.InvoiceKey is not null && invoices.TryGetValue(row.InvoiceKey, out JsonNode? invoice))
            {
                decimal gross = invoice["values"]!["grossTotal"]!.GetValue<decimal>();
                decimal allocated = row.Amount ?? Math.Round(gross * row.Share, 2);
                amount = allocated;
                values["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = Id(invoice).ToString(), ["amount"] = allocated });
            }
            else if (row.InvoiceKey is not null)
            {
                continue;
            }

            values["amount"] = amount;
            JsonNode payment = await WriteAsync(api, entityKey, WithoutNulls(values), ct);
            if (row.CancelReason is not null)
            {
                await api.PostAsync($"{Api}/{route}/{Id(payment)}/cancel", new { version = Version(payment), reason = row.CancelReason }, ct);
            }
        }
    }

    private static async Task CreateJournalAsync(DemoSeedContext context, DemoApi api, DemoJournal[] entries, CancellationToken ct)
    {
        Dictionary<string, Guid> ledger = new(StringComparer.Ordinal);
        foreach (string code in entries.SelectMany(e => e.Lines).Select(l => l.Code).Distinct())
        {
            JsonNode page = (await api.GetAsync($"/api/records/{LedgerKey}?pageSize=50&search={code}", ct))!;
            JsonNode? match = page["items"]!.AsArray().FirstOrDefault(i => i!["values"]!["code"]!.GetValue<string>() == code);
            if (match is not null)
            {
                ledger[code] = match["id"]!.GetValue<Guid>();
            }
        }

        foreach (DemoJournal row in entries.Where(e => e.Lines.All(l => ledger.ContainsKey(l.Code))))
        {
            JsonNode entry = await WriteAsync(api, JournalKey, new JsonObject
            {
                ["entryDate"] = Iso(context.Today.AddDays(-row.DaysAgo)),
                ["description"] = row.Description,
                ["lines"] = new JsonArray([.. row.Lines.Select(l => (JsonNode)new JsonObject
                {
                    ["ledgerAccountId"] = ledger[l.Code].ToString(), ["debit"] = l.Debit, ["credit"] = l.Credit,
                })]),
            }, ct);
            if (row.State == DemoJournalState.Draft)
            {
                continue;
            }

            JsonNode posted = (await api.PostAsync($"{Api}/journal-entries/{Id(entry)}/post", new { version = Version(entry) }, ct))!;
            if (row.State == DemoJournalState.Reversed)
            {
                await api.PostAsync($"{Api}/journal-entries/{Id(posted)}/reverse", new { version = Version(posted), reason = row.ReverseReason }, ct);
            }
        }
    }

    /// <summary>Onaylı ya da kapanmış ilk iki siparişten fatura taslağı açar, ilkini keser. Carisi olmayan ya da kalemi kalmamış sipariş atlanır.</summary>
    private static async Task InvoiceOrdersAsync(DemoSeedContext context, DemoApi api, Guid companyId, CancellationToken ct)
    {
        JsonNode page = (await context.Api.GetAsync("/api/records/orders.order?pageSize=100", ct))!;
        int created = 0;
        foreach (JsonNode? order in page["items"]!.AsArray())
        {
            string status = order!["values"]?["status"]?.GetValue<string>() ?? string.Empty;
            if (created == 2 || !(status.Contains("approv", StringComparison.OrdinalIgnoreCase) || status.Contains("clos", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            try
            {
                await EnsureOrderAccountAsync(api, order, companyId, ct);
                JsonNode draft = (await api.PostAsync($"{Api}/sales-invoices/from-order", new
                {
                    orderId = order["id"]!.GetValue<Guid>(), companyId, invoiceDate = context.Today.AddDays(-2 - created), notes = "Siparişten oluşturuldu.",
                }, ct))!;
                // Kur yoksa dövizli kesim başarısız olabilir; taslak kalır ve sayıya dahildir.
                if (created++ == 0)
                {
                    await api.PostAsync($"{Api}/sales-invoices/{Id(draft)}/issue", new { version = Version(draft) }, ct);
                }
            }
            catch (DemoSeedException)
            {
                // Cari açılamadı, faturalanacak kalem kalmamış ya da kur yok: sıradaki sipariş denenir.
            }
        }
    }

    /// <summary>
    /// Onaylı ya da kapanmış siparişlerden, firmasının carisi olup sipariş para biriminde carisi olmayanlar (firma, para birimi,
    /// şirket). Şirket firmanın var olan carisinden alınır; hiç carisi olmayan firma listeye girmez.
    /// </summary>
    private static async Task<List<(string PartyId, string Currency, string CompanyId)>> MissingOrderAccountsAsync(DemoSeedContext context, CancellationToken ct)
    {
        List<(string PartyId, string Currency, string CompanyId)> missing = [];
        if (!context.HasModule("orders"))
        {
            return missing;
        }

        JsonNode page = (await context.Api.GetAsync("/api/records/orders.order?pageSize=100", ct))!;
        HashSet<(string, string)> seen = [];
        foreach (JsonNode? order in page["items"]!.AsArray())
        {
            string status = order!["values"]?["status"]?.GetValue<string>() ?? string.Empty;
            string? partyId = order["values"]?["partyId"]?.GetValue<string>();
            string? currency = order["values"]?["currency"]?.GetValue<string>();
            if (partyId is null || currency is null
                || !(status.Contains("approv", StringComparison.OrdinalIgnoreCase) || status.Contains("clos", StringComparison.OrdinalIgnoreCase))
                || !seen.Add((partyId, currency)))
            {
                continue;
            }

            JsonArray accounts = (await context.Api.GetAsync($"/api/records/{AccountKey}?partyId={partyId}&pageSize=50", ct))!["items"]!.AsArray();
            if (accounts.Count > 0 && accounts.All(a => a!["values"]!["currency"]!.GetValue<string>() != currency))
            {
                missing.Add((partyId, currency, accounts[0]!["values"]!["companyId"]!.GetValue<string>()));
            }
        }

        return missing;
    }

    /// <summary>Siparişin firmasının bu şirkette sipariş para biriminde carisi yoksa o para biriminde müşteri carisi açar.</summary>
    private static async Task EnsureOrderAccountAsync(DemoApi api, JsonNode order, Guid companyId, CancellationToken ct)
    {
        string partyId = order["values"]!["partyId"]!.GetValue<string>();
        string currency = order["values"]!["currency"]!.GetValue<string>();
        JsonNode accounts = (await api.GetAsync($"/api/records/{AccountKey}?partyId={partyId}&pageSize=50", ct))!;
        bool exists = accounts["items"]!.AsArray().Any(a =>
            a!["values"]!["currency"]!.GetValue<string>() == currency && Guid.Parse(a["values"]!["companyId"]!.GetValue<string>()) == companyId);
        if (!exists)
        {
            await WriteAsync(api, AccountKey, new JsonObject
            {
                ["partyId"] = partyId,
                ["companyId"] = companyId.ToString(),
                ["currency"] = currency,
                ["isCustomer"] = true,
                ["paymentTermDays"] = 30,
            }, ct);
        }
    }

    /// <summary>e-Belge profili (simülasyon sağlayıcısı) ve kesilmiş iki satış faturasının gönderimi.</summary>
    private static async Task SendEDocumentsAsync(DemoSeedContext context, DemoApi api, DemoBooks books, Dictionary<string, JsonNode> sales, CancellationToken ct)
    {
        // Satıcı bilgisi: (unvan, vergi no, vergi dairesi, adres, ilçe, il, e-Fatura öneki, e-Arşiv öneki).
        (string seller, string taxNumber, string taxOffice, string address, string district, string city, string prefix, string archive) = context.Tenant.Slug switch
        {
            "acme" => ("Acme Lojistik ve Antrepo Hizmetleri A.Ş.", "9876543210", "Çayırova", "Şekerpınar Mah. Lojistik Cad. No: 12", "Çayırova", "Kocaeli", "ACM", "ACA"),
            "boyss" => ("Boyss Petrokimya San. ve Tic. A.Ş.", "6271045866", "Ümraniye", "Tatlısu Mah. Erkaya Sok. No: 1", "Ümraniye", "İstanbul", "BYS", "BYA"),
            _ => ($"{context.Tenant.Name} A.Ş.", "9876543210", "Tuzla", "Aydınlı Mah. Nakliyeciler Sitesi B Blok No: 7", "Tuzla", "İstanbul", "BTA", "BTR"),
        };
        await WriteAsync(context.Api, ProfileKey, new JsonObject
        {
            ["sellerName"] = seller,
            ["taxNumber"] = taxNumber,
            ["taxOffice"] = taxOffice,
            ["address"] = address,
            ["district"] = district,
            ["city"] = city,
            ["eInvoiceEnabled"] = true,
            ["senderAlias"] = "urn:mail:defaultgb@ornek.com.tr",
            ["invoicePrefix"] = prefix,
            ["archivePrefix"] = archive,
            ["defaultScenario"] = "basic",
            ["provider"] = "simulation",
        }, ct);

        foreach (string key in books.EDocumentInvoiceKeys.Where(sales.ContainsKey))
        {
            await api.PostAsync($"{Api}/e-documents/send", new { invoiceId = Id(sales[key]) }, ct);
        }
    }

    private static async Task<JsonNode> WriteAsync(DemoApi api, string entityKey, JsonObject values, CancellationToken ct) =>
        await api.PostAsync($"/api/records/{entityKey}", new RecordWriteRequest(values), ct)
        ?? throw new DemoSeedException($"Örnek veri: {entityKey} yanıtı boş.");

    private static Guid Id(JsonNode record) => record["id"]!.GetValue<Guid>();

    private static long Version(JsonNode record) => record["version"]!.GetValue<long>();
}
