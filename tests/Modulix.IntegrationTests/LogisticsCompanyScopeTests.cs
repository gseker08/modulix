using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0008 / ADR-0038 şirket kapsamı: talep, sevkiyat, sefer, durak, teslim kanıtı ve masraf kullanıcının aktif şirketine yazılır ve yalnız erişilebilir
/// şirketlerde görünür. Mutlu yol (kayıt aktif şirkete düşer), şirket izolasyonu (liste, tekil okuma, güncelleme, pano, firma özeti), devralma
/// (sevkiyat talebin, durak ve masraf seferin, teslim kanıtı sevkiyatın şirketini taşır), doğrulama (erişilemeyen şirket, şirket değiştirme, farklı
/// şirketli atama ve masraf aktarımı), yetki, tenant izolasyonu ve eski sürümün şirket sütunsuz eklemesi.
/// </summary>
public class LogisticsCompanyScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";
    private const string Shipments = "/api/records/logistics.shipment";
    private const string Trips = "/api/records/logistics.trip";
    private const string Stops = "/api/records/logistics.trip-stop";
    private const string Proofs = "/api/records/logistics.delivery-proof";
    private const string Expenses = "/api/records/logistics.trip-expense";
    private const string Parties = "/api/records/core.party";
    private const string Dashboard = "/api/logistics/dashboard";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Records_are_written_to_the_active_company_of_the_user()
    {
        var s = await SetUpAsync();
        using var a = await LoginAsync(s.UserA);
        using var b = await LoginAsync(s.UserB);

        var requestA = await PostAsync(a, Requests, Request(s.CustomerId, "Ankara"));
        var requestB = await PostAsync(b, Requests, Request(s.CustomerId, "Bursa"));

        Assert.Equal(s.DefaultCompanyId.ToString(), Company(requestA));
        Assert.Equal(s.SecondCompanyId.ToString(), Company(requestB));
    }

    [Fact]
    public async Task A_user_does_not_see_the_other_companys_records_while_the_administrator_sees_both()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var a = await LoginAsync(s.UserA);
        using var b = await LoginAsync(s.UserB);

        var requestA = await PostAsync(a, Requests, Request(s.CustomerId, "Ankara"));
        RecordResponse shipmentA = await ApprovedShipmentAsync(a, requestA);
        var tripA = await PostAsync(a, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        var requestB = await PostAsync(b, Requests, Request(s.CustomerId, "Bursa"));
        RecordResponse shipmentB = await ApprovedShipmentAsync(b, requestB);
        var tripB = await PostAsync(b, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });

        // Liste: B yalnız kendi kayıtlarını görür.
        Assert.Equal([requestB.Id], (await ListAsync(b, Requests)).Select(r => r.Id));
        Assert.Equal([shipmentB.Id], (await ListAsync(b, Shipments)).Select(r => r.Id));
        Assert.Equal([tripB.Id], (await ListAsync(b, Trips)).Select(r => r.Id));

        // Tekil okuma ve güncelleme 404.
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"{Requests}/{requestA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"{Shipments}/{shipmentA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"{Trips}/{tripA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PutAsJsonAsync($"{Requests}/{requestA.Id}",
            new RecordWriteRequest(new JsonObject { ["notes"] = "ele geçirme" }, requestA.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PutAsJsonAsync($"{Trips}/{tripA.Id}",
            new RecordWriteRequest(new JsonObject { ["notes"] = "ele geçirme" }, tripA.Version))).StatusCode);

        // Pano ve firma özeti yalnız kendi şirketini sayar; yönetici ikisini birden sayar.
        // Her şirkette bir onaylı sevkiyat vardır (talepler onaylandı).
        Assert.Equal(1, (await b.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!.Shipments!.Pending);
        Assert.Equal(1, (await a.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!.Shipments!.Pending);
        Assert.Equal(2, (await admin.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!.Shipments!.Pending);
        Assert.Equal(1, (await SummaryAsync(a, s.CustomerId)).Total);
        Assert.Equal(1, (await SummaryAsync(b, s.CustomerId)).Total);
        Assert.Equal(2, (await SummaryAsync(admin, s.CustomerId)).Total);

        var all = (await ListAsync(admin, Requests)).Select(r => r.Id).ToHashSet();
        Assert.Contains(requestA.Id, all);
        Assert.Contains(requestB.Id, all);
    }

    [Fact]
    public async Task Shipment_stop_proof_and_expense_inherit_the_company_of_their_parent()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var b = await LoginAsync(s.UserB);

        var request = await PostAsync(b, Requests, Request(s.CustomerId, "Bursa"));
        RecordResponse shipment = await ApprovedShipmentAsync(b, request);
        Assert.Equal(s.SecondCompanyId.ToString(), Company(shipment)); // talebin şirketi

        var trip = await PostAsync(b, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        Assert.Equal(s.SecondCompanyId.ToString(), Company(trip));
        shipment = await AssignAsync(b, trip, shipment);

        var stops = await ListAsync(b, Stops, $"tripId={trip.Id}");
        Assert.NotEmpty(stops);
        Assert.All(stops, stop => Assert.Equal(s.SecondCompanyId.ToString(), Company(stop)));
        var manualStop = await PostAsync(b, Stops, new JsonObject { ["tripId"] = trip.Id.ToString(), ["stopType"] = "rest", ["city"] = "Bolu", ["sequence"] = 15 });
        Assert.Equal(s.SecondCompanyId.ToString(), Company(manualStop));

        var expense = await PostAsync(b, Expenses, Toll(trip.Id));
        Assert.Equal(s.SecondCompanyId.ToString(), Company(expense));

        shipment = await ActAsync(b, "shipments", await ActAsync(b, "shipments", shipment, "startLoading"), "depart");
        var delivered = await b.PostAsJsonAsync($"/api/logistics/shipments/{shipment.Id}/delivery",
            new RecordDeliveryRequest(shipment.Version, "delivered", "Ali Yılmaz", false, false, null, null));
        Assert.True(delivered.StatusCode == HttpStatusCode.OK, await delivered.Content.ReadAsStringAsync());
        var proof = (await delivered.Content.ReadFromJsonAsync<DeliveryResponse>())!.Proof;
        Assert.Equal(s.SecondCompanyId.ToString(), Company(proof));

        // Yönetici ham kayıttan da doğrular; A kullanıcısı bunların hiçbirini görmez.
        Assert.Equal(s.SecondCompanyId.ToString(), Company(await GetAsync(admin, $"{Proofs}/{proof.Id}")));
        using var a = await LoginAsync(s.UserA);
        Assert.Empty(await ListAsync(a, Expenses));
        Assert.Empty(await ListAsync(a, Proofs));
        Assert.Empty(await ListAsync(a, Stops));
    }

    [Fact]
    public async Task Company_rules_reject_inaccessible_company_company_change_and_cross_company_links()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var a = await LoginAsync(s.UserA);
        using var b = await LoginAsync(s.UserB);

        // Erişilemeyen şirketle talep açma ve şirket değiştirme.
        JsonObject foreign = Request(s.CustomerId, "Ankara");
        foreign["companyId"] = s.SecondCompanyId.ToString();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await a.PostAsJsonAsync(Requests, new RecordWriteRequest(foreign))).StatusCode);

        var requestA = await PostAsync(a, Requests, Request(s.CustomerId, "Ankara"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await a.PutAsJsonAsync($"{Requests}/{requestA.Id}",
            new RecordWriteRequest(new JsonObject { ["companyId"] = s.SecondCompanyId.ToString() }, requestA.Version))).StatusCode);

        // Yönetici bile A şirketi seferine B şirketi sevkiyatını atayamaz.
        var tripA = await PostAsync(a, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        RecordResponse shipmentB = await ApprovedShipmentAsync(b, await PostAsync(b, Requests, Request(s.CustomerId, "Bursa")));
        var assign = await admin.PostAsJsonAsync($"/api/logistics/trips/{tripA.Id}/shipments", new AssignShipmentRequest(shipmentB.Id));
        Assert.Contains("shipmentId", (await ValidationProblemAsync(assign)).Errors.Keys);

        // Masraf başka şirketin seferine aktarılamaz (iptal edilen seferin masrafı açık seferlere taşınır).
        var cancelled = await PostAsync(a, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        var expense = await PostAsync(a, Expenses, Toll(cancelled.Id));
        await ActAsync(a, "trips", cancelled, "cancel", "Müşteri vazgeçti");
        expense = await GetAsync(a, $"{Expenses}/{expense.Id}");
        var tripB = await PostAsync(b, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        var transfer = await admin.PostAsJsonAsync($"/api/logistics/expenses/{expense.Id}/transfer", new TransferExpenseRequest(tripB.Id, expense.Version, "Yanlış şirket"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, transfer.StatusCode);
    }

    [Fact]
    public async Task A_company_member_without_the_logistics_read_permission_is_forbidden()
    {
        var s = await SetUpAsync();
        using var outsider = await LoginAsync(s.Outsider);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Requests)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Dashboard)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.PostAsJsonAsync(Requests, new RecordWriteRequest(Request(s.CustomerId, "Ankara")))).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_the_company_records()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var a = await LoginAsync(s.UserA);
        using var otherUser = await LoginAsync(other.UserA);
        using var otherAdmin = await LoginAsync(other.Admin);

        var request = await PostAsync(a, Requests, Request(s.CustomerId, "Ankara"));
        RecordResponse shipment = await ApprovedShipmentAsync(a, request);
        var trip = await PostAsync(a, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });

        foreach (HttpClient client in new[] { otherUser, otherAdmin })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Requests}/{request.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Shipments}/{shipment.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Trips}/{trip.Id}")).StatusCode);
            Assert.Empty(await ListAsync(client, Requests));
        }
    }

    [Fact]
    public async Task A_legacy_insert_without_the_company_column_lands_in_the_default_company()
    {
        var s = await SetUpAsync();
        using var a = await LoginAsync(s.UserA);
        var request = await PostAsync(a, Requests, Request(s.CustomerId, "Ankara"));
        Guid newId = Guid.NewGuid();

        // Eski sürüm CompanyId'yi bilmez: sütun listesinde yoktur, DEFAULT fn_DefaultCompanyId() devreye girer.
        string? company = await factory.ScalarAsync<string>(s.TenantId, """
            DECLARE @cols nvarchar(max) = (SELECT STRING_AGG(CAST(QUOTENAME(name) AS nvarchar(max)), N',') FROM sys.columns
                WHERE object_id = OBJECT_ID(N'[logistics].[TransportRequests]') AND name NOT IN (N'Id', N'CompanyId') AND is_computed = 0 AND system_type_id <> 189);
            DECLARE @sql nvarchar(max) = N'INSERT INTO [logistics].[TransportRequests] ([Id],' + @cols + N') SELECT @newId,' + @cols
                + N' FROM [logistics].[TransportRequests] WHERE [Id] = @srcId AND [TenantId] = @tenant';
            EXEC sys.sp_executesql @sql, N'@newId uniqueidentifier, @srcId uniqueidentifier, @tenant uniqueidentifier', @newId = @newId, @srcId = @srcId, @tenant = @tenant;
            SELECT CONVERT(nvarchar(36), [CompanyId]) FROM [logistics].[TransportRequests] WHERE [Id] = @newId AND [TenantId] = @tenant;
            """, ("@newId", newId), ("@srcId", request.Id), ("@tenant", s.TenantId));

        Assert.Equal(s.DefaultCompanyId.ToString(), company, ignoreCase: true);
    }

    // --- yardımcılar ---

    private sealed record Setup(
        Guid TenantId, Guid DefaultCompanyId, Guid SecondCompanyId, Guid CustomerId, ModulixUser Admin, ModulixUser UserA, ModulixUser UserB, ModulixUser Outsider);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "fleet", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var second = await factory.CreateCompanyAsync(tenant.Id, "İkinci Şirket");
        var admin = await factory.CreateUserAsync(tenant);
        var userA = await factory.CreateUserAsync(tenant);
        var userB = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(userA.Id, tenant.Id), company.Id);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(outsider.Id, tenant.Id), company.Id);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(userB.Id, tenant.Id), second.Id);
        string[] permissions =
        [
            RequestsRead, RequestsWrite, RequestsApprove, ShipmentsRead, ShipmentsWrite, TripsRead, TripsWrite, ExpensesRead, ExpensesWrite,
        ];
        await factory.CreateRoleAsync(tenant.Id, permissions, Scope.All, userA, userB);
        await factory.CreateRoleAsync(tenant.Id, ["core.audit.read"], Scope.All, outsider);

        using var adminClient = await LoginAsync(admin);
        var customer = await PostAsync(adminClient, Parties, new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        return new Setup(tenant.Id, company.Id, second.Id, customer.Id, admin, userA, userB, outsider);
    }

    private static JsonObject Request(Guid customer, string from) => new()
    {
        ["customerPartyId"] = customer.ToString(), ["pickupCity"] = from, ["deliveryCity"] = "İzmir", ["pickupDate"] = Iso(Today.AddDays(1)),
        ["cargoDescription"] = $"{from} yükü", ["weightKg"] = 5_000,
    };

    private static JsonObject Toll(Guid tripId) => new()
    {
        ["tripId"] = tripId.ToString(), ["kindKey"] = "Toll", ["description"] = "Osmangazi Köprüsü", ["expenseDate"] = Iso(Today), ["amount"] = 1200, ["currency"] = "TRY",
    };

    private static string? Company(RecordResponse record) => record.Values["companyId"]?.GetValue<string>();

    private static async Task<RecordResponse> ApprovedShipmentAsync(HttpClient client, RecordResponse request)
    {
        var approved = await ActAsync(client, "requests", request, "approve");
        return await GetAsync(client, $"{Shipments}/{approved.Values["shipmentId"]!.GetValue<string>()}");
    }

    private static async Task<RecordResponse> AssignAsync(HttpClient client, RecordResponse trip, RecordResponse shipment)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(shipment.Id));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<RecordResponse> ActAsync(HttpClient client, string kind, RecordResponse record, string action, string? reason = null)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/{kind}/{record.Id}/actions", new RunLogisticsActionRequest(action, record.Version, reason));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<CustomerShipmentSummaryDto> SummaryAsync(HttpClient client, Guid partyId) =>
        (await client.GetFromJsonAsync<CustomerShipmentSummaryDto>($"/api/logistics/customers/{partyId}/summary"))!;

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<IReadOnlyList<RecordResponse>> ListAsync(HttpClient client, string url, string? query = null) =>
        (await client.GetFromJsonAsync<RecordPageResponse>(query is null ? url : $"{url}?{query}"))!.Items;

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
