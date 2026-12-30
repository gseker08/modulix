using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Tenancy;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Lookups;
using Modulix.Shared.Records;
using Modulix.Shared.Warehouse;
using static Modulix.Modules.Warehouse.WarehouseModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Rampa randevusu: durum akışı, çakışma sınırları ve eşzamanlılık, genel kayıt uçlarıyla yazmanın reddi, görünümler ve arama, tenant
/// izolasyonu, yetki, salt okunur lisans ve firma bağı. Zamanlar firmanın saat diliminde (Europe/Istanbul) kurulur.
/// </summary>
public class WarehouseDockAppointmentTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Facilities = "/api/records/warehouse.facility";
    private const string Docks = "/api/records/warehouse.dock";
    private const string Records = "/api/records/warehouse.dock-appointment";
    private const string Appointments = "/api/warehouse/dock-appointments";

    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    [Fact]
    public async Task Appointment_goes_through_all_steps_and_the_server_writes_the_moments()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        Site site = await SiteAsync(admin, "AKS");

        RecordResponse created = await CreateAsync(admin, Values(site, At(0, 0), 60));
        Assert.Equal("planned", Text(created, "status"));
        Assert.Equal(At(0, 1).ToUniversalTime(), created.Values["endsAt"]!.GetValue<DateTimeOffset>());

        // Plaka olmadan kapıya alınamaz; plaka aynı istekte girilebilir.
        ValidationProblemDetails noPlate = await ValidationProblemAsync(await StepAsync(admin, created, "check-in"));
        Assert.True(noPlate.Errors.ContainsKey("plate"));
        RecordResponse atGate = await OkAsync(await StepAsync(admin, created, "check-in", plate: "34 abc 123", driver: "Ali Şoför"));
        Assert.Equal("at-gate", Text(atGate, "status"));
        Assert.Equal("34 ABC 123", Text(atGate, "plate"));
        Assert.NotNull(atGate.Values["arrivedAt"]);

        RecordResponse atDock = await OkAsync(await StepAsync(admin, atGate, "dock"));
        RecordResponse completed = await OkAsync(await StepAsync(admin, atDock, "complete"));
        Assert.Equal("completed", Text(completed, "status"));
        Assert.NotNull(completed.Values["dockedAt"]);
        Assert.NotNull(completed.Values["completedAt"]);

        AuditPageResponse history = (await admin.GetFromJsonAsync<AuditPageResponse>($"{Records}/{created.Id}/history"))!;
        Assert.Equal(3, history.Items.Count(h => h.Changes.Any(c => c.Field == "status") && h.Action == AuditOperation.Updated));
        Assert.Contains(history.Items, h => h.Action == AuditOperation.Created);

        // Sonuçlanmış randevu salt okunurdur ve geri dönülemez.
        Assert.Equal(HttpStatusCode.Conflict, (await UpdateAsync(admin, completed, new JsonObject { ["note"] = "sonradan" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await StepAsync(admin, completed, "cancel")).StatusCode);
    }

    [Fact]
    public async Task Overlapping_intervals_are_rejected_on_the_same_dock_only()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        Site site = await SiteAsync(admin, "CAK");
        Guid otherDock = (await DockAsync(admin, site.FacilityId, "R2")).Id;

        RecordResponse first = await CreateAsync(admin, Values(site, At(1, 10), 60));
        await CreateAsync(admin, Values(site, At(1, 11), 60));
        await CreateAsync(admin, Values(site, At(1, 9), 60));

        foreach ((DateTimeOffset start, int minutes) in new[] { (At(1, 10, 59), 30), (At(1, 9, 30), 120), (At(1, 10, 15), 15), (At(1, 9, 30), 31) })
        {
            ValidationProblemDetails overlap = await ValidationProblemAsync(await PostAsync(admin, Values(site, start, minutes)));
            Assert.Equal(["Bu rampada seçilen saat aralığında başka bir randevu var."], overlap.Errors["startsAt"]);
        }

        JsonObject onOtherDock = Values(site, At(1, 10), 60);
        onOtherDock["dockId"] = otherDock.ToString();
        RecordResponse second = await CreateAsync(admin, onOtherDock);

        // Kendisiyle çakışmaz; dolu rampaya taşınamaz.
        await OkAsync(await UpdateAsync(admin, first, new JsonObject { ["durationMinutes"] = 45 }));
        ValidationProblemDetails moved = await ValidationProblemAsync(
            await UpdateAsync(admin, second, new JsonObject { ["dockId"] = site.DockId.ToString() }));
        Assert.True(moved.Errors.ContainsKey("startsAt"));
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("no-show")]
    [InlineData("complete")]
    public async Task Closed_appointments_release_their_interval(string outcome)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        Site site = await SiteAsync(admin, "BOS");
        RecordResponse appointment = await CreateAsync(admin, Values(site, At(0, 0), 60));
        await ValidationProblemAsync(await PostAsync(admin, Values(site, At(0, 0), 60)));

        if (outcome == "complete")
        {
            appointment = await OkAsync(await StepAsync(admin, appointment, "check-in", plate: "06 AA 001"));
            appointment = await OkAsync(await StepAsync(admin, appointment, "dock"));
        }

        await OkAsync(await StepAsync(admin, appointment, outcome));
        await CreateAsync(admin, Values(site, At(0, 0), 60));
    }

    [Fact]
    public async Task Concurrent_overlapping_creations_let_exactly_one_through()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient writer = await LoginAsync(s.Writer);
        Site site = await SiteAsync(admin, "YAR");

        for (int day = 1; day <= 4; day++)
        {
            HttpResponseMessage[] responses = await Task.WhenAll(
                PostAsync(admin, Values(site, At(day, 10), 60)),
                PostAsync(writer, Values(site, At(day, 10, 30), 60)));

            Assert.Equal(
                [HttpStatusCode.Created, HttpStatusCode.UnprocessableEntity],
                responses.Select(r => r.StatusCode).Order());
        }
    }

    [Fact]
    public async Task Invalid_values_are_field_errors()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        Site site = await SiteAsync(admin, "HAT");
        Site other = await SiteAsync(admin, "DIG");

        async Task ExpectAsync(string field, Action<JsonObject> change)
        {
            JsonObject values = Values(site, At(1, 10), 60);
            change(values);
            ValidationProblemDetails problem = await ValidationProblemAsync(await PostAsync(admin, values));
            Assert.True(problem.Errors.ContainsKey(field), $"{field}: {string.Join(", ", problem.Errors.Keys)}");
        }

        await ExpectAsync("direction", v => v.Remove("direction"));
        await ExpectAsync("direction", v => v["direction"] = "yukari");
        await ExpectAsync("dockId", v => v["dockId"] = other.DockId.ToString());
        await ExpectAsync("dockId", v => v["dockId"] = Guid.NewGuid().ToString());
        await ExpectAsync("partyId", v => v["partyId"] = Guid.NewGuid().ToString());
        await ExpectAsync("startsAt", v => v["startsAt"] = At(-1, 23, 55).ToString("O"));
        await ExpectAsync("startsAt", v => v["startsAt"] = "yarın");
        await ExpectAsync("durationMinutes", v => v["durationMinutes"] = 0);
        await ExpectAsync("durationMinutes", v => v["durationMinutes"] = 1441);
        await ExpectAsync("palletCount", v => v["palletCount"] = -1);

        RecordResponse dock = (await admin.GetFromJsonAsync<RecordResponse>($"{Docks}/{site.DockId}"))!;
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Docks}/{dock.Id}",
            new RecordWriteRequest(new JsonObject { ["isActive"] = false }, dock.Version))).StatusCode);
        await ExpectAsync("dockId", _ => { });

        RecordResponse facility = (await admin.GetFromJsonAsync<RecordResponse>($"{Facilities}/{site.FacilityId}"))!;
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Facilities}/{facility.Id}",
            new RecordWriteRequest(new JsonObject { ["isActive"] = false }, facility.Version))).StatusCode);
        await ExpectAsync("facilityId", _ => { });
    }

    [Fact]
    public async Task Status_rules_locked_fields_and_dock_protection_are_enforced()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        Site site = await SiteAsync(admin, "DUR");

        RecordResponse first = await CreateAsync(admin, Values(site, At(0, 0), 60));
        RecordResponse second = await CreateAsync(admin, Values(site, At(0, 1), 60));
        RecordResponse future = await CreateAsync(admin, Values(site, At(2, 10), 60));

        // Atlama yok; başlamamış randevu gelmedi olamaz; sürüm zorunlu ve bayat sürüm reddedilir.
        Assert.Equal(HttpStatusCode.Conflict, (await StepAsync(admin, first, "dock")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await StepAsync(admin, first, "complete")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await StepAsync(admin, future, "no-show")).StatusCode);
        await ValidationProblemAsync(await admin.PostAsJsonAsync($"{Appointments}/{first.Id}/cancel", new DockAppointmentActionRequest()));
        await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Appointments}/{first.Id}", new RecordWriteRequest(new JsonObject { ["note"] = "x" })));

        RecordResponse firstAtGate = await OkAsync(await StepAsync(admin, first, "check-in", plate: "34 A 1"));
        Assert.Equal(HttpStatusCode.Conflict, (await StepAsync(admin, first, "cancel")).StatusCode);

        // Kapıda: yön, tesis ve başlangıç kilitli; plaka silinemez.
        ValidationProblemDetails gateLocked = await ValidationProblemAsync(
            await UpdateAsync(admin, firstAtGate, new JsonObject { ["direction"] = "outbound", ["startsAt"] = At(3, 10).ToString("O") }));
        Assert.True(gateLocked.Errors.ContainsKey("direction"));
        Assert.True(gateLocked.Errors.ContainsKey("startsAt"));
        await ValidationProblemAsync(await UpdateAsync(admin, firstAtGate, new JsonObject { ["plate"] = null }));

        RecordResponse firstAtDock = await OkAsync(await StepAsync(admin, firstAtGate, "dock"));
        RecordResponse secondAtGate = await OkAsync(await StepAsync(admin, second, "check-in", plate: "34 B 2"));
        Assert.Equal(HttpStatusCode.Conflict, (await StepAsync(admin, secondAtGate, "dock")).StatusCode);

        ValidationProblemDetails dockLocked = await ValidationProblemAsync(
            await UpdateAsync(admin, firstAtDock, new JsonObject { ["durationMinutes"] = 30 }));
        Assert.True(dockLocked.Errors.ContainsKey("durationMinutes"));

        // Genel güncelleme durumu ve anları değiştiremez.
        RecordResponse noted = await OkAsync(await UpdateAsync(admin, firstAtDock, new JsonObject
        {
            ["note"] = "palet sayıldı", ["status"] = "completed", ["completedAt"] = At(0, 1).ToString("O"), ["arrivedAt"] = null,
        }));
        Assert.Equal("at-dock", Text(noted, "status"));
        Assert.Null(noted.Values["completedAt"]);
        Assert.NotNull(noted.Values["arrivedAt"]);
        Assert.Equal(HttpStatusCode.Conflict, (await UpdateAsync(admin, firstAtDock, new JsonObject { ["note"] = "bayat" })).StatusCode);

        // Açık randevusu olan rampa pasifleştirilemez; randevusu olan rampa silinemez.
        RecordResponse dock = (await admin.GetFromJsonAsync<RecordResponse>($"{Docks}/{site.DockId}"))!;
        await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Docks}/{dock.Id}",
            new RecordWriteRequest(new JsonObject { ["isActive"] = false }, dock.Version)));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Docks}/{dock.Id}?version={dock.Version}")).StatusCode);
    }

    [Fact]
    public async Task Generic_record_endpoints_cannot_write_appointments()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        Site site = await SiteAsync(admin, "GNL");
        RecordResponse existing = await CreateAsync(admin, Values(site, At(1, 10), 60));

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(Records, new RecordWriteRequest(Values(site, At(2, 10), 60)))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"{Records}/{existing.Id}",
            new RecordWriteRequest(new JsonObject { ["note"] = "genel" }, existing.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Records}/{existing.Id}?version={existing.Version}")).StatusCode);

        RecordPageResponse all = (await admin.GetFromJsonAsync<RecordPageResponse>($"{Records}?view=all"))!;
        RecordResponse only = Assert.Single(all.Items);
        Assert.Equal(existing.Version, only.Version);
    }

    [Fact]
    public async Task Views_queue_search_and_filters_return_the_right_appointments()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        Site site = await SiteAsync(admin, "GOR");
        await factory.SetModuleAsync(s.TenantId, "crm", enabled: true);
        Guid party = await PartyAsync(admin, "Marmara Nakliyat");

        // Saat dilimi sınırı: bugünün 00:00'ı UTC'de dündür ama "bugün" sayılır; yarının 00:00'ı sayılmaz.
        JsonObject values = Values(site, At(0, 0), 30);
        values["plate"] = "34 ABC 123";
        values["driverName"] = "Veli Yılmaz";
        values["partyId"] = party.ToString();
        RecordResponse early = await CreateAsync(admin, values);
        JsonObject lateValues = Values(site, At(0, 23, 30), 30);
        lateValues["reference"] = "IRS-778";
        lateValues["direction"] = "outbound";
        RecordResponse late = await CreateAsync(admin, lateValues);
        RecordResponse tomorrow = await CreateAsync(admin, Values(site, At(1, 0), 30));

        async Task<List<Guid>> ListAsync(string query) =>
            [.. (await admin.GetFromJsonAsync<RecordPageResponse>($"{Records}?{query}"))!.Items.Select(i => i.Id)];

        Assert.Equal([early.Id, late.Id], await ListAsync("view=today"));
        Assert.Contains(tomorrow.Id, await ListAsync("view=upcoming"));
        Assert.DoesNotContain(early.Id, await ListAsync("view=upcoming"));
        Assert.Equal([tomorrow.Id, late.Id, early.Id], await ListAsync("view=all"));
        Assert.Equal([early.Id], await ListAsync("view=all&search=34abc"));
        Assert.Equal([early.Id], await ListAsync($"view=all&search={Uri.EscapeDataString("34 abc 1")}"));
        Assert.Equal([early.Id], await ListAsync($"search={Uri.EscapeDataString("Veli")}"));
        Assert.Equal([early.Id], await ListAsync("search=marmara"));
        Assert.Equal([late.Id], await ListAsync("search=IRS-77"));
        Assert.Equal([late.Id], await ListAsync("direction=outbound"));
        Assert.Equal([early.Id], await ListAsync($"partyId={party}"));
        Assert.Equal(3, (await ListAsync($"dockId={site.DockId}&facilityId={site.FacilityId}&status=planned&sort=-startsAt")).Count);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.GetAsync($"{Records}?view=yok")).StatusCode);

        // Araç sırası varışa göre; rampaya alınan ve iptal edilen düşer.
        RecordResponse second = await OkAsync(await StepAsync(admin, late, "check-in", plate: "06 B 1"));
        RecordResponse first = await OkAsync(await StepAsync(admin, early, "check-in"));
        Assert.Equal([late.Id, early.Id], await ListAsync("view=queue"));
        await OkAsync(await StepAsync(admin, second, "cancel"));
        RecordResponse docked = await OkAsync(await StepAsync(admin, first, "dock"));
        Assert.Empty(await ListAsync("view=queue"));
        await OkAsync(await StepAsync(admin, docked, "complete"));
        Assert.Equal([early.Id], await ListAsync("view=completed"));

        // Rampa seçimi tesise bağlıdır.
        LookupPageDto docks = (await admin.GetFromJsonAsync<LookupPageDto>(
            $"/api/lookups/{WarehouseAccess.AppointmentDockLookup}/search?page=1&parentId={site.FacilityId}"))!;
        Assert.Equal([site.DockId], docks.Items.Select(i => i.Id));
        LookupPageDto none = (await admin.GetFromJsonAsync<LookupPageDto>(
            $"/api/lookups/{WarehouseAccess.AppointmentDockLookup}/search?page=1&parentId={Guid.NewGuid()}"))!;
        Assert.Empty(none.Items);
    }

    [Fact]
    public async Task A_used_company_cannot_be_deleted_and_merge_moves_the_appointment()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        Site site = await SiteAsync(admin, "FRM");
        await factory.SetModuleAsync(s.TenantId, "crm", enabled: true);

        CompanyDto source = await CompanyAsync(admin, "Kaynak Lojistik");
        CompanyDto target = await CompanyAsync(admin, "Hedef Lojistik");
        JsonObject values = Values(site, At(1, 10), 60);
        values["partyId"] = source.PartyId!.Value.ToString();
        RecordResponse appointment = await CreateAsync(admin, values);

        Guid direct = await PartyAsync(admin, "Yalnız Randevu A.Ş.");
        JsonObject directValues = Values(site, At(2, 10), 60);
        directValues["partyId"] = direct.ToString();
        await CreateAsync(admin, directValues);
        RecordResponse party = (await admin.GetFromJsonAsync<RecordResponse>($"/api/records/core.party/{direct}"))!;
        HttpResponseMessage delete = await admin.DeleteAsync($"/api/records/core.party/{direct}?version={party.Version}");
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Contains("rampa randevusu", await delete.Content.ReadAsStringAsync());

        HttpResponseMessage merge = await admin.PostAsJsonAsync($"/api/crm/companies/{target.Id}/merge",
            new MergeRecordsRequest(source.Id, source.Version, target.Version));
        Assert.True(merge.StatusCode == HttpStatusCode.OK, await merge.Content.ReadAsStringAsync());
        RecordResponse moved = (await admin.GetFromJsonAsync<RecordResponse>($"{Records}/{appointment.Id}"))!;
        Assert.Equal(target.PartyId!.Value.ToString(), Text(moved, "partyId"));
        Assert.True(moved.Version > appointment.Version);
    }

    [Fact]
    public async Task Tenants_cannot_see_or_use_each_others_appointments_and_export_and_delete_cover_them()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        Site siteA = await SiteAsync(adminA, "AAA");
        Site siteB = await SiteAsync(adminB, "BBB");
        await factory.SetModuleAsync(a.TenantId, "crm", enabled: true);
        Guid partyA = await PartyAsync(adminA, "A Firması");
        JsonObject values = Values(siteA, At(1, 10), 60);
        values["plate"] = "34 GIZ 01";
        RecordResponse appointment = await CreateAsync(adminA, values);

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Records}/{appointment.Id}")).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>($"{Records}?view=all&search=34GIZ"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await UpdateAsync(adminB, appointment, new JsonObject { ["note"] = "sızıntı" })).StatusCode);
        foreach (string step in new[] { "check-in", "dock", "complete", "cancel", "no-show" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await StepAsync(adminB, appointment, step)).StatusCode);
        }

        // Yabancı tesis, rampa ve firma kimliği reddedilir.
        await ValidationProblemAsync(await PostAsync(adminB, Values(siteA, At(1, 12), 60)));
        JsonObject foreignDock = Values(siteB, At(1, 12), 60);
        foreignDock["dockId"] = siteA.DockId.ToString();
        await ValidationProblemAsync(await PostAsync(adminB, foreignDock));
        JsonObject foreignParty = Values(siteB, At(1, 12), 60);
        foreignParty["partyId"] = partyA.ToString();
        await ValidationProblemAsync(await PostAsync(adminB, foreignParty));

        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            TenantExportResult export = await transfer.ExportAsync(a.TenantId, directory, CancellationToken.None);
            Assert.Contains(export.Tables, t => t is { Schema: "warehouse", Table: "DockAppointments", Rows: 1 });
            Assert.Contains(export.Tables, t => t is { Schema: "warehouse", Table: "Docks", Rows: 1 });

            TenantDeleteResult deleted = await transfer.DeleteAsync(a.TenantId, CancellationToken.None);
            Assert.Contains(deleted.Tables, t => t is { Schema: "warehouse", Table: "DockAppointments" });
            Assert.Contains(deleted.Tables, t => t is { Schema: "warehouse", Table: "Docks" });
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Appointments_need_permission_and_a_writable_license()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient reader = await LoginAsync(s.Reader);
        using HttpClient writer = await LoginAsync(s.Writer);
        using HttpClient dockOnly = await LoginAsync(s.DockOnly);
        Site site = await SiteAsync(admin, "YTK");
        RecordResponse appointment = await CreateAsync(writer, Values(site, At(1, 10), 60));

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Records}/{appointment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dockOnly.GetAsync(Records)).StatusCode);
        await ForbiddenForAsync(reader);
        await ForbiddenForAsync(dockOnly);

        await factory.SetEntitlementEndAsync(s.TenantId, "warehouse", DateTimeOffset.UtcNow.AddDays(-30));
        await ForbiddenForAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{Records}/{appointment.Id}")).StatusCode);

        async Task ForbiddenForAsync(HttpClient client)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(client, Values(site, At(2, 10), 60))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await UpdateAsync(client, appointment, new JsonObject { ["note"] = "x" })).StatusCode);
            foreach (string step in new[] { "check-in", "dock", "complete", "cancel", "no-show" })
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await StepAsync(client, appointment, step)).StatusCode);
            }
        }
    }

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Reader, ModulixUser Writer, ModulixUser DockOnly);

    private sealed record Site(Guid FacilityId, Guid DockId);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "warehouse", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser reader = await factory.CreateUserAsync(tenant);
        ModulixUser writer = await factory.CreateUserAsync(tenant);
        ModulixUser dockOnly = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            IRoleService roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [AppointmentsRead], Scope.All, reader);
        await factory.CreateRoleAsync(tenant.Id, [AppointmentsRead, AppointmentsWrite], Scope.All, writer);
        await factory.CreateRoleAsync(tenant.Id, [DocksRead, DocksWrite], Scope.All, dockOnly);
        return new Setup(tenant.Id, admin, reader, writer, dockOnly);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    /// <summary>Bugünden <paramref name="days"/> gün sonrası, firmanın saat diliminde.</summary>
    private static DateTimeOffset At(int days, int hour, int minute = 0)
    {
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Zone).DateTime);
        DateTime local = today.AddDays(days).ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }

    private static JsonObject Values(Site site, DateTimeOffset start, int minutes) => new()
    {
        ["direction"] = "inbound",
        ["facilityId"] = site.FacilityId.ToString(),
        ["dockId"] = site.DockId.ToString(),
        ["startsAt"] = start.ToString("O"),
        ["durationMinutes"] = minutes,
    };

    private async Task<Site> SiteAsync(HttpClient client, string code)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Facilities, new RecordWriteRequest(new JsonObject { ["code"] = code, ["name"] = code }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        Guid facility = (await response.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
        return new Site(facility, (await DockAsync(client, facility, "R1")).Id);
    }

    private static async Task<RecordResponse> DockAsync(HttpClient client, Guid facility, string code)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Docks, new RecordWriteRequest(new JsonObject
        {
            ["facilityId"] = facility.ToString(), ["code"] = code, ["name"] = code,
        }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<Guid> PartyAsync(HttpClient client, string name)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/records/core.party", new RecordWriteRequest(new JsonObject { ["name"] = name }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
    }

    private static async Task<CompanyDto> CompanyAsync(HttpClient client, string name)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, JsonObject values) =>
        client.PostAsJsonAsync(Appointments, new RecordWriteRequest(values));

    private static async Task<RecordResponse> CreateAsync(HttpClient client, JsonObject values)
    {
        HttpResponseMessage response = await PostAsync(client, values);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static Task<HttpResponseMessage> UpdateAsync(HttpClient client, RecordResponse record, JsonObject values) =>
        client.PutAsJsonAsync($"{Appointments}/{record.Id}", new RecordWriteRequest(values, record.Version));

    private static Task<HttpResponseMessage> StepAsync(HttpClient client, RecordResponse record, string step, string? plate = null, string? driver = null) =>
        client.PostAsJsonAsync($"{Appointments}/{record.Id}/{step}", new DockAppointmentActionRequest(record.Version, plate, driver));

    private static async Task<RecordResponse> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static string? Text(RecordResponse record, string field) => record.Values[field]?.GetValue<string>();

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
