using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Logistics;
using Modulix.Shared.Lookups;
using Modulix.Shared.Records;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Lojistik talep, sevkiyat ve seferin sorumlusu. Mutlu yol (verilmeyen sorumlu
/// oluşturandır, onayla açılan sevkiyat talebin sorumlusunu devralır), doğrulama (etkin üye olmayan, devre dışı ya da destek üyesi sorumlu olamaz),
/// tenant izolasyonu (başka tenant'ın kullanıcısı sorumlu yapılamaz) ve yetki (yazma izni olmayan sorumluyu değiştiremez).
/// </summary>
public class LogisticsOwnerTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";
    private const string Shipments = "/api/records/logistics.shipment";
    private const string Trips = "/api/records/logistics.trip";
    private const string Parties = "/api/records/core.party";
    private const string NotMember = "Kullanıcı bu kuruluşun üyesi değil.";

    [Fact]
    public async Task A_new_record_belongs_to_its_creator_and_the_shipment_inherits_the_request_owner()
    {
        var s = await SetUpAsync();
        using var operations = await LoginAsync(s.Operations);
        using var manager = await LoginAsync(s.Manager);

        var request = await PostAsync(operations, Requests, Request(s.CustomerId));
        Assert.Equal(s.Operations.Id, Owner(request));
        var trip = await PostAsync(operations, Trips, Trip());
        Assert.Equal(s.Operations.Id, Owner(trip));

        var assigned = Request(s.CustomerId);
        assigned["ownerId"] = s.Manager.Id.ToString();
        Assert.Equal(s.Manager.Id, Owner(await PostAsync(operations, Requests, assigned)));

        // Sorumlu onaylayan değil talebin sorumlusudur.
        var shipment = await ApproveAsync(manager, request);
        Assert.Equal(s.Operations.Id, Owner(shipment));
    }

    [Fact]
    public async Task Approval_copies_a_disabled_or_empty_owner_without_failing()
    {
        var s = await SetUpAsync();
        using var operations = await LoginAsync(s.Operations);
        using var manager = await LoginAsync(s.Manager);
        var owned = Request(s.CustomerId);
        owned["ownerId"] = s.Reader.Id.ToString();
        var disabled = await PostAsync(operations, Requests, owned);
        var unowned = await PutAsync(operations, Requests, await PostAsync(operations, Requests, Request(s.CustomerId)), new JsonObject { ["ownerId"] = null });
        Assert.Null(Owner(unowned));

        await factory.DisableMembershipAsync(s.Reader.Id, s.TenantId);

        Assert.Equal(s.Reader.Id, Owner(await ApproveAsync(manager, disabled)));
        Assert.Null(Owner(await ApproveAsync(manager, unowned)));
    }

    [Fact]
    public async Task Only_an_active_member_of_the_same_tenant_can_own_a_record()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var operations = await LoginAsync(s.Operations);
        await factory.DisableMembershipAsync(s.Reader.Id, s.TenantId);
        await MakeSupportAsync(s.TenantId, s.Outsider.Id);
        var trip = await PostAsync(operations, Trips, Trip());

        foreach (Guid owner in new[] { Guid.NewGuid(), other.Operations.Id, s.Reader.Id, s.Outsider.Id })
        {
            var request = Request(s.CustomerId);
            request["ownerId"] = owner.ToString();
            Assert.Equal([NotMember], (await ValidationProblemAsync(await operations.PostAsJsonAsync(Requests, new RecordWriteRequest(request)))).Errors["ownerId"]);
            var update = await operations.PutAsJsonAsync($"{Trips}/{trip.Id}", new RecordWriteRequest(new JsonObject { ["ownerId"] = owner.ToString() }, trip.Version));
            Assert.Equal([NotMember], (await ValidationProblemAsync(update)).Errors["ownerId"]);
        }
    }

    [Fact]
    public async Task A_support_membership_never_becomes_the_default_owner()
    {
        var s = await SetUpAsync();
        await MakeSupportAsync(s.TenantId, s.Outsider.Id);
        Guid membershipId = await factory.GetMembershipIdAsync(s.Outsider.Id, s.TenantId);
        string company = (await factory.ScalarAsync<string>(s.TenantId, "SELECT CONVERT(nvarchar(36), [Id]) FROM [core].[Companies] WHERE [IsDefault] = 1"))!;
        var values = Trip();
        values["companyId"] = company;

        using var scope = factory.OpenScope(s.TenantId, (s.Outsider.Id, membershipId));
        var result = await scope.ServiceProvider.GetRequiredService<IRecordPipeline>()
            .CreateAsync(new RecordCommand("logistics.trip", null, values), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error?.Message.ToString());
        Assert.Null(result.Value!.Values["ownerId"]);
    }

    [Fact]
    public async Task Changing_the_owner_needs_the_write_permission()
    {
        var s = await SetUpAsync();
        using var operations = await LoginAsync(s.Operations);
        using var reader = await LoginAsync(s.Reader);
        var request = await PostAsync(operations, Requests, Request(s.CustomerId));

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Requests}/{request.Id}",
            new RecordWriteRequest(new JsonObject { ["ownerId"] = s.Reader.Id.ToString() }, request.Version))).StatusCode);
        var changed = await PutAsync(operations, Requests, request, new JsonObject { ["ownerId"] = s.Reader.Id.ToString() });
        Assert.Equal(s.Reader.Id, Owner(changed));
    }

    [Fact]
    public async Task A_shipment_owner_change_is_validated_like_the_others()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var operations = await LoginAsync(s.Operations);
        using var manager = await LoginAsync(s.Manager);
        var shipment = await ApproveAsync(manager, await PostAsync(operations, Requests, Request(s.CustomerId)));

        foreach (Guid owner in new[] { Guid.NewGuid(), other.Operations.Id })
        {
            var update = await operations.PutAsJsonAsync($"{Shipments}/{shipment.Id}",
                new RecordWriteRequest(new JsonObject { ["ownerId"] = owner.ToString() }, shipment.Version));
            Assert.Equal([NotMember], (await ValidationProblemAsync(update)).Errors["ownerId"]);
        }

        var changed = await PutAsync(operations, Shipments, shipment, new JsonObject { ["ownerId"] = s.Manager.Id.ToString() });
        Assert.Equal(s.Manager.Id, Owner(changed));
    }

    [Fact]
    public async Task An_own_scoped_user_does_not_see_another_users_records()
    {
        var s = await SetUpAsync();
        using var operations = await LoginAsync(s.Operations);
        using var manager = await LoginAsync(s.Manager);
        var request = await PostAsync(operations, Requests, Request(s.CustomerId));
        var shipment = await ApproveAsync(manager, request);
        var trip = await PostAsync(operations, Trips, Trip());
        await factory.CreateRoleAsync(s.TenantId, [RequestsRead, ShipmentsRead, TripsRead], Scope.Own, s.OwnScoped);
        using var own = await LoginAsync(s.OwnScoped);

        foreach (var (url, record) in new[] { (Requests, request), (Shipments, shipment), (Trips, trip) })
        {
            var page = (await own.GetFromJsonAsync<RecordPageResponse>(url))!;
            Assert.Empty(page.Items);
            Assert.Equal(0, page.TotalCount);
            Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{url}/{record.Id}")).StatusCode);
        }
    }

    [Fact]
    public async Task The_owner_lookup_offers_only_active_members_of_the_tenant()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        await factory.DisableMembershipAsync(s.Reader.Id, s.TenantId);
        await MakeSupportAsync(s.TenantId, s.Outsider.Id);
        using var operations = await LoginAsync(s.Operations);

        foreach (string key in new[] { LogisticsAccess.RequestOwnerLookup, LogisticsAccess.ShipmentOwnerLookup, LogisticsAccess.TripOwnerLookup })
        {
            var page = (await operations.GetFromJsonAsync<LookupPageDto>($"/api/lookups/{key}/search?pageSize=50"))!;
            var ids = page.Items.Select(i => i.Id).ToHashSet();
            Assert.Contains(s.Manager.Id, ids);
            Assert.DoesNotContain(s.Reader.Id, ids);
            Assert.DoesNotContain(s.Outsider.Id, ids);
            Assert.DoesNotContain(other.Manager.Id, ids);
        }
    }

    // --- yardımcılar ---

    private sealed record Setup(Guid TenantId, Guid CustomerId, ModulixUser Manager, ModulixUser Operations, ModulixUser Reader, ModulixUser Outsider, ModulixUser OwnScoped);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true); // müşteri firmayı kayıt ucundan açmak için
        var admin = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var operations = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        var ownScoped = await factory.CreateUserAsync(tenant); // rolünü yalnız kapsam testi verir
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        string[] all = [RequestsRead, RequestsWrite, RequestsApprove, ShipmentsRead, ShipmentsWrite, TripsRead, TripsWrite];
        await factory.CreateRoleAsync(tenant.Id, all, Scope.All, manager, operations, outsider);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, ShipmentsRead], Scope.All, reader);

        using var adminClient = await LoginAsync(admin);
        var customer = await PostAsync(adminClient, Parties, new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        return new Setup(tenant.Id, customer.Id, manager, operations, reader, outsider, ownScoped);
    }

    // Destek üyeliği (MembershipStatus.Support = 4): etkin üye sayılmaz. Platform tablosu Row-Level Security dışındadır.
    private async Task MakeSupportAsync(Guid tenantId, Guid userId) =>
        Assert.Equal(1, await factory.ScalarAsync<int>(null,
            "UPDATE [platform].[Memberships] SET [Status] = 4 WHERE [TenantId] = @t AND [UserId] = @u; SELECT @@ROWCOUNT;", ("@t", tenantId), ("@u", userId)));

    private static string Tomorrow => DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static JsonObject Request(Guid customer) => new()
    {
        ["customerPartyId"] = customer.ToString(), ["pickupCity"] = "Ankara", ["deliveryCity"] = "İzmir", ["pickupDate"] = Tomorrow, ["cargoDescription"] = "24 palet",
    };

    private static JsonObject Trip() => new() { ["plannedStart"] = Tomorrow };

    private static Guid? Owner(RecordResponse record) => record.Values["ownerId"] is { } node ? Guid.Parse(node.GetValue<string>()) : null;

    private static async Task<RecordResponse> ApproveAsync(HttpClient client, RecordResponse request)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/requests/{request.Id}/actions", new RunLogisticsActionRequest("approve", request.Version, null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var approved = (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
        return (await client.GetFromJsonAsync<RecordResponse>($"{Shipments}/{approved.Values["shipmentId"]!.GetValue<string>()}"))!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<RecordResponse> PutAsync(HttpClient client, string url, RecordResponse record, JsonObject values)
    {
        var response = await client.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(values, record.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
