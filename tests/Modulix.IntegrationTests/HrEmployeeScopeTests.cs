using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Api.Tenancy;
using Modulix.Modules.Hr.Endpoints;
using Modulix.Modules.Hr;
using Modulix.Shared.Auth;
using Modulix.Shared.Files;
using Modulix.Shared.Hr;
using Modulix.Shared.Lookups;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using Modulix.Shared.Users;
using static Modulix.Modules.Hr.HrModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0082: çalışan kartı kayıt kapsamı. Mutlu yol (kendi kartı, "Tümü", rehber ve organizasyon şeması herkese), hata/doğrulama (hesap bağlama
/// "Tümü" ister), tenant izolasyonu (rehber, şema, kimlikle çözümleme) ve yetki: kapsam dışı kart, görev geçmişi, dosya, not, özlük belgesi,
/// seçici ve izin önizlemesi "bulunamadı"; yönetici astını okur ama yazamaz; rehber dar alanlıdır ve sicille aranamaz.
/// </summary>
public class HrEmployeeScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Employees = "/api/records/hr.employee";
    private const string Positions = "/api/records/hr.employee-position";
    private const string Credentials = "/api/records/core.credential";
    private const string People = "/api/records/core.person";
    private const string Notes = "/api/records/core.note";
    private const string Directory = "/api/hr/directory";
    private const string OrgChart = "/api/hr/org-chart";

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n");

    [Fact]
    public async Task Own_scope_sees_only_its_own_card_on_every_path()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var staff = await LoginAsync(s.Staff);
        using (var form = Form("hr.employee", s.OtherCard))
        {
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/files", form)).StatusCode);
        }

        var file = Assert.Single((await admin.GetFromJsonAsync<List<StoredFileDto>>($"/api/files?entityKey=hr.employee&recordId={s.OtherCard}"))!);
        var note = await PostAsync(admin, Notes, new JsonObject
        {
            ["parentEntityKey"] = "hr.employee", ["parentId"] = s.OtherCard.ToString(), ["body"] = "Kapsam dışı not",
        });
        var otherPosition = Assert.Single((await PageAsync(admin, $"{Positions}?employeeId={s.OtherCard}")).Items);

        var own = await PageAsync(staff, Employees);
        Assert.Equal(s.StaffCard, Assert.Single(own.Items).Id);
        Assert.Equal(1, own.TotalCount);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"{Employees}/{s.StaffCard}")).StatusCode);
        foreach (var query in new[] { $"userId={s.Mate.Id}", "employeeNumber=S-3", "search=S-3", "search=Başka", "search=Hesapsız" })
        {
            Assert.Equal(0, (await PageAsync(staff, $"{Employees}?{query}")).TotalCount);
        }

        foreach (var url in new[]
        {
            $"{Employees}/{s.OtherCard}", $"{Employees}/{s.UnlinkedCard}", $"{Employees}/{s.OtherCard}/history", $"{Positions}/{otherPosition.Id}",
            $"/api/files?entityKey=hr.employee&recordId={s.OtherCard}", $"/api/files/{file.Id}/content", $"{Notes}/{note.Id}",
        })
        {
            Assert.True((await staff.GetAsync(url)).StatusCode == HttpStatusCode.NotFound, url);
        }

        var notes = await staff.GetAsync($"{Notes}?parentEntityKey=hr.employee&parentId={s.OtherCard}");
        Assert.DoesNotContain("Kapsam dışı not", await notes.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        Assert.Equal(0, (await PageAsync(staff, $"{Positions}?employeeId={s.OtherCard}")).TotalCount);
        Assert.Equal(s.StaffCard.ToString(), Assert.Single((await PageAsync(staff, Positions)).Items).Values["employeeId"]!.GetValue<string>());

        // Seçiciler ve izin önizlemesi kart kapsamını uygular; yönetici seçicisi muafiyeti yalnız kartı yazana açılır.
        foreach (var key in new[] { HrLookupDefinitions.LeaveRequestEmployee, HrLookupDefinitions.EmployeeManager })
        {
            var found = (await staff.GetFromJsonAsync<LookupPageDto>($"/api/lookups/{key}/search?pageSize=50"))!;
            Assert.Equal(s.StaffCard, Assert.Single(found.Items).Id);
        }

        var resolved = await staff.PostAsJsonAsync($"/api/lookups/{HrLookupDefinitions.EmployeeManager}/resolve", new ResolveLookupRequest([s.OtherCard]));
        Assert.True(Assert.Single((await resolved.Content.ReadFromJsonAsync<LookupResolveDto>())!.Items).Unavailable);
        var preview = await staff.PostAsJsonAsync("/api/hr/leave-requests/preview",
            new LeavePreviewRequest(s.OtherCard, null, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 2), false));
        Assert.Equal(HttpStatusCode.NotFound, preview.StatusCode);

        // "Tümü" hepsini görür; kart paylaşılamaz.
        Assert.Equal(4, (await PageAsync(admin, Employees)).TotalCount);
        var membership = await factory.GetMembershipIdAsync(s.Admin.Id, s.TenantId);
        using var scope = factory.OpenScope(s.TenantId, (s.Admin.Id, membership));
        var shared = await scope.ServiceProvider.GetRequiredService<IRecordShareService>()
            .SetAsync("hr.employee", s.OtherCard, RecordShareTargetKind.User, s.Staff.Id, RecordShareRights.Read, CancellationToken.None);
        Assert.False(shared.IsSuccess);
        Assert.Equal(RecordErrorCode.ValidationFailed, shared.Error!.Code);
    }

    [Fact]
    public async Task Former_employees_contact_details_stay_with_card_writers()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var staff = await LoginAsync(s.Staff);
        await TerminateAsync(admin, s.OtherCard);

        var seen = Assert.Single((await staff.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?ids={s.OtherCard}"))!.Items);
        Assert.Equal((null, null), (seen.Email, seen.Phone));
        Assert.Equal("Başka Kişi", seen.FullName);

        // Kimlikle çözümlemede arama uygulanmaz: boş dönen alan aramayla sınanamaz.
        Assert.Single((await staff.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?ids={s.OtherCard}&search=eslesmez"))!.Items);
        var full = Assert.Single((await admin.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?ids={s.OtherCard}"))!.Items);
        Assert.NotNull(full.Email);
        Assert.NotNull(full.Phone);
    }

    [Fact]
    public async Task Manager_picker_shows_current_employees_without_the_employee_number()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        var search = $"/api/lookups/{HrLookupDefinitions.EmployeeManager}/search?pageSize=50";

        var all = (await manager.GetFromJsonAsync<LookupPageDto>(search))!;
        Assert.DoesNotContain(all.Items, i => i.Secondary?.Contains("S-", StringComparison.Ordinal) == true);
        foreach (var client in new[] { manager, admin })
        {
            Assert.Empty((await client.GetFromJsonAsync<LookupPageDto>($"{search}&q=S-3"))!.Items);
            Assert.NotEmpty((await client.GetFromJsonAsync<LookupPageDto>($"{search}&q=Başka"))!.Items);
        }

        await TerminateAsync(admin, s.OtherCard);
        Assert.DoesNotContain((await manager.GetFromJsonAsync<LookupPageDto>(search))!.Items, i => i.Id == s.OtherCard);

        // Kayıttaki yönetici ayrılmış olsa da adı çözülür.
        var resolved = await manager.PostAsJsonAsync($"/api/lookups/{HrLookupDefinitions.EmployeeManager}/resolve", new ResolveLookupRequest([s.OtherCard]));
        var item = Assert.Single((await resolved.Content.ReadFromJsonAsync<LookupResolveDto>())!.Items);
        Assert.False(item.Unavailable);
        Assert.Equal("Başka Kişi", item.Label);
    }

    [Fact]
    public async Task Hidden_fields_stay_empty_and_unsearchable_in_directory_chart_and_printed_fields()
    {
        var s = await SetUpAsync();

        // Bugün e-posta, telefon ve unvan gizlenebilir değildir; kuralın boru hattından geldiği sahte alan yetkisiyle sınanır.
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IFieldAccessService>(_ => new HiddenContactFields())));
        var staff = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        Assert.Equal(HttpStatusCode.OK,
            (await staff.PostAsJsonAsync("/api/auth/login", new LoginRequest(s.Staff.Email!, ModulixApiFactory.Password))).StatusCode);

        var directory = (await staff.GetFromJsonAsync<HrDirectoryPageDto>(Directory))!;
        var chart = (await staff.GetFromJsonAsync<HrOrgChartDto>(OrgChart))!;
        Assert.All(directory.Items.Concat(chart.Items), e => Assert.Equal((null, null, null), (e.Email, e.Phone, e.JobTitle)));
        Assert.All(directory.Items, e => Assert.NotEmpty(e.FullName));
        foreach (var term in new[] { "ornek.test", "555 000", "Uzman" })
        {
            Assert.Empty((await staff.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?search={term}"))!.Items);
        }

        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current =
            new TenantContext(s.TenantId, s.Staff.Id, await factory.GetMembershipIdAsync(s.Staff.Id, s.TenantId));
        var printed = await AssetAssignmentPdf.EmployeeFieldsAsync(
            scope.ServiceProvider.GetRequiredService<IRecordPipeline>(), s.OtherCard, CancellationToken.None);
        Assert.Equal(("S-3", null), printed);

        // Aynı terimler alan açıkken bulur.
        using var open = await LoginAsync(s.Staff);
        foreach (var term in new[] { "ornek.test", "555 000", "Uzman" })
        {
            Assert.NotEmpty((await open.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?search={term}"))!.Items);
        }
    }

    [Fact]
    public async Task Printed_employee_fields_ignore_the_owner_scope_but_need_the_read_permission()
    {
        var s = await SetUpAsync();

        async Task<(string?, string?)> PrintedAsync(ModulixUser user)
        {
            var membership = await factory.GetMembershipIdAsync(user.Id, s.TenantId);
            using var scope = factory.OpenScope(s.TenantId, (user.Id, membership));
            return await AssetAssignmentPdf.EmployeeFieldsAsync(
                scope.ServiceProvider.GetRequiredService<IRecordPipeline>(), s.OtherCard, CancellationToken.None);
        }

        Assert.Equal(("S-3", "Uzman"), await PrintedAsync(s.Staff));
        Assert.Equal((null, null), await PrintedAsync(s.Outsider));
    }

    [Fact]
    public async Task Directory_and_org_chart_list_everyone_with_a_narrow_shape()
    {
        var s = await SetUpAsync();
        using var staff = await LoginAsync(s.Staff);
        using var outsider = await LoginAsync(s.Outsider);

        var directory = (await staff.GetFromJsonAsync<HrDirectoryPageDto>(Directory))!;
        Assert.Equal(4, directory.TotalCount);
        var chart = (await staff.GetFromJsonAsync<HrOrgChartDto>(OrgChart))!;
        Assert.Equal(4, chart.Items.Count);
        Assert.False(chart.Truncated);
        Assert.Equal(s.ManagerCard, chart.Items.Single(e => e.Id == s.StaffCard).ManagerEmployeeId);

        var raw = JsonNode.Parse(await staff.GetStringAsync($"{Directory}?ids={s.OtherCard}"))!;
        var chartRaw = await staff.GetStringAsync(OrgChart);
        foreach (var field in HrModule.PersonalFields.Append("employeeNumber").Append("userId"))
        {
            Assert.DoesNotContain($"\"{field}\"", raw.ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain($"\"{field}\"", chartRaw, StringComparison.Ordinal);
        }

        var keys = raw["items"]!.AsArray().Single()!.AsObject().Select(p => p.Key).Order().ToArray();
        Assert.Equal(
            new[] { "businessUnitId", "businessUnitName", "email", "fullName", "id", "jobTitle", "managerEmployeeId", "onLeave", "phone" }, keys);

        // Arama ad ve unvanda bulur, sicil numarasıyla eşleşmez.
        Assert.Equal(s.OtherCard, Assert.Single((await staff.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?search=Başka"))!.Items).Id);
        Assert.Empty((await staff.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?search=S-3"))!.Items);

        // Ayrılan çalışan listeden düşer; "ayrılanlar dahil" isteği yalnız kartı yazana ya da bordroyu görene işler.
        using var admin = await LoginAsync(s.Admin);
        var other = (await admin.GetFromJsonAsync<RecordResponse>($"{Employees}/{s.OtherCard}"))!;
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Employees}/{s.OtherCard}",
            new RecordWriteRequest(new JsonObject { ["status"] = "terminated", ["terminationDate"] = "2026-12-01" }, other.Version))).StatusCode);
        Assert.Equal(3, (await staff.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?includeFormer=true"))!.TotalCount);
        Assert.Equal(4, (await admin.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?includeFormer=true"))!.TotalCount);
        Assert.Single((await staff.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?ids={s.OtherCard}"))!.Items);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staff.GetAsync(
            $"{Directory}?" + string.Join('&', Enumerable.Range(0, 201).Select(_ => $"ids={Guid.NewGuid()}")))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Directory)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(OrgChart)).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_never_appears_in_the_directory_or_org_chart()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var staffB = await LoginAsync(b.Staff);
        using var adminB = await LoginAsync(b.Admin);

        Assert.Empty((await staffB.GetFromJsonAsync<HrDirectoryPageDto>($"{Directory}?ids={a.StaffCard}"))!.Items);
        var mine = new[] { b.StaffCard, b.ManagerCard, b.OtherCard, b.UnlinkedCard }.Order();
        Assert.Equal(mine, (await staffB.GetFromJsonAsync<HrDirectoryPageDto>(Directory))!.Items.Select(e => e.Id).Order());
        Assert.Equal(mine, (await staffB.GetFromJsonAsync<HrOrgChartDto>(OrgChart))!.Items.Select(e => e.Id).Order());
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Employees}/{a.StaffCard}")).StatusCode);
    }

    [Fact]
    public async Task Manager_hierarchy_reads_the_reports_card_but_never_writes_it()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var response = await admin.PutAsJsonAsync($"/api/users/{await factory.GetMembershipIdAsync(s.Staff.Id, s.TenantId)}/manager",
            new SetManagerRequest(await factory.GetMembershipIdAsync(s.Manager.Id, s.TenantId)));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        SettingDto mode = (await admin.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == CoreModule.SettingKeys.HierarchyMode);
        Assert.True((await admin.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [CoreModule.SettingKeys.HierarchyMode] = new("manager", mode.Version) }))).IsSuccessStatusCode);

        using (var adminForm = Form("hr.employee", s.StaffCard))
        {
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/files", adminForm)).StatusCode);
        }

        var file = Assert.Single((await admin.GetFromJsonAsync<List<StoredFileDto>>($"/api/files?entityKey=hr.employee&recordId={s.StaffCard}"))!);
        var note = await PostAsync(admin, Notes, new JsonObject
        {
            ["parentEntityKey"] = "hr.employee", ["parentId"] = s.StaffCard.ToString(), ["body"] = "Silinemez",
        });

        using var manager = await LoginAsync(s.Manager);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/files/{file.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.DeleteAsync($"/api/files/{file.Id}?version={file.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.DeleteAsync($"{Notes}/{note.Id}?version={note.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/files/{file.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{Notes}/{note.Id}")).StatusCode);
        Assert.Equal(new[] { s.StaffCard, s.ManagerCard }.Order(), (await PageAsync(manager, Employees)).Items.Select(e => e.Id).Order());
        var report = (await manager.GetFromJsonAsync<RecordResponse>($"{Employees}/{s.StaffCard}"))!;
        Assert.Equal(1, (await PageAsync(manager, $"{Positions}?employeeId={s.StaffCard}")).TotalCount);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync($"{Employees}/{s.StaffCard}",
            new RecordWriteRequest(new JsonObject { ["jobTitle"] = "Değişti" }, report.Version))).StatusCode);
        using var form = Form("hr.employee", s.StaffCard);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsync("/api/files", form)).StatusCode);
        Assert.False((await manager.PostAsJsonAsync(Notes, new RecordWriteRequest(new JsonObject
        {
            ["parentEntityKey"] = "hr.employee", ["parentId"] = s.StaffCard.ToString(), ["body"] = "Yazılamaz",
        }))).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Linking_an_account_needs_the_all_update_scope_and_narrow_writers_stay_in_their_card()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var own = (await manager.GetFromJsonAsync<RecordResponse>($"{Employees}/{s.ManagerCard}"))!;

        // Kendi kartını düzenler (yönetici alanında kapsam dışı kart da seçilebilir); hesabı değiştiremez ve kaldıramaz.
        var found = (await manager.GetFromJsonAsync<LookupPageDto>($"/api/lookups/{HrLookupDefinitions.EmployeeManager}/search?pageSize=50"))!;
        Assert.Equal(4, found.Items.Count);
        var saved = await manager.PutAsJsonAsync($"{Employees}/{s.ManagerCard}",
            new RecordWriteRequest(new JsonObject { ["jobTitle"] = "Ekip lideri", ["userId"] = s.Manager.Id.ToString() }, own.Version));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        own = (await saved.Content.ReadFromJsonAsync<RecordResponse>())!;
        foreach (var user in new[] { s.Outsider.Id.ToString(), null })
        {
            var rejected = await manager.PutAsJsonAsync($"{Employees}/{s.ManagerCard}",
                new RecordWriteRequest(new JsonObject { ["userId"] = user }, own.Version));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
            Assert.True((await rejected.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.ContainsKey("userId"));
        }

        using var admin = await LoginAsync(s.Admin);
        var other = (await admin.GetFromJsonAsync<RecordResponse>($"{Employees}/{s.OtherCard}"))!;
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PutAsJsonAsync($"{Employees}/{s.OtherCard}",
            new RecordWriteRequest(new JsonObject { ["jobTitle"] = "X" }, other.Version))).StatusCode);

        // Başkasının kartını kendine bağlayıp kapsamına alamaz.
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PutAsJsonAsync($"{Employees}/{s.OtherCard}",
            new RecordWriteRequest(new JsonObject { ["userId"] = s.Manager.Id.ToString() }, other.Version))).StatusCode);
        Assert.Equal(s.Mate.Id.ToString(),
            (await admin.GetFromJsonAsync<RecordResponse>($"{Employees}/{s.OtherCard}"))!.Values["userId"]!.GetValue<string>());

        // Dar kapsamlı yazan yeni kart açamaz (hesapsız kart yalnız "Tümü"; hesap bağlamak da "Tümü").
        var person = await PersonAsync(admin, "Yeni", "Kayıt");
        foreach (var user in new[] { s.Manager.Id.ToString(), null })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await manager.PostAsJsonAsync(Employees, new RecordWriteRequest(new JsonObject
            {
                ["personId"] = person.ToString(), ["hireDate"] = "2026-01-05", ["userId"] = user,
            }))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Employees}/{s.OtherCard}",
            new RecordWriteRequest(new JsonObject { ["userId"] = s.Outsider.Id.ToString() }, other.Version))).StatusCode);
    }

    [Fact]
    public async Task Personal_documents_follow_the_card_scope()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var mine = await PostAsync(admin, Credentials, Credential(s.ManagerCard, "KPS-1"));
        var others = await PostAsync(admin, Credentials, Credential(s.OtherCard, "KPS-2"));
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, EmployeesWrite, EmployeesPersonal], Scope.Own, s.Manager);

        using var manager = await LoginAsync(s.Manager);
        Assert.Equal(mine.Id, Assert.Single((await PageAsync(manager, Credentials)).Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"{Credentials}/{others.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await manager.PostAsJsonAsync(Credentials, new RecordWriteRequest(Credential(s.OtherCard, "KPS-3")))).StatusCode);
    }

    // --- yardımcılar ---

    private sealed record Setup(
        Guid TenantId, ModulixUser Admin, ModulixUser Staff, ModulixUser Mate, ModulixUser Manager, ModulixUser Outsider,
        Guid StaffCard, Guid ManagerCard, Guid OtherCard, Guid UnlinkedCard);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "hr", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var staff = await factory.CreateUserAsync(tenant);
        var mate = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(
            tenant.Id,
            [EmployeesRead, EmployeesWrite, EmployeesPersonal, CoreModule.Permissions.ManageUsers, CoreModule.Permissions.ManageSettings],
            Scope.All, admin);
        await factory.CreateRoleAsync(tenant.Id, [EmployeesRead, LeavesRead, LeavesRequest], Scope.Own, staff, mate);
        await factory.CreateRoleAsync(tenant.Id, [EmployeesRead, EmployeesWrite], Scope.Own, manager);

        using var client = await LoginAsync(admin);
        var managerCard = await CardAsync(client, "Yönetici", "S-1", manager.Id, null);
        var staffCard = await CardAsync(client, "Selin", "S-2", staff.Id, managerCard);
        var otherCard = await CardAsync(client, "Başka", "S-3", mate.Id, null);
        var unlinked = await CardAsync(client, "Hesapsız", "S-4", null, null);
        return new Setup(tenant.Id, admin, staff, mate, manager, outsider, staffCard, managerCard, otherCard, unlinked);
    }

    private static async Task<Guid> PersonAsync(HttpClient client, string first, string last) =>
        (await PostAsync(client, People, new JsonObject
        {
            ["firstName"] = first, ["lastName"] = last, ["email"] = $"{Guid.NewGuid():N}@ornek.test", ["phone"] = "+90 555 000 00 00",
        })).Id;

    private static async Task TerminateAsync(HttpClient admin, Guid card)
    {
        var current = (await admin.GetFromJsonAsync<RecordResponse>($"{Employees}/{card}"))!;
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Employees}/{card}",
            new RecordWriteRequest(new JsonObject { ["status"] = "terminated", ["terminationDate"] = "2026-12-01" }, current.Version))).StatusCode);
    }

    private sealed class HiddenContactFields : IFieldAccessService
    {
        public Task<IReadOnlySet<string>> GetHiddenFieldsAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<string>>(entityKey == "hr.employee" ? new HashSet<string> { "email", "phone", "jobTitle" } : new HashSet<string>());
    }

    private static async Task<Guid> CardAsync(HttpClient client, string first, string number, Guid? userId, Guid? managerCard)
    {
        var values = new JsonObject
        {
            ["personId"] = (await PersonAsync(client, first, "Kişi")).ToString(), ["hireDate"] = "2024-01-02", ["employeeNumber"] = number, ["jobTitle"] = "Uzman",
            ["userId"] = userId?.ToString(), ["managerEmployeeId"] = managerCard?.ToString(),
        };
        return (await PostAsync(client, Employees, values)).Id;
    }

    private static JsonObject Credential(Guid card, string number) => new()
    {
        ["ownerEntityKey"] = "hr.employee", ["ownerId"] = card.ToString(), ["typeKey"] = "EmploymentContract", ["documentNo"] = number,
    };

    private static MultipartFormDataContent Form(string entityKey, Guid id)
    {
        var file = new ByteArrayContent([.. Pdf, .. Encoding.ASCII.GetBytes(Guid.NewGuid().ToString())]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent
        {
            { new StringContent(entityKey), "entityKey" },
            { new StringContent(id.ToString()), "recordId" },
            { file, "file", "belge.pdf" },
        };
    }

    private static async Task<RecordPageResponse> PageAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<RecordPageResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
