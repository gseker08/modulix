using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Talep yanıt süresi: Yeni'den çıkış (onay, ret, iptal) yanıt anını sunucu saatiyle yazar, kayıt ucundan yazılamaz; pano ortalama yanıt süresini,
/// hedef saati ve hedefi aşan bekleyen talepleri verir. Mutlu yol, ayar doğrulaması, tenant izolasyonu, şirket kapsamı, yetki ve salt okunur lisans.
/// </summary>
public class LogisticsRequestResponseTimeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";
    private const string Dashboard = "/api/logistics/dashboard";
    private const string TargetKey = "logistics.request-response-target-hours";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Approval_stamps_the_response_time_and_opens_the_shipment()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        DateTimeOffset before = DateTimeOffset.UtcNow.AddMinutes(-1);
        var request = await PostAsync(admin, Requests, Request(s.CustomerId));
        Assert.Null(RespondedAt(request));

        var approved = await ActAsync(admin, request, "approve");
        Assert.NotNull(approved.Values["shipmentId"]);
        var stored = await GetAsync(admin, $"{Requests}/{request.Id}");
        DateTimeOffset responded = RespondedAt(stored)!.Value;
        Assert.True(responded >= before);
        Assert.True(responded <= DateTimeOffset.UtcNow.AddMinutes(1));
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("cancel")]
    public async Task Rejection_and_cancellation_from_new_stamp_the_response_time(string action)
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var request = await PostAsync(admin, Requests, Request(s.CustomerId));

        await ActAsync(admin, request, action, "Kapasite yok");
        Assert.NotNull(RespondedAt(await GetAsync(admin, $"{Requests}/{request.Id}")));
    }

    [Fact]
    public async Task A_new_request_has_no_response_time_and_the_record_endpoint_cannot_write_it()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var request = await PostAsync(admin, Requests, Request(s.CustomerId));
        Assert.Null(RespondedAt(request));

        JsonObject values = Request(s.CustomerId);
        values["respondedAt"] = DateTimeOffset.UtcNow.ToString("o");
        var response = await admin.PutAsJsonAsync($"{Requests}/{request.Id}", new RecordWriteRequest(values, request.Version));
        Assert.True((int)response.StatusCode < 500, await response.Content.ReadAsStringAsync());
        Assert.Null(RespondedAt(await GetAsync(admin, $"{Requests}/{request.Id}")));
    }

    [Fact]
    public async Task Dashboard_averages_the_response_minutes_of_answered_requests()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var first = await PostAsync(admin, Requests, Request(s.CustomerId));
        var second = await PostAsync(admin, Requests, Request(s.CustomerId));
        await ActAsync(admin, first, "approve");
        await ActAsync(admin, second, "approve");
        await ShiftCreatedAsync(s.TenantId, first.Id, TimeSpan.FromMinutes(60));
        await ShiftCreatedAsync(s.TenantId, second.Id, TimeSpan.FromMinutes(120));

        var board = (await admin.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!;
        Assert.InRange(board.Requests!.AvgResponseMinutes!.Value, 88, 92);
    }

    [Fact]
    public async Task Without_a_target_nothing_is_overdue_and_with_one_only_old_new_requests_count()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var board = (await admin.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!;
        Assert.Null(board.Requests!.TargetHours);
        Assert.Null(board.Requests.AvgResponseMinutes);
        Assert.Equal(0, board.Requests.OverdueAwaiting);

        var oldNew = await PostAsync(admin, Requests, Request(s.CustomerId));
        var oldAnswered = await PostAsync(admin, Requests, Request(s.CustomerId));
        await PostAsync(admin, Requests, Request(s.CustomerId)); // taze: hedefi aşmadı
        await ActAsync(admin, oldAnswered, "approve");
        await ShiftCreatedAsync(s.TenantId, oldNew.Id, TimeSpan.FromHours(2));
        await ShiftCreatedAsync(s.TenantId, oldAnswered.Id, TimeSpan.FromHours(2));

        // Hedef yokken eski talep de sayılmaz.
        Assert.Equal(0, (await admin.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!.Requests!.OverdueAwaiting);

        await SetSettingAsync(admin, TargetKey, "1");
        board = (await admin.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!;
        Assert.Equal(1, board.Requests!.TargetHours);
        Assert.Equal(1, board.Requests.OverdueAwaiting);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("721")]
    [InlineData("abc")]
    public async Task An_invalid_target_setting_is_rejected(string value)
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        SettingDto setting = (await admin.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == TargetKey);
        var response = await admin.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [TargetKey] = new(value, setting.Version) }));
        int status = (int)response.StatusCode;
        Assert.True(status is >= 400 and < 500, $"{status}: {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task Another_tenants_responses_and_overdue_requests_do_not_enter_the_dashboard()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        await SetSettingAsync(adminB, TargetKey, "1");
        var answered = await PostAsync(adminB, Requests, Request(b.CustomerId));
        var waiting = await PostAsync(adminB, Requests, Request(b.CustomerId));
        await ActAsync(adminB, answered, "approve");
        await ShiftCreatedAsync(b.TenantId, answered.Id, TimeSpan.FromHours(5));
        await ShiftCreatedAsync(b.TenantId, waiting.Id, TimeSpan.FromHours(5));

        var boardB = (await adminB.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!;
        Assert.NotNull(boardB.Requests!.AvgResponseMinutes);
        Assert.Equal(1, boardB.Requests.OverdueAwaiting);

        var boardA = (await adminA.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!;
        Assert.Null(boardA.Requests!.AvgResponseMinutes);
        Assert.Null(boardA.Requests.TargetHours);
        Assert.Equal(0, boardA.Requests.OverdueAwaiting);
    }

    [Fact]
    public async Task Without_the_requests_read_permission_the_section_is_missing_and_without_approve_the_approval_is_forbidden()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var shipmentsOnly = await LoginAsync(s.ShipmentsOnly);
        using var writer = await LoginAsync(s.Writer);
        var request = await PostAsync(admin, Requests, Request(s.CustomerId));

        Assert.Null((await shipmentsOnly.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!.Requests);

        var response = await writer.PostAsJsonAsync($"/api/logistics/requests/{request.Id}/actions", new RunLogisticsActionRequest("approve", request.Version, null));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(RespondedAt(await GetAsync(admin, $"{Requests}/{request.Id}")));
    }

    [Fact]
    public async Task Another_companys_response_times_are_not_averaged()
    {
        var s = await SetUpAsync();
        using var userA = await LoginAsync(s.UserA);
        using var userB = await LoginAsync(s.UserB);
        var requestB = await PostAsync(userB, Requests, Request(s.CustomerId));
        await ActAsync(userB, requestB, "approve");
        await ShiftCreatedAsync(s.TenantId, requestB.Id, TimeSpan.FromMinutes(300));

        Assert.Null((await userA.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!.Requests!.AvgResponseMinutes);
        Assert.InRange((await userB.GetFromJsonAsync<LogisticsDashboardDto>(Dashboard))!.Requests!.AvgResponseMinutes!.Value, 299, 303);
    }

    [Fact]
    public async Task A_read_only_license_blocks_the_approval_and_leaves_no_stamp()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var request = await PostAsync(admin, Requests, Request(s.CustomerId));

        await factory.SetEntitlementEndAsync(s.TenantId, "logistics", DateTimeOffset.UtcNow.AddDays(-20));
        var response = await admin.PostAsJsonAsync($"/api/logistics/requests/{request.Id}/actions", new RunLogisticsActionRequest("approve", request.Version, null));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        await factory.SetEntitlementEndAsync(s.TenantId, "logistics", null);
        Assert.Null(RespondedAt(await GetAsync(admin, $"{Requests}/{request.Id}")));
    }

    // --- yardımcılar ---

    private sealed record Setup(
        Guid TenantId, Guid CustomerId, ModulixUser Admin, ModulixUser UserA, ModulixUser UserB, ModulixUser ShipmentsOnly, ModulixUser Writer);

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
        var shipmentsOnly = await factory.CreateUserAsync(tenant);
        var writer = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(userA.Id, tenant.Id), company.Id);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(writer.Id, tenant.Id), company.Id);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(userB.Id, tenant.Id), second.Id);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite, RequestsApprove, ShipmentsRead, ShipmentsWrite], Scope.All, userA, userB);
        await factory.CreateRoleAsync(tenant.Id, [ShipmentsRead], Scope.All, shipmentsOnly);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite], Scope.All, writer);

        using var adminClient = await LoginAsync(admin);
        var customer = await PostAsync(adminClient, "/api/records/core.party",
            new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        return new Setup(tenant.Id, customer.Id, admin, userA, userB, shipmentsOnly, writer);
    }

    private static JsonObject Request(Guid customer) => new()
    {
        ["customerPartyId"] = customer.ToString(),
        ["pickupCity"] = "Ankara",
        ["deliveryCity"] = "İzmir",
        ["pickupDate"] = Iso(Today.AddDays(2)),
        ["cargoDescription"] = "24 palet gıda",
        ["weightKg"] = 12_000,
    };

    private static DateTimeOffset? RespondedAt(RecordResponse record) =>
        record.Values["respondedAt"]?.GetValue<string>() is { Length: > 0 } text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture) : null;

    // Talebin oluşturulma anı doğrudan veritabanında geriye çekilir (bekleme süresini simüle eder).
    private async Task ShiftCreatedAsync(Guid tenantId, Guid requestId, TimeSpan back)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        int rows = await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE [logistics].[TransportRequests] SET [CreatedAt] = DATEADD(second, {-(int)back.TotalSeconds}, [CreatedAt]) WHERE [Id] = {requestId} AND [TenantId] = {tenantId}");
        Assert.Equal(1, rows);
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<RecordResponse> ActAsync(HttpClient client, RecordResponse record, string action, string? reason = null)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/requests/{record.Id}/actions", new RunLogisticsActionRequest(action, record.Version, reason));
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

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
