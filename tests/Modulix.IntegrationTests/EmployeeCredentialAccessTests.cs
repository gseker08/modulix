using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Files;
using Modulix.Shared.Records;
using static Modulix.Modules.Hr.HrModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0079: özlük belgesi erişimi. Mutlu yol (özlük izniyle belge ve dosya; kartın bağlı kullanıcısı kendi belgesini okur ve indirir),
/// doğrulama (başkasının kartına belge açılamaz), tenant izolasyonu ve yetki (yalnızca çalışan okuyan başkasının belgesini, dosyasını, notunu ve
/// geçmişini göremez; kendi belgesini değiştiremez; destek erişimi "kendi kartı" sayılmaz).
/// </summary>
public class EmployeeCredentialAccessTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Credentials = "/api/records/core.credential";
    private const string Employees = "/api/records/hr.employee";
    private const string People = "/api/records/core.person";
    private const string Notes = "/api/records/core.note";

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n");

    [Fact]
    public async Task Personal_permission_manages_documents_and_the_linked_user_reads_their_own()
    {
        var s = await SetUpAsync();
        using var officer = await LoginAsync(s.Officer);
        using var staff = await LoginAsync(s.Staff);

        var contract = await PostAsync(officer, Credentials, Credential(s.StaffCard, "OZL-1"));
        var other = await PostAsync(officer, Credentials, Credential(s.OtherCard, "OZL-2"));
        var updated = await officer.PutAsJsonAsync($"{Credentials}/{contract.Id}",
            new RecordWriteRequest(new JsonObject { ["issuedBy"] = "İK" }, contract.Version));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using (var form = Form(contract.Id, "Sözleşme.pdf"))
        {
            Assert.Equal(HttpStatusCode.Created, (await officer.PostAsync("/api/files", form)).StatusCode);
        }

        Assert.Equal(new[] { contract.Id, other.Id }.Order(), (await ListAsync(officer)).Select(c => c.Id).Order());

        Assert.Equal([contract.Id], (await ListAsync(staff)).Select(c => c.Id));
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"{Credentials}/{contract.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"{Credentials}/{contract.Id}/history")).StatusCode);
        var file = Assert.Single(await FilesAsync(staff, contract.Id));
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"/api/files/{file.Id}/content")).StatusCode);

        var spare = await PostAsync(officer, Credentials, Credential(s.OtherCard, "OZL-3"));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{Credentials}/{spare.Id}?version={spare.Version}")).StatusCode);
    }

    [Fact]
    public async Task A_writer_without_personal_permission_cannot_add_documents()
    {
        var s = await SetUpAsync();
        using var writer = await LoginAsync(s.Writer);

        // Başkasının kartı "bulunamadı"; kendi kartı okunur ama yazılamaz.
        var foreign = await writer.PostAsJsonAsync(Credentials, new RecordWriteRequest(Credential(s.OtherCard, "X-1")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreign.StatusCode);
        var problem = (await foreign.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
        Assert.Equal(["Kayıt bulunamadı."], problem.Errors["ownerId"]);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await writer.PostAsJsonAsync(Credentials, new RecordWriteRequest(Credential(s.WriterCard, "X-2")))).StatusCode);

        using var officer = await LoginAsync(s.Officer);
        var own = await PostAsync(officer, Credentials, Credential(s.WriterCard, "X-3"));
        var others = await PostAsync(officer, Credentials, Credential(s.OtherCard, "X-4"));
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.PutAsJsonAsync($"{Credentials}/{own.Id}",
            new RecordWriteRequest(new JsonObject { ["status"] = "revoked" }, own.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.DeleteAsync($"{Credentials}/{own.Id}?version={own.Version}")).StatusCode);
        using (var form = Form(own.Id, "Kendi.pdf"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await writer.PostAsync("/api/files", form)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await writer.PutAsJsonAsync($"{Credentials}/{others.Id}",
            new RecordWriteRequest(new JsonObject { ["status"] = "revoked" }, others.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await writer.DeleteAsync($"{Credentials}/{others.Id}?version={others.Version}")).StatusCode);
    }

    [Fact]
    public async Task Readers_do_not_see_other_peoples_documents_files_notes_or_history()
    {
        var s = await SetUpAsync();
        using var officer = await LoginAsync(s.Officer);
        using var staff = await LoginAsync(s.Staff);
        using var reader = await LoginAsync(s.Reader);
        var document = await PostAsync(officer, Credentials, Credential(s.StaffCard, "GZL-1"));
        using (var form = Form(document.Id, "Sağlık raporu.pdf"))
        {
            Assert.Equal(HttpStatusCode.Created, (await officer.PostAsync("/api/files", form)).StatusCode);
        }

        var file = Assert.Single(await FilesAsync(officer, document.Id));
        var note = await PostAsync(officer, Notes, new JsonObject
        {
            ["parentEntityKey"] = "core.credential",
            ["parentId"] = document.Id.ToString(),
            ["body"] = "Gizli not",
        });

        Assert.Empty(await ListAsync(reader));
        var byOwner = $"{Credentials}?ownerId={s.StaffCard}";
        var filtered = (await reader.GetFromJsonAsync<RecordPageResponse>(byOwner))!;
        Assert.Empty(filtered.Items);
        Assert.Equal(0, filtered.TotalCount);
        Assert.Equal(1, (await officer.GetFromJsonAsync<RecordPageResponse>(byOwner))!.TotalCount); // süzgeç belgeyi gerçekten buluyor
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"{Credentials}/{document.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"{Credentials}/{document.Id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/files?entityKey=core.credential&recordId={document.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/files/{file.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"{Notes}/{note.Id}")).StatusCode);
        var notes = await reader.GetAsync($"{Notes}?parentEntityKey=core.credential&parentId={document.Id}");
        Assert.DoesNotContain("Gizli not", await notes.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Bağlı kullanıcı kendi belgesini okur ama değiştiremez.
        Assert.Equal([document.Id], (await ListAsync(staff)).Select(c => c.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PutAsJsonAsync($"{Credentials}/{document.Id}",
            new RecordWriteRequest(new JsonObject { ["status"] = "revoked" }, document.Version))).StatusCode);

        // Destek erişimine dönen üyelik "kendi kartı" sayılmaz.
        using (var scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == s.Staff.Id && m.TenantId == s.TenantId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
            Guid membershipId = await factory.GetMembershipIdAsync(s.Staff.Id, s.TenantId);
            db.SupportAccessGrants.Add(new SupportAccessGrant(s.TenantId, s.Staff.Id, membershipId, "Özlük erişimi sınaması", DateTimeOffset.UtcNow, 30));
            await db.SaveChangesAsync();
        }

        using var support = await LoginAsync(s.Staff);
        Assert.Empty(await ListAsync(support));
        Assert.Equal(HttpStatusCode.NotFound, (await support.GetAsync($"{Credentials}/{document.Id}")).StatusCode);
    }

    [Fact]
    public async Task Another_tenants_documents_and_files_are_invisible()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var officerA = await LoginAsync(a.Officer);
        using var officerB = await LoginAsync(b.Officer);
        var document = await PostAsync(officerA, Credentials, Credential(a.StaffCard, "ISO-1"));
        using (var form = Form(document.Id, "A.pdf"))
        {
            Assert.Equal(HttpStatusCode.Created, (await officerA.PostAsync("/api/files", form)).StatusCode);
        }

        var file = Assert.Single(await FilesAsync(officerA, document.Id));

        Assert.Empty(await ListAsync(officerB));
        Assert.Equal(HttpStatusCode.NotFound, (await officerB.GetAsync($"{Credentials}/{document.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officerB.GetAsync($"/api/files/{file.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officerB.PutAsJsonAsync($"{Credentials}/{document.Id}",
            new RecordWriteRequest(new JsonObject { ["status"] = "revoked" }, document.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await officerB.DeleteAsync($"{Credentials}/{document.Id}?version={document.Version}")).StatusCode);
        Assert.Equal(document.Version, (await officerA.GetFromJsonAsync<RecordResponse>($"{Credentials}/{document.Id}"))!.Version);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await officerB.PostAsJsonAsync(Credentials, new RecordWriteRequest(Credential(a.StaffCard, "ISO-2")))).StatusCode);
    }

    // --- yardımcılar ---

    private sealed record Setup(
        Guid TenantId, ModulixUser Officer, ModulixUser Writer, ModulixUser Staff, ModulixUser Reader, Guid StaffCard, Guid WriterCard, Guid OtherCard);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "hr", enabled: true);
        var officer = await factory.CreateUserAsync(tenant);
        var writer = await factory.CreateUserAsync(tenant);
        var staff = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [EmployeesRead, EmployeesWrite, EmployeesPersonal], Scope.All, officer);
        await factory.CreateRoleAsync(tenant.Id, [EmployeesRead, EmployeesWrite], Scope.All, writer);
        await factory.CreateRoleAsync(tenant.Id, [EmployeesRead], Scope.Own, staff, reader);

        using var client = await LoginAsync(officer);
        var staffCard = await CardAsync(client, "Selin", staff.Id);
        var writerCard = await CardAsync(client, "Yazan", writer.Id);
        var otherCard = await CardAsync(client, "Başka", null);
        return new Setup(tenant.Id, officer, writer, staff, reader, staffCard, writerCard, otherCard);
    }

    private static async Task<Guid> CardAsync(HttpClient client, string name, Guid? userId)
    {
        var person = await PostAsync(client, People, new JsonObject { ["firstName"] = name, ["lastName"] = "Deneme" });
        var values = new JsonObject { ["personId"] = person.Id.ToString(), ["hireDate"] = "2024-01-02" };
        if (userId is { } user)
        {
            values["userId"] = user.ToString();
        }

        return (await PostAsync(client, Employees, values)).Id;
    }

    private static JsonObject Credential(Guid employeeId, string no) => new()
    {
        ["ownerEntityKey"] = "hr.employee",
        ["ownerId"] = employeeId.ToString(),
        ["typeKey"] = "EmploymentContract",
        ["documentNo"] = no,
    };

    private static MultipartFormDataContent Form(Guid credentialId, string fileName)
    {
        var file = new ByteArrayContent([.. Pdf, .. Encoding.ASCII.GetBytes(Guid.NewGuid().ToString())]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent
        {
            { new StringContent("core.credential"), "entityKey" },
            { new StringContent(credentialId.ToString()), "recordId" },
            { file, "file", fileName },
        };
    }

    private static async Task<List<StoredFileDto>> FilesAsync(HttpClient client, Guid credentialId) =>
        (await client.GetFromJsonAsync<List<StoredFileDto>>($"/api/files?entityKey=core.credential&recordId={credentialId}"))!;

    private static async Task<IReadOnlyList<RecordResponse>> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<RecordPageResponse>($"{Credentials}?pageSize=50"))!.Items;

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
}
