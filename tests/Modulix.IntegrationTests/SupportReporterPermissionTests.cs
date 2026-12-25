using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Support;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Support;
using static Modulix.Modules.Support.SupportModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Başvuran adı, e-postası ve telefonu <c>support.ticket-reporters.read</c> iznine bağlıdır: izinsiz kullanıcıya liste, detay, dışa aktarma ve
/// denetim görünümünde değer dönmez; arama, süzgeç ve mükerrer denetimi sezdirmez; dolu değer yazılamaz, boş gönderim korur.
/// </summary>
public class SupportReporterPermissionTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string ReporterName = "Zübeyde Başvuran";
    private const string ReporterPhone = "+90 555 987 65 43";

    private static readonly string[] Unpermitted =
    [
        TicketsRead, TicketsCreate, TicketsWrite, MessagesReply, TicketsMerge, TicketsExport,
    ];

    private static readonly string[] Permitted = [.. Unpermitted, TicketReportersRead];

    private sealed record Setup(Tenant Tenant, Guid PartyId, ModulixUser Permitted, ModulixUser Unpermitted);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "support", enabled: true);
        var permitted = await factory.CreateUserAsync(tenant);
        var unpermitted = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, Permitted, Scope.All, permitted);
        await factory.CreateRoleAsync(tenant.Id, Unpermitted, Scope.All, unpermitted);

        using var scope = factory.OpenScope(tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var party = new Party { Name = "Başvuran Müşterisi A.Ş." };
        db.Set<Party>().Add(party);
        await db.SaveChangesAsync();

        return new Setup(tenant, party.Id, permitted, unpermitted);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static string NewAddress() => $"basvuran-{Guid.NewGuid():N}@musteri.example.test";

    private static async Task<TicketDto> CreateAsync(HttpClient client, SaveTicketRequest request)
    {
        var response = await client.PostAsJsonAsync("/api/support/tickets", request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TicketDto>())!;
    }

    private static Task<TicketDto> CreatePartylessAsync(HttpClient client, string subject, string email) =>
        CreateAsync(client, new SaveTicketRequest(Subject: subject, ReporterName: ReporterName, ReporterEmail: email, ReporterPhone: ReporterPhone));

    private static async Task<int> CountAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<PagedResult<TicketDto>>($"/api/support/tickets?{query}"))!.TotalCount;

    private static async Task<List<TicketDuplicateDto>> DuplicatesAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<List<TicketDuplicateDto>>($"/api/support/tickets/duplicates?{query}"))!;

    private static void AssertNoReporterValue(string content, string email)
    {
        Assert.DoesNotContain(email, content);
        Assert.DoesNotContain("Zübeyde", content);
        Assert.DoesNotContain("987 65 43", content);
    }

    [Fact]
    public async Task Permitted_user_reads_searches_filters_and_writes_as_before()
    {
        var s = await SetUpAsync();
        using var client = await LoginAsync(s.Permitted);
        var email = NewAddress();
        var ticket = await CreatePartylessAsync(client, "Kargo gecikti", email);

        var read = (await client.GetFromJsonAsync<TicketDto>($"/api/support/tickets/{ticket.Id}"))!;
        Assert.Equal((ReporterName, email, ReporterPhone), (read.ReporterName, read.ReporterEmail, read.ReporterPhone));
        Assert.Equal(1, await CountAsync(client, "search=Z%C3%BCbeyde"));
        Assert.Equal(1, await CountAsync(client, $"search={Uri.EscapeDataString(email)}"));
        Assert.Equal(1, await CountAsync(client, $"reporterEmail={Uri.EscapeDataString(email)}"));
        Assert.Equal(1, await CountAsync(client, $"reporterPhone={Uri.EscapeDataString(ReporterPhone)}"));
        Assert.Contains(email, await client.GetStringAsync("/api/support/tickets/export"));
        Assert.Contains(email, await client.GetStringAsync($"/api/records/support.ticket/{ticket.Id}/history"));
        Assert.Single(await DuplicatesAsync(client, $"reporterEmail={Uri.EscapeDataString(email)}&subject=Kargo%20gecikti"));
    }

    [Fact]
    public async Task Unpermitted_user_gets_no_reporter_value_from_read_list_export_history_or_search()
    {
        var s = await SetUpAsync();
        using var permitted = await LoginAsync(s.Permitted);
        using var client = await LoginAsync(s.Unpermitted);
        var email = NewAddress();
        var ticket = await CreatePartylessAsync(permitted, "Kargo gecikti", email);

        AssertNoReporterValue(await client.GetStringAsync($"/api/support/tickets/{ticket.Id}"), email);
        AssertNoReporterValue(await client.GetStringAsync("/api/support/tickets"), email);
        AssertNoReporterValue(await client.GetStringAsync("/api/support/tickets/export"), email);
        AssertNoReporterValue(await client.GetStringAsync($"/api/records/support.ticket/{ticket.Id}/history"), email);
        var history = (await client.GetFromJsonAsync<AuditPageResponse>($"/api/records/support.ticket/{ticket.Id}/history"))!;
        Assert.All(history.Items.SelectMany(i => i.Changes).Where(c => c.Field.StartsWith("reporter", StringComparison.Ordinal)), c => Assert.True(c.Hidden));

        // Arama yalnızca konu ve numarada çalışır; süzgeç değeri sezdirmesin diye reddedilir.
        Assert.Equal(0, await CountAsync(client, "search=Z%C3%BCbeyde"));
        Assert.Equal(0, await CountAsync(client, $"search={Uri.EscapeDataString(email)}"));
        Assert.Equal(1, await CountAsync(client, "search=Kargo"));
        Assert.Equal(1, await CountAsync(client, $"search={Uri.EscapeDataString(ticket.Number)}"));
        foreach (var query in new[] { $"reporterEmail={Uri.EscapeDataString(email)}", $"reporterPhone={Uri.EscapeDataString(ReporterPhone)}" })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync($"/api/support/tickets?{query}")).StatusCode);
        }
    }

    [Fact]
    public async Task Unpermitted_user_cannot_write_reporter_fields_and_blank_update_keeps_them()
    {
        var s = await SetUpAsync();
        using var permitted = await LoginAsync(s.Permitted);
        using var client = await LoginAsync(s.Unpermitted);
        var email = NewAddress();
        var ticket = await CreatePartylessAsync(permitted, "Fatura hatalı", email);

        var filled = await client.PostAsJsonAsync("/api/support/tickets", new SaveTicketRequest(Subject: "Yeni", PartyId: s.PartyId, ReporterEmail: NewAddress()));
        Assert.Equal(HttpStatusCode.Forbidden, filled.StatusCode);
        var overwrite = await client.PutAsJsonAsync($"/api/support/tickets/{ticket.Id}", new SaveTicketRequest(ticket.Version, Subject: ticket.Subject, ReporterName: "Başkası"));
        Assert.Equal(HttpStatusCode.Forbidden, overwrite.StatusCode);

        // Müşterisiz ve kişisiz talep başvuran adı ister; izinsiz kullanıcı ad veremediği için açamaz.
        var partyless = await client.PostAsJsonAsync("/api/support/tickets", new SaveTicketRequest(Subject: "Sahipsiz"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, partyless.StatusCode);
        await CreateAsync(client, new SaveTicketRequest(Subject: "Müşterili", PartyId: s.PartyId));

        var updated = await client.PutAsJsonAsync($"/api/support/tickets/{ticket.Id}", new SaveTicketRequest(ticket.Version, Subject: "Fatura düzeltildi", TypeKey: ticket.TypeKey));
        Assert.True(updated.StatusCode == HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        AssertNoReporterValue(await updated.Content.ReadAsStringAsync(), email);

        var read = (await permitted.GetFromJsonAsync<TicketDto>($"/api/support/tickets/{ticket.Id}"))!;
        Assert.Equal(("Fatura düzeltildi", ReporterName, email, ReporterPhone), (read.Subject, read.ReporterName, read.ReporterEmail, read.ReporterPhone));
    }

    [Fact]
    public async Task Duplicate_check_without_permission_matches_only_by_customer()
    {
        var s = await SetUpAsync();
        using var permitted = await LoginAsync(s.Permitted);
        using var client = await LoginAsync(s.Unpermitted);
        var email = NewAddress();
        await CreatePartylessAsync(permitted, "Ürün kırık geldi", email);
        var withParty = await CreateAsync(permitted, new SaveTicketRequest(Subject: "Ürün kırık geldi", PartyId: s.PartyId));
        const string subject = "subject=%C3%9Cr%C3%BCn%20k%C4%B1r%C4%B1k%20geldi";

        Assert.Empty(await DuplicatesAsync(client, $"reporterEmail={Uri.EscapeDataString(email)}&{subject}"));
        Assert.Empty(await DuplicatesAsync(client, $"reporterPhone={Uri.EscapeDataString(ReporterPhone)}&{subject}"));
        var found = await DuplicatesAsync(client, $"partyId={s.PartyId}&reporterEmail={Uri.EscapeDataString(email)}&{subject}");
        Assert.Equal(withParty.Id, Assert.Single(found).Id);
    }

    [Fact]
    public async Task Merge_applies_same_applicant_rule_without_permission_and_never_reveals_values()
    {
        var s = await SetUpAsync();
        using var permitted = await LoginAsync(s.Permitted);
        using var client = await LoginAsync(s.Unpermitted);
        var email = NewAddress();
        var source = await CreatePartylessAsync(permitted, "Aynı sorun", email);
        var target = await CreatePartylessAsync(permitted, "Aynı sorun tekrar", email);
        var other = await CreateAsync(permitted, new SaveTicketRequest(Subject: "Başka kişi", ReporterName: "Başka", ReporterEmail: NewAddress()));

        var rejected = await client.PostAsJsonAsync($"/api/support/tickets/{source.Id}/merge", new MergeTicketRequest(other.Id, source.Version, "Deneme"));
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        AssertNoReporterValue(await rejected.Content.ReadAsStringAsync(), email);

        var merged = await client.PostAsJsonAsync($"/api/support/tickets/{source.Id}/merge", new MergeTicketRequest(target.Id, source.Version, "Mükerrer"));
        Assert.True(merged.StatusCode == HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());
        AssertNoReporterValue(await merged.Content.ReadAsStringAsync(), email);
    }

    // Belgeleme: kategori başvuran e-postasını zorunlu kılıyorsa, alanı yazamayan izinsiz kullanıcı müşteri seçse de talep açamaz.
    [Fact]
    public async Task Category_requiring_reporter_email_blocks_creation_without_permission()
    {
        var s = await SetUpAsync();
        var manager = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [.. Permitted, SettingsManage], Scope.All, manager);
        using var managerClient = await LoginAsync(manager);
        using var client = await LoginAsync(s.Unpermitted);
        var categoryResponse = await managerClient.PostAsJsonAsync("/api/support/categories", new SaveCategoryRequest(Name: "E-posta şart", RequiredFields: "reporterEmail"));
        Assert.True(categoryResponse.IsSuccessStatusCode, await categoryResponse.Content.ReadAsStringAsync());
        var category = (await categoryResponse.Content.ReadFromJsonAsync<CategoryDto>())!;
        var request = new SaveTicketRequest(Subject: "Zorunlu alan", PartyId: s.PartyId, CategoryId: category.Id);

        var blank = await client.PostAsJsonAsync("/api/support/tickets", request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blank.StatusCode);
        Assert.Contains("reporterEmail", await blank.Content.ReadAsStringAsync());
        var filled = await client.PostAsJsonAsync("/api/support/tickets", request with { ReporterEmail = NewAddress() });
        Assert.Equal(HttpStatusCode.Forbidden, filled.StatusCode);
        await CreateAsync(managerClient, request with { ReporterEmail = NewAddress() });
    }

    [Fact]
    public async Task Search_duplicates_and_merge_stay_inside_the_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var ownerA = await LoginAsync(a.Permitted);
        using var clientB = await LoginAsync(b.Permitted);
        using var unpermittedB = await LoginAsync(b.Unpermitted);
        var email = NewAddress();
        var ticketA = await CreatePartylessAsync(ownerA, "Gizli talep", email);
        var ticketB = await CreatePartylessAsync(clientB, "Gizli talep", email);

        Assert.Equal(1, await CountAsync(clientB, $"search={Uri.EscapeDataString(email)}"));
        Assert.Equal(1, await CountAsync(clientB, $"reporterEmail={Uri.EscapeDataString(email)}"));
        Assert.Equal(1, await CountAsync(unpermittedB, "search=Gizli"));
        Assert.DoesNotContain(await DuplicatesAsync(clientB, $"reporterEmail={Uri.EscapeDataString(email)}&subject=Gizli%20talep"), d => d.Id == ticketA.Id);
        var merge = await unpermittedB.PostAsJsonAsync($"/api/support/tickets/{ticketB.Id}/merge", new MergeTicketRequest(ticketA.Id, ticketB.Version, "Deneme"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, merge.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await unpermittedB.GetAsync($"/api/support/tickets/{ticketA.Id}")).StatusCode);
    }

    [Fact]
    public async Task Integration_role_template_opens_a_ticket_with_reporter_fields_from_inbound_mail()
    {
        var templates = ((IModule)new SupportModule()).RoleTemplates;
        Assert.All(templates, t => Assert.Contains(TicketReportersRead, t.Permissions));

        var s = await SetUpAsync();
        var integration = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, templates.Single(t => t.Key == "support.integration").Permissions, Scope.All, integration);
        using var client = await LoginAsync(integration);
        using var permitted = await LoginAsync(s.Permitted);
        var from = NewAddress();

        var response = await client.PostAsJsonAsync("/api/support/inbound",
            new InboundMessageRequest("Email", $"<{Guid.NewGuid():N}@mx.test>", null, null, from, "Müşteri Kişi", "Kargom gelmedi", "Merhaba.", null, null, false, false));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var created = (await response.Content.ReadFromJsonAsync<InboundResultDto>())!;

        var read = (await permitted.GetFromJsonAsync<TicketDto>($"/api/support/tickets/{created.TicketId}"))!;
        Assert.Equal(("Müşteri Kişi", from), (read.ReporterName, read.ReporterEmail));
    }

    [Fact]
    public async Task Migration_grants_the_permission_to_roles_that_read_tickets_and_is_repeatable()
    {
        var tenant = await factory.CreateTenantAsync();
        var reader = await factory.CreateRoleAsync(tenant.Id, [TicketsRead]);
        var other = await factory.CreateRoleAsync(tenant.Id, [SettingsManage]);

        // Testler aynı veritabanını paylaştığı için migration SQL'i yalnızca bu testin tenant'ında çalıştırılır.
        var all = PermissionGrantSql.GrantWhereGranted(TicketReportersRead, TicketsRead);
        const string source = "FROM [platform].[Tenants];";
        Assert.Contains(source, all);
        var sql = all.Replace(source, $"FROM [platform].[Tenants] WHERE [Id] = '{tenant.Id}';");

        async Task<string> PermissionsOfAsync(Guid roleId) =>
            (await factory.ScalarAsync<string>(tenant.Id, "SELECT [Permissions] FROM [core].[Roles] WHERE [Id] = @id", ("@id", roleId)))!;

        using (var scope = factory.OpenScope(null))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlRawAsync(sql);
        }

        var granted = await PermissionsOfAsync(reader.Id);
        Assert.Contains(TicketReportersRead, granted);
        Assert.DoesNotContain(TicketReportersRead, await PermissionsOfAsync(other.Id));

        using (var scope = factory.OpenScope(null))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlRawAsync(sql);
        }

        Assert.Equal(granted, await PermissionsOfAsync(reader.Id));
    }
}
