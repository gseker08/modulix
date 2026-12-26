using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Orders.Domain;
using Modulix.Shared.Access;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;
using Orders = Modulix.Modules.Orders.OrdersModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Sipariş ve fatura bütünlüğü: hiçbir yoldan faturalanan miktar etkin miktarı aşamaz, faturalanamaz siparişe kesim olmaz. İptal, miktar azaltma
/// (değişiklik talebi), kesim, eşzamanlılık, tenant izolasyonu ve yetkiden bağımsız koruma.
/// </summary>
public class OrderBillingIntegrityTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string SalesReturns = "/api/records/" + AccountingAccess.SalesReturnEntityKey;
    private const string FromOrder = "/api/accounting/sales-invoices/from-order";
    private const string BilledText = "faturalanmış miktar var";
    private const string SourceChangedText = "Kaynak sipariş iptal edilmiş ya da miktarı azalmış";

    // ---- AC1, AC2: geçerli kesim

    [Fact]
    public async Task Ac01_approved_order_draft_is_issued_with_number_and_journal_entry()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await EnableAutoPostingAsync(admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        RecordResponse draft = await BillAsync(s, admin, order);

        RecordResponse issued = await IssueOkAsync(admin, draft);

        Assert.Equal("issued", issued.Values["status"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(issued.Values["number"]?.GetValue<string>()));
        Assert.Equal(1, await JournalCountAsync(s.TenantId, issued.Id));
    }

    [Fact]
    public async Task Ac02_draft_of_a_force_closed_order_can_still_be_issued()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        RecordResponse draft = await BillAsync(s, admin, order);
        OrderDto closed = await TransitionAsync(admin, order.Id, "force-close", "Müşteri teslim aldı");
        Assert.Equal("Closed", closed.Status);

        Assert.Equal("issued", (await IssueOkAsync(admin, draft)).Values["status"]!.GetValue<string>());
    }

    // ---- AC3, AC4: bozuk eski veri

    [Fact]
    public async Task Ac03_issuing_over_a_cancelled_order_is_refused_without_side_effects_and_numbering_has_no_gap()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await EnableAutoPostingAsync(admin);
        OrderDto good = await ApprovedOrderAsync(s, admin);
        OrderDto broken = await ApprovedOrderAsync(s, admin);
        OrderDto next = await ApprovedOrderAsync(s, admin);
        RecordResponse first = await IssueOkAsync(admin, await BillAsync(s, admin, good));
        RecordResponse bad = await BillAsync(s, admin, broken);
        await CorruptOrderAsync(s.TenantId, broken.Id, "Cancelled", cancelAll: true);

        HttpResponseMessage refused = await IssueAsync(admin, bad);
        await AssertConflictAsync(refused, SourceChangedText);
        await AssertUntouchedDraftAsync(s, admin, bad);

        RecordResponse second = await IssueOkAsync(admin, await BillAsync(s, admin, next));
        Assert.Equal(Sequence(first) + 1, Sequence(second));
        Assert.Equal(1, await JournalCountAsync(s.TenantId, second.Id));
    }

    [Theory]
    [InlineData("Approved")]
    [InlineData("Closed")]
    public async Task Ac04_issuing_when_billed_exceeds_the_effective_quantity_is_refused(string status)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await EnableAutoPostingAsync(admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        RecordResponse draft = await BillAsync(s, admin, order);
        OrderLineDto line = (await LinesAsync(admin, order.Id)).Single(l => l.Name == "Sunucu");
        await CorruptLineAsync(s.TenantId, line.Id, cancelled: 1m);
        await CorruptOrderStatusAsync(s.TenantId, order.Id, status);

        await AssertConflictAsync(await IssueAsync(admin, draft), SourceChangedText);
        await AssertUntouchedDraftAsync(s, admin, draft);
    }

    [Theory]
    [InlineData("Draft")]
    [InlineData("PendingApproval")]
    public async Task Rule01_issuing_over_a_draft_or_pending_order_is_refused_without_side_effects(string status)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await EnableAutoPostingAsync(admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        RecordResponse draft = await BillAsync(s, admin, order);
        await CorruptOrderStatusAsync(s.TenantId, order.Id, status);

        await AssertConflictAsync(await IssueAsync(admin, draft), SourceChangedText);
        await AssertUntouchedDraftAsync(s, admin, draft);

        // Ret yalnız sipariş durumundan: durum düzelince aynı taslak kesilir ve fiş oluşur.
        await CorruptOrderStatusAsync(s.TenantId, order.Id, "Approved");
        await IssueOkAsync(admin, draft);
        Assert.Equal(1, await JournalCountAsync(s.TenantId, draft.Id));
    }

    // ---- AC5, AC6: iptal

    [Fact]
    public async Task Ac05_cancelling_a_fully_billed_undelivered_order_is_refused_and_nothing_changes()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        await AcceptHandoverAsync(s, admin, approver, order.Id);
        OrderLineDto server = (await LinesAsync(admin, order.Id)).Single(l => l.Name == "Sunucu");
        HttpResponseMessage planned = await admin.PostAsJsonAsync($"/api/orders/orders/{order.Id}/deliveries",
            new PlanDeliveryRequest(new DateOnly(2027, 1, 8), [new QuantityDto(server.Id, 2m)]));
        Assert.True(planned.StatusCode == HttpStatusCode.Created, await planned.Content.ReadAsStringAsync());
        await CreateChangeRequestAsync(admin, order.Id, new OrderChangeRequestInputDto("Adres", new Dictionary<string, string?> { ["location"] = "Kocaeli" }));
        await BillAsync(s, admin, order);
        Assert.NotEmpty((await admin.GetFromJsonAsync<PagedResult<OperationJobDto>>($"/api/orders/operation-jobs?orderId={order.Id}"))!.Items);
        string before = await SnapshotAsync(admin, order);
        Assert.Contains("Planned", before);
        Assert.Contains("Pending", before);

        OrderDto current = await GetOrderAsync(admin, order.Id);
        HttpResponseMessage response = await CancelAsync(approver, current);

        await AssertConflictAsync(response, BilledText);
        Assert.Equal(before, await SnapshotAsync(admin, order));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/orders/from-quote/{order.SourceQuoteId}", new CreateOrderFromQuoteRequest())).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ac06_after_the_invoice_is_removed_the_order_can_be_cancelled_and_the_quote_converted_again(bool issued)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        RecordResponse invoice = await BillAsync(s, admin, order);
        if (issued)
        {
            invoice = await IssueOkAsync(admin, invoice);
        }

        await AssertConflictAsync(await CancelAsync(approver, await GetOrderAsync(admin, order.Id)), BilledText);

        if (issued)
        {
            HttpResponseMessage cancelled = await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{invoice.Id}/cancel", new CancelInvoiceRequest(invoice.Version, "Yanlış"));
            Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        }
        else
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Sales}/{invoice.Id}?version={invoice.Version}")).StatusCode);
        }

        HttpResponseMessage ok = await CancelAsync(approver, await GetOrderAsync(admin, order.Id));
        Assert.True(ok.StatusCode == HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        HttpResponseMessage again = await admin.PostAsJsonAsync($"/api/orders/from-quote/{order.SourceQuoteId}", new CreateOrderFromQuoteRequest());
        Assert.True(again.StatusCode == HttpStatusCode.Created, await again.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_an_invoice_with_an_inconsistent_billing_ledger_is_refused_without_server_error(bool issued)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        RecordResponse invoice = await BillAsync(s, admin, order);
        if (issued)
        {
            invoice = await IssueOkAsync(admin, invoice);
        }

        using (IServiceScope scope = factory.OpenScope(s.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            foreach (OrderLineBilling row in await db.Set<OrderLineBilling>().Where(b => b.OrderId == order.Id).ToListAsync())
            {
                db.Entry(row).Property(b => b.BilledQuantity).CurrentValue = 0m;
            }

            await db.SaveChangesAsync();
        }

        HttpResponseMessage response = issued
            ? await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{invoice.Id}/cancel", new CancelInvoiceRequest(invoice.Version, "Yanlış"))
            : await admin.DeleteAsync($"{Sales}/{invoice.Id}?version={invoice.Version}");

        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {body}");
        Assert.Contains("Sipariş faturalama kaydı bu faturayla tutarsız", System.Text.RegularExpressions.Regex.Unescape(body));
        RecordResponse now = (await admin.GetFromJsonAsync<RecordResponse>($"{Sales}/{invoice.Id}"))!;
        Assert.Equal(invoice.Version, now.Version);
    }

    // ---- AC7, AC8, AC9: azaltma

    [Fact]
    public async Task Ac07_reducing_below_the_billed_quantity_is_rejected_by_preview_and_create()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin, ("Cihaz", 40000m, 1m));
        OrderLineDto line = (await LinesAsync(admin, order.Id)).Single();
        await BillAsync(s, admin, order);
        OrderChangeRequestInputDto input = Reduce(line.Id, 20000m);

        HttpResponseMessage preview = await admin.PostAsJsonAsync($"/api/orders/orders/{order.Id}/change-requests/preview", input);
        HttpResponseMessage create = await admin.PostAsJsonAsync($"/api/orders/orders/{order.Id}/change-requests", input);

        foreach (HttpResponseMessage response in new[] { preview, create })
        {
            string body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {body}");
            Assert.Contains("faturalanm", body);
        }

        Assert.Empty(await RequestsAsync(admin, order.Id));
    }

    [Fact]
    public async Task Ac08_reducing_to_exactly_the_billed_quantity_succeeds_and_one_less_is_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        OrderDto order = await ApprovedOrderAsync(s, admin, ("Cihaz", 40000m, 1m));
        OrderLineDto line = (await LinesAsync(admin, order.Id)).Single();
        await BillAsync(s, admin, order, new FromOrderLineRequest(line.Id, 15000m));
        string url = $"/api/orders/orders/{order.Id}/change-requests";

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(url + "/preview", Reduce(line.Id, 14999m))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(url, Reduce(line.Id, 14999m))).StatusCode);
        OrderChangeRequestDto request = await CreateChangeRequestAsync(admin, order.Id, Reduce(line.Id, 15000m));
        HttpResponseMessage applied = await approver.PostAsJsonAsync($"/api/orders/change-requests/{request.Id}/approve", new DecideOrderChangeRequest(request.Version));

        Assert.True(applied.StatusCode == HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        OrderLineDto after = (await LinesAsync(admin, order.Id)).Single();
        Assert.Equal(15000m, after.Quantity - after.CancelledQuantity);
    }

    [Fact]
    public async Task Ac08b_a_change_that_does_not_touch_quantities_is_not_blocked_by_billing()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        await BillAsync(s, admin, order);

        OrderChangeRequestDto request = await CreateChangeRequestAsync(admin, order.Id,
            new OrderChangeRequestInputDto("Adres", new Dictionary<string, string?> { ["location"] = "Kocaeli" }));
        HttpResponseMessage applied = await approver.PostAsJsonAsync($"/api/orders/change-requests/{request.Id}/approve", new DecideOrderChangeRequest(request.Version));

        Assert.True(applied.StatusCode == HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Ac09_invoice_created_after_the_request_makes_approval_conflict_and_keeps_it_pending()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        OrderDto order = await ApprovedOrderAsync(s, admin, ("Cihaz", 40000m, 1m));
        OrderLineDto line = (await LinesAsync(admin, order.Id)).Single();
        OrderChangeRequestDto request = await CreateChangeRequestAsync(admin, order.Id, Reduce(line.Id, 20000m));
        await BillAsync(s, admin, order);

        HttpResponseMessage response = await approver.PostAsJsonAsync($"/api/orders/change-requests/{request.Id}/approve", new DecideOrderChangeRequest(request.Version));

        await AssertConflictAsync(response, "faturalanm");
        Assert.Equal("Pending", (await RequestsAsync(admin, order.Id)).Single().Status);
        OrderLineDto after = (await LinesAsync(admin, order.Id)).Single();
        Assert.Equal((40000m, 0m), (after.Quantity, after.CancelledQuantity));
    }

    // ---- AC10: paket

    [Fact]
    public async Task Ac10_priced_package_cannot_be_reduced_below_the_billed_package_line()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedPackageOrderAsync(s, admin, 100m, 10m);
        OrderLineDto package = (await LinesAsync(admin, order.Id)).Single(l => l.ParentSourceLineKey is null);
        await BillAsync(s, admin, order);
        string url = $"/api/orders/orders/{order.Id}/change-requests";

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(url + "/preview", Reduce(package.Id, 5m))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(url, Reduce(package.Id, 5m))).StatusCode);
        Assert.Empty(await RequestsAsync(admin, order.Id));
    }

    [Fact]
    public async Task Ac10_unpriced_package_reduction_that_drops_a_component_below_billed_is_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedPackageOrderAsync(s, admin, 0m, 10m);
        List<OrderLineDto> lines = await LinesAsync(admin, order.Id);
        OrderLineDto package = lines.Single(l => l.ParentSourceLineKey is null);
        OrderLineDto component = lines.Single(l => l.ParentSourceLineKey is not null && l.Quantity == 50m);

        // Bileşenlerin tutarı 0 olduğundan faturaya girmez; eski veri gibi defter satırı doğrudan yazılır.
        await InsertBillingAsync(s.TenantId, s.CompanyId, order.Id, component.Id, 30m);
        string url = $"/api/orders/orders/{order.Id}/change-requests";

        HttpResponseMessage refused = await admin.PostAsJsonAsync(url, Reduce(package.Id, 5m));
        string body = await refused.Content.ReadAsStringAsync();
        Assert.True(refused.StatusCode == HttpStatusCode.UnprocessableEntity, $"{refused.StatusCode}: {body}");
        Assert.Contains("faturalanm", body);
        Assert.Empty(await RequestsAsync(admin, order.Id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(url + "/preview", Reduce(package.Id, 5m))).StatusCode);

        // 6 paket: bileşen 30, faturalanana eşit.
        await CreateChangeRequestAsync(admin, order.Id, Reduce(package.Id, 6m));
    }

    // ---- AC11: kısmi teslim

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(1, true, true)]
    [InlineData(2, false, false)]
    public async Task Ac11_partial_delivery_allows_cancel_only_when_billed_does_not_exceed_delivered(int billed, bool allowed, bool issueFirst)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await EnableAutoPostingAsync(admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        await AcceptHandoverAsync(s, admin, approver, order.Id);
        OrderLineDto server = (await LinesAsync(admin, order.Id)).Single(l => l.Name == "Sunucu");
        await DeliverAsync(admin, order.Id, server.Id, 1m);
        RecordResponse draft = await BillAsync(s, admin, order, new FromOrderLineRequest(server.Id, billed));
        if (issueFirst)
        {
            await IssueOkAsync(admin, draft);
        }

        HttpResponseMessage response = await CancelAsync(approver, await GetOrderAsync(admin, order.Id));

        if (!allowed)
        {
            await AssertConflictAsync(response, BilledText);
            return;
        }

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal("Cancelled", (await GetOrderAsync(admin, order.Id)).Status);
        if (issueFirst)
        {
            Assert.Equal("issued", (await admin.GetFromJsonAsync<RecordResponse>($"{Sales}/{draft.Id}"))!.Values["status"]!.GetValue<string>());
            return;
        }

        // İptal edilmiş siparişin faturası, teslim edilen kadar olsa da kesilemez.
        await AssertConflictAsync(await IssueAsync(admin, draft), SourceChangedText);
        await AssertUntouchedDraftAsync(s, admin, draft);
    }

    // ---- AC12: eşzamanlılık
    // Her yarıştan önce yarışan yazma isteği tek başına denenir: her turda reddedilen bir istek testi boşa geçirmesin.

    [Fact]
    public async Task Ac12_parallel_cancel_and_from_order_never_leave_billed_above_effective()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        await AssertFromOrderSucceedsAloneAsync(s, admin, await ApprovedOrderAsync(s, admin));
        for (int round = 0; round < 8; round++)
        {
            OrderDto order = await ApprovedOrderAsync(s, admin);
            await EnsureAccountAsync(admin, order.PartyId);
            OrderDto current = await GetOrderAsync(admin, order.Id);

            HttpResponseMessage[] results = await Task.WhenAll(
                CancelAsync(approver, current), admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId)));

            await AssertRaceAsync(s, order.Id, results, onlyOneWins: true);
        }
    }

    [Fact]
    public async Task Ac12_parallel_change_approval_and_from_order_never_leave_billed_above_effective()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        await AssertFromOrderSucceedsAloneAsync(s, admin, await ApprovedOrderAsync(s, admin, ("Cihaz", 10m, 100m)));
        for (int round = 0; round < 6; round++)
        {
            OrderDto order = await ApprovedOrderAsync(s, admin, ("Cihaz", 10m, 100m));
            await EnsureAccountAsync(admin, order.PartyId);
            OrderLineDto line = (await LinesAsync(admin, order.Id)).Single();
            OrderChangeRequestDto request = await CreateChangeRequestAsync(admin, order.Id, Reduce(line.Id, 4m));

            HttpResponseMessage[] results = await Task.WhenAll(
                approver.PostAsJsonAsync($"/api/orders/change-requests/{request.Id}/approve", new DecideOrderChangeRequest(request.Version)),
                admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId)));

            // Onay önce işlerse fatura azaltılmış miktarla açılır: ikisi birden başarılı olabilir.
            await AssertRaceAsync(s, order.Id, results, onlyOneWins: false);
        }
    }

    [Fact]
    public async Task Ac12_parallel_cancel_and_draft_quantity_increase_never_leave_billed_above_effective()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);

        // Taslak teslim edilen 1 adetle açılır (iptal serbest); yazma isteği miktarı 2'ye çıkarır.
        async Task<(OrderDto Order, RecordResponse Draft, RecordWriteRequest Increase)> ArrangeAsync()
        {
            OrderDto order = await ApprovedOrderAsync(s, admin);
            await AcceptHandoverAsync(s, admin, approver, order.Id);
            OrderLineDto server = (await LinesAsync(admin, order.Id)).Single(l => l.Name == "Sunucu");
            await DeliverAsync(admin, order.Id, server.Id, 1m);
            RecordResponse draft = await BillAsync(s, admin, order, new FromOrderLineRequest(server.Id, 1m));
            JsonArray lines = [Line("Sunucu", 2m, 1000m, server.Id.ToString())];
            return (await GetOrderAsync(admin, order.Id), draft, new RecordWriteRequest(new JsonObject { ["lines"] = lines }, draft.Version));
        }

        var alone = await ArrangeAsync();
        HttpResponseMessage accepted = await admin.PutAsJsonAsync($"{Sales}/{alone.Draft.Id}", alone.Increase);
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        Assert.Equal(2m, (await LedgerAsync(s.TenantId, alone.Order.Id)).Values.Sum());

        for (int round = 0; round < 6; round++)
        {
            var race = await ArrangeAsync();

            HttpResponseMessage[] results = await Task.WhenAll(
                CancelAsync(approver, race.Order), admin.PutAsJsonAsync($"{Sales}/{race.Draft.Id}", race.Increase));

            await AssertRaceAsync(s, race.Order.Id, results, onlyOneWins: true);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public async Task Ac12_parallel_cancel_and_issue_end_in_a_consistent_state(int billed)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);

        // 2: tamamı faturalı, teslimatsız (iptal reddedilmeli, kesim geçerli). 1: faturalanan = teslim edilen (iptal geçerli; kesim yalnız iptalden önce işlerse).
        bool cancellable = billed == 1;
        for (int round = 0; round < 4; round++)
        {
            OrderDto order = await ApprovedOrderAsync(s, admin);
            RecordResponse draft;
            if (cancellable)
            {
                await AcceptHandoverAsync(s, admin, approver, order.Id);
                OrderLineDto server = (await LinesAsync(admin, order.Id)).Single(l => l.Name == "Sunucu");
                await DeliverAsync(admin, order.Id, server.Id, 1m);
                draft = await BillAsync(s, admin, order, new FromOrderLineRequest(server.Id, 1m));
            }
            else
            {
                draft = await BillAsync(s, admin, order);
            }

            OrderDto current = await GetOrderAsync(admin, order.Id);

            HttpResponseMessage[] results = await Task.WhenAll(CancelAsync(approver, current), IssueAsync(admin, draft));

            await AssertRaceAsync(s, order.Id, results, onlyOneWins: !cancellable);
            bool issued = results[1].StatusCode == HttpStatusCode.OK;
            if (cancellable)
            {
                Assert.True(results[0].StatusCode == HttpStatusCode.OK, await results[0].Content.ReadAsStringAsync());
                if (!issued)
                {
                    await AssertConflictAsync(results[1], SourceChangedText);
                }
            }
            else
            {
                Assert.True(issued, await results[1].Content.ReadAsStringAsync());
                await AssertConflictAsync(results[0], BilledText);
            }

            Assert.Equal(cancellable ? "Cancelled" : "Approved", (await GetOrderAsync(admin, order.Id)).Status);
            Assert.Equal(issued ? "issued" : "draft", (await admin.GetFromJsonAsync<RecordResponse>($"{Sales}/{draft.Id}"))!.Values["status"]!.GetValue<string>());
        }
    }

    private async Task AssertFromOrderSucceedsAloneAsync(Setup s, HttpClient admin, OrderDto order)
    {
        await EnsureAccountAsync(admin, order.PartyId);
        await PostCreatedAsync<RecordResponse>(admin, FromOrder, new FromOrderRequest(order.Id, s.CompanyId));
    }

    // ---- AC13: tenant izolasyonu

    [Fact]
    public async Task Ac13_other_tenant_cannot_cancel_or_issue_and_its_ledger_rows_do_not_count()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        OrderDto order = await ApprovedOrderAsync(a, adminA);
        OrderLineDto line = (await LinesAsync(adminA, order.Id)).Single(l => l.Name == "Sunucu");
        RecordResponse draft = await BillAsync(a, adminA, order);

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"/api/orders/orders/{order.Id}/cancel",
            new OrderTransitionRequest(order.Version, "Ele geçirme"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await IssueAsync(adminB, draft)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await adminA.DeleteAsync($"{Sales}/{draft.Id}?version={draft.Version}")).StatusCode);
        await InsertBillingAsync(b.TenantId, b.CompanyId, order.Id, line.Id, 999m);
        HttpResponseMessage cancelled = await CancelAsync(adminA, await GetOrderAsync(adminA, order.Id));
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
    }

    // ---- AC14, AC15, AC16: yetki

    [Fact]
    public async Task Ac14_cancel_change_approve_and_issue_need_their_permissions()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        RecordResponse draft = await BillAsync(s, admin, order);
        OrderLineDto line = (await LinesAsync(admin, order.Id)).Single(l => l.Name == "Sunucu");
        using HttpClient reader = await LoginAsync(s.Reader);

        Assert.Equal(HttpStatusCode.Forbidden, (await CancelAsync(reader, await GetOrderAsync(admin, order.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"/api/orders/orders/{order.Id}/change-requests", Reduce(line.Id, 1m))).StatusCode);
        OrderChangeRequestDto request = await CreateChangeRequestAsync(admin, order.Id,
            new OrderChangeRequestInputDto("Adres", new Dictionary<string, string?> { ["location"] = "X" }));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"/api/orders/change-requests/{request.Id}/approve",
            new DecideOrderChangeRequest(request.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await IssueAsync(reader, draft)).StatusCode);
        await AssertUntouchedDraftAsync(s, admin, draft);
    }

    [Fact]
    public async Task Ac15_order_user_without_accounting_permission_is_still_blocked()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        OrderLineDto line = (await LinesAsync(admin, order.Id)).Single(l => l.Name == "Sunucu");
        await BillAsync(s, admin, order);
        using HttpClient sales = await LoginAsync(s.OrderOnly);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.GetAsync(Sales)).StatusCode);

        await AssertConflictAsync(await CancelAsync(sales, await GetOrderAsync(sales, order.Id)), BilledText);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await sales.PostAsJsonAsync($"/api/orders/orders/{order.Id}/change-requests/preview", Reduce(line.Id, 1m))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await sales.PostAsJsonAsync($"/api/orders/orders/{order.Id}/change-requests", Reduce(line.Id, 1m))).StatusCode);
    }

    [Fact]
    public async Task Ac15_issuer_without_order_permissions_issues_a_valid_draft_and_is_refused_for_an_invalid_one()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto good = await ApprovedOrderAsync(s, admin);
        OrderDto bad = await ApprovedOrderAsync(s, admin);
        RecordResponse goodDraft = await BillAsync(s, admin, good);
        RecordResponse badDraft = await BillAsync(s, admin, bad);
        await CorruptOrderAsync(s.TenantId, bad.Id, "Cancelled", cancelAll: true);
        using HttpClient issuer = await LoginAsync(s.Issuer);
        Assert.Equal(HttpStatusCode.Forbidden, (await issuer.GetAsync($"/api/orders/orders/{good.Id}")).StatusCode);

        Assert.Equal("issued", (await IssueOkAsync(issuer, goodDraft)).Values["status"]!.GetValue<string>());
        await AssertConflictAsync(await IssueAsync(issuer, badDraft), SourceChangedText);
    }

    [Fact]
    public async Task Ac16_invoice_issued_in_an_inaccessible_company_still_blocks_and_leaks_nothing()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        OrderLineDto line = (await LinesAsync(admin, order.Id)).Single(l => l.Name == "Sunucu");
        RecordResponse invoice = await IssueOkAsync(admin, await BillAsync(s, admin, order, s.OtherCompanyId));
        using HttpClient sales = await LoginAsync(s.OrderOnly);
        MyAccessResponse access = (await sales.GetFromJsonAsync<MyAccessResponse>("/api/tenant/access"))!;
        Assert.Equal(s.CompanyId, Assert.Single(access.Companies!).Id);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await sales.PostAsJsonAsync("/api/auth/active-company", new SelectCompanyRequest(s.OtherCompanyId))).StatusCode);

        HttpResponseMessage cancel = await CancelAsync(sales, await GetOrderAsync(sales, order.Id));
        string body = await cancel.Content.ReadAsStringAsync();
        await AssertConflictAsync(cancel, BilledText);
        Assert.DoesNotContain(invoice.Values["number"]!.GetValue<string>(), body);
        Assert.DoesNotContain("Anka", body);
        Assert.DoesNotContain("2760", body);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await sales.PostAsJsonAsync($"/api/orders/orders/{order.Id}/change-requests", Reduce(line.Id, 1m))).StatusCode);
    }

    // ---- AC17, AC18, AC19

    [Fact]
    public async Task Ac17_tenant_without_accounting_cancels_and_reduces_as_before()
    {
        Setup s = await SetUpAsync(accounting: false);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        OrderDto reduced = await ApprovedOrderAsync(s, admin);
        OrderLineDto line = (await LinesAsync(admin, reduced.Id)).Single(l => l.Name == "Sunucu");
        OrderChangeRequestDto request = await CreateChangeRequestAsync(admin, reduced.Id, Reduce(line.Id, 1m));
        HttpResponseMessage applied = await approver.PostAsJsonAsync($"/api/orders/change-requests/{request.Id}/approve", new DecideOrderChangeRequest(request.Version));
        Assert.True(applied.StatusCode == HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());

        HttpResponseMessage cancelled = await CancelAsync(approver, await GetOrderAsync(admin, reduced.Id));
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Ac18_action_list_shows_a_blocked_cancel_with_its_reason()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        OrderActionDto free = (await ActionsAsync(admin, order.Id)).Single(a => a.Action == "cancel");
        Assert.True(free.Allowed);
        await BillAsync(s, admin, order);

        OrderActionDto blocked = (await ActionsAsync(admin, order.Id)).Single(a => a.Action == "cancel");

        Assert.False(blocked.Allowed);
        Assert.Contains(BilledText, blocked.Message);
        Assert.Contains("Sunucu", blocked.Message);
    }

    [Fact]
    public async Task Ac19_preview_writes_nothing_and_a_cancelled_order_is_still_refused()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        await EnsureAccountAsync(admin, order.PartyId);

        HttpResponseMessage preview = await admin.PostAsJsonAsync(FromOrder + "/preview", new FromOrderRequest(order.Id, s.CompanyId));
        Assert.True(preview.StatusCode == HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items);
        Assert.Empty(await LedgerAsync(s.TenantId, order.Id));

        await TransitionAsync(admin, order.Id, "cancel", "Vazgeçti");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(FromOrder + "/preview", new FromOrderRequest(order.Id, s.CompanyId))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId))).StatusCode);
        Assert.Empty(await LedgerAsync(s.TenantId, order.Id));
    }

    // ---- iş kuralı 12: modül durumu

    [Fact]
    public async Task Rule12_disabled_accounting_still_blocks_cancel_and_disabled_orders_still_checks_issue()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin);
        OrderDto bad = await ApprovedOrderAsync(s, admin);
        await BillAsync(s, admin, order);
        RecordResponse badDraft = await BillAsync(s, admin, bad);

        await factory.SetModuleAsync(s.TenantId, AccountingAccess.ModuleKey, enabled: false);
        await AssertConflictAsync(await CancelAsync(admin, await GetOrderAsync(admin, order.Id)), BilledText);
        await factory.SetModuleAsync(s.TenantId, AccountingAccess.ModuleKey, enabled: true);

        await CorruptOrderAsync(s.TenantId, bad.Id, "Cancelled", cancelAll: true);
        await factory.SetModuleAsync(s.TenantId, "orders", enabled: false);
        await AssertConflictAsync(await IssueAsync(admin, badDraft), SourceChangedText);
    }

    // ---- yardımcılar

    private sealed record Setup(
        Guid TenantId, ModulixUser Admin, ModulixUser Approver, ModulixUser Reader, ModulixUser OrderOnly, ModulixUser Issuer,
        Guid CompanyId, Guid OtherCompanyId, Guid CrmCompanyId);

    // ---- Satıştan iade: faturalama defteri

    [Fact]
    public async Task Issued_sales_return_lowers_the_billing_ledger_and_cancelling_it_gives_the_quantity_back()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin, ("Sunucu", 10m, 100m));
        Guid orderLine = (await LinesAsync(admin, order.Id)).Single().Id;
        RecordResponse invoice = await IssueOkAsync(admin, await BillAsync(s, admin, order));

        RecordResponse issued = await IssuedReturnAsync(admin, invoice, 3m);
        Assert.Equal(7m, (await LedgerAsync(s.TenantId, order.Id))[orderLine]);

        HttpResponseMessage cancelled = await CancelReturnAsync(admin, issued);
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        Assert.Equal(10m, (await LedgerAsync(s.TenantId, order.Id))[orderLine]);
    }

    [Fact]
    public async Task Sales_return_cannot_be_cancelled_after_the_returned_quantity_is_billed_again()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin, ("Sunucu", 10m, 100m));
        Guid orderLine = (await LinesAsync(admin, order.Id)).Single().Id;
        RecordResponse invoice = await IssueOkAsync(admin, await BillAsync(s, admin, order));
        RecordResponse issued = await IssuedReturnAsync(admin, invoice, 3m);
        await BillAsync(s, admin, order);
        Assert.Equal(10m, (await LedgerAsync(s.TenantId, order.Id))[orderLine]);

        HttpResponseMessage refused = await CancelReturnAsync(admin, issued);

        string body = await refused.Content.ReadAsStringAsync();
        Assert.True(refused.StatusCode == HttpStatusCode.UnprocessableEntity, $"{refused.StatusCode}: {body}");
        Assert.Contains("iade iptal edilemez", System.Text.RegularExpressions.Regex.Unescape(body));
        Assert.Equal(10m, (await LedgerAsync(s.TenantId, order.Id))[orderLine]);
        RecordResponse now = (await admin.GetFromJsonAsync<RecordResponse>($"{SalesReturns}/{issued.Id}"))!;
        Assert.Equal("issued", now.Values["status"]!.GetValue<string>());
        Assert.Equal(issued.Version, now.Version);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sales_return_cannot_be_cancelled_after_the_fully_returned_order_is_reduced_or_cancelled(bool cancelOrder)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        OrderDto order = await ApprovedOrderAsync(s, admin, ("Sunucu", 10m, 100m));
        Guid orderLine = (await LinesAsync(admin, order.Id)).Single().Id;
        RecordResponse invoice = await IssueOkAsync(admin, await BillAsync(s, admin, order));
        RecordResponse issued = await IssuedReturnAsync(admin, invoice, 10m);
        Assert.Equal(0m, (await LedgerAsync(s.TenantId, order.Id))[orderLine]);

        if (cancelOrder)
        {
            HttpResponseMessage cancelled = await CancelAsync(approver, await GetOrderAsync(admin, order.Id));
            Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        }
        else
        {
            OrderChangeRequestDto request = await CreateChangeRequestAsync(admin, order.Id, Reduce(orderLine, 4m));
            HttpResponseMessage applied = await approver.PostAsJsonAsync($"/api/orders/change-requests/{request.Id}/approve", new DecideOrderChangeRequest(request.Version));
            Assert.True(applied.StatusCode == HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        }

        HttpResponseMessage refused = await CancelReturnAsync(admin, issued);

        Assert.True(refused.StatusCode == HttpStatusCode.UnprocessableEntity, $"{refused.StatusCode}: {await refused.Content.ReadAsStringAsync()}");
        Assert.Equal(0m, (await LedgerAsync(s.TenantId, order.Id))[orderLine]);
        RecordResponse now = (await admin.GetFromJsonAsync<RecordResponse>($"{SalesReturns}/{issued.Id}"))!;
        Assert.Equal(("issued", issued.Version), (now.Values["status"]!.GetValue<string>(), now.Version));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_partial_returns_keep_the_ledger_equal_to_billed_minus_issued_returns(bool cancelFirstFirst)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin, ("Sunucu", 10m, 100m));
        Guid orderLine = (await LinesAsync(admin, order.Id)).Single().Id;
        RecordResponse invoice = await IssueOkAsync(admin, await BillAsync(s, admin, order));
        async Task<decimal> BilledAsync() => (await LedgerAsync(s.TenantId, order.Id))[orderLine];

        RecordResponse first = await IssuedReturnAsync(admin, invoice, 3m);
        Assert.Equal(7m, await BilledAsync());
        RecordResponse second = await IssuedReturnAsync(admin, invoice, 2m);
        Assert.Equal(5m, await BilledAsync());

        HttpResponseMessage one = await CancelReturnAsync(admin, cancelFirstFirst ? first : second);
        Assert.True(one.StatusCode == HttpStatusCode.OK, await one.Content.ReadAsStringAsync());
        Assert.Equal(cancelFirstFirst ? 8m : 7m, await BilledAsync());
        HttpResponseMessage two = await CancelReturnAsync(admin, cancelFirstFirst ? second : first);
        Assert.True(two.StatusCode == HttpStatusCode.OK, await two.Content.ReadAsStringAsync());
        Assert.Equal(10m, await BilledAsync());
    }

    [Fact]
    public async Task Draft_sales_return_and_purchase_return_do_not_change_the_billing_ledger()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(s, admin, ("Sunucu", 10m, 100m));
        Guid orderLine = (await LinesAsync(admin, order.Id)).Single().Id;
        RecordResponse account = await PostCreatedAsync<RecordResponse>(admin, Accounts, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = order.PartyId.ToString(), ["isCustomer"] = true, ["isSupplier"] = true, ["currency"] = "TRY", ["companyId"] = s.CompanyId.ToString(),
        }));
        RecordResponse invoice = await IssueOkAsync(admin, await BillAsync(s, admin, order));

        await DraftReturnAsync(admin, invoice, 3m);
        Assert.Equal(10m, (await LedgerAsync(s.TenantId, order.Id))[orderLine]);

        RecordResponse purchaseDraft = await PostCreatedAsync<RecordResponse>(admin, "/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey,
            new RecordWriteRequest(new JsonObject
            {
                ["accountId"] = account.Id.ToString(), ["companyId"] = s.CompanyId.ToString(), ["supplierDocumentNo"] = "ALIS-1",
                ["invoiceDate"] = invoice.Values["invoiceDate"]!.GetValue<string>(),
                ["lines"] = new JsonArray(new JsonObject { ["name"] = "Hammadde", ["quantity"] = 5m, ["unitPrice"] = 200m, ["taxRatePercent"] = 20m }),
            }));
        HttpResponseMessage purchaseResponse = await admin.PostAsJsonAsync($"/api/accounting/purchase-invoices/{purchaseDraft.Id}/issue",
            new IssueInvoiceRequest(purchaseDraft.Version));
        Assert.True(purchaseResponse.StatusCode == HttpStatusCode.OK, await purchaseResponse.Content.ReadAsStringAsync());
        RecordResponse purchase = (await purchaseResponse.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
        ReturnableLinesDto lines = (await admin.GetFromJsonAsync<ReturnableLinesDto>($"/api/accounting/purchase-invoices/{purchase.Id}/returnable-lines"))!;
        RecordResponse returnDraft = await PostCreatedAsync<RecordResponse>(admin, "/api/records/" + AccountingAccess.PurchaseReturnEntityKey,
            new RecordWriteRequest(new JsonObject
            {
                ["originalInvoiceId"] = purchase.Id.ToString(), ["companyId"] = s.CompanyId.ToString(),
                ["invoiceDate"] = invoice.Values["invoiceDate"]!.GetValue<string>(),
                ["lines"] = new JsonArray(new JsonObject { ["originalLineId"] = lines.Lines.Single().LineId.ToString(), ["quantity"] = 2m }),
            }));
        HttpResponseMessage issuedReturn = await admin.PostAsJsonAsync($"/api/accounting/purchase-returns/{returnDraft.Id}/issue",
            new IssueInvoiceRequest(returnDraft.Version));
        Assert.True(issuedReturn.StatusCode == HttpStatusCode.OK, await issuedReturn.Content.ReadAsStringAsync());
        Assert.Equal(10m, (await LedgerAsync(s.TenantId, order.Id))[orderLine]);
    }

    [Fact]
    public async Task Return_issue_and_cancel_need_permission_and_stay_in_their_tenant()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient admin = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        using HttpClient reader = await LoginAsync(a.Reader);
        OrderDto order = await ApprovedOrderAsync(a, admin, ("Sunucu", 10m, 100m));
        Guid orderLine = (await LinesAsync(admin, order.Id)).Single().Id;
        RecordResponse invoice = await IssueOkAsync(admin, await BillAsync(a, admin, order));
        RecordResponse draft = await DraftReturnAsync(admin, invoice, 3m);
        string issueUrl = $"/api/accounting/sales-returns/{draft.Id}/issue";

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(issueUrl, new IssueInvoiceRequest(draft.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync(issueUrl, new IssueInvoiceRequest(draft.Version))).StatusCode);
        Assert.Equal(10m, (await LedgerAsync(a.TenantId, order.Id))[orderLine]);

        HttpResponseMessage response = await admin.PostAsJsonAsync(issueUrl, new IssueInvoiceRequest(draft.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        RecordResponse issued = (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;

        Assert.Equal(HttpStatusCode.Forbidden, (await CancelReturnAsync(reader, issued)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CancelReturnAsync(adminB, issued)).StatusCode);
        Assert.Equal(7m, (await LedgerAsync(a.TenantId, order.Id))[orderLine]);
    }

    /// <summary>Tek kalemli faturaya verilen miktarda satıştan iade açar ve keser.</summary>
    private static async Task<RecordResponse> IssuedReturnAsync(HttpClient client, RecordResponse invoice, decimal quantity)
    {
        RecordResponse draft = await DraftReturnAsync(client, invoice, quantity);
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/accounting/sales-returns/{draft.Id}/issue", new IssueInvoiceRequest(draft.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
    }

    private static async Task<RecordResponse> DraftReturnAsync(HttpClient client, RecordResponse invoice, decimal quantity)
    {
        ReturnableLinesDto returnable = (await client.GetFromJsonAsync<ReturnableLinesDto>($"/api/accounting/sales-invoices/{invoice.Id}/returnable-lines"))!;
        JsonObject values = new()
        {
            ["originalInvoiceId"] = invoice.Id.ToString(),
            ["invoiceDate"] = invoice.Values["invoiceDate"]!.GetValue<string>(),
            ["supplierDocumentNo"] = $"IADE-{Guid.NewGuid():N}"[..16],
            ["companyId"] = invoice.Values["companyId"]!.GetValue<string>(),
            ["lines"] = new JsonArray(new JsonObject { ["originalLineId"] = returnable.Lines.Single().LineId.ToString(), ["quantity"] = quantity }),
        };
        return await PostCreatedAsync<RecordResponse>(client, SalesReturns, new RecordWriteRequest(values));
    }

    private static Task<HttpResponseMessage> CancelReturnAsync(HttpClient client, RecordResponse issued) =>
        client.PostAsJsonAsync($"/api/accounting/sales-returns/{issued.Id}/cancel", new CancelInvoiceRequest(issued.Version, "Yanlış iade"));

    private async Task<Setup> SetUpAsync(bool accounting = true)
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "orders", enabled: true);
        if (accounting)
        {
            await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        }

        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var other = await factory.CreateCompanyAsync(tenant.Id, "İkinci Şirket");
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser approver = await factory.CreateUserAsync(tenant);
        ModulixUser reader = await factory.CreateUserAsync(tenant);
        ModulixUser orderOnly = await factory.CreateUserAsync(tenant);
        ModulixUser issuer = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin, approver);
        foreach (ModulixUser user in new[] { reader, orderOnly, issuer })
        {
            await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(user.Id, tenant.Id), company.Id);
        }

        await factory.CreateRoleAsync(tenant.Id, [Orders.OrdersRead, Orders.FinancialsRead, AccountsRead, SalesInvoicesRead], Scope.All, reader);
        await factory.CreateRoleAsync(tenant.Id, [Orders.OrdersRead, Orders.OrdersWrite, Orders.OrdersCancel, Orders.OrdersApprove], Scope.All, orderOnly);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, SalesInvoicesIssue], Scope.All, issuer);
        using HttpClient client = await LoginAsync(admin);
        CompanyDto crm = await PostCreatedAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        return new Setup(tenant.Id, admin, approver, reader, orderOnly, issuer, company.Id, other.Id, crm.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<T> PostCreatedAsync<T>(HttpClient client, string url, object body)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url} {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<OrderDto> ApprovedOrderAsync(Setup s, HttpClient admin, params (string Name, decimal Quantity, decimal Price)[] lines)
    {
        QuoteDto quote = await PostCreatedAsync<QuoteDto>(admin, "/api/crm/quotes",
            new SaveQuoteRequest("Cihaz teklifi", s.CrmCompanyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        foreach ((string name, decimal quantity, decimal price) in lines.Length > 0 ? lines : [("Sunucu", 2m, 1000m), ("Kurulum", 1m, 300m)])
        {
            await PostCreatedAsync<QuoteLineDto>(admin, "/api/crm/quote-lines",
                new SaveQuoteLineRequest(quote.Id, name, "Free", null, quantity, price, null, "None", 0m, 20m, null, "Standard"));
        }

        return await ApproveFromQuoteAsync(s, admin, quote.Id);
    }

    private async Task<OrderDto> ApproveFromQuoteAsync(Setup s, HttpClient admin, Guid quoteId)
    {
        await QuoteTransitionAsync(admin, quoteId, "present");
        await QuoteTransitionAsync(admin, quoteId, "record-accepted");
        OrderDto order = await PostCreatedAsync<OrderDto>(admin, $"/api/orders/from-quote/{quoteId}", new CreateOrderFromQuoteRequest());
        await TransitionAsync(admin, order.Id, "submit-for-approval");
        using HttpClient approver = await LoginAsync(s.Approver);
        return await TransitionAsync(approver, order.Id, "approve");
    }

    /// <summary>Bileşen miktarları 1 ve 5 olan paketli, onaylı sipariş; paket birim fiyatı verilir.</summary>
    private async Task<OrderDto> ApprovedPackageOrderAsync(Setup s, HttpClient admin, decimal price, decimal packages)
    {
        string tag = Guid.NewGuid().ToString("N")[..6];
        MeasureUnitDto unit = await PostCreatedAsync<MeasureUnitDto>(admin, "/api/crm/units", new SaveMeasureUnitRequest($"U{tag}", $"Adet {tag}", "count"));

        async Task<ProductDto> ProductAsync(string code) =>
            await PostCreatedAsync<ProductDto>(admin, "/api/crm/products", new SaveProductRequest(code, $"Ürün {code}", unit.Id, Status: "Active", QuantityPrecision: 2));

        ProductDto package = await ProductAsync($"PK-{tag}");
        decimal[] componentQuantities = [1m, 5m];
        for (int i = 0; i < componentQuantities.Length; i++)
        {
            ProductDto component = await ProductAsync($"BL-{tag}-{i}");
            await PostCreatedAsync<ProductComponentDto>(admin, "/api/crm/product-components",
                new SaveProductComponentRequest(package.Id, component.Id, componentQuantities[i], IsOptional: false));
        }

        QuoteDto quote = await PostCreatedAsync<QuoteDto>(admin, "/api/crm/quotes",
            new SaveQuoteRequest("Paket teklifi", s.CrmCompanyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        await PostCreatedAsync<QuoteLineDto>(admin, "/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Kalem", "Product", package.Id, packages, price, null, TaxRatePercent: 20m));
        return await ApproveFromQuoteAsync(s, admin, quote.Id);
    }

    private static async Task QuoteTransitionAsync(HttpClient client, Guid id, string action)
    {
        QuoteDto current = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/crm/quotes/{id}/{action}", new QuoteTransitionRequest(current.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
    }

    private static Task<OrderDto> GetOrderAsync(HttpClient client, Guid id) => client.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{id}")!;

    private static async Task<OrderDto> TransitionAsync(HttpClient client, Guid id, string action, string? reason = null)
    {
        OrderDto current = await GetOrderAsync(client, id);
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/orders/orders/{id}/{action}", new OrderTransitionRequest(current.Version, reason));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    private static Task<HttpResponseMessage> CancelAsync(HttpClient client, OrderDto order) =>
        client.PostAsJsonAsync($"/api/orders/orders/{order.Id}/cancel", new OrderTransitionRequest(order.Version, "Vazgeçildi"));

    private static async Task<List<OrderActionDto>> ActionsAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<List<OrderActionDto>>($"/api/orders/orders/{id}/actions"))!;

    private static async Task<List<OrderLineDto>> LinesAsync(HttpClient client, Guid orderId) =>
        (await client.GetFromJsonAsync<PagedResult<OrderLineDto>>($"/api/orders/order-lines?orderId={orderId}"))!.Items.ToList();

    private static async Task<List<OrderChangeRequestDto>> RequestsAsync(HttpClient client, Guid orderId) =>
        (await client.GetFromJsonAsync<List<OrderChangeRequestDto>>($"/api/orders/orders/{orderId}/change-requests"))!;

    private static OrderChangeRequestInputDto Reduce(Guid lineId, decimal quantity) => new("Miktar azaltma", null, [new OrderLineChangeDto(lineId, quantity)]);

    private static async Task<OrderChangeRequestDto> CreateChangeRequestAsync(HttpClient client, Guid orderId, OrderChangeRequestInputDto input) =>
        await PostCreatedAsync<OrderChangeRequestDto>(client, $"/api/orders/orders/{orderId}/change-requests", input);

    /// <summary>Siparişin değişmemesi gereken bütün durumu: sipariş, kalemler, talepler, operasyon işleri ve teslimatlar.</summary>
    private static async Task<string> SnapshotAsync(HttpClient client, OrderDto order)
    {
        OrderDto current = await GetOrderAsync(client, order.Id);
        var lines = (await LinesAsync(client, order.Id)).OrderBy(l => l.Id).Select(l => $"{l.Id}:{l.Quantity}/{l.CancelledQuantity}/{l.IsCancelled}/{l.Version}");
        var requests = (await RequestsAsync(client, order.Id)).Select(r => $"{r.Id}:{r.Status}:{r.Version}");
        var jobs = (await client.GetFromJsonAsync<PagedResult<OperationJobDto>>($"/api/orders/operation-jobs?orderId={order.Id}"))!.Items
            .OrderBy(j => j.Id).Select(j => $"{j.Id}:{j.Status}:{j.Version}");
        FulfillmentDto fulfillment = (await client.GetFromJsonAsync<FulfillmentDto>($"/api/orders/orders/{order.Id}/fulfillment"))!;
        var deliveries = fulfillment.Deliveries.OrderBy(d => d.Id).Select(d => $"{d.Id}:{d.Status}:{d.Version}");
        OrderSourceDto source = (await client.GetFromJsonAsync<OrderSourceDto>($"/api/orders/from-quote/{order.SourceQuoteId}"))!;
        var consumption = source.Lines.OrderBy(l => l.Name).Select(l => $"{l.Name}:{l.ConvertedQuantity:0.##}/{l.RemainingQuantity:0.##}");
        return $"{current.Status}|{current.Version}|{string.Join(",", lines)}|{string.Join(",", requests)}|{string.Join(",", jobs)}|{string.Join(",", deliveries)}|{string.Join(",", consumption)}";
    }

    /// <summary>Devir kaydını kabul ettirir (teslimat için); "Sunucu" kalemi ürün kalemi yapılır.</summary>
    private async Task AcceptHandoverAsync(Setup s, HttpClient admin, HttpClient approver, Guid orderId)
    {
        using (IServiceScope scope = factory.OpenScope(s.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.True(await db.Database.ExecuteSqlRawAsync("UPDATE orders.OrderLines SET Kind = 'Product' WHERE OrderId = {0} AND Name = 'Sunucu'", orderId) >= 1);
        }

        HandoverDetailDto detail = await PostCreatedAsync<HandoverDetailDto>(admin, $"/api/orders/orders/{orderId}/handover", new { });
        HttpResponseMessage saved = await admin.PutAsJsonAsync($"/api/orders/handovers/{detail.Handover.Id}", new SaveHandoverRequest(
            detail.Handover.Version, Scope: "Sunucu kurulumu", Deliverables: "Kurulu cihazlar", Location: "Gebze", ContactName: "Ali Veli", ContactPhone: "0532 000 00 00",
            TargetStartDate: new DateOnly(2099, 12, 1), TargetEndDate: new DateOnly(2099, 12, 15), Priority: "High", ResponsibleUserId: s.Approver.Id,
            CompletionCriteria: "Çalışır durumda", AcceptanceCriteria: "Kabul tutanağı"));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        string url = $"/api/orders/orders/{orderId}/handover";
        foreach (var item in (await admin.GetFromJsonAsync<HandoverDetailDto>(url))!.Items)
        {
            HttpResponseMessage done = await admin.PutAsJsonAsync($"/api/orders/handover-items/{item.Id}",
                new SaveHandoverItemRequest(detail.Handover.Id, item.Text, true, null, item.Version));
            Assert.True(done.StatusCode == HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
        }

        detail = (await admin.GetFromJsonAsync<HandoverDetailDto>(url))!;
        HttpResponseMessage sent = await admin.PostAsJsonAsync($"/api/orders/handovers/{detail.Handover.Id}/send", new HandoverActionRequest(detail.Handover.Version));
        Assert.True(sent.StatusCode == HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
        detail = (await sent.Content.ReadFromJsonAsync<HandoverDetailDto>())!;
        HttpResponseMessage accepted = await approver.PostAsJsonAsync($"/api/orders/handovers/{detail.Handover.Id}/accept",
            new HandoverActionRequest(detail.Handover.Version, "Kabul"));
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
    }

    private static async Task DeliverAsync(HttpClient client, Guid orderId, Guid lineId, decimal quantity)
    {
        DeliveryViewDto delivery = await PostCreatedAsync<DeliveryViewDto>(client, $"/api/orders/orders/{orderId}/deliveries",
            new PlanDeliveryRequest(new DateOnly(2027, 1, 8), [new QuantityDto(lineId, quantity)]));
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/orders/deliveries/{delivery.Id}/deliver",
            new DeliveryActionRequest(delivery.Version, ReceiverName: "Ali Veli", Lines: [new QuantityDto(lineId, quantity)]));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task EnsureAccountAsync(HttpClient client, Guid partyId, Guid? companyId = null)
    {
        JsonObject values = new() { ["partyId"] = partyId.ToString(), ["isCustomer"] = true, ["currency"] = "TRY" };
        if (companyId is { } id)
        {
            values["companyId"] = id.ToString();
        }

        HttpResponseMessage response = await client.PostAsJsonAsync(Accounts, new RecordWriteRequest(values));

        // Aynı cari ikinci kez açılamaz; ilk siparişte açılan yeniden kullanılır.
        Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity,
            await response.Content.ReadAsStringAsync());
    }

    private Task<RecordResponse> BillAsync(Setup s, HttpClient admin, OrderDto order, params FromOrderLineRequest[] lines) =>
        BillAsync(s, admin, order, s.CompanyId, lines);

    private async Task<RecordResponse> BillAsync(Setup s, HttpClient admin, OrderDto order, Guid companyId, params FromOrderLineRequest[] lines)
    {
        await EnsureAccountAsync(admin, order.PartyId, companyId);
        return await PostCreatedAsync<RecordResponse>(admin, FromOrder, new FromOrderRequest(order.Id, companyId, Lines: lines.Length > 0 ? lines : null));
    }

    private static Task<HttpResponseMessage> IssueAsync(HttpClient client, RecordResponse draft) =>
        client.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/issue", new IssueInvoiceRequest(draft.Version));

    private static async Task<RecordResponse> IssueOkAsync(HttpClient client, RecordResponse draft)
    {
        HttpResponseMessage response = await IssueAsync(client, draft);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
    }

    private static int Sequence(RecordResponse invoice)
    {
        string number = invoice.Values["number"]!.GetValue<string>();
        return int.Parse(new string(number.Reverse().TakeWhile(char.IsAsciiDigit).Reverse().ToArray()), CultureInfo.InvariantCulture);
    }

    private static JsonObject Line(string name, decimal quantity, decimal unitPrice, string source) => new()
    {
        ["name"] = name, ["quantity"] = quantity, ["unitPrice"] = unitPrice, ["taxRatePercent"] = 20m, ["discountPercent"] = 0m, ["sourceOrderLineId"] = source,
    };

    private static async Task AssertConflictAsync(HttpResponseMessage response, string contains)
    {
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{response.StatusCode}: {body}");
        Assert.Contains(contains, System.Text.RegularExpressions.Regex.Unescape(body));
    }

    /// <summary>Reddedilen kesim yan etkisizdir: fatura taslak ve numarasız, sürümü aynı, fişi yok.</summary>
    private async Task AssertUntouchedDraftAsync(Setup s, HttpClient admin, RecordResponse draft)
    {
        RecordResponse now = (await admin.GetFromJsonAsync<RecordResponse>($"{Sales}/{draft.Id}"))!;
        Assert.Equal("draft", now.Values["status"]!.GetValue<string>());
        Assert.True(string.IsNullOrEmpty(now.Values["number"]?.GetValue<string>()));
        Assert.Equal(draft.Version, now.Version);
        Assert.Equal(0, await JournalCountAsync(s.TenantId, draft.Id));
    }

    /// <summary>
    /// Yarış sonucu: en az bir taraf başarılı; kaybeden yalnızca 409 (ikinci istek için 422 de olabilir); hiçbir kalemde faturalanan etkin
    /// miktarı aşmıyor. İlk istek sipariş işlemi (iptal/onay), ikincisi fatura yazmasıdır.
    /// </summary>
    private async Task AssertRaceAsync(Setup s, Guid orderId, HttpResponseMessage[] results, bool onlyOneWins)
    {
        List<string> outcomes = [];
        foreach (HttpResponseMessage result in results)
        {
            outcomes.Add($"{(int)result.StatusCode} {await result.Content.ReadAsStringAsync()}");
        }

        string summary = string.Join(" || ", outcomes);
        Assert.True(results[0].IsSuccessStatusCode || results[0].StatusCode == HttpStatusCode.Conflict, summary);
        Assert.True(results[1].IsSuccessStatusCode || results[1].StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, summary);
        int winners = results.Count(r => r.IsSuccessStatusCode);
        Assert.True(onlyOneWins ? winners == 1 : winners >= 1, summary);
        Dictionary<Guid, decimal> billed = await LedgerAsync(s.TenantId, orderId);
        using IServiceScope scope = factory.OpenScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        foreach (SalesOrderLine line in await db.Set<SalesOrderLine>().AsNoTracking().Where(l => l.OrderId == orderId).ToListAsync())
        {
            Assert.True(billed.GetValueOrDefault(line.Id) <= line.Quantity - line.CancelledQuantity,
                $"{line.Name}: faturalanan {billed.GetValueOrDefault(line.Id)} > etkin {line.Quantity - line.CancelledQuantity}; {summary}");
        }
    }

    private async Task<Dictionary<Guid, decimal>> LedgerAsync(Guid tenantId, Guid orderId)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Set<OrderLineBilling>().AsNoTracking().Where(b => b.OrderId == orderId).ToDictionaryAsync(b => b.OrderLineId, b => b.BilledQuantity);
    }

    // Ham SQL: EF sorgusu şirket süzgeci yüzünden fişi gizleyip "yok" denetimlerini boşa çıkarırdı.
    private Task<int> JournalCountAsync(Guid tenantId, Guid sourceId) =>
        factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM accounting.JournalEntries WHERE SourceId = @id", ("@id", sourceId));

    private async Task InsertBillingAsync(Guid tenantId, Guid companyId, Guid orderId, Guid lineId, decimal quantity)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO accounting.OrderLineBillings (Id, TenantId, CompanyId, OrderId, OrderLineId, BilledQuantity, Version, UpdatedAt) VALUES (NEWID(), {0}, {1}, {2}, {3}, {4}, 1, SYSUTCDATETIME())",
            tenantId, companyId, orderId, lineId, quantity));
    }

    private async Task CorruptLineAsync(Guid tenantId, Guid lineId, decimal cancelled)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Set<SalesOrderLine>().Where(l => l.Id == lineId).ExecuteUpdateAsync(u => u.SetProperty(l => l.CancelledQuantity, cancelled)));
    }

    private async Task CorruptOrderStatusAsync(Guid tenantId, Guid orderId, string status)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Set<SalesOrder>().Where(o => o.Id == orderId).ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, status)));
    }

    /// <summary>Eski bozuk veri: sipariş durumu ve (istenirse) bütün kalemlerin iptali, faturalama korumasını atlayarak doğrudan yazılır.</summary>
    private async Task CorruptOrderAsync(Guid tenantId, Guid orderId, string status, bool cancelAll)
    {
        await CorruptOrderStatusAsync(tenantId, orderId, status);
        if (cancelAll)
        {
            using IServiceScope scope = factory.OpenScope(tenantId);
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.True(await db.Set<SalesOrderLine>().Where(l => l.OrderId == orderId)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.CancelledQuantity, l => l.Quantity).SetProperty(l => l.IsCancelled, true)) >= 1);
        }
    }

    /// <summary>Otomatik fiş: ayar açılır ve hesap planı yüklenir (plansız şirkette fiş yazılmaz).</summary>
    private static async Task EnableAutoPostingAsync(HttpClient client)
    {
        await SetSettingAsync(client, "accounting.journal.auto-post", "true");
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        HttpResponseMessage response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }
}
