using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Sürücü kartının kullanıcı bağı (<c>userId</c>). Mutlu yol (bağlama, kaldırma, denetim kaydı), doğrulama (yinelenen, destek, etkin olmayan
/// ve başka tenant kullanıcısı reddedilir; değişmeyen etkin olmayan değer kabul edilir), tenant izolasyonu ve yetki (sürücü yazma izni ve
/// "Tümü" kapsamlı sefer okuma birlikte gerekir).
/// </summary>
public class LogisticsDriverUserTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Drivers = "/api/records/logistics.driver";
    private const string People = "/api/records/core.person";
    private const string NotMember = "Kullanıcı bu kuruluşun üyesi değil.";
    private const string Taken = "Bu kullanıcı başka bir sürücü kartına bağlı.";

    [Fact]
    public async Task A_driver_can_be_linked_to_a_user_and_unlinked_with_an_audit_trail()
    {
        var s = await SetUpAsync();
        using var writer = await LoginAsync(s.Writer);

        var driver = await PostAsync(writer, Drivers, await DriverAsync(writer, "Bir", s.Member.Id));
        Assert.Equal(s.Member.Id, User(driver));

        var unlinked = await PutAsync(writer, driver, new JsonObject { ["userId"] = null });
        Assert.Null(User(unlinked));
        var linked = await PutAsync(writer, unlinked, new JsonObject { ["userId"] = s.Member.Id.ToString() });
        Assert.Equal(s.Member.Id, User(linked));

        using var admin = await LoginAsync(s.Admin);
        var history = (await admin.GetFromJsonAsync<AuditPageResponse>($"{Drivers}/{driver.Id}/history"))!;
        Assert.Contains(history.Items, h => h.Action == AuditOperation.Updated && h.Changes.Any(c => c.Field == "userId"));
    }

    [Fact]
    public async Task Only_a_free_active_member_of_the_same_tenant_can_be_linked()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var writer = await LoginAsync(s.Writer);
        await PostAsync(writer, Drivers, await DriverAsync(writer, "Bir", s.Member.Id));
        var second = await PostAsync(writer, Drivers, await DriverAsync(writer, "İki", null));
        await factory.DisableMembershipAsync(s.Disabled.Id, s.TenantId);
        await MakeSupportAsync(s.TenantId, s.Support.Id);

        foreach (Guid user in new[] { Guid.NewGuid(), other.Member.Id, s.Disabled.Id, s.Support.Id })
        {
            Assert.Equal([NotMember], (await ValidationProblemAsync(await UpdateAsync(writer, second, user))).Errors["userId"]);
        }

        Assert.Equal([Taken], (await ValidationProblemAsync(await UpdateAsync(writer, second, s.Member.Id))).Errors["userId"]);
        var created = await writer.PostAsJsonAsync(Drivers, new RecordWriteRequest(await DriverAsync(writer, "Üç", s.Member.Id)));
        Assert.Equal([Taken], (await ValidationProblemAsync(created)).Errors["userId"]);
    }

    [Fact]
    public async Task An_unchanged_link_is_accepted_after_the_member_is_disabled()
    {
        var s = await SetUpAsync();
        using var writer = await LoginAsync(s.Writer);
        var driver = await PostAsync(writer, Drivers, await DriverAsync(writer, "Bir", s.Member.Id));
        await factory.DisableMembershipAsync(s.Member.Id, s.TenantId);

        var updated = await PutAsync(writer, driver, new JsonObject { ["userId"] = s.Member.Id.ToString(), ["notes"] = "Gece hattı" });

        Assert.Equal(s.Member.Id, User(updated));
    }

    [Fact]
    public async Task Linking_needs_the_driver_write_permission_and_an_unrestricted_trip_scope()
    {
        var s = await SetUpAsync();
        using var writer = await LoginAsync(s.Writer);
        using var reader = await LoginAsync(s.Reader);
        using var restricted = await LoginAsync(s.Restricted);
        var driver = await PostAsync(writer, Drivers, await DriverAsync(writer, "Bir", null));

        Assert.Equal(HttpStatusCode.Forbidden, (await UpdateAsync(reader, driver, s.Member.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UpdateAsync(restricted, driver, s.Restricted.Id)).StatusCode);
        var created = await restricted.PostAsJsonAsync(Drivers, new RecordWriteRequest(await DriverAsync(restricted, "İki", s.Restricted.Id)));
        Assert.Equal(HttpStatusCode.Forbidden, created.StatusCode);

        // Bağı değiştirmeyen düzenlemeler kısıtlı kullanıcıda da çalışır; kaldırmak ise yine kısıtsız kapsam ister.
        var linked = await PutAsync(writer, driver, new JsonObject { ["userId"] = s.Member.Id.ToString() });
        var noted = await PutAsync(restricted, linked, new JsonObject { ["userId"] = s.Member.Id.ToString(), ["notes"] = "Not" });
        Assert.Equal(HttpStatusCode.Forbidden, (await UpdateAsync(restricted, noted, null)).StatusCode);
    }

    [Fact]
    public async Task A_restricted_scope_writer_can_create_and_edit_cards_without_touching_the_link()
    {
        var s = await SetUpAsync();
        using var writer = await LoginAsync(s.Writer);
        using var restricted = await LoginAsync(s.Restricted);

        // userId hiç gönderilmeden kart açılır ve düzenlenir.
        var created = await PostAsync(restricted, Drivers, await DriverAsync(restricted, "Bir", null));
        Assert.Null(User(created));
        var edited = await PutAsync(restricted, created, new JsonObject { ["notes"] = "Gündüz hattı" });
        Assert.Equal("Gündüz hattı", edited.Values["notes"]!.GetValue<string>());
        Assert.Null(User(edited));

        // Bağlı kartta userId gönderilmezse bağ korunur; aynı değerle gönderilirse de düzenleme geçer.
        var linked = await PutAsync(writer, edited, new JsonObject { ["userId"] = s.Member.Id.ToString() });
        var omitted = await PutAsync(restricted, linked, new JsonObject { ["notes"] = "Gece hattı" });
        Assert.Equal("Gece hattı", omitted.Values["notes"]!.GetValue<string>());
        Assert.Equal(s.Member.Id, User(omitted));

        var unchanged = await PutAsync(restricted, omitted, new JsonObject { ["userId"] = s.Member.Id.ToString(), ["notes"] = "Hafta sonu" });
        Assert.Equal("Hafta sonu", unchanged.Values["notes"]!.GetValue<string>());
        Assert.Equal(s.Member.Id, User(unchanged));
    }

    [Fact]
    public async Task Another_tenant_can_neither_see_nor_link_the_driver()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var writer = await LoginAsync(s.Writer);
        using var stranger = await LoginAsync(other.Writer);
        var driver = await PostAsync(writer, Drivers, await DriverAsync(writer, "Bir", null));

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"{Drivers}/{driver.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UpdateAsync(stranger, driver, other.Member.Id)).StatusCode);

        // Aynı kullanıcı kimliği başka tenant'ın tekilliğine girmez: yabancı tenant kendi üyesini bağlar.
        await PutAsync(writer, driver, new JsonObject { ["userId"] = s.Member.Id.ToString() });
        var own = await PostAsync(stranger, Drivers, await DriverAsync(stranger, "Bir", other.Member.Id));
        Assert.Equal(other.Member.Id, User(own));
    }

    // --- yardımcılar ---

    private sealed record Setup(
        Guid TenantId, ModulixUser Admin, ModulixUser Writer, ModulixUser Reader, ModulixUser Restricted, ModulixUser Member, ModulixUser Disabled, ModulixUser Support);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var writer = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var restricted = await factory.CreateUserAsync(tenant);
        var member = await factory.CreateUserAsync(tenant);
        var disabled = await factory.CreateUserAsync(tenant);
        var support = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id, [DriversRead, DriversWrite, TripsRead], Scope.All, writer);
        await factory.CreateRoleAsync(tenant.Id, [DriversRead, TripsRead], Scope.All, reader);
        await factory.CreateRoleAsync(tenant.Id, [DriversRead, DriversWrite, TripsRead], Scope.Own, restricted);
        return new Setup(tenant.Id, admin, writer, reader, restricted, member, disabled, support);
    }

    // Destek üyeliği (MembershipStatus.Support = 4): etkin üye sayılmaz. Platform tablosu Row-Level Security dışındadır.
    private async Task MakeSupportAsync(Guid tenantId, Guid userId) =>
        Assert.Equal(1, await factory.ScalarAsync<int>(null,
            "UPDATE [platform].[Memberships] SET [Status] = 4 WHERE [TenantId] = @t AND [UserId] = @u; SELECT @@ROWCOUNT;", ("@t", tenantId), ("@u", userId)));

    private static async Task<JsonObject> DriverAsync(HttpClient client, string name, Guid? user)
    {
        var person = await PostAsync(client, People, new JsonObject { ["firstName"] = name, ["lastName"] = "Sürücü" });
        var values = new JsonObject { ["personId"] = person.Id.ToString() };
        if (user is { } id)
        {
            values["userId"] = id.ToString();
        }

        return values;
    }

    private static Task<HttpResponseMessage> UpdateAsync(HttpClient client, RecordResponse driver, Guid? user) =>
        client.PutAsJsonAsync($"{Drivers}/{driver.Id}", new RecordWriteRequest(new JsonObject { ["userId"] = user?.ToString() }, driver.Version));

    private static Guid? User(RecordResponse record) => record.Values["userId"] is { } node ? Guid.Parse(node.GetValue<string>()) : null;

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

    private static async Task<RecordResponse> PutAsync(HttpClient client, RecordResponse driver, JsonObject values)
    {
        var response = await client.PutAsJsonAsync($"{Drivers}/{driver.Id}", new RecordWriteRequest(values, driver.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
