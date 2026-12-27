using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Logistics;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Customization;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using Modulix.Shared.Users;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Lojistik kayıt kapsamı: talep, sevkiyat, sefer ve alt kayıtları. Mutlu yol (Kendi/Ekip/Departman/Tümü, sürücü kendi seferini görür),
/// hata/doğrulama (atama kapsamı, kilitli kayıtta sorumlu değişikliği), tenant izolasyonu ve yetki (kapsam dışı 404, okunup güncellenemeyen 403).
/// </summary>
public class LogisticsRecordScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";
    private const string Shipments = "/api/records/logistics.shipment";
    private const string Trips = "/api/records/logistics.trip";
    private const string Stops = "/api/records/logistics.trip-stop";
    private const string Expenses = "/api/records/logistics.trip-expense";
    private const string Proofs = "/api/records/logistics.delivery-proof";
    private const string Links = "/api/records/logistics.tracking-link";
    private const string Drivers = "/api/records/logistics.driver";

    private static readonly string[] AllPermissions =
    [
        RequestsRead, RequestsWrite, RequestsApprove, ShipmentsRead, ShipmentsWrite, TripsRead, TripsWrite,
        ExpensesRead, ExpensesWrite, ExpensesApprove, DriversRead, DriversWrite,
    ];

    [Fact]
    public async Task Own_scope_sees_and_touches_only_its_own_records()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var theirs = await ChainAsync(manager, s);
        var mine = await ChainAsync(own, s, approver: manager);
        var unowned = await PostAsync(manager, Trips, Trip());
        unowned = await PutAsync(manager, Trips, unowned, new JsonObject { ["ownerId"] = null });

        foreach (var (url, hidden, visible) in new[]
        {
            (Requests, theirs.Request, mine.Request), (Shipments, theirs.Shipment, mine.Shipment), (Trips, theirs.Trip, mine.Trip),
        })
        {
            var page = await PageAsync(own, url);
            Assert.Equal(1, page.TotalCount);
            Assert.Equal(visible.Id, Assert.Single(page.Items).Id);
            Assert.Equal(1, (await PageAsync(own, url + "?ownerId=me")).TotalCount);
            Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{url}/{hidden.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await own.PutAsJsonAsync($"{url}/{hidden.Id}", new RecordWriteRequest(new JsonObject { ["notes"] = "x" }, hidden.Version))).StatusCode);
            string entity = url[(url.LastIndexOf('/') + 1)..];
            Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(own, entity, hidden.Id)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Trips}/{unowned.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"{Trips}/{unowned.Id}")).StatusCode);
        foreach (var (kind, id) in new[] { ("requests", theirs.Request.Id), ("shipments", theirs.Shipment.Id), ("trips", theirs.Trip.Id) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/logistics/{kind}/{id}/actions")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await own.PostAsJsonAsync($"/api/logistics/{kind}/{id}/actions", new RunLogisticsActionRequest("cancel", 1, "x"))).StatusCode);
        }

        // Alt kayıtlar üst kayıtla birlikte görünmez ve yazılamaz; kapsam dışı üst kayıt "bulunamadı" alan hatasıdır.
        Assert.Equal(2, (await PageAsync(own, Stops)).TotalCount);
        Assert.DoesNotContain((await PageAsync(own, Stops)).Items, i => i.Values["tripId"]!.GetValue<string>() == theirs.Trip.Id.ToString());
        Assert.Equal(1, (await PageAsync(own, Expenses)).TotalCount);
        Assert.Contains("tripId", (await ValidationAsync(await own.PostAsJsonAsync(Expenses, new RecordWriteRequest(Expense(theirs.Trip.Id))))).Errors.Keys);
        Assert.Contains("tripId", (await ValidationAsync(await own.PostAsJsonAsync(Stops, new RecordWriteRequest(Stop(theirs.Trip.Id))))).Errors.Keys);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Expenses}/{theirs.Expense.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/logistics/shipments/{theirs.Shipment.Id}/tracking-link")).StatusCode);
    }

    [Fact]
    public async Task Team_and_unit_scopes_add_their_members_and_all_sees_everything()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var admin = await LoginAsync(s.Admin);
        using var own = await LoginAsync(s.Own);
        using var mate = await LoginAsync(s.Mate);
        var mine = await PostAsync(own, Trips, Trip());
        var mates = await PostAsync(mate, Trips, Trip());
        var others = await PostAsync(manager, Trips, Trip());

        await factory.CreateRoleAsync(s.TenantId, [TripsRead], Scope.Team, s.Own);
        await TeamAsync(admin, s.TenantId, s.Own, s.Mate);
        using var team = await LoginAsync(s.Own);
        Assert.Equal(new[] { mine.Id, mates.Id }.Order(), (await PageAsync(team, Trips)).Items.Select(i => i.Id).Order());

        Guid unit = await HrDepartments.CreateAsync(admin, "Operasyon");
        await HrDepartments.MoveAsync(admin, factory, s.Outsider.Id, s.TenantId, unit);
        await HrDepartments.MoveAsync(admin, factory, s.Mate.Id, s.TenantId, unit);
        await factory.CreateRoleAsync(s.TenantId, [TripsRead], Scope.Unit, s.Outsider);
        using var member = await LoginAsync(s.Outsider);
        Assert.Equal(mates.Id, Assert.Single((await PageAsync(member, Trips)).Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"{Trips}/{others.Id}")).StatusCode);

        Assert.Equal(3, (await PageAsync(manager, Trips)).TotalCount);

        // Departman+alt: üst departmandaki kullanıcı alt departmandakinin kaydını da görür.
        Guid child = await HrDepartments.CreateAsync(admin, "Alt operasyon", unit);
        await HrDepartments.MoveAsync(admin, factory, s.Mate.Id, s.TenantId, child);
        await factory.CreateRoleAsync(s.TenantId, [TripsRead], Scope.UnitAndBelow, s.Outsider);
        using var parent = await LoginAsync(s.Outsider);
        Assert.Equal(mates.Id, Assert.Single((await PageAsync(parent, Trips)).Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await parent.GetAsync($"{Trips}/{others.Id}")).StatusCode);
    }

    [Fact]
    public async Task Read_without_update_scope_is_forbidden_to_write()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var theirs = await ChainAsync(manager, s);
        await ScopedRoleAsync(s, s.Own, Scope.All, (RecordScopeOperation.Update, Scope.Own));
        using var reader = await LoginAsync(s.Own);

        foreach (var (url, record) in new[] { (Requests, theirs.Request), (Shipments, theirs.Shipment), (Trips, theirs.Trip) })
        {
            Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{url}/{record.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,
                (await reader.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(new JsonObject { ["notes"] = "x" }, record.Version))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(reader, url[(url.LastIndexOf('/') + 1)..], record.Id)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Expenses, new RecordWriteRequest(Expense(theirs.Trip.Id)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Stops, new RecordWriteRequest(Stop(theirs.Trip.Id)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await reader.PostAsJsonAsync($"/api/logistics/shipments/{theirs.Shipment.Id}/tracking-link", new TrackingLinkIssueRequest(null))).StatusCode);
        // Okunan ama yazılamayan üstün alt kaydına dosya da eklenemez.
        var stop = (await PageAsync(reader, Stops)).Items[0];
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(reader, "logistics.trip-stop", stop.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(reader, "logistics.trip-expense", theirs.Expense.Id)).StatusCode);

        Assert.Empty((await reader.GetFromJsonAsync<List<LogisticsActionDto>>($"/api/logistics/trips/{theirs.Trip.Id}/actions"))!);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"/api/logistics/trips/{theirs.Trip.Id}/actions",
            new RunLogisticsActionRequest("cancel", theirs.Trip.Version, "x"))).StatusCode);

        // Sevkiyat çıkarma hem seferde hem sevkiyatta güncelleme ister.
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"/api/logistics/trips/{theirs.Trip.Id}/shipments/{theirs.Shipment.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_driver_link_does_not_widen_the_delete_scope()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        await ScopedRoleAsync(s, s.Own, Scope.All, (RecordScopeOperation.Delete, Scope.Own));
        var theirs = await ChainAsync(manager, s, driver: await DriverAsync(admin, "Sürücü", s.Own.Id));
        using var driving = await LoginAsync(s.Own);
        var ownTrip = await PostAsync(driving, Trips, Trip());

        foreach (var (url, id) in new[] { (Trips, theirs.Trip.Id), (Shipments, theirs.Shipment.Id) })
        {
            var current = await GetAsync(driving, $"{url}/{id}");
            Assert.Equal(HttpStatusCode.Forbidden, (await driving.DeleteAsync($"{url}/{id}?version={current.Version}")).StatusCode);
        }

        // Kendi seferinde kapsam engeli yoktur; sefer zaten silinmez (K12).
        Assert.Equal(HttpStatusCode.Conflict, (await driving.DeleteAsync($"{Trips}/{ownTrip.Id}?version={ownTrip.Version}")).StatusCode);
    }

    [Fact]
    public async Task A_driver_link_does_not_widen_who_a_shipment_can_be_assigned_to()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var chain = await ChainAsync(own, s, approver: manager, driver: await DriverAsync(admin, "Sürücü", s.Own.Id));
        var shipment = await GetAsync(own, $"{Shipments}/{chain.Shipment.Id}");
        Assert.Equal(s.Own.Id, Owner(shipment));

        var response = await own.PutAsJsonAsync($"{Shipments}/{shipment.Id}",
            new RecordWriteRequest(new JsonObject { ["ownerId"] = s.Mate.Id.ToString() }, shipment.Version));

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task Assign_needs_both_the_trip_and_the_shipment_in_scope()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var theirs = await ShipmentAsync(manager, manager, s);
        var mine = await ShipmentAsync(own, manager, s);
        var myTrip = await PostAsync(own, Trips, Trip());

        Assert.Equal(HttpStatusCode.NotFound,
            (await own.PostAsJsonAsync($"/api/logistics/trips/{myTrip.Id}/shipments", new AssignShipmentRequest(theirs.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await own.PostAsJsonAsync($"/api/logistics/trips/{myTrip.Id}/shipments", new AssignShipmentRequest(mine.Id))).StatusCode);
    }

    [Fact]
    public async Task Owner_must_be_inside_the_assign_scope_even_on_a_driven_trip()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var own = await LoginAsync(s.Own);

        var values = Trip();
        values["ownerId"] = s.Mate.Id.ToString();
        Assert.Contains("ownerId", (await ValidationAsync(await own.PostAsJsonAsync(Trips, new RecordWriteRequest(values)))).Errors.Keys);

        // Kendi sürdüğü seferde de sorumluyu atama kapsamı dışına veremez.
        var driver = await DriverAsync(admin, "Kendi", s.Own.Id);
        var driven = Trip();
        driven["driverId"] = driver.ToString();
        var trip = await PostAsync(own, Trips, driven);
        foreach (string? owner in new[] { s.Mate.Id.ToString(), null })
        {
            var response = await own.PutAsJsonAsync($"{Trips}/{trip.Id}", new RecordWriteRequest(new JsonObject { ["ownerId"] = owner }, trip.Version));
            Assert.Contains("ownerId", (await ValidationAsync(response)).Errors.Keys);
        }
    }

    [Fact]
    public async Task Owner_only_change_is_accepted_on_locked_records_and_an_unchanged_disabled_owner_is_kept()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var chain = await ChainAsync(manager, s);
        var request = await GetAsync(manager, $"{Requests}/{chain.Request.Id}");
        var trip = await ActAsync(manager, "trips", chain.Trip, "cancel");
        var shipment = await ActAsync(manager, "shipments", await GetAsync(manager, $"{Shipments}/{chain.Shipment.Id}"), "cancel");

        foreach (var (url, record) in new[] { (Requests, request), (Shipments, shipment), (Trips, trip) })
        {
            Assert.Equal(HttpStatusCode.Conflict,
                (await manager.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(new JsonObject { ["notes"] = "Değişti" }, record.Version))).StatusCode);
            var changed = await PutAsync(manager, url, record, new JsonObject { ["ownerId"] = s.Mate.Id.ToString() });
            Assert.Equal(s.Mate.Id, Owner(changed));
        }

        var open = await PostAsync(manager, Requests, Request(s.CustomerId));
        open = await PutAsync(manager, Requests, open, new JsonObject { ["ownerId"] = s.Mate.Id.ToString() });
        await factory.DisableMembershipAsync(s.Mate.Id, s.TenantId);
        var saved = await PutAsync(manager, Requests, open, new JsonObject { ["ownerId"] = s.Mate.Id.ToString(), ["notes"] = "Not" });
        Assert.Equal(s.Mate.Id, Owner(saved));
    }

    [Fact]
    public async Task Cancel_and_approval_complete_their_effects_on_records_out_of_scope()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var setting = (await admin.GetFromJsonAsync<Modulix.Shared.Settings.SettingsResponse>("/api/settings"))!
            .Settings.Single(x => x.Key == LogisticsModule.SettingKeys.CancelPendingExpenses);
        var save = await admin.PutAsJsonAsync("/api/settings", new Modulix.Shared.Settings.SaveSettingsRequest(
            new Dictionary<string, Modulix.Shared.Settings.SettingWriteDto>
            {
                [setting.Key] = new(LogisticsModule.CancelPendingExpenseModes.Reject, setting.Version),
            }));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);

        // Onaylayan bütün kayıtları günceller ama yalnız kendine atayabilir: açılan sevkiyat yine talebin sorumlusunundur.
        var request = await PostAsync(manager, Requests, Request(s.CustomerId));
        await ScopedRoleAsync(s, s.Mate, Scope.All, (RecordScopeOperation.Assign, Scope.Own));
        using var approver = await LoginAsync(s.Mate);
        var shipment = await ApproveAsync(approver, request);
        Assert.Equal(s.Manager.Id, Owner(shipment));

        var trip = await PostAsync(own, Trips, Trip());
        var assigned = await manager.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(shipment.Id));
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var expense = await PostAsync(manager, Expenses, Expense(trip.Id));

        var cancelled = await ActAsync(own, "trips", await GetAsync(own, $"{Trips}/{trip.Id}"), "cancel");
        Assert.Equal("cancelled", cancelled.Values["status"]!.GetValue<string>());
        var released = await GetAsync(manager, $"{Shipments}/{shipment.Id}");
        Assert.Equal("pending", released.Values["status"]!.GetValue<string>());
        Assert.Null(released.Values["tripId"]);
        Assert.Equal("rejected", (await GetAsync(manager, $"{Expenses}/{expense.Id}")).Values["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Trip_check_is_scope_independent_and_hides_an_unreadable_trip_number()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var driver = await DriverAsync(admin, "Ortak", null);
        var values = Trip();
        values["driverId"] = driver.ToString();
        var theirs = await PostAsync(manager, Trips, (JsonObject)values.DeepClone());
        var mine = await PostAsync(own, Trips, values);

        var asOwn = (await own.GetFromJsonAsync<TripCheckDto>($"/api/logistics/trips/{mine.Id}/check"))!;
        var asAll = (await manager.GetFromJsonAsync<TripCheckDto>($"/api/logistics/trips/{mine.Id}/check"))!;

        Assert.Equal(asAll.Issues.Select(i => (i.Code, i.Blocking)), asOwn.Issues.Select(i => (i.Code, i.Blocking)));
        string number = theirs.Values["number"]!.GetValue<string>();
        Assert.Contains(number, asAll.Issues.Single(i => i.Code == "overlap").Message);
        Assert.DoesNotContain(number, asOwn.Issues.Single(i => i.Code == "overlap").Message);
    }

    [Fact]
    public async Task A_linked_driver_and_co_driver_see_the_trip_and_its_records()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        var driver = await DriverAsync(admin, "Bir", s.Own.Id);
        var coDriver = await DriverAsync(admin, "İki", s.Mate.Id);
        var chain = await ChainAsync(manager, s, driver: driver, coDriver: coDriver);
        var other = await ChainAsync(manager, s);
        var other2 = await SetUpAsync();

        foreach (var user in new[] { s.Own, s.Mate })
        {
            using var client = await LoginAsync(user);
            Assert.Equal(chain.Trip.Id, Assert.Single((await PageAsync(client, Trips)).Items).Id);
            Assert.Equal(chain.Shipment.Id, Assert.Single((await PageAsync(client, Shipments)).Items).Id);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Shipments}/{chain.Shipment.Id}")).StatusCode);
            Assert.Equal(2, (await PageAsync(client, Stops)).TotalCount);
            Assert.Equal(chain.Expense.Id, Assert.Single((await PageAsync(client, Expenses)).Items).Id);
            Assert.Equal(0, (await PageAsync(client, Requests)).TotalCount);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Trips}/{other.Trip.Id}")).StatusCode);
        }

        // Bağsız kullanıcı ve başka tenant'ın kullanıcısı hiçbir şey görmez.
        foreach (var user in new[] { s.Outsider, other2.Own })
        {
            await factory.CreateRoleAsync(user == s.Outsider ? s.TenantId : other2.TenantId, AllPermissions, Scope.Own, user);
            using var client = await LoginAsync(user);
            foreach (string url in new[] { Trips, Shipments, Stops, Expenses, Proofs })
            {
                Assert.Equal(0, (await PageAsync(client, url)).TotalCount);
            }

            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Trips}/{chain.Trip.Id}")).StatusCode);
        }

        // Okuma izni olmayana sürücü bağı bir şey vermez.
        await factory.CreateRoleAsync(s.TenantId, [RequestsRead], Scope.Own, s.Own);
        using var noRead = await LoginAsync(s.Own);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.GetAsync(Trips)).StatusCode);
    }

    [Fact]
    public async Task A_driver_writes_only_arrival_notes_expenses_and_delivery()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        var driver = await DriverAsync(admin, "Sürücü", s.Own.Id);
        var chain = await ChainAsync(manager, s, driver: driver);
        using var own = await LoginAsync(s.Own);
        var trip = await GetAsync(own, $"{Trips}/{chain.Trip.Id}");
        var shipment = await GetAsync(own, $"{Shipments}/{chain.Shipment.Id}");

        foreach (var (url, record) in new[] { (Trips, trip), (Shipments, shipment) })
        {
            foreach (var change in new[] { new JsonObject { ["notes"] = "x" }, new JsonObject { ["ownerId"] = s.Own.Id.ToString() } })
            {
                Assert.Equal(HttpStatusCode.Forbidden,
                    (await own.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(change, record.Version))).StatusCode);
            }

            Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(own, url[(url.LastIndexOf('/') + 1)..], record.Id)).StatusCode);
        }

        Assert.Empty((await own.GetFromJsonAsync<List<LogisticsActionDto>>($"/api/logistics/trips/{trip.Id}/actions"))!);
        Assert.Empty((await own.GetFromJsonAsync<List<LogisticsActionDto>>($"/api/logistics/shipments/{shipment.Id}/actions"))!);
        // Masrafta yalnız yeniden gönderme sunulur (bekleyen masrafta kapalı); onay ve ret sunulmaz.
        var expenseActions = (await own.GetFromJsonAsync<List<LogisticsActionDto>>($"/api/logistics/expenses/{chain.Expense.Id}/actions"))!;
        Assert.False(Assert.Single(expenseActions, x => x.Action == "resubmit").Allowed);
        Assert.Single(expenseActions);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/actions",
            new RunLogisticsActionRequest("confirm", trip.Version, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PostAsJsonAsync($"/api/logistics/expenses/{chain.Expense.Id}/actions",
            new RunLogisticsActionRequest("approve", chain.Expense.Version, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PutAsJsonAsync($"/api/logistics/trips/{trip.Id}/cost-allocation",
            new SetTripCostAllocationRequest("equal", trip.Version))).StatusCode);

        var stop = (await PageAsync(own, Stops)).Items[0];
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PutAsJsonAsync($"{Stops}/{stop.Id}",
            new RecordWriteRequest(new JsonObject { ["city"] = "Bursa" }, stop.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PostAsJsonAsync(Stops, new RecordWriteRequest(Stop(trip.Id)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.DeleteAsync($"{Stops}/{stop.Id}?version={stop.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.DeleteAsync($"/api/logistics/trips/{trip.Id}/shipments/{shipment.Id}")).StatusCode);
        var spare = await ShipmentAsync(manager, manager, s);
        // Seferin sorumlusu olmayan sürücü önce seferde reddedilir; yanıt sevkiyatın var olup olmadığını belli etmez.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await own.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(spare.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await own.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await own.PostAsJsonAsync($"/api/logistics/shipments/{shipment.Id}/tracking-link", new TrackingLinkIssueRequest(null))).StatusCode);
        Assert.Equal(0, (await PageAsync(own, Links)).TotalCount);

        // İzinli yazmalar: varış ve not, masraf, teslim ve dosyaları.
        await factory.ScalarAsync<int>(s.TenantId, "UPDATE [logistics].[Trips] SET [Status] = N'inProgress' WHERE [Id] = @id; SELECT @@ROWCOUNT;", ("@id", trip.Id));
        var arrived = await PutAsync(own, Stops, stop, new JsonObject
        {
            ["arrivedAt"] = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O", CultureInfo.InvariantCulture), ["notes"] = "Vardım",
        });
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(own, "logistics.trip-stop", arrived.Id)).StatusCode);
        var expense = await PostAsync(own, Expenses, Expense(trip.Id));
        expense = await PutAsync(own, Expenses, expense, new JsonObject { ["description"] = "Düzeltildi" });
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(own, "logistics.trip-expense", expense.Id)).StatusCode);

        shipment = await ActAsync(manager, "shipments", shipment, "startLoading");
        shipment = await ActAsync(manager, "shipments", shipment, "depart");
        var delivered = await own.PostAsJsonAsync($"/api/logistics/shipments/{shipment.Id}/delivery",
            new RecordDeliveryRequest(shipment.Version, "delivered", "Ali Yılmaz", false, false, null, null));
        Assert.True(delivered.StatusCode == HttpStatusCode.OK, await delivered.Content.ReadAsStringAsync());
        var delivery = (await delivered.Content.ReadFromJsonAsync<DeliveryResponse>())!;
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(own, "logistics.delivery-proof", delivery.Proof.Id)).StatusCode);
        Assert.Equal(1, (await PageAsync(own, Proofs)).TotalCount);
    }

    [Fact]
    public async Task A_team_lead_sees_a_members_driven_trip_and_removing_the_link_ends_access()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        var driver = await DriverAsync(admin, "Üye", s.Mate.Id);
        var chain = await ChainAsync(manager, s, driver: driver);
        await factory.CreateRoleAsync(s.TenantId, [TripsRead, ShipmentsRead], Scope.Team, s.Own);
        await TeamAsync(admin, s.TenantId, s.Own, s.Mate);
        using var lead = await LoginAsync(s.Own);
        using var member = await LoginAsync(s.Mate);

        Assert.Equal(chain.Trip.Id, Assert.Single((await PageAsync(lead, Trips)).Items).Id);

        // Sevkiyat seferden çıkınca sevkiyat görünmez olur.
        var removed = await manager.DeleteAsync($"/api/logistics/trips/{chain.Trip.Id}/shipments/{chain.Shipment.Id}");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"{Shipments}/{chain.Shipment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync($"{Trips}/{chain.Trip.Id}")).StatusCode);

        // Sürücü seferden alınınca sefer de görünmez olur.
        await PutAsync(manager, Trips, await GetAsync(manager, $"{Trips}/{chain.Trip.Id}"), new JsonObject { ["driverId"] = null });
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"{Trips}/{chain.Trip.Id}")).StatusCode);
        Assert.Equal(0, (await PageAsync(lead, Trips)).TotalCount);
    }

    [Fact]
    public async Task Dashboard_summary_and_profitability_match_the_lists_of_the_same_user()
    {
        var s = await SetUpAsync();
        await factory.CreateRoleAsync(s.TenantId, [.. AllPermissions, FreightRead], Scope.All, s.Manager);
        await factory.CreateRoleAsync(s.TenantId, [.. AllPermissions, FreightRead], Scope.Own, s.Own, s.Mate);
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var driver = await DriverAsync(admin, "Sürücü", s.Mate.Id);
        var chains = new[]
        {
            await ChainAsync(manager, s), await ChainAsync(own, s, approver: manager), await ChainAsync(manager, s, driver: driver),
        };
        foreach (var chain in chains)
        {
            var shipment = await ActAsync(manager, "shipments", await GetAsync(manager, $"{Shipments}/{chain.Shipment.Id}"), "startLoading");
            shipment = await ActAsync(manager, "shipments", shipment, "depart");
            var delivered = await manager.PostAsJsonAsync($"/api/logistics/shipments/{shipment.Id}/delivery",
                new RecordDeliveryRequest(shipment.Version, "delivered", "Ali Yılmaz", false, false, null, null));
            Assert.True(delivered.StatusCode == HttpStatusCode.OK, await delivered.Content.ReadAsStringAsync());
            await factory.ScalarAsync<int>(s.TenantId, "UPDATE [logistics].[Trips] SET [Status] = N'completed' WHERE [Id] = @id; SELECT @@ROWCOUNT;",
                ("@id", chain.Trip.Id));
        }

        // Açık kayıtlar: bekleyen talep, onaylanmış sevkiyat ve planlanan sefer.
        foreach (var client in new[] { manager, own })
        {
            await PostAsync(client, Requests, Request(s.CustomerId));
            await PostAsync(client, Trips, Trip());
        }

        await ShipmentAsync(own, manager, s);

        using var driving = await LoginAsync(s.Mate);
        string range = $"from={DateTime.UtcNow.AddDays(-1):yyyy-MM-dd}&to={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}";
        foreach (var (client, completed) in new[] { (own, 1), (driving, 1), (manager, 3) })
        {
            var board = (await client.GetFromJsonAsync<LogisticsDashboardDto>("/api/logistics/dashboard"))!;
            var shipments = await PageAsync(client, Shipments + "?pageSize=100");
            var proofs = await PageAsync(client, Proofs + "?pageSize=100");
            Assert.Equal((await PageAsync(client, Requests + "?status=new")).TotalCount, board.Requests!.Awaiting);
            Assert.Equal((await PageAsync(client, Shipments + "?status=pending,planned,loading,inTransit")).TotalCount, board.Shipments!.ByStatus.Sum(x => x.Count));
            Assert.Equal((await PageAsync(client, Trips + "?status=planning,ready,inProgress")).TotalCount,
                board.Trips!.Planning + board.Trips.Ready + board.Trips.InProgress);
            Assert.Equal(proofs.TotalCount, board.Deliveries!.Delivered + board.Deliveries.Partial + board.Deliveries.Failed);

            var summary = (await client.GetFromJsonAsync<CustomerShipmentSummaryDto>($"/api/logistics/customers/{s.CustomerId}/summary"))!;
            Assert.Equal(shipments.TotalCount, summary.Total);
            Assert.Equal(board.Shipments.ByStatus.Sum(x => x.Count), summary.Open);
            Assert.Equal(proofs.TotalCount, summary.Delivery?.Delivered ?? 0);

            var trips = await PageAsync(client, Trips + "?status=completed");
            var report = (await client.GetFromJsonAsync<TripProfitabilityDto>($"/api/logistics/profitability/trips?{range}"))!;
            Assert.Equal(completed, report.TotalCount);
            Assert.Equal(trips.Items.Select(i => i.Id).Order(), report.Items.Select(i => i.TripId).Order());
            string csv = await client.GetStringAsync($"/api/logistics/profitability/trips/export?{range}");
            Assert.Equal(completed + 1, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        }

        Assert.Equal(1, (await own.GetFromJsonAsync<LogisticsDashboardDto>("/api/logistics/dashboard"))!.Requests!.Awaiting);
        Assert.Equal(2, (await manager.GetFromJsonAsync<LogisticsDashboardDto>("/api/logistics/dashboard"))!.Requests!.Awaiting);
    }

    [Fact]
    public async Task A_driver_learns_nothing_about_the_tracking_link()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var driver = await DriverAsync(admin, "Sürücü", s.Own.Id);
        var chain = await ChainAsync(manager, s, driver: driver);
        string url = $"/api/logistics/shipments/{chain.Shipment.Id}/tracking-link";

        // Bağlantı yokken de varken de yanıt ve yazma sonucu aynıdır.
        Assert.Equal(HttpStatusCode.Forbidden, (await own.DeleteAsync(url)).StatusCode);
        var issued = await manager.PostAsJsonAsync(url, new TrackingLinkIssueRequest("musteri@example.com"));
        Assert.True(issued.IsSuccessStatusCode, await issued.Content.ReadAsStringAsync());

        Assert.True((await manager.GetFromJsonAsync<TrackingLinkStatusDto>(url))!.Active);
        var status = (await own.GetFromJsonAsync<TrackingLinkStatusDto>(url))!;
        Assert.False(status.Active);
        Assert.False(status.NotifyEnabled);
        Assert.Null(status.NotifyEmail);
        Assert.Null(status.CreatedAt);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PutAsJsonAsync($"{url}/notify", new TrackingNotifyRequest(null))).StatusCode);
    }

    [Fact]
    public async Task A_driver_resubmits_a_rejected_expense_but_cannot_decide_or_transfer_it()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var driver = await DriverAsync(admin, "Sürücü", s.Own.Id);
        var chain = await ChainAsync(manager, s, driver: driver);
        var rejected = await ActAsync(manager, "expenses", chain.Expense, "reject");
        string url = $"/api/logistics/expenses/{rejected.Id}";

        Assert.Equal("resubmit", Assert.Single((await own.GetFromJsonAsync<List<LogisticsActionDto>>($"{url}/actions"))!).Action);
        var pending = await ActAsync(own, "expenses", rejected, "resubmit");
        Assert.Equal("pending", pending.Values["status"]!.GetValue<string>());

        foreach (string action in new[] { "approve", "reject" })
        {
            Assert.Equal(HttpStatusCode.Forbidden,
                (await own.PostAsJsonAsync($"{url}/actions", new RunLogisticsActionRequest(action, pending.Version, "x"))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden,
            (await own.PostAsJsonAsync($"{url}/transfer", new TransferExpenseRequest(chain.Trip.Id, pending.Version, "x"))).StatusCode);
    }

    [Fact]
    public async Task Expense_transfer_needs_an_owned_target_and_proofs_stay_hidden_from_others()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var chain = await ChainAsync(own, s, approver: manager);
        await ActAsync(own, "trips", chain.Trip, "cancel");
        var values = Trip();
        values["driverId"] = (await DriverAsync(admin, "Sürücü", s.Own.Id)).ToString();
        var driven = await PostAsync(manager, Trips, values);

        // Hedef sefer sürücü olarak okunur ama sorumlusu başkasıdır.
        Assert.Equal(HttpStatusCode.OK, (await own.GetAsync($"{Trips}/{driven.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.PostAsJsonAsync($"/api/logistics/expenses/{chain.Expense.Id}/transfer",
            new TransferExpenseRequest(driven.Id, chain.Expense.Version, "Aktar"))).StatusCode);

        var theirs = await ChainAsync(manager, s);
        var shipment = await ActAsync(manager, "shipments", theirs.Shipment, "startLoading");
        shipment = await ActAsync(manager, "shipments", shipment, "depart");
        var delivered = await manager.PostAsJsonAsync($"/api/logistics/shipments/{shipment.Id}/delivery",
            new RecordDeliveryRequest(shipment.Version, "delivered", "Ali Yılmaz", false, false, null, null));
        Assert.True(delivered.StatusCode == HttpStatusCode.OK, await delivered.Content.ReadAsStringAsync());
        var proof = (await delivered.Content.ReadFromJsonAsync<DeliveryResponse>())!.Proof;
        Assert.Equal(0, (await PageAsync(own, Proofs)).TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Proofs}/{proof.Id}")).StatusCode);
    }

    [Fact]
    public async Task Open_logistics_work_of_a_leaver_is_handed_over_including_an_in_transit_shipment()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var mate = await LoginAsync(s.Mate);

        var scopeTypes = (await admin.GetFromJsonAsync<List<RoleScopeTypeDto>>("/api/roles/scope-types"))!;
        Assert.Superset(
            new HashSet<string> { "logistics.transport-request", "logistics.shipment", "logistics.trip" },
            scopeTypes.Select(t => t.EntityKey).ToHashSet());

        var chain = await ChainAsync(mate, s, approver: manager);
        var shipment = await ActAsync(mate, "shipments", chain.Shipment, "startLoading");
        shipment = await ActAsync(mate, "shipments", shipment, "depart");
        var open = await PostAsync(mate, Requests, Request(s.CustomerId));

        Guid leaver = await factory.GetMembershipIdAsync(s.Mate.Id, s.TenantId);
        Guid receiver = await factory.GetMembershipIdAsync(s.Own.Id, s.TenantId);
        var owned = (await admin.GetFromJsonAsync<List<OwnedRecordsDto>>($"/api/users/{leaver}/owned-records"))!;
        foreach (string label in new[] { "açık taşıma talebi", "açık sevkiyat", "açık sefer" })
        {
            Assert.Equal(1, owned.Single(o => o.Label == label).Count);
        }

        var disabled = await admin.PostAsJsonAsync($"/api/users/{leaver}/disable", new DisableUserRequest(receiver));
        Assert.True(disabled.StatusCode == HttpStatusCode.NoContent, await disabled.Content.ReadAsStringAsync());

        var moved = await GetAsync(manager, $"{Shipments}/{shipment.Id}");
        Assert.Equal(s.Own.Id, Owner(moved));
        Assert.Equal("inTransit", moved.Values["status"]!.GetValue<string>());
        Assert.Equal(s.Own.Id, Owner(await GetAsync(manager, $"{Requests}/{open.Id}")));
        Assert.Equal(s.Own.Id, Owner(await GetAsync(manager, $"{Trips}/{chain.Trip.Id}")));
        // Kapanmış (onaylanmış) talep eski sorumlusunda kalır.
        Assert.Equal(s.Mate.Id, Owner(await GetAsync(manager, $"{Requests}/{chain.Request.Id}")));
    }

    [Fact]
    public async Task Another_tenants_all_scope_user_reaches_none_of_the_records()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        var chain = await ChainAsync(managerA, a);
        await factory.ScalarAsync<int>(a.TenantId, "UPDATE [logistics].[Trips] SET [Status] = N'completed' WHERE [Id] = @id; SELECT @@ROWCOUNT;", ("@id", chain.Trip.Id));
        await factory.CreateRoleAsync(b.TenantId, [.. AllPermissions, FreightRead], Scope.All, b.Manager);
        using var managerB = await LoginAsync(b.Manager);

        foreach (var (url, kind, record) in new[]
        {
            (Requests, "requests", chain.Request), (Shipments, "shipments", chain.Shipment), (Trips, "trips", chain.Trip),
        })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await managerB.GetAsync($"{url}/{record.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await managerB.PutAsJsonAsync($"{url}/{record.Id}",
                new RecordWriteRequest(new JsonObject { ["ownerId"] = b.Manager.Id.ToString() }, record.Version))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await managerB.GetAsync($"/api/logistics/{kind}/{record.Id}/actions")).StatusCode);
            Assert.Equal(0, (await PageAsync(managerB, url)).TotalCount);
        }

        var board = (await managerB.GetFromJsonAsync<LogisticsDashboardDto>("/api/logistics/dashboard"))!;
        Assert.Equal(0, board.Requests!.Awaiting);
        Assert.Equal(0, board.Shipments!.ByStatus.Sum(x => x.Count));
        Assert.Equal(0, board.Trips!.Planning + board.Trips.Ready + board.Trips.InProgress);
        string range = $"from={DateTime.UtcNow.AddDays(-1):yyyy-MM-dd}&to={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}";
        var report = (await managerB.GetFromJsonAsync<TripProfitabilityDto>($"/api/logistics/profitability/trips?{range}"))!;
        Assert.Equal(0, report.TotalCount);
        Assert.Empty(report.Items);

        // A'nın kullanıcısı B'nin kaydına sorumlu yapılamaz: yeni kayıtta da güncellemede de alan hatası.
        var values = Trip();
        values["ownerId"] = a.Manager.Id.ToString();
        Assert.Contains("ownerId", (await ValidationAsync(await managerB.PostAsJsonAsync(Trips, new RecordWriteRequest(values)))).Errors.Keys);
        var own = await PostAsync(managerB, Trips, Trip());
        Assert.Contains("ownerId", (await ValidationAsync(await managerB.PutAsJsonAsync($"{Trips}/{own.Id}",
            new RecordWriteRequest(new JsonObject { ["ownerId"] = a.Manager.Id.ToString() }, own.Version)))).Errors.Keys);
        Assert.Equal(b.Manager.Id, Owner(await GetAsync(managerB, $"{Trips}/{own.Id}")));
    }

    [Fact]
    public async Task A_driver_who_owns_the_shipment_cannot_move_it_on_a_driven_trip_or_change_its_crew()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var driver = await DriverAsync(admin, "Sürücü", s.Own.Id);
        var other = await DriverAsync(admin, "Öbür", null);
        var values = Trip();
        values["driverId"] = driver.ToString();
        var trip = await PostAsync(manager, Trips, values);
        var mine = await ShipmentAsync(own, manager, s);
        Assert.Equal(s.Own.Id, Owner(mine));

        // Atama: sevkiyat kendisinin, sefer yalnız sürdüğü.
        var assign = await own.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(mine.Id));
        Assert.True(assign.StatusCode == HttpStatusCode.Forbidden, $"ata: {(int)assign.StatusCode} {await assign.Content.ReadAsStringAsync()}");
        Assert.Null((await GetAsync(manager, $"{Shipments}/{mine.Id}")).Values["tripId"]);
        Assert.Equal(0, (await PageAsync(manager, Stops)).TotalCount);

        // Çıkarma: sorumlunun atadığı kendi sevkiyatını da seferden çıkaramaz.
        var assigned = await manager.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(mine.Id));
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var unassign = await own.DeleteAsync($"/api/logistics/trips/{trip.Id}/shipments/{mine.Id}");
        Assert.True(unassign.StatusCode == HttpStatusCode.Forbidden, $"çıkar: {(int)unassign.StatusCode} {await unassign.Content.ReadAsStringAsync()}");
        Assert.Equal(trip.Id.ToString(), (await GetAsync(manager, $"{Shipments}/{mine.Id}")).Values["tripId"]!.GetValue<string>());
        Assert.Equal(2, (await PageAsync(manager, Stops)).TotalCount);

        var current = await GetAsync(manager, $"{Trips}/{trip.Id}");
        foreach (var change in new[]
        {
            new JsonObject { ["driverId"] = other.ToString() }, new JsonObject { ["driverId"] = null },
            new JsonObject { ["coDriverId"] = other.ToString() }, new JsonObject { ["ownerId"] = s.Own.Id.ToString() },
        })
        {
            var response = await own.PutAsJsonAsync($"{Trips}/{trip.Id}", new RecordWriteRequest(change, current.Version));
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{change.ToJsonString()}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }

        var after = await GetAsync(manager, $"{Trips}/{trip.Id}");
        Assert.Equal(driver.ToString(), after.Values["driverId"]!.GetValue<string>());
        Assert.Null(after.Values["coDriverId"]);
        Assert.Equal(s.Manager.Id, Owner(after));
    }

    [Fact]
    public async Task A_driver_cannot_move_an_approved_expense_back_to_pending()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var driver = await DriverAsync(admin, "Sürücü", s.Own.Id);
        var chain = await ChainAsync(manager, s, driver: driver);
        var approved = await ActAsync(manager, "expenses", chain.Expense, "approve");
        string url = $"/api/logistics/expenses/{approved.Id}";

        Assert.DoesNotContain((await own.GetFromJsonAsync<List<LogisticsActionDto>>($"{url}/actions"))!, x => x.Allowed);
        var resubmit = await own.PostAsJsonAsync($"{url}/actions", new RunLogisticsActionRequest("resubmit", approved.Version, "x"));
        Assert.True(resubmit.StatusCode == HttpStatusCode.Conflict, $"{(int)resubmit.StatusCode} {await resubmit.Content.ReadAsStringAsync()}");
        foreach (var change in new[] { new JsonObject { ["status"] = "pending" }, new JsonObject { ["description"] = "x" } })
        {
            var response = await own.PutAsJsonAsync($"{Expenses}/{approved.Id}", new RecordWriteRequest(change, approved.Version));
            Assert.False(response.IsSuccessStatusCode, $"{change.ToJsonString()}: {(int)response.StatusCode}");
        }

        foreach (string action in new[] { "approve", "reject" })
        {
            Assert.Equal(HttpStatusCode.Forbidden,
                (await own.PostAsJsonAsync($"{url}/actions", new RunLogisticsActionRequest(action, approved.Version, "x"))).StatusCode);
        }

        Assert.Equal("approved", (await GetAsync(manager, $"{Expenses}/{approved.Id}")).Values["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_driver_cannot_create_a_trip_for_an_owner_outside_the_assign_scope()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var values = Trip();
        values["driverId"] = (await DriverAsync(admin, "Sürücü", s.Own.Id)).ToString();
        values["ownerId"] = s.Mate.Id.ToString();

        var response = await own.PostAsJsonAsync(Trips, new RecordWriteRequest(values));

        Assert.Contains("ownerId", (await ValidationAsync(response)).Errors.Keys);
        Assert.Equal(0, (await PageAsync(manager, Trips)).TotalCount);
    }

    [Fact]
    public async Task A_new_custom_value_sent_with_the_owner_keeps_a_locked_record_locked()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        var keys = new Dictionary<string, string>();
        foreach (string entity in new[] { "logistics.transport-request", "logistics.shipment", "logistics.trip" })
        {
            var created = await admin.PostAsJsonAsync("/api/customization/fields", new SaveCustomFieldRequest(entity, "Kapanış notu", CustomFieldType.Text));
            Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            keys[entity] = (await created.Content.ReadFromJsonAsync<CustomFieldDto>())!.Key;
        }

        var chain = await ChainAsync(manager, s);
        var request = await GetAsync(manager, $"{Requests}/{chain.Request.Id}");
        var trip = await ActAsync(manager, "trips", chain.Trip, "cancel");
        var shipment = await ActAsync(manager, "shipments", await GetAsync(manager, $"{Shipments}/{chain.Shipment.Id}"), "cancel");

        foreach (var (url, record) in new[] { (Requests, request), (Shipments, shipment), (Trips, trip) })
        {
            string key = keys[url[(url.LastIndexOf('/') + 1)..]];
            var mixed = new JsonObject { ["ownerId"] = s.Mate.Id.ToString(), ["custom"] = new JsonObject { [key] = "Sızdı" } };
            var response = await manager.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(mixed, record.Version));
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            var kept = await GetAsync(manager, $"{url}/{record.Id}");
            Assert.Equal(s.Manager.Id, Owner(kept));
            Assert.DoesNotContain("Sızdı", kept.Values["custom"]?.ToJsonString() ?? string.Empty);

            Assert.Equal(s.Mate.Id, Owner(await PutAsync(manager, url, kept, new JsonObject { ["ownerId"] = s.Mate.Id.ToString() })));
        }
    }

    // --- yardımcılar ---

    private sealed record Setup(Guid TenantId, Guid CustomerId, ModulixUser Admin, ModulixUser Manager, ModulixUser Own, ModulixUser Mate, ModulixUser Outsider);

    private sealed record Chain(RecordResponse Request, RecordResponse Shipment, RecordResponse Trip, RecordResponse Expense);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true); // müşteri firmayı kayıt ucundan açmak için
        var admin = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var own = await factory.CreateUserAsync(tenant);
        var mate = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id, AllPermissions, Scope.All, manager);
        await factory.CreateRoleAsync(tenant.Id, AllPermissions, Scope.Own, own, mate);

        using var adminClient = await LoginAsync(admin);
        var customer = await PostAsync(adminClient, "/api/records/core.party",
            new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        return new Setup(tenant.Id, customer.Id, admin, manager, own, mate, outsider);
    }

    private async Task ScopedRoleAsync(Setup s, ModulixUser user, Scope read, (RecordScopeOperation Operation, Scope Scope) cell)
    {
        var role = await factory.CreateRoleAsync(s.TenantId, AllPermissions, read, user);
        using var scope = factory.OpenScope(s.TenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        foreach (string entity in new[] { "logistics.transport-request", "logistics.shipment", "logistics.trip" })
        {
            db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(role.Id, entity, cell.Operation, cell.Scope));
        }

        await db.SaveChangesAsync();
    }

    private async Task TeamAsync(HttpClient admin, Guid tenantId, params ModulixUser[] users)
    {
        var created = await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Operasyon ekibi", null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var team = (await created.Content.ReadFromJsonAsync<TeamDetailDto>())!;
        var members = new List<Guid>();
        foreach (var user in users)
        {
            members.Add(await factory.GetMembershipIdAsync(user.Id, tenantId));
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([.. members]))).StatusCode);
    }

    /// <summary>Talep → onay (sevkiyat) → sefer (sevkiyat atanmış) → bekleyen masraf; hepsi <paramref name="client"/> adına.</summary>
    private async Task<Chain> ChainAsync(HttpClient client, Setup s, HttpClient? approver = null, Guid? driver = null, Guid? coDriver = null)
    {
        var request = await PostAsync(client, Requests, Request(s.CustomerId));
        var shipment = await ApproveAsync(approver ?? client, request);
        var values = Trip();
        if (driver is { } first)
        {
            values["driverId"] = first.ToString();
        }

        if (coDriver is { } second)
        {
            values["coDriverId"] = second.ToString();
        }

        var trip = await PostAsync(client, Trips, values);
        var assigned = await client.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(shipment.Id));
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        shipment = (await assigned.Content.ReadFromJsonAsync<RecordResponse>())!;
        var expense = await PostAsync(client, Expenses, Expense(trip.Id));
        return new Chain(request, shipment, await GetAsync(client, $"{Trips}/{trip.Id}"), expense);
    }

    private async Task<RecordResponse> ShipmentAsync(HttpClient client, HttpClient approver, Setup s) =>
        await ApproveAsync(approver, await PostAsync(client, Requests, Request(s.CustomerId)));

    private static async Task<Guid> DriverAsync(HttpClient admin, string name, Guid? user)
    {
        var person = await PostAsync(admin, "/api/records/core.person", new JsonObject { ["firstName"] = name, ["lastName"] = "Sürücü" });
        var values = new JsonObject { ["personId"] = person.Id.ToString() };
        if (user is { } id)
        {
            values["userId"] = id.ToString();
        }

        return (await PostAsync(admin, Drivers, values)).Id;
    }

    private static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static JsonObject Request(Guid customer) => new()
    {
        ["customerPartyId"] = customer.ToString(), ["pickupCity"] = "Ankara", ["deliveryCity"] = "İzmir", ["pickupDate"] = Today, ["cargoDescription"] = "24 palet",
    };

    private static JsonObject Trip() => new() { ["plannedStart"] = Today };

    private static JsonObject Stop(Guid trip) => new() { ["tripId"] = trip.ToString(), ["stopType"] = "loading", ["city"] = "Konya" };

    private static JsonObject Expense(Guid trip) => new()
    {
        ["tripId"] = trip.ToString(), ["kindKey"] = "Toll", ["description"] = "Köprü", ["expenseDate"] = Today, ["amount"] = 100, ["currency"] = "TRY",
    };

    private static Guid? Owner(RecordResponse record) => record.Values["ownerId"] is { } node ? Guid.Parse(node.GetValue<string>()) : null;

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string entityKey, Guid recordId)
    {
        var file = new ByteArrayContent([.. Encoding.ASCII.GetBytes("%PDF-1.4\n" + Guid.NewGuid())]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var form = new MultipartFormDataContent
        {
            { new StringContent(entityKey), "entityKey" },
            { new StringContent(recordId.ToString()), "recordId" },
            { file, "file", "belge.pdf" },
        };
        return client.PostAsync("/api/files", form);
    }

    private static async Task<RecordResponse> ApproveAsync(HttpClient client, RecordResponse request)
    {
        var approved = await ActAsync(client, "requests", request, "approve");
        return await GetAsync(client, $"{Shipments}/{approved.Values["shipmentId"]!.GetValue<string>()}");
    }

    private static async Task<RecordResponse> ActAsync(HttpClient client, string kind, RecordResponse record, string action)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/{kind}/{record.Id}/actions", new RunLogisticsActionRequest(action, record.Version, "Test"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordPageResponse> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordPageResponse>())!;
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<RecordResponse> PutAsync(HttpClient client, string url, RecordResponse record, JsonObject values)
    {
        var response = await client.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(values, record.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
