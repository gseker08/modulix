using System.Net;
using System.Net.Http.Json;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// "Erişimi denetle" ucu (ADR-0069, PR-4a): mutlu yol (sahip, paylaşımla okuma, paylaşımsız hiçbir hak), hata (bilinmeyen kullanıcı),
/// tenant izolasyonu (başka tenant kaydı 404) ve yetki (core.access.check olmayan başkasını sorgulayamaz, kendini sorgulayabilir).
/// </summary>
public class AccessCheckTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string CheckAccess = CoreModule.Permissions.CheckAccess;
    private static readonly string[] OwnerAccess = [CompaniesRead, CompaniesWrite, CompaniesShare];
    private static readonly string[] TargetAccess = [CompaniesRead, CompaniesWrite];
    private static readonly string[] CheckerAccess = [CompaniesRead, CheckAccess];
    private static readonly string[] ReaderAccess = [CompaniesRead];

    [Fact]
    public async Task Owner_shared_and_unshared_users_get_explained_rights()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var checker = await LoginAsync(env.Checker);
        var company = await CreateCompanyAsync(owner, "Denetlenen");

        // Sahip kendi kaydında hak sahibidir (kendini sorgulamak için userId verilmez); sahibi de bildirilir.
        var self = await GetCheckAsync(owner, company.Id, null);
        Assert.Equal(env.Owner.Id, self.UserId);
        Assert.Equal(env.Owner.Id, self.OwnerUserId);
        Assert.True(Right(self, RecordShareRightsDto.Read).Allowed);
        Assert.Equal(RecordAccessReasonDto.OwnerScope, Right(self, RecordShareRightsDto.Update).Reason);
        Assert.True(Right(self, RecordShareRightsDto.Share).Allowed);

        // Paylaşımsız kullanıcı hiçbir hakka sahip değildir.
        var none = await GetCheckAsync(checker, company.Id, env.Target.Id);
        Assert.Equal(5, none.Rights.Count);
        Assert.All(none.Rights, r =>
        {
            Assert.False(r.Allowed);
            Assert.Equal(RecordAccessReasonDto.OutOfScope, r.Reason);
        });
        Assert.Empty(none.Shares);

        // Okuma + Güncelleme paylaşımı: yalnızca o haklar, doğrudan paylaşım nedeniyle.
        var put = await owner.PutAsJsonAsync(
            $"/api/crm/companies/{company.Id}/shares",
            new SaveRecordShareRequest(RecordShareTargetKindDto.User, env.Target.Id, RecordShareRightsDto.Update));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var shared = await GetCheckAsync(checker, company.Id, env.Target.Id);
        Assert.Equal(RecordAccessReasonDto.ShareDirect, Right(shared, RecordShareRightsDto.Read).Reason);
        Assert.True(Right(shared, RecordShareRightsDto.Update).Allowed);
        Assert.False(Right(shared, RecordShareRightsDto.Delete).Allowed);
        Assert.False(Right(shared, RecordShareRightsDto.Assign).Allowed);
        Assert.False(Right(shared, RecordShareRightsDto.Share).Allowed);
        var row = Assert.Single(shared.Shares);
        Assert.Equal(RecordShareRightsDto.Read | RecordShareRightsDto.Update, row.Rights);
    }

    [Fact]
    public async Task Unknown_or_foreign_user_is_422()
    {
        var env = await SetUpAsync();
        using var checker = await LoginAsync(env.Checker);
        using var owner = await LoginAsync(env.Owner);
        var company = await CreateCompanyAsync(owner, "Hata");
        var other = await factory.CreateTenantAsync();
        var foreign = await factory.CreateUserAsync(other);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await checker.GetAsync($"/api/crm/companies/{company.Id}/access-check?userId={Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await checker.GetAsync($"/api/crm/companies/{company.Id}/access-check?userId={foreign.Id}")).StatusCode);
    }

    [Fact]
    public async Task Record_of_another_tenant_is_404()
    {
        var env = await SetUpAsync();
        using var checker = await LoginAsync(env.Checker);
        var other = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(other.Id, "crm", enabled: true);
        var foreignOwner = await factory.CreateUserAsync(other);
        await factory.CreateRoleAsync(other.Id, [.. OwnerAccess], Scope.All, foreignOwner);
        using var foreign = await LoginAsync(foreignOwner);
        var foreignCompany = await CreateCompanyAsync(foreign, "Yabancı");

        Assert.Equal(HttpStatusCode.NotFound, (await checker.GetAsync($"/api/crm/companies/{foreignCompany.Id}/access-check")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await checker.GetAsync($"/api/crm/companies/{foreignCompany.Id}/access-check?userId={env.Target.Id}")).StatusCode);
    }

    [Fact]
    public async Task Checking_someone_else_requires_the_check_permission()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var reader = await LoginAsync(env.Reader);
        var company = await CreateCompanyAsync(owner, "Yetki");

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/crm/companies/{company.Id}/access-check?userId={env.Target.Id}")).StatusCode);
        var self = await GetCheckAsync(reader, company.Id, env.Reader.Id);
        Assert.Equal(env.Reader.Id, self.UserId);
        Assert.True(Right(self, RecordShareRightsDto.Read).Allowed);
        Assert.False(Right(self, RecordShareRightsDto.Update).Allowed);
        Assert.Equal(RecordAccessReasonDto.PermissionMissing, Right(self, RecordShareRightsDto.Update).Reason);

        // Kayıt çağırana okunamıyorsa (Own kapsamlı hedef sorgulayıcı) 404, varlığı sızmaz.
        using var target = await LoginAsync(env.Target);
        Assert.Equal(HttpStatusCode.NotFound, (await target.GetAsync($"/api/crm/companies/{company.Id}/access-check")).StatusCode);
    }

    private static RecordAccessRightDto Right(RecordAccessCheckDto dto, int right) => dto.Rights.Single(r => r.Right == right);

    private static async Task<RecordAccessCheckDto> GetCheckAsync(HttpClient client, Guid recordId, Guid? userId)
    {
        string query = userId is { } id ? $"?userId={id}" : string.Empty;
        var response = await client.GetAsync($"/api/crm/companies/{recordId}/access-check{query}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordAccessCheckDto>())!;
    }

    private sealed record Env(Tenant Tenant, ModulixUser Owner, ModulixUser Target, ModulixUser Checker, ModulixUser Reader);

    private async Task<Env> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var owner = await factory.CreateUserAsync(tenant);
        var target = await factory.CreateUserAsync(tenant);
        var checker = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [.. OwnerAccess], Scope.Own, owner);
        await factory.CreateRoleAsync(tenant.Id, [.. TargetAccess], Scope.Own, target);
        await factory.CreateRoleAsync(tenant.Id, [.. CheckerAccess], Scope.All, checker);
        await factory.CreateRoleAsync(tenant.Id, [.. ReaderAccess], Scope.All, reader);
        return new Env(tenant, owner, target, checker, reader);
    }

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
