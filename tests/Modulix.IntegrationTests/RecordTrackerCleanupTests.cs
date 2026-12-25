using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Başarısız güncelleme, silme ve birleştirme change tracker'da bekleyen değişiklik bırakmaz: aynı DI kapsamındaki sonraki başarılı bir
/// kaydetme reddedilen işlemin hiçbir değişikliğini yazmaz; izleme öncesinde bekleyen değişiklikler korunur.
/// </summary>
public class RecordTrackerCleanupTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Entity = "crm.company";
    private const string Companies = "/api/crm/companies";

    private static readonly string[] Access =
        [CompaniesRead, CompaniesWrite, CompaniesMerge, ContactsRead, ContactsWrite, ContactsMerge, OpportunitiesRead, ActivitiesRead];

    [Fact]
    public async Task Rejected_update_is_not_written_by_the_next_save_in_the_same_scope()
    {
        (Tenant tenant, ModulixUser rep, ModulixUser other) = await SetUpAsync(Scope.Own);
        using HttpClient client = await LoginAsync(rep);
        CompanyDto rejected = await CreateCompanyAsync(client, "Reddedilecek firma");
        CompanyDto next = await CreateCompanyAsync(client, "Sıradaki firma");

        using (IServiceScope scope = await OpenScopeAsync(tenant, rep))
        {
            IRecordPipeline pipeline = scope.ServiceProvider.GetRequiredService<IRecordPipeline>();

            RecordResult<RecordData> denied = await pipeline.UpdateAsync(
                new RecordCommand(Entity, rejected.Id, new JsonObject { ["name"] = "Devredildi", ["ownerId"] = other.Id.ToString() }),
                CancellationToken.None);
            Assert.Equal(RecordErrorCode.ValidationFailed, denied.Error!.Code);

            Assert.True((await pipeline.UpdateAsync(
                new RecordCommand(Entity, next.Id, new JsonObject { ["name"] = "Güncellendi" }), CancellationToken.None)).IsSuccess);
        }

        using IServiceScope check = factory.OpenScope(tenant.Id);
        ModulixDbContext db = Db(check);
        Company company = await db.Set<Company>().Include(c => c.Party).SingleAsync(c => c.Id == rejected.Id);
        Assert.Equal("Reddedilecek firma", company.Party.Name);
        Assert.Equal(rep.Id, company.OwnerId);
        Assert.Equal(rejected.Version, company.Version);
        Assert.False(await db.AuditLog.AnyAsync(a => a.RecordId == rejected.Id && a.Action == AuditAction.Updated));
        Assert.Equal(1, await db.OutboxMessages.CountAsync(o => o.RecordId == rejected.Id));
    }

    [Fact]
    public async Task Conflicting_delete_is_not_written_by_the_next_save_in_the_same_scope()
    {
        (Tenant tenant, ModulixUser rep, ModulixUser other) = await SetUpAsync(Scope.All);
        using HttpClient client = await LoginAsync(rep);
        CompanyDto company = await CreateCompanyAsync(client, "Silinemeyen firma");
        await ShareAsync(tenant, company.Id, other);

        using (IServiceScope scope = await OpenScopeAsync(tenant, rep))
        {
            // Kapsamdaki bayat kopya: silme kaydetme anında sürüm yarışına düşer.
            Company tracked = await Db(scope).Set<Company>().SingleAsync(c => c.Id == company.Id);
            // Sorumlu firmanın kendi satırındadır: sürüm artar.
            await UpdateAsync(client, company, "Silinemeyen firma (yeni)", other.Id);
            IRecordPipeline pipeline = scope.ServiceProvider.GetRequiredService<IRecordPipeline>();

            RecordResult<bool> conflict = await pipeline.DeleteAsync(new RecordRef(Entity, company.Id), null, CancellationToken.None);
            Assert.Equal(RecordErrorCode.Conflict, conflict.Error!.Code);

            // Çakışma sürüm ön denetiminden değil kaydetmeden gelmeli: depo değişikliklerini hazırlamış olmalı.
            Assert.Equal(ServerMessages.Record.Concurrency.Text, conflict.Error.Message);
            Assert.Equal(EntityState.Unchanged, Db(scope).Entry(tracked).State);

            await CreateInPipelineAsync(pipeline, "Sonraki firma");
        }

        using IServiceScope check = factory.OpenScope(tenant.Id);
        ModulixDbContext db = Db(check);
        Company stored = await db.Set<Company>().Include(c => c.Party).SingleAsync(c => c.Id == company.Id);
        Assert.Equal("Silinemeyen firma (yeni)", stored.Party.Name);
        Assert.True(await db.RecordShares.AnyAsync(s => s.RecordId == company.Id));
        Assert.False(await db.AuditLog.AnyAsync(a => a.RecordId == company.Id && a.Action == AuditAction.Deleted));
    }

    [Fact]
    public async Task Failed_merge_is_not_written_by_the_next_save_in_the_same_scope()
    {
        (Tenant tenant, ModulixUser rep, ModulixUser other) = await SetUpAsync(Scope.All);
        using HttpClient client = await LoginAsync(rep);
        CompanyDto target = await CreateCompanyAsync(client, "Hedef firma");
        CompanyDto source = await CreateCompanyAsync(client, "Kaynak firma");
        var contactResponse = await client.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest("Ali", "Veli"));
        ContactDto contact = (await contactResponse.Content.ReadFromJsonAsync<ContactDto>())!;
        var linkResponse = await client.PostAsJsonAsync("/api/crm/company-contacts", new SaveCompanyContactRequest(source.Id, contact.Id));
        Assert.Equal(HttpStatusCode.Created, linkResponse.StatusCode);
        CompanyContactDto link = (await linkResponse.Content.ReadFromJsonAsync<CompanyContactDto>())!;
        await ShareAsync(tenant, source.Id, other);
        source = (await client.GetFromJsonAsync<CompanyDto>($"{Companies}/{source.Id}"))!;
        target = (await client.GetFromJsonAsync<CompanyDto>($"{Companies}/{target.Id}"))!;

        using (IServiceScope scope = await OpenScopeAsync(tenant, rep))
        {
            await Db(scope).Set<Company>().SingleAsync(c => c.Id == source.Id);
            // Yalnız sorumlu değişir: ortak kaydın sürümü aynı kalır, sürüm ön denetimi bayat kopyayla geçer ve çakışma kaydetmede çıkar.
            await UpdateAsync(client, source, source.Name, other.Id);
            IRecordPipeline pipeline = scope.ServiceProvider.GetRequiredService<IRecordPipeline>();

            RecordResult<MergeResult> conflict = await pipeline.MergeAsync(
                Entity, new MergeRequest(source.Id, target.Id, source.Version, target.Version), CancellationToken.None);
            Assert.Equal(RecordErrorCode.Conflict, conflict.Error!.Code);

            // Çakışma sürüm ön denetiminden değil kaydetmeden gelmeli: depo değişikliklerini hazırlamış olmalı.
            Assert.Equal(ServerMessages.Record.Concurrency.Text, conflict.Error.Message);

            await CreateInPipelineAsync(pipeline, "Sonraki firma");
        }

        using IServiceScope check = factory.OpenScope(tenant.Id);
        ModulixDbContext db = Db(check);
        List<Company> stored = await db.Set<Company>().Include(c => c.Party)
            .Where(c => c.Id == source.Id || c.Id == target.Id).ToListAsync();
        Assert.Equal(2, stored.Count);
        Assert.Equal(target.Version, stored.Single(c => c.Id == target.Id).Version);
        Assert.Equal(other.Id, stored.Single(c => c.Id == source.Id).OwnerId);
        Assert.Equal(source.Id, (await db.Set<CompanyContact>().SingleAsync(l => l.Id == link.Id)).CompanyId);
        Assert.Equal(source.Id, (await db.RecordShares.SingleAsync(s => s.EntityKey == Entity)).RecordId);
        Assert.False(await db.AuditLog.AnyAsync(a => a.Action == AuditAction.Merged));
    }

    [Fact]
    public async Task Changes_pending_before_tracking_are_kept_and_later_changes_to_them_are_undone()
    {
        (Tenant tenant, _, _) = await SetUpAsync(Scope.All);
        Guid modifiedId = await SeedGroupAsync(tenant, "Değişecek", "kg");
        Guid addedId;

        using (IServiceScope scope = factory.OpenScope(tenant.Id))
        {
            ModulixDbContext db = Db(scope);
            UnitGroup modified = await db.Set<UnitGroup>().SingleAsync(g => g.Id == modifiedId);
            Set(db, modified, "Name", "İzleme öncesi ad");
            UnitGroup added = NewGroup(db, "Bekleyen grup");
            addedId = added.Id;

            using IPendingChanges changes = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().TrackChanges();
            Set(db, modified, "Name", "İşlemin adı");
            Set(db, modified, "IsActive", false);
            Set(db, added, "Name", "İşlemin eklediği ad");
            UnitGroup rejected = NewGroup(db, "Reddedilen grup");
            changes.Discard();

            Assert.Equal(EntityState.Detached, db.Entry(rejected).State);
            Assert.Equal(EntityState.Added, db.Entry(added).State);
            Assert.Equal("İzleme öncesi ad", modified.Name);
            Assert.True(modified.IsActive);
            Assert.False(db.Entry(modified).Property(g => g.IsActive).IsModified);
            await db.SaveChangesAsync();
        }

        using IServiceScope check = factory.OpenScope(tenant.Id);
        List<UnitGroup> stored = await Db(check).Set<UnitGroup>().ToListAsync();
        Assert.Equal("İzleme öncesi ad", stored.Single(g => g.Id == modifiedId).Name);
        Assert.True(stored.Single(g => g.Id == modifiedId).IsActive);
        Assert.Equal("Bekleyen grup", stored.Single(g => g.Id == addedId).Name);
        Assert.DoesNotContain(stored, g => g.Name == "Reddedilen grup");
    }

    [Fact]
    public async Task Children_removed_and_added_on_a_tracked_parent_are_restored()
    {
        (Tenant tenant, _, _) = await SetUpAsync(Scope.All);
        Guid groupId = await SeedGroupAsync(tenant, "Ağırlık", "kg", "ton");

        using (IServiceScope scope = factory.OpenScope(tenant.Id))
        {
            ModulixDbContext db = Db(scope);
            UnitGroup group = await db.Set<UnitGroup>().Include(g => g.Units).SingleAsync(g => g.Id == groupId);
            List<MeasureUnit> original = [.. group.Units];

            using IPendingChanges changes = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().TrackChanges();
            group.Units.Clear();
            MeasureUnit rejected = NewUnit(db, group, "gr");
            changes.Discard();

            Assert.Equal(original.OrderBy(u => u.Id), group.Units.OrderBy(u => u.Id));
            Assert.All(original, u => Assert.Equal(groupId, u.UnitGroupId));
            await db.SaveChangesAsync();
            Assert.Equal(EntityState.Detached, db.Entry(rejected).State);
        }

        using IServiceScope check = factory.OpenScope(tenant.Id);
        List<MeasureUnit> units = await Db(check).Set<MeasureUnit>().Where(u => u.UnitGroupId == groupId).ToListAsync();
        Assert.Equal(["kg", "ton"], units.Select(u => u.Code).Order());
    }

    [Fact]
    public async Task Row_tracked_before_tracking_and_removed_later_is_not_deleted()
    {
        (Tenant tenant, _, _) = await SetUpAsync(Scope.All);
        Guid groupId = await SeedGroupAsync(tenant, "Silinmeyecek", "kg");

        using (IServiceScope scope = factory.OpenScope(tenant.Id))
        {
            ModulixDbContext db = Db(scope);
            UnitGroup group = await db.Set<UnitGroup>().Include(g => g.Units).SingleAsync(g => g.Id == groupId);
            MeasureUnit unit = group.Units.Single();

            using IPendingChanges changes = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().TrackChanges();
            db.Set<UnitGroup>().Remove(group);
            Assert.Equal(EntityState.Deleted, db.Entry(group).State);
            changes.Discard();

            Assert.Equal(EntityState.Unchanged, db.Entry(group).State);
            Assert.Equal(EntityState.Unchanged, db.Entry(unit).State);
            Assert.Equal(0, await db.SaveChangesAsync());
        }

        using IServiceScope check = factory.OpenScope(tenant.Id);
        Assert.True(await Db(check).Set<UnitGroup>().AnyAsync(g => g.Id == groupId));
        Assert.Equal(1, await Db(check).Set<MeasureUnit>().CountAsync(u => u.UnitGroupId == groupId));
    }

    [Fact]
    public async Task Discarding_an_inner_tracking_keeps_the_changes_of_the_outer_one()
    {
        (Tenant tenant, _, _) = await SetUpAsync(Scope.All);
        Guid sharedId = await SeedGroupAsync(tenant, "Ortak", "kg");
        Guid innerOnlyId = await SeedGroupAsync(tenant, "Yalnız iç", "lt");
        Guid outerAddedId;

        using (IServiceScope scope = factory.OpenScope(tenant.Id))
        {
            ModulixDbContext db = Db(scope);
            IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            UnitGroup shared = await db.Set<UnitGroup>().SingleAsync(g => g.Id == sharedId);
            UnitGroup innerOnly = await db.Set<UnitGroup>().SingleAsync(g => g.Id == innerOnlyId);

            using IPendingChanges outer = unitOfWork.TrackChanges();
            Set(db, shared, "Name", "Dış pencerenin adı");
            UnitGroup outerAdded = NewGroup(db, "Dış pencerenin grubu");
            outerAddedId = outerAdded.Id;

            UnitGroup innerAdded;
            using (IPendingChanges inner = unitOfWork.TrackChanges())
            {
                Set(db, shared, "Name", "İç pencerenin adı");
                Set(db, shared, "IsActive", false);
                Set(db, innerOnly, "Name", "İç pencerenin değiştirdiği");
                Set(db, outerAdded, "Name", "İç pencerenin değiştirdiği ek");
                innerAdded = NewGroup(db, "İç pencerenin grubu");
                inner.Discard();
            }

            Assert.Equal("Dış pencerenin adı", shared.Name);
            Assert.True(shared.IsActive);
            Assert.Equal(EntityState.Modified, db.Entry(shared).State);
            Assert.False(db.Entry(shared).Property(g => g.IsActive).IsModified);
            Assert.Equal("Yalnız iç", innerOnly.Name);
            Assert.Equal(EntityState.Unchanged, db.Entry(innerOnly).State);
            Assert.Equal(EntityState.Added, db.Entry(outerAdded).State);
            Assert.Equal("Dış pencerenin grubu", outerAdded.Name);
            Assert.Equal(EntityState.Detached, db.Entry(innerAdded).State);
            await db.SaveChangesAsync();
        }

        using IServiceScope check = factory.OpenScope(tenant.Id);
        List<UnitGroup> stored = await Db(check).Set<UnitGroup>().ToListAsync();
        Assert.Equal("Dış pencerenin adı", stored.Single(g => g.Id == sharedId).Name);
        Assert.True(stored.Single(g => g.Id == sharedId).IsActive);
        Assert.Equal("Yalnız iç", stored.Single(g => g.Id == innerOnlyId).Name);
        Assert.Equal("Dış pencerenin grubu", stored.Single(g => g.Id == outerAddedId).Name);
        Assert.DoesNotContain(stored, g => g.Name == "İç pencerenin grubu");
    }

    [Fact]
    public async Task Row_first_loaded_while_tracking_is_detached_and_read_again_from_the_database()
    {
        (Tenant tenant, _, _) = await SetUpAsync(Scope.All);
        Guid groupId = await SeedGroupAsync(tenant, "Pencerede okunan", "kg");

        using IServiceScope scope = factory.OpenScope(tenant.Id);
        ModulixDbContext db = Db(scope);
        using IPendingChanges changes = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().TrackChanges();
        UnitGroup loaded = await db.Set<UnitGroup>().SingleAsync(g => g.Id == groupId);
        Assert.Equal(EntityState.Unchanged, db.Entry(loaded).State);
        changes.Discard();

        Assert.Equal(EntityState.Detached, db.Entry(loaded).State);
        Assert.NotSame(loaded, await db.Set<UnitGroup>().SingleAsync(g => g.Id == groupId));
    }

    [Fact]
    public async Task Rejected_company_creation_detaches_both_party_and_company()
    {
        (Tenant tenant, ModulixUser rep, ModulixUser other) = await SetUpAsync(Scope.Own);

        using (IServiceScope scope = await OpenScopeAsync(tenant, rep))
        {
            ModulixDbContext db = Db(scope);
            IRecordPipeline pipeline = scope.ServiceProvider.GetRequiredService<IRecordPipeline>();
            List<(object Entity, EntityState State)> tracked = [];
            db.ChangeTracker.Tracked += (_, e) => tracked.Add((e.Entry.Entity, e.Entry.State));

            // Sorumlu kapsam dışıdır: ret, depo Party ile Company satırlarını hazırladıktan sonra gelir.
            RecordResult<RecordData> denied = await pipeline.CreateAsync(
                new RecordCommand(Entity, null, new JsonObject { ["name"] = "Reddedilen firma", ["ownerId"] = other.Id.ToString() }),
                CancellationToken.None);
            Assert.Equal(RecordErrorCode.ValidationFailed, denied.Error!.Code);

            object party = Assert.Single(tracked, t => t.Entity is Party && t.State == EntityState.Added).Entity;
            object company = Assert.Single(tracked, t => t.Entity is Company && t.State == EntityState.Added).Entity;
            Assert.Equal(EntityState.Detached, db.Entry(party).State);
            Assert.Equal(EntityState.Detached, db.Entry(company).State);

            await CreateInPipelineAsync(pipeline, "Sonraki firma");
        }

        using IServiceScope check = factory.OpenScope(tenant.Id);
        Assert.Equal(["Sonraki firma"], await Db(check).Set<Party>().Select(p => p.Name).ToListAsync());
        Assert.Equal(1, await Db(check).Set<Company>().CountAsync());
    }

    [Fact]
    public async Task Rows_saved_in_a_rejected_atomic_run_are_forgotten_and_pending_rows_are_restored()
    {
        (Tenant tenant, _, _) = await SetUpAsync(Scope.All);
        Guid savedId = await SeedGroupAsync(tenant, "Eski ad", "kg");
        Guid dirtyId = await SeedGroupAsync(tenant, "Bekleyen", "lt");
        Guid createdId = Guid.Empty;

        using (IServiceScope scope = factory.OpenScope(tenant.Id))
        {
            ModulixDbContext db = Db(scope);
            UnitGroup saved = await db.Set<UnitGroup>().Include(g => g.Units).SingleAsync(g => g.Id == savedId);
            MeasureUnit unit = saved.Units.Single();
            UnitGroup dirty = await db.Set<UnitGroup>().SingleAsync(g => g.Id == dirtyId);
            Set(db, dirty, "Name", "İşlem öncesi ad");

            RecordResult<bool> result = await scope.ServiceProvider.GetRequiredService<IRecordPipeline>().RunAtomicAsync<bool>(
                async ct =>
                {
                    Set(db, saved, "Name", "Geri alınacak ad");
                    Set(db, unit, "Name", "Geri alınacak birim");
                    createdId = NewGroup(db, "Geri alınacak grup").Id;
                    await db.SaveChangesAsync(ct);
                    return RecordResult<bool>.Fail(RecordErrorCode.Conflict, "ret");
                },
                CancellationToken.None);

            Assert.False(result.IsSuccess);
            Assert.Equal(EntityState.Detached, db.Entry(saved).State);
            Assert.Equal(EntityState.Detached, db.Entry(unit).State);
            Assert.Equal(EntityState.Modified, db.Entry(dirty).State);
            Assert.Equal("İşlem öncesi ad", dirty.Name);
            Assert.DoesNotContain(db.ChangeTracker.Entries<UnitGroup>(), e => e.Entity.Id == createdId || e.Entity.Id == savedId);
            Assert.Equal("Eski ad", (await db.Set<UnitGroup>().SingleAsync(g => g.Id == savedId)).Name);

            // Yalnız işlemden önce bekleyen satır yazılır.
            Assert.Equal(1, await db.SaveChangesAsync());
        }

        using IServiceScope check = factory.OpenScope(tenant.Id);
        List<UnitGroup> stored = await Db(check).Set<UnitGroup>().ToListAsync();
        Assert.Equal("Eski ad", stored.Single(g => g.Id == savedId).Name);
        Assert.Equal("İşlem öncesi ad", stored.Single(g => g.Id == dirtyId).Name);
        Assert.DoesNotContain(stored, g => g.Id == createdId);
        Assert.Equal("kg", (await Db(check).Set<MeasureUnit>().SingleAsync(u => u.UnitGroupId == savedId)).Name);
    }

    [Fact]
    public async Task A_saved_child_of_a_tracked_parent_is_not_written_again_after_a_rejected_atomic_run()
    {
        (Tenant tenant, _, _) = await SetUpAsync(Scope.All);
        Guid groupId = await SeedGroupAsync(tenant, "Ağırlık", "kg");

        using IServiceScope scope = factory.OpenScope(tenant.Id);
        ModulixDbContext db = Db(scope);
        UnitGroup group = await db.Set<UnitGroup>().Include(g => g.Units).SingleAsync(g => g.Id == groupId);
        MeasureUnit unit = group.Units.Single();

        await scope.ServiceProvider.GetRequiredService<IRecordPipeline>().RunAtomicAsync<bool>(
            async ct =>
            {
                Set(db, unit, "Name", "Geri alınacak birim");
                await db.SaveChangesAsync(ct);
                return RecordResult<bool>.Fail(RecordErrorCode.Conflict, "ret");
            },
            CancellationToken.None);

        Assert.Equal(EntityState.Detached, db.Entry(unit).State);
        Assert.Equal(EntityState.Unchanged, db.Entry(group).State);
        Assert.Equal(0, await db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_saved_parent_of_a_tracked_child_is_detached_without_breaking_the_tracker()
    {
        (Tenant tenant, _, _) = await SetUpAsync(Scope.All);
        Guid groupId = await SeedGroupAsync(tenant, "Hacim", "lt");

        using IServiceScope scope = factory.OpenScope(tenant.Id);
        ModulixDbContext db = Db(scope);
        UnitGroup group = await db.Set<UnitGroup>().Include(g => g.Units).SingleAsync(g => g.Id == groupId);

        await scope.ServiceProvider.GetRequiredService<IRecordPipeline>().RunAtomicAsync<bool>(
            async ct =>
            {
                Set(db, group, "Name", "Geri alınacak ad");
                await db.SaveChangesAsync(ct);
                return RecordResult<bool>.Fail(RecordErrorCode.Conflict, "ret");
            },
            CancellationToken.None);

        Assert.Equal(EntityState.Detached, db.Entry(group).State);
        Assert.Equal(0, await db.SaveChangesAsync());
        Assert.Equal("Hacim", (await db.Set<UnitGroup>().SingleAsync(g => g.Id == groupId)).Name);
    }

    private static ModulixDbContext Db(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<ModulixDbContext>();

    private static void Set(ModulixDbContext db, object entity, string property, object? value) =>
        db.Entry(entity).Property(property).CurrentValue = value;

    private static UnitGroup NewGroup(ModulixDbContext db, string name)
    {
        UnitGroup group = new();
        db.Set<UnitGroup>().Add(group);
        Set(db, group, "Name", name);
        Set(db, group, "Key", $"g{Guid.NewGuid():N}"[..UnitGroup.KeyMaxLength]);
        return group;
    }

    private static MeasureUnit NewUnit(ModulixDbContext db, UnitGroup group, string code)
    {
        MeasureUnit unit = new();
        group.Units.Add(unit);
        db.Set<MeasureUnit>().Add(unit);
        Set(db, unit, "Code", code);
        Set(db, unit, "Name", code);
        Set(db, unit, "GroupKey", group.Key);
        return unit;
    }

    private async Task<Guid> SeedGroupAsync(Tenant tenant, string name, params string[] codes)
    {
        using IServiceScope scope = factory.OpenScope(tenant.Id);
        ModulixDbContext db = Db(scope);
        UnitGroup group = NewGroup(db, name);
        foreach (string code in codes)
        {
            NewUnit(db, group, code);
        }

        await db.SaveChangesAsync();
        return group.Id;
    }

    private async Task<(Tenant Tenant, ModulixUser Rep, ModulixUser Other)> SetUpAsync(Scope recordScope)
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser rep = await factory.CreateUserAsync(tenant);
        ModulixUser other = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, Access, recordScope, rep, other);
        return (tenant, rep, other);
    }

    private async Task<IServiceScope> OpenScopeAsync(Tenant tenant, ModulixUser user) =>
        factory.OpenScope(tenant.Id, (user.Id, await factory.GetMembershipIdAsync(user.Id, tenant.Id)));

    private async Task ShareAsync(Tenant tenant, Guid companyId, ModulixUser target)
    {
        Guid membershipId = await factory.GetMembershipIdAsync(target.Id, tenant.Id);
        using IServiceScope scope = factory.OpenScope(tenant.Id);
        Db(scope).RecordShares.Add(RecordShare.ForMembership(Entity, companyId, membershipId, RecordShareRights.Read, null));
        await Db(scope).SaveChangesAsync();
    }

    private static async Task CreateInPipelineAsync(IRecordPipeline pipeline, string name) =>
        Assert.True((await pipeline.CreateAsync(
            new RecordCommand(Entity, null, new JsonObject { ["name"] = name }), CancellationToken.None)).IsSuccess);

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Companies, new SaveCompanyRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private static async Task UpdateAsync(HttpClient client, CompanyDto company, string name, Guid ownerId) =>
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(
            $"{Companies}/{company.Id}", new SaveCompanyRequest(name, Version: company.Version, OwnerId: ownerId))).StatusCode);

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
