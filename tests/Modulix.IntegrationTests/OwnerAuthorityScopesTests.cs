using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Events;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;
using System.Text.Json.Nodes;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0071: sahip yetkisiyle çalıştırma. Zamanlayıcı çalıştırılmaz; işin kapsamı (tenant bağlamı + olay kapsamı + etkin iş işareti)
/// <see cref="ModuleJobRunner"/> ile aynı kalıpta elle kurulur. Tenant her zaman ortam bağlamından gelir.
/// </summary>
public class OwnerAuthorityScopesTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string ModuleKey = "orders";

    private static readonly ModuleJobDefinition Flagged =
        new("orders.test-owner", TimeSpan.FromMinutes(5), typeof(IModuleJob), "orders.scheduler") { AllowsOwnerAuthority = true };

    private static readonly ModuleJobDefinition NotFlagged = Flagged with { AllowsOwnerAuthority = false };

    private async Task<OwnerRunResult<Guid>> RunAsync(Guid tenantId, Guid ownerUserId, ModuleJobDefinition? job, string moduleKey = ModuleKey)
    {
        var tenantScopes = factory.Services.GetRequiredService<ITenantScopeFactory>();
        await using var scope = tenantScopes.Create(new TenantContext(tenantId, Guid.Empty, Guid.Empty));
        var services = scope.ServiceProvider;
        if (job is not null)
        {
            var cause = new EventEnvelope(
                Guid.NewGuid(), tenantId, "orders.test", 1, "orders.order", Guid.Empty, null, Guid.Empty,
                ExecutionSource.Import, null, null, 0, new JsonObject(), DateTimeOffset.UtcNow);
            services.GetRequiredService<EventHandlingScope>().Begin(cause, job.Identity);
            services.GetRequiredService<ActiveModuleJob>().Begin(ModuleKey, job);
        }

        return await services.GetRequiredService<IOwnerAuthorityScopes>().RunAsAsync(
            moduleKey, ownerUserId,
            (sp, _) => Task.FromResult(sp.GetRequiredService<ITenantContextAccessor>().Current!.UserId),
            CancellationToken.None);
    }

    private async Task<(Tenant Tenant, ModulixUser Owner)> SetupAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, ModuleKey, enabled: true);
        var owner = await factory.CreateUserAsync(tenant);
        return (tenant, owner);
    }

    [Fact]
    public async Task Flagged_job_runs_work_as_the_owner()
    {
        var (tenant, owner) = await SetupAsync();

        var result = await RunAsync(tenant.Id, owner.Id, Flagged);

        Assert.True(result.Ran);
        Assert.Equal(owner.Id, result.Value);
    }

    [Fact]
    public async Task Call_outside_a_job_or_from_an_unflagged_job_is_rejected()
    {
        var (tenant, owner) = await SetupAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(tenant.Id, owner.Id, job: null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(tenant.Id, owner.Id, NotFlagged));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(tenant.Id, owner.Id, Flagged, moduleKey: "crm"));
    }

    [Fact]
    public async Task Owner_membership_is_rechecked_on_every_call()
    {
        var (tenant, owner) = await SetupAsync();
        Assert.True((await RunAsync(tenant.Id, owner.Id, Flagged)).Ran);

        await factory.DisableMembershipAsync(owner.Id, tenant.Id);

        Assert.Equal(OwnerRunStopReason.OwnerNotActiveMember, (await RunAsync(tenant.Id, owner.Id, Flagged)).Stopped);
    }

    [Fact]
    public async Task Support_membership_is_not_an_active_owner()
    {
        var (tenant, owner) = await SetupAsync();
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Memberships
                .Where(m => m.UserId == owner.Id && m.TenantId == tenant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        Assert.Equal(OwnerRunStopReason.OwnerNotActiveMember, (await RunAsync(tenant.Id, owner.Id, Flagged)).Stopped);
    }

    [Fact]
    public async Task Owner_of_another_tenant_cannot_be_used()
    {
        var (a, _) = await SetupAsync();
        var (_, ownerOfB) = await SetupAsync();

        Assert.Equal(OwnerRunStopReason.OwnerNotActiveMember, (await RunAsync(a.Id, ownerOfB.Id, Flagged)).Stopped);
        Assert.Equal(OwnerRunStopReason.OwnerNotActiveMember, (await RunAsync(a.Id, Guid.Empty, Flagged)).Stopped);
    }

    [Fact]
    public async Task Read_only_license_stops_the_run()
    {
        var (tenant, owner) = await SetupAsync();
        await factory.SetEntitlementEndAsync(tenant.Id, ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));

        Assert.Equal(OwnerRunStopReason.ModuleNotWritable, (await RunAsync(tenant.Id, owner.Id, Flagged)).Stopped);
    }

    [Fact]
    public async Task Non_operational_tenant_stops_the_run()
    {
        var (tenant, owner) = await SetupAsync();
        await factory.CloseTenantAsync(tenant.Id);

        Assert.Equal(OwnerRunStopReason.TenantNotOperational, (await RunAsync(tenant.Id, owner.Id, Flagged)).Stopped);
    }
}
