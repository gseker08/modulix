using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modulix.AI;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Ai;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Settings;

namespace Modulix.IntegrationTests;

/// <summary>
/// Yapay zekâ geçidi ve kullanım defteri (ADR-0047 dilim 1). Gerçek sağlayıcı yoktur; kayıt tutan sahte sağlayıcı yalnızca testte kaydedilir
/// ve davranışını istekteki talimattan seçer. Geçidin ucu olmadığı için servis doğrudan bir istek kapsamından çağrılır.
/// </summary>
public sealed class AiGatewayTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string CoreAiSetting = "core.ai.enabled";
    private const int DailyCalls = 3;
    private const int DailyTokens = 1000;

    // ASCII: denetim JSON'unda kaçışlanmaz, "metin yazılmadı" iddiası boşa geçmez.
    private const string InstructionMarker = "TALIMAT-ISARETI-71";
    private const string InputMarker = "GIRDI-ISARETI-72";
    private const string ReplyMarker = "YANIT-ISARETI-73";
    private const string ErrorMarker = "HATA-ISARETI-74";

    private static readonly FakeProvider Provider = new();
    private static readonly CapturingLogs Logs = new();

    private sealed record Env(Tenant Tenant, Guid UserId, Guid MembershipId, HttpClient Client);

    private WebApplicationFactory<Program> Host => factory.SharedHost("ai", builder =>
    {
        builder.UseSetting("Ai:Quota:DailyCalls", DailyCalls.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Ai:Quota:DailyTokens", DailyTokens.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureTestServices(services =>
        {
            services.AddLogging(logging => logging.AddProvider(Logs).AddFilter<CapturingLogs>(null, LogLevel.Trace));
            services.RemoveAll<IAiModelProvider>();
            services.AddSingleton<IAiModelProvider>(Provider);
            services.RemoveAll<AiGatewayLimits>();
            services.AddSingleton(new AiGatewayLimits { Timeout = TimeSpan.FromSeconds(2) });
        });
    });

    // ---- Mutlu yol ----

    [Fact]
    public async Task A_call_is_written_to_the_ledger_and_audit_without_any_text()
    {
        Env env = await StartAsync();

        AiResponse response = await CallAsync(env, "echo");

        Assert.Equal(AiResultCode.Ok, response.Code);
        Assert.Contains(ReplyMarker, response.Text!, StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync(env.Tenant, "Status = 2 AND InputTokens = 11 AND OutputTokens = 7 AND Model = 'sahte-1' AND Purpose = 'test.summary' AND DurationMs IS NOT NULL AND CompletedAt IS NOT NULL"));
        string audit = await AuditAsync(env.Tenant);
        Assert.Contains("model.complete", audit, StringComparison.Ordinal);
        Assert.Contains("sahte-1", audit, StringComparison.Ordinal);
        await AssertNoTextStoredAsync(env.Tenant);
    }

    // ---- Hata ve doğrulama ----

    [Theory]
    [InlineData("fail", AiResultCode.ProviderError, AiCallStatus.ProviderError)]
    [InlineData("hang", AiResultCode.Timeout, AiCallStatus.Timeout)]
    public async Task A_failed_call_leaves_a_finished_row_and_no_error_text(string mode, AiResultCode code, AiCallStatus status)
    {
        Env env = await StartAsync();

        AiResponse response = await CallAsync(env, mode);

        Assert.Equal(code, response.Code);
        Assert.Null(response.Text);
        Assert.Equal(1, await CountAsync(env.Tenant, $"Status = {(int)status}"));
        Assert.Equal(0, await CountAsync(env.Tenant, "Status = 1"));
        Assert.Contains(status.ToString(), await AuditAsync(env.Tenant), StringComparison.Ordinal);
        await AssertNoTextStoredAsync(env.Tenant);
    }

    [Fact]
    public async Task A_cancelled_call_is_still_recorded()
    {
        Env env = await StartAsync();
        using var cancellation = new CancellationTokenSource();
        Provider.OnHang = cancellation.Cancel;

        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CallAsync(env, "hang", cancellationToken: cancellation.Token));
        }
        finally
        {
            Provider.OnHang = null;
        }

        Assert.Equal(1, await CountAsync(env.Tenant, "Status = 5"));
    }

    [Theory]
    [InlineData("fail")]
    [InlineData("hang")]
    [InlineData("cancel")]
    public async Task An_unsuccessful_call_writes_only_its_ledger_row_and_audit_entry(string mode)
    {
        Env env = await StartAsync();
        const string audits = "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t";
        const string events = "SELECT COUNT(*) FROM platform.OutboxMessages WHERE TenantId = @t";
        int auditsBefore = await factory.ScalarAsync<int>(env.Tenant.Id, audits, ("@t", env.Tenant.Id));
        int eventsBefore = await factory.ScalarAsync<int>(env.Tenant.Id, events, ("@t", env.Tenant.Id));

        if (mode == "cancel")
        {
            await LeaveReservationAsync(env, AiCallStatus.Cancelled, 100);
        }
        else
        {
            Assert.NotEqual(AiResultCode.Ok, (await CallAsync(env, mode)).Code);
        }

        Assert.Equal(1, await CountAsync(env.Tenant, "1 = 1"));
        Assert.Equal(1, await CountAsync(env.Tenant, "Status <> 1 AND DurationMs IS NOT NULL AND CompletedAt IS NOT NULL"));
        Assert.Equal(auditsBefore + 1, await factory.ScalarAsync<int>(env.Tenant.Id, audits, ("@t", env.Tenant.Id)));
        Assert.Equal(eventsBefore, await factory.ScalarAsync<int>(env.Tenant.Id, events, ("@t", env.Tenant.Id)));
    }

    [Fact]
    public async Task Free_text_purpose_and_pending_changes_of_the_caller_are_refused()
    {
        Env env = await StartAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => CallAsync(env, "echo", purpose: "Ali Veli özeti"));

        using IServiceScope scope = OpenScope(env);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var role = await db.Roles.FirstAsync();
        db.Entry(role).State = EntityState.Modified;
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<IAiGateway>().CompleteAsync(Request("echo"), CancellationToken.None));

        Assert.Equal(0, await CountAsync(env.Tenant, "1 = 1"));
    }

    // ---- Kota ----

    [Fact]
    public async Task The_daily_quota_stops_calls_before_the_provider()
    {
        Env env = await StartAsync();
        for (int i = 0; i < DailyCalls; i++)
        {
            Assert.Equal(AiResultCode.Ok, (await CallAsync(env, "echo")).Code);
        }

        string input = $"asim-{Guid.NewGuid():N}";
        Assert.Equal(AiResultCode.QuotaExceeded, (await CallAsync(env, "echo", input)).Code);

        Assert.DoesNotContain(Provider.Requests, r => r.Input == input);
        Assert.Equal(DailyCalls, await CountAsync(env.Tenant, "1 = 1"));
    }

    [Fact]
    public async Task Concurrent_calls_do_not_exceed_the_quota()
    {
        Env env = await StartAsync();
        string input = $"paralel-{Guid.NewGuid():N}";

        AiResponse[] responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => CallAsync(env, "echo", input))));

        Assert.Equal(DailyCalls, responses.Count(r => r.Code == AiResultCode.Ok));
        Assert.Equal(10 - DailyCalls, responses.Count(r => r.Code == AiResultCode.QuotaExceeded));
        Assert.Equal(DailyCalls, Provider.Requests.Count(r => r.Input == input));
        Assert.Equal(DailyCalls, await CountAsync(env.Tenant, "1 = 1"));
    }

    [Theory]
    [InlineData(AiCallStatus.Pending)]
    [InlineData(AiCallStatus.Timeout)]
    [InlineData(AiCallStatus.Cancelled)]
    public async Task The_daily_token_quota_counts_reported_usage_and_kept_reservations(AiCallStatus kept)
    {
        const int reservation = 500;
        const int reported = 11 + 7;
        Env env = await StartAsync();
        Assert.Equal(AiResultCode.Ok, (await CallAsync(env, "echo")).Code);
        await LeaveReservationAsync(env, kept, reservation);
        Assert.Equal(1, await CountAsync(env.Tenant, $"Status = {(int)kept} AND ReservedTokens = {reservation} AND InputTokens + OutputTokens = 0"));

        string input = $"token-{Guid.NewGuid():N}";
        int free = DailyTokens - reported - reservation;
        Assert.Equal(AiResultCode.QuotaExceeded, (await CallAsync(env, "echo", input, maxOutputTokens: free + 1)).Code);
        Assert.DoesNotContain(Provider.Requests, r => r.Input == input);

        Assert.Equal(AiResultCode.Ok, (await CallAsync(env, "echo", input, maxOutputTokens: free)).Code);
    }

    [Fact]
    public async Task A_finished_row_cannot_be_completed_again()
    {
        Env env = await StartAsync();
        using IServiceScope scope = OpenScope(env);
        var ledger = scope.ServiceProvider.GetRequiredService<IAiUsageLedger>();
        Guid id = (await ledger.TryReserveAsync(new AiUsageReservation("test.summary", "sahte-1", 100), CancellationToken.None))!.Value;
        await ledger.CompleteAsync(id, new AiUsageResult(AiCallStatus.Ok, 11, 7, 1), CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ledger.CompleteAsync(id, new AiUsageResult(AiCallStatus.ProviderError, 0, 0, 1), CancellationToken.None));

        Assert.Equal(1, await CountAsync(env.Tenant, "Status = 2 AND InputTokens = 11 AND OutputTokens = 7"));
    }

    // ---- Kapalı ----

    [Fact]
    public async Task The_ai_setting_turned_off_disables_the_gateway()
    {
        Env env = await StartAsync();
        await SetSettingAsync(env.Client, CoreAiSetting, "false");
        string input = $"kapali-{Guid.NewGuid():N}";

        Assert.Equal(AiResultCode.Disabled, (await CallAsync(env, "echo", input)).Code);
        Assert.DoesNotContain(Provider.Requests, r => r.Input == input);
        Assert.Equal(0, await CountAsync(env.Tenant, "1 = 1"));
        await AssertRefusalsAuditedAsync(env.Tenant, AiResultCode.Disabled, 1, input);
    }

    [Fact]
    public async Task A_refusal_does_not_save_the_callers_pending_changes()
    {
        Env env = await StartAsync();
        await SetSettingAsync(env.Client, CoreAiSetting, "false");
        using IServiceScope scope = OpenScope(env);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var role = await db.Roles.FirstAsync();
        db.Entry(role).State = EntityState.Modified;

        AiResponse response = await scope.ServiceProvider.GetRequiredService<IAiGateway>().CompleteAsync(Request("echo"), CancellationToken.None);

        Assert.Equal(AiResultCode.Disabled, response.Code);
        Assert.Equal(EntityState.Modified, db.Entry(role).State);
        Assert.Equal(0, await RefusalCountAsync(env.Tenant, AiResultCode.Disabled));
    }

    // ---- Meşgul ----

    [Fact]
    public async Task A_quota_lock_timeout_returns_busy_without_calling_or_writing()
    {
        Env env = await StartAsync();
        string input = $"mesgul-{Guid.NewGuid():N}";
        using IServiceScope holderScope = OpenScope(env);
        var holder = holderScope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await holder.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // Aynı kilidi ayrı bağlantıda tutar; geçit kendi zaman aşımını (15 sn) bekler.
            await using var transaction = await holder.Database.BeginTransactionAsync();
            await holder.Database.ExecuteSqlRawAsync(
                "EXEC sys.sp_getapplock @Resource = {0}, @LockMode = N'Exclusive', @LockOwner = N'Transaction';", $"ai-quota:{env.Tenant.Id:N}");

            Assert.Equal(AiResultCode.Busy, (await CallAsync(env, "echo", input)).Code);
        });

        Assert.DoesNotContain(Provider.Requests, r => r.Input == input);
        Assert.Equal(0, await CountAsync(env.Tenant, "1 = 1"));
        Assert.Equal(AiResultCode.Ok, (await CallAsync(env, "echo", input)).Code);
    }

    [Fact]
    public async Task A_missing_or_read_only_license_and_a_read_only_request_are_refused()
    {
        Env env = await StartAsync();
        string input = $"lisans-{Guid.NewGuid():N}";

        using (IServiceScope scope = OpenScope(env))
        {
            var accessor = scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>();
            accessor.Current = accessor.Current! with { ReadOnly = true };
            var gateway = scope.ServiceProvider.GetRequiredService<IAiGateway>();
            Assert.Equal(AiResultCode.Forbidden, (await gateway.CompleteAsync(Request("echo", input), CancellationToken.None)).Code);
        }

        await AssertRefusalsAuditedAsync(env.Tenant, AiResultCode.Forbidden, 1, input);

        await factory.SetEntitlementEndAsync(env.Tenant.Id, AiModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));
        Assert.Equal(AiResultCode.NotLicensed, (await CallAsync(env, "echo", input)).Code);
        await factory.SetEntitlementEndAsync(env.Tenant.Id, AiModule.ModuleKey, null);
        await factory.SetModuleAsync(env.Tenant.Id, AiModule.ModuleKey, enabled: false);
        Assert.Equal(AiResultCode.NotLicensed, (await CallAsync(env, "echo", input)).Code);
        Assert.DoesNotContain(Provider.Requests, r => r.Input == input);
        Assert.Equal(0, await CountAsync(env.Tenant, "1 = 1"));
        await AssertRefusalsAuditedAsync(env.Tenant, AiResultCode.NotLicensed, 2, input);
    }

    [Fact]
    public async Task Without_a_configured_provider_nothing_is_called_or_written()
    {
        Env env = await StartAsync();

        // Ürünün kendi kaydı: sahte sağlayıcı eklenmemiş sunucu.
        using IServiceScope scope = factory.OpenScope(env.Tenant.Id, (env.UserId, env.MembershipId));
        Assert.IsType<NoAiModelProvider>(scope.ServiceProvider.GetRequiredService<IAiModelProvider>());
        AiResponse response = await scope.ServiceProvider.GetRequiredService<IAiGateway>().CompleteAsync(Request("echo"), CancellationToken.None);

        Assert.Equal(AiResultCode.NotConfigured, response.Code);
        Assert.Equal(0, await CountAsync(env.Tenant, "1 = 1"));
        Assert.Equal(0, await RefusalCountAsync(env.Tenant, AiResultCode.NotConfigured));
    }

    // ---- Yetki ----

    [Fact]
    public async Task Members_without_the_permission_and_support_memberships_are_refused()
    {
        Env env = await StartAsync();

        var member = await factory.CreateUserAsync(env.Tenant);
        Env without = env with { UserId = member.Id, MembershipId = await factory.GetMembershipIdAsync(member.Id, env.Tenant.Id) };
        Assert.Equal(AiResultCode.Forbidden, (await CallAsync(without, "echo")).Code);
        await AssertRefusalsAuditedAsync(env.Tenant, AiResultCode.Forbidden, 1, InputMarker);
        await factory.CreateRoleAsync(env.Tenant.Id, [AiModule.Permissions.AssistantUse], member);
        Assert.Equal(AiResultCode.Ok, (await CallAsync(without, "echo")).Code);

        var support = await factory.CreateUserAsync(env.Tenant);
        await factory.MakeAdministratorAsync(env.Tenant.Id, support);
        Env supportEnv = env with { UserId = support.Id, MembershipId = await factory.GetMembershipIdAsync(support.Id, env.Tenant.Id) };
        using (IServiceScope scope = factory.OpenScope(env.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.Id == supportEnv.MembershipId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        Assert.Equal(AiResultCode.Forbidden, (await CallAsync(supportEnv, "echo")).Code);
        Assert.Equal(1, await CountAsync(env.Tenant, "1 = 1"));
    }

    // ---- Tenant izolasyonu ----

    [Fact]
    public async Task One_tenant_neither_sees_nor_consumes_anothers_usage()
    {
        Env a = await StartAsync();
        Env b = await StartAsync();
        string inputA = $"firma-a-{Guid.NewGuid():N}";
        string inputB = $"firma-b-{Guid.NewGuid():N}";
        for (int i = 0; i < DailyCalls; i++)
        {
            Assert.Equal(AiResultCode.Ok, (await CallAsync(a, "echo", inputA)).Code);
        }

        Assert.Equal(AiResultCode.Ok, (await CallAsync(b, "echo", inputB)).Code);

        using (IServiceScope scope = OpenScope(b))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(1, await db.AiUsages.CountAsync());
            Assert.Equal(1, await db.AiUsages.IgnoreQueryFilters().CountAsync()); // RLS
        }

        Assert.Equal(0, await factory.ScalarAsync<int>(b.Tenant.Id, "SELECT COUNT(*) FROM core.AiUsage WHERE TenantId = @t", ("@t", a.Tenant.Id)));
        AiModelRequest sent = Assert.Single(Provider.Requests, r => r.Input == inputB);
        Assert.DoesNotContain(inputA, sent.Instructions + sent.Input, StringComparison.Ordinal);
        Assert.Equal(new AiModelRequest($"echo {InstructionMarker}", inputB, 100), sent);
    }

    [Fact]
    public async Task One_tenant_cannot_complete_anothers_usage_row()
    {
        Env a = await StartAsync();
        Env b = await StartAsync();
        Guid id;
        using (IServiceScope scope = OpenScope(a))
        {
            id = (await scope.ServiceProvider.GetRequiredService<IAiUsageLedger>()
                .TryReserveAsync(new AiUsageReservation("test.summary", "sahte-1", 100), CancellationToken.None))!.Value;
        }

        using (IServiceScope scope = OpenScope(b))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IAiUsageLedger>()
                .CompleteAsync(id, new AiUsageResult(AiCallStatus.Ok, 11, 7, 1), CancellationToken.None));
        }

        Assert.Equal(1, await CountAsync(a.Tenant, "Status = 1 AND InputTokens = 0 AND CompletedAt IS NULL"));
        Assert.Equal(0, await CountAsync(b.Tenant, "1 = 1"));
    }

    // ---- Yardımcılar ----

    private async Task<Env> StartAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, AiModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        HttpClient client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        await SetSettingAsync(client, CoreAiSetting, "true");
        return new Env(tenant, user.Id, await factory.GetMembershipIdAsync(user.Id, tenant.Id), client);
    }

    private IServiceScope OpenScope(Env env)
    {
        IServiceScope scope = Host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = new TenantContext(env.Tenant.Id, env.UserId, env.MembershipId);
        return scope;
    }

    // Ayrılan token'ı kotada kalan bir satır bırakır: yarıda kalmış, zaman aşımına uğramış ya da vazgeçilmiş çağrı.
    private async Task LeaveReservationAsync(Env env, AiCallStatus status, int tokens)
    {
        if (status == AiCallStatus.Pending)
        {
            using IServiceScope scope = OpenScope(env);
            Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IAiUsageLedger>()
                .TryReserveAsync(new AiUsageReservation("test.summary", "sahte-1", tokens), CancellationToken.None));
        }
        else if (status == AiCallStatus.Timeout)
        {
            Assert.Equal(AiResultCode.Timeout, (await CallAsync(env, "hang", maxOutputTokens: tokens)).Code);
        }
        else
        {
            using var cancellation = new CancellationTokenSource();
            Provider.OnHang = cancellation.Cancel;
            try
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => CallAsync(env, "hang", maxOutputTokens: tokens, cancellationToken: cancellation.Token));
            }
            finally
            {
                Provider.OnHang = null;
            }
        }
    }

    private static AiRequest Request(string mode, string? input = null, string purpose = "test.summary", int maxOutputTokens = 100) =>
        new(purpose, $"{mode} {InstructionMarker}", input ?? InputMarker, maxOutputTokens);

    private async Task<AiResponse> CallAsync(
        Env env, string mode, string? input = null, string purpose = "test.summary", int maxOutputTokens = 100,
        CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = OpenScope(env);
        return await scope.ServiceProvider.GetRequiredService<IAiGateway>().CompleteAsync(Request(mode, input, purpose, maxOutputTokens), cancellationToken);
    }

    private async Task<int> CountAsync(Tenant tenant, string where) =>
        await factory.ScalarAsync<int>(tenant.Id, $"SELECT COUNT(*) FROM core.AiUsage WHERE TenantId = @t AND {where}", ("@t", tenant.Id));

    private async Task<string> AuditAsync(Tenant tenant) =>
        (await factory.ScalarAsync<string>(
            tenant.Id, "SELECT STRING_AGG(CAST(Changes AS nvarchar(max)), '|') FROM core.AuditLog WHERE TenantId = @t AND Action = 22",
            ("@t", tenant.Id)))!;

    private async Task<int> RefusalCountAsync(Tenant tenant, AiResultCode code) =>
        await factory.ScalarAsync<int>(
            tenant.Id,
            "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t AND Action = 22 AND Changes LIKE '%model.complete%' AND Changes LIKE @code",
            ("@t", tenant.Id), ("@code", $"%\"{code}\"%"));

    // Ret denetime yazılır; istem ve girdi metni yazılmaz.
    private async Task AssertRefusalsAuditedAsync(Tenant tenant, AiResultCode code, int expected, string input)
    {
        Assert.Equal(expected, await RefusalCountAsync(tenant, code));
        string audit = await AuditAsync(tenant);
        Assert.Contains("test.summary", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(InstructionMarker, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(input, audit, StringComparison.Ordinal);
    }

    // Defter, denetim ve loglarda istem, yanıt ve sağlayıcı hata metni yoktur.
    private async Task AssertNoTextStoredAsync(Tenant tenant)
    {
        string ledger = (await factory.ScalarAsync<string>(
            tenant.Id, "SELECT STRING_AGG(Purpose + ' ' + Model, '|') FROM core.AiUsage WHERE TenantId = @t", ("@t", tenant.Id)))!;
        string audit = await AuditAsync(tenant);
        string logs = string.Join('\n', Logs.Messages);
        Assert.NotEmpty(logs);
        foreach (string marker in new[] { InstructionMarker, InputMarker, ReplyMarker, ErrorMarker })
        {
            Assert.DoesNotContain(marker, ledger, StringComparison.Ordinal);
            Assert.DoesNotContain(marker, audit, StringComparison.Ordinal);
            Assert.DoesNotContain(marker, logs, StringComparison.Ordinal);
        }
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private sealed class FakeProvider : IAiModelProvider
    {
        public ConcurrentQueue<AiModelRequest> Requests { get; } = new();

        public Action? OnHang { get; set; }

        public bool IsConfigured => true;

        public string Model => "sahte-1";

        public async Task<AiModelCompletion> CompleteAsync(AiModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            await Task.Yield();
            if (request.Instructions.StartsWith("fail", StringComparison.Ordinal))
            {
                throw new HttpRequestException($"{ErrorMarker} {request.Input}");
            }

            if (request.Instructions.StartsWith("hang", StringComparison.Ordinal))
            {
                OnHang?.Invoke();

                // İptali bilerek dikkate almaz: süre sınırını geçit uygular.
                await Task.Delay(TimeSpan.FromSeconds(20), CancellationToken.None);
            }

            return new AiModelCompletion($"{ReplyMarker} {request.Input}", 11, 7);
        }
    }

    private sealed class CapturingLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Capture(Messages);

        public void Dispose()
        {
        }

        private sealed class Capture(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue($"{formatter(state, exception)} {exception}");
        }
    }
}
