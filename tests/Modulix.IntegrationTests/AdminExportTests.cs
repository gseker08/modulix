using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Account;
using Modulix.Shared.Auth;
using Modulix.Shared.Users;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kullanıcı ve ekip CSV dışa aktarması (GET /api/users/export, /api/teams/export): BOM, başlık, satırlar, formül kaçışı, liste ile aynı
/// süzgeç, denetim kaydı, tenant izolasyonu ve yetki.
/// </summary>
public class AdminExportTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task User_csv_has_bom_header_rows_and_escapes_formulas_and_is_audited()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        var formula = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await RenameAsync(formula.Id, "=cmd|' /C calc'!A0");
        using var client = await LoginAsync(admin);

        var response = await client.GetAsync("/api/users/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/csv", response.Content.Headers.ContentType!.MediaType);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        string csv = Encoding.UTF8.GetString(bytes)[1..];
        string[] lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Ad;E-posta;Departman;Roller;Durum;Son giriş;Devralınan roller", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Contains(lines, l => l.Contains(admin.Email!) && l.Contains("Etkin"));
        // Formül başlatan ad ham yazılmaz.
        Assert.DoesNotContain(lines, l => l.StartsWith("=cmd", StringComparison.Ordinal) || l.StartsWith("\"=cmd", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains(formula.Email!) && l.Contains("'=cmd"));

        // Liste ile aynı süzgeç: arama tek satıra daraltır.
        var filtered = await (await client.GetAsync($"/api/users/export?search={Uri.EscapeDataString(admin.Email!)}")).Content.ReadAsStringAsync();
        Assert.Equal(2, filtered.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);

        using var scope = factory.OpenScope(tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.True(await db.AuditLog.AsNoTracking().AnyAsync(a =>
            a.EntityKey == CoreModule.AuditedEntityKeys.Membership && a.Action == AuditAction.Exported));
    }

    [Fact]
    public async Task User_csv_does_not_contain_other_tenants_users_and_is_closed_to_members_without_permission()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        var adminA = await factory.CreateUserAsync(a);
        var outsider = await factory.CreateUserAsync(a);
        var userB = await factory.CreateUserAsync(b);
        await factory.MakeAdministratorAsync(a.Id, adminA);
        using var admin = await LoginAsync(adminA);

        string csv = await (await admin.GetAsync("/api/users/export")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(userB.Email!, csv);
        Assert.Contains(outsider.Email!, csv);

        using var denied = await LoginAsync(outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.GetAsync("/api/users/export")).StatusCode);
    }

    [Fact]
    public async Task Team_csv_happy_path_and_forbidden_without_permission()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using var client = await LoginAsync(admin);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Satış Ekibi", "Saha"))).StatusCode);

        var response = await client.GetAsync("/api/teams/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        string[] lines = Encoding.UTF8.GetString(bytes)[1..].Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Ad;Açıklama;Üye sayısı", lines[0]);
        Assert.Contains("Satış Ekibi;Saha;0", lines);

        using var denied = await LoginAsync(outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.GetAsync("/api/teams/export")).StatusCode);
    }

    [Fact]
    public async Task User_and_team_csv_headers_follow_the_users_language()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using var client = await LoginAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/account/language", new UpdateLanguageRequest("en"))).StatusCode);

        string users = Encoding.UTF8.GetString(await client.GetByteArrayAsync("/api/users/export"))[1..];
        string teams = Encoding.UTF8.GetString(await client.GetByteArrayAsync("/api/teams/export"))[1..];

        Assert.Equal("Name;Email;Department;Roles;Status;Last sign-in;Inherited roles", users.Split("\r\n")[0]);
        Assert.Contains(";Active;", users, StringComparison.Ordinal);
        Assert.Equal("Name;Description;Member count", teams.Split("\r\n")[0]);
    }

    private async Task RenameAsync(Guid userId, string name)
    {
        using var scope = factory.OpenScope(null);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE platform.Users SET DisplayName = {name} WHERE Id = {userId}");
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
