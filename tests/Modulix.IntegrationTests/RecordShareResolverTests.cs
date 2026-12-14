using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kayıt paylaşımı çözücüsü (ADR-0069): doğrudan ve elle kurulan ekip üzerinden paylaşım sayılır; departman ekibi, destek üyeliği ve
/// Read'siz satır sayılmaz; bir tenant'ın paylaşımı diğerinde görünmez.
/// </summary>
public class RecordShareResolverTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Key = "crm.company";

    [Fact]
    public async Task Direct_share_is_visible_only_for_granted_operations()
    {
        Setup s = await SetUpAsync();
        Guid recordId = Guid.NewGuid();
        await AddAsync(s, RecordShare.ForMembership(Key, recordId, s.MemberId, RecordShareRights.Read | RecordShareRights.Update, s.OwnerId));

        using IServiceScope scope = factory.OpenScope(s.Tenant.Id, (s.MemberUserId, s.MemberId));
        IRecordShareResolver resolver = scope.ServiceProvider.GetRequiredService<IRecordShareResolver>();
        TenantContext ctx = new(s.Tenant.Id, s.MemberUserId, s.MemberId);

        Assert.Contains(recordId, await resolver.SharedRecordIdsAsync(ctx, Key, RecordScopeOperation.Read, default));
        Assert.Contains(recordId, await resolver.SharedRecordIdsAsync(ctx, Key, RecordScopeOperation.Update, default));
        Assert.DoesNotContain(recordId, await resolver.SharedRecordIdsAsync(ctx, Key, RecordScopeOperation.Delete, default));
        Assert.DoesNotContain(recordId, await resolver.SharedRecordIdsAsync(ctx, Key, RecordScopeOperation.Assign, default));
        Assert.True(await resolver.HasRightAsync(ctx, Key, recordId, RecordShareRights.Update, default));
        Assert.False(await resolver.HasRightAsync(ctx, Key, recordId, RecordShareRights.Delete, default));

        // Başka kayıt türünde ve başka kayıtta hak yoktur.
        Assert.Empty(await resolver.SharedRecordIdsAsync(ctx, "crm.lead", RecordScopeOperation.Read, default));
        Assert.False(await resolver.HasRightAsync(ctx, Key, Guid.NewGuid(), RecordShareRights.Read, default));
    }

    [Fact]
    public async Task Manual_team_share_reaches_members_but_not_outsiders()
    {
        Setup s = await SetUpAsync();
        Guid teamId = await CreateTeamAsync(s, businessUnitId: null, s.MemberId);
        Guid recordId = Guid.NewGuid();
        await AddAsync(s, RecordShare.ForTeam(Key, recordId, teamId, RecordShareRights.Read, s.OwnerId));

        Assert.Contains(recordId, await SharedAsync(s, s.MemberUserId, s.MemberId));
        Assert.DoesNotContain(recordId, await SharedAsync(s, s.OutsiderUserId, s.OutsiderId));
    }

    [Fact]
    public async Task Department_default_team_does_not_count()
    {
        Setup s = await SetUpAsync();
        Guid unitId;
        using (IServiceScope scope = factory.OpenScope(s.Tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            unitId = await db.BusinessUnits.Select(u => u.Id).FirstAsync();
        }

        Guid teamId = await CreateTeamAsync(s, unitId, s.MemberId);
        Guid recordId = Guid.NewGuid();
        await AddAsync(s, RecordShare.ForTeam(Key, recordId, teamId, RecordShareRights.Read, s.OwnerId));

        Assert.DoesNotContain(recordId, await SharedAsync(s, s.MemberUserId, s.MemberId));
    }

    [Fact]
    public async Task Support_membership_gets_no_shares()
    {
        Setup s = await SetUpAsync();
        Guid recordId = Guid.NewGuid();
        await AddAsync(s, RecordShare.ForMembership(Key, recordId, s.MemberId, RecordShareRights.Read, s.OwnerId));
        Assert.Contains(recordId, await SharedAsync(s, s.MemberUserId, s.MemberId));

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.Id == s.MemberId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        Assert.Empty(await SharedAsync(s, s.MemberUserId, s.MemberId));
    }

    [Fact]
    public async Task Row_without_read_flag_grants_nothing()
    {
        Setup s = await SetUpAsync();
        Guid recordId = Guid.NewGuid();
        RecordShare row = RecordShare.ForMembership(Key, recordId, s.MemberId, RecordShareRights.Read | RecordShareRights.Update, s.OwnerId);

        // Fabrika Read'i örtük ekler; Read'siz satır yalnızca doğrudan veritabanı yazısıyla oluşur.
        await AddAsync(s, row);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                "EXEC sp_set_session_context @key = N'TenantId', @value = {0}; UPDATE core.RecordShares SET Rights = 2 WHERE Id = {1}",
                s.Tenant.Id, row.Id);
        }

        using IServiceScope check = factory.OpenScope(s.Tenant.Id, (s.MemberUserId, s.MemberId));
        IRecordShareResolver resolver = check.ServiceProvider.GetRequiredService<IRecordShareResolver>();
        TenantContext ctx = new(s.Tenant.Id, s.MemberUserId, s.MemberId);
        Assert.DoesNotContain(recordId, await resolver.SharedRecordIdsAsync(ctx, Key, RecordScopeOperation.Update, default));
        Assert.False(await resolver.HasRightAsync(ctx, Key, recordId, RecordShareRights.Update, default));
    }

    [Fact]
    public async Task Share_of_one_tenant_is_not_visible_in_another()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        Guid recordId = Guid.NewGuid();
        await AddAsync(a, RecordShare.ForMembership(Key, recordId, a.MemberId, RecordShareRights.Read, a.OwnerId));

        Assert.Contains(recordId, await SharedAsync(a, a.MemberUserId, a.MemberId));
        Assert.Empty(await SharedAsync(b, b.MemberUserId, b.MemberId));

        // B'nin bağlamında A'nın üyeliği için sorulsa bile A'nın satırı görünmez.
        Assert.DoesNotContain(recordId, await SharedAsync(b, a.MemberUserId, a.MemberId));
    }

    private async Task<IReadOnlyCollection<Guid>> SharedAsync(Setup s, Guid userId, Guid membershipId)
    {
        using IServiceScope scope = factory.OpenScope(s.Tenant.Id, (userId, membershipId));
        IRecordShareResolver resolver = scope.ServiceProvider.GetRequiredService<IRecordShareResolver>();
        return await resolver.SharedRecordIdsAsync(new TenantContext(s.Tenant.Id, userId, membershipId), Key, RecordScopeOperation.Read, default);
    }

    private async Task AddAsync(Setup s, RecordShare share)
    {
        using IServiceScope scope = factory.OpenScope(s.Tenant.Id, (s.OwnerUserId, s.OwnerId));
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.RecordShares.Add(share);
        await db.SaveChangesAsync();
    }

    private async Task<Guid> CreateTeamAsync(Setup s, Guid? businessUnitId, params Guid[] membershipIds)
    {
        using IServiceScope scope = factory.OpenScope(s.Tenant.Id, (s.OwnerUserId, s.OwnerId));
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        string name = "Ekip " + Guid.NewGuid().ToString("N")[..8];
        // Departmanın varsayılan ekibi zaten vardır (departmanla birlikte kurulur); ikincisi eklenemez.
        Team? existing = businessUnitId is { } unit
            ? await db.Teams.FirstOrDefaultAsync(t => t.BusinessUnitId == unit)
            : null;
        Team team = existing ?? (businessUnitId is { } newUnit ? Team.CreateDepartmentDefault(newUnit, name) : new Team(name, null));
        if (existing is null)
        {
            db.Teams.Add(team);
        }

        List<Guid> already = await db.TeamMembers.Where(tm => tm.TeamId == team.Id).Select(tm => tm.MembershipId).ToListAsync();
        foreach (Guid membershipId in membershipIds.Except(already))
        {
            db.TeamMembers.Add(new TeamMember(team.Id, membershipId));
        }

        await db.SaveChangesAsync();
        return team.Id;
    }

    private async Task<Setup> SetUpAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        ModulixUser owner = await factory.CreateUserAsync(tenant);
        ModulixUser member = await factory.CreateUserAsync(tenant);
        ModulixUser outsider = await factory.CreateUserAsync(tenant);
        return new Setup(
            tenant,
            owner.Id, await factory.GetMembershipIdAsync(owner.Id, tenant.Id),
            member.Id, await factory.GetMembershipIdAsync(member.Id, tenant.Id),
            outsider.Id, await factory.GetMembershipIdAsync(outsider.Id, tenant.Id));
    }

    private sealed record Setup(
        Tenant Tenant, Guid OwnerUserId, Guid OwnerId, Guid MemberUserId, Guid MemberId, Guid OutsiderUserId, Guid OutsiderId);
}
