using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Files;
using Modulix.Shared.Records;
using Modulix.Shared.Users;
using Modulix.Shared.Warehouse;
using static Modulix.Modules.Warehouse.WarehouseModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Depo kayıt kapsamı (ADR-0083): gümrük beyannamesi ve satırı. Mutlu yol (Kendi/Ekip/Departman/Tümü, varsayılan sorumlu, devir), hata/doğrulama
/// (atama kapsamı, üye olmayan, destek üyesi, tescil no tekilliği), tenant izolasyonu, yetki (kapsam dışı 404, okunup güncellenemeyen 403), pano,
/// zaman çizelgesi, firma silme/birleştirme koruması ve stok tutarlılığı.
/// </summary>
public class WarehouseRecordScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Declarations = "/api/records/warehouse.customs-declaration";
    private const string Lines = "/api/records/warehouse.customs-declaration-line";
    private const string Balances = "/api/records/warehouse.stock-balance";
    private const string Movements = "/api/records/warehouse.stock-movement";
    private const string Lots = "/api/records/warehouse.lot";
    private const string Parties = "/api/records/core.party";
    private const string Notes = "/api/records/core.note";

    private static readonly string[] All = [DeclarationsRead, DeclarationsWrite];

    [Fact]
    public async Task Own_scope_sees_and_touches_only_its_own_declarations_and_lines()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        Guid importer = await ImporterAsync(manager);
        var theirs = await ChainAsync(manager, "THR-1", importer);
        var mine = await ChainAsync(own, "OWN-1", importer);
        var unowned = await PostAsync(manager, Declarations, Declaration("NON-1", importer));
        unowned = await PutAsync(manager, Declarations, unowned, new JsonObject { ["ownerId"] = null });

        Assert.Equal(s.Own.Id, Owner(mine.Declaration));
        Assert.Equal(s.Manager.Id, Owner(theirs.Declaration));
        foreach (var (url, hidden, visible) in new[] { (Declarations, theirs.Declaration, mine.Declaration), (Lines, theirs.Line, mine.Line) })
        {
            var page = await PageAsync(own, url);
            Assert.Equal(visible.Id, Assert.Single(page.Items).Id);
            Assert.Equal(1, page.TotalCount);
            Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{url}/{hidden.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{url}/{hidden.Id}/history")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await own.PutAsJsonAsync($"{url}/{hidden.Id}", new RecordWriteRequest(new JsonObject(), hidden.Version))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await own.DeleteAsync($"{url}/{hidden.Id}?version={hidden.Version}")).StatusCode);
        }

        Assert.Equal(1, (await PageAsync(own, Declarations + "?ownerId=me")).TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Declarations}/{unowned.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(own, "warehouse.customs-declaration", theirs.Declaration.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(own, "warehouse.customs-declaration", mine.Declaration.Id)).StatusCode);

        // Kapsam dışı beyannameye satır "bulunamadı" alan hatasıdır.
        Assert.Contains("declarationId", (await ValidationAsync(await own.PostAsJsonAsync(Lines, new RecordWriteRequest(Line(theirs.Declaration.Id, 2))))).Errors.Keys);

        // Tescil no tekilliği kapsamsızdır; ileti sorumlu ya da kimlik sızdırmaz.
        var taken = await ValidationAsync(await own.PostAsJsonAsync(Declarations, new RecordWriteRequest(Declaration("THR-1", importer))));
        string message = string.Join(' ', taken.Errors["registrationNo"]);
        Assert.DoesNotContain(theirs.Declaration.Id.ToString(), message);
        Assert.DoesNotContain(s.Manager.Id.ToString(), message);

        // Tümü kapsamı değişmez.
        Assert.Equal(3, (await PageAsync(manager, Declarations)).TotalCount);
        Assert.Equal(2, (await PageAsync(manager, Lines)).TotalCount);

        // Sorumlusu olmayan diğer depo türleri kapsamdan etkilenmez; beyanname paylaşılamaz.
        using var scope = factory.OpenScope(s.TenantId);
        var stores = scope.ServiceProvider.GetRequiredService<IRecordStoreRegistry>();
        Assert.False(stores.Find("warehouse.customs-declaration")!.SupportsSharing);
        Assert.False(stores.Find("warehouse.lot")!.UsesOwnerScope);
        Assert.False(stores.Find("warehouse.stock-balance")!.UsesOwnerScope);
    }

    [Fact]
    public async Task Team_and_unit_scopes_add_their_members()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var admin = await LoginAsync(s.Admin);
        using var own = await LoginAsync(s.Own);
        using var mate = await LoginAsync(s.Mate);
        Guid importer = await ImporterAsync(manager);
        var mine = await ChainAsync(own, "EKP-1", importer);
        var mates = await ChainAsync(mate, "EKP-2", importer);
        var others = await ChainAsync(manager, "EKP-3", importer);

        await factory.CreateRoleAsync(s.TenantId, All, Scope.Team, s.Own);
        await TeamAsync(admin, s.TenantId, s.Own, s.Mate);
        using var team = await LoginAsync(s.Own);
        Assert.Equal(new[] { mine.Declaration.Id, mates.Declaration.Id }.Order(), (await PageAsync(team, Declarations)).Items.Select(i => i.Id).Order());
        Assert.Equal(2, (await PageAsync(team, Lines)).TotalCount);

        Guid unit = await HrDepartments.CreateAsync(admin, "Gümrük");
        await HrDepartments.MoveAsync(admin, factory, s.Outsider.Id, s.TenantId, unit);
        await HrDepartments.MoveAsync(admin, factory, s.Mate.Id, s.TenantId, unit);
        await factory.CreateRoleAsync(s.TenantId, All, Scope.Unit, s.Outsider);
        using var member = await LoginAsync(s.Outsider);
        Assert.Equal(mates.Declaration.Id, Assert.Single((await PageAsync(member, Declarations)).Items).Id);
        Assert.Equal(mates.Line.Id, Assert.Single((await PageAsync(member, Lines)).Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"{Declarations}/{others.Declaration.Id}")).StatusCode);
    }

    [Fact]
    public async Task Owner_must_be_an_active_member_within_the_assign_scope()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        Guid importer = await ImporterAsync(manager);
        var mine = await PostAsync(own, Declarations, Declaration("ATA-1", importer));

        Assert.Contains("ownerId", (await ValidationAsync(await own.PutAsJsonAsync($"{Declarations}/{mine.Id}",
            new RecordWriteRequest(new JsonObject { ["ownerId"] = s.Mate.Id.ToString() }, mine.Version)))).Errors.Keys);
        var values = Declaration("ATA-2", importer);
        values["ownerId"] = s.Mate.Id.ToString();
        Assert.Contains("ownerId", (await ValidationAsync(await own.PostAsJsonAsync(Declarations, new RecordWriteRequest(values)))).Errors.Keys);

        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == s.Mate.Id && m.TenantId == s.TenantId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        foreach (Guid stranger in new[] { s.Mate.Id, Guid.NewGuid() })
        {
            Assert.Contains("ownerId", (await ValidationAsync(await manager.PutAsJsonAsync($"{Declarations}/{mine.Id}",
                new RecordWriteRequest(new JsonObject { ["ownerId"] = stranger.ToString() }, mine.Version)))).Errors.Keys);
        }

        // İptal edilmiş beyannamede de sorumlu değiştirilebilir.
        var cancelled = await PutAsync(manager, Declarations, mine, new JsonObject { ["statusKey"] = "Cancelled" });
        var moved = await PutAsync(manager, Declarations, cancelled, new JsonObject { ["ownerId"] = s.Manager.Id.ToString() });
        Assert.Equal(s.Manager.Id, Owner(moved));
    }

    [Fact]
    public async Task Read_without_update_scope_is_forbidden_to_write()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        Guid importer = await ImporterAsync(manager);
        var theirs = await ChainAsync(manager, "OKU-1", importer);
        await OverrideAsync(s, Scope.All, s.Own, (RecordScopeOperation.Update, Scope.Own));

        using var reader = await LoginAsync(s.Own);
        foreach (var (url, record) in new[] { (Declarations, theirs.Declaration), (Lines, theirs.Line) })
        {
            Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{url}/{record.Id}")).StatusCode);
            var update = await reader.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(new JsonObject(), record.Version));
            Assert.True(update.StatusCode == HttpStatusCode.Forbidden, $"{url}: {(int)update.StatusCode} {await update.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Lines}/{theirs.Line.Id}?version={theirs.Line.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Lines, new RecordWriteRequest(Line(theirs.Declaration.Id, 2)))).StatusCode);
        foreach (var (entity, id) in new[] { ("warehouse.customs-declaration", theirs.Declaration.Id), ("warehouse.customs-declaration-line", theirs.Line.Id) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(reader, entity, id)).StatusCode);
            var note = await reader.PostAsJsonAsync(Notes, new RecordWriteRequest(new JsonObject
            {
                ["parentEntityKey"] = entity, ["parentId"] = id.ToString(), ["body"] = "Not",
            }));
            Assert.True(note.StatusCode == HttpStatusCode.Forbidden, $"{entity}: {(int)note.StatusCode} {await note.Content.ReadAsStringAsync()}");
        }

        // Beyanname izni olmayan 403 alır.
        using var outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Declarations)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"{Declarations}/{theirs.Declaration.Id}")).StatusCode);

        // Atama kapsamı güncellemeden dar olsa da satır yazma beyannamenin güncellemesidir.
        await OverrideAsync(s, Scope.All, s.Mate, (RecordScopeOperation.Assign, Scope.Own));
        using var writer = await LoginAsync(s.Mate);
        var line = await PostAsync(writer, Lines, Line(theirs.Declaration.Id, 2));
        Assert.Equal(HttpStatusCode.NoContent, (await writer.DeleteAsync($"{Lines}/{line.Id}?version={line.Version}")).StatusCode);
    }

    [Fact]
    public async Task Dashboard_timeline_and_handover_follow_the_owner()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var mate = await LoginAsync(s.Mate);
        var created = await admin.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Ithalat {Guid.NewGuid():N}"[..20]));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var company = (await created.Content.ReadFromJsonAsync<CompanyDto>())!;
        Guid importer = company.PartyId!.Value;
        await GiveImporterRoleAsync(admin, importer);

        var hiddenDraft = await PostAsync(manager, Declarations, Declaration("PNO-1", importer));
        var draft = await PostAsync(mate, Declarations, Declaration("PNO-2", importer));
        var registered = Declaration("PNO-3", importer);
        registered["statusKey"] = "Registered";
        var closed = await PostAsync(mate, Declarations, registered);

        // İki taslak da bayat eşiğinden (7 gün) eskiye çekilir.
        foreach (Guid id in new[] { hiddenDraft.Id, draft.Id })
        {
            Assert.Equal(1, await factory.ScalarAsync<int>(s.TenantId,
                "UPDATE [warehouse].[CustomsDeclarations] SET [CreatedAt] = DATEADD(day, -10, SYSDATETIMEOFFSET()) WHERE [Id] = @id; SELECT @@ROWCOUNT;",
                ("@id", id)));
        }

        // Firma ve pano herkese açık kalsın diye yalnız beyanname okuma kapsamı daraltılır.
        await OverrideAsync(s, Scope.All, s.Mate, [(RecordScopeOperation.Read, Scope.Own)], CrmModule.Permissions.CompaniesRead, FacilitiesRead);
        using var scoped = await LoginAsync(s.Mate);
        var narrow = (await scoped.GetFromJsonAsync<WarehouseDashboardDto>("/api/warehouse/dashboard"))!;
        Assert.Equal(2, narrow.Declarations!.ByStatus.Sum(x => x.Count));
        var wide = (await manager.GetFromJsonAsync<WarehouseDashboardDto>("/api/warehouse/dashboard"))!;
        Assert.Equal(3, wide.Declarations!.ByStatus.Sum(x => x.Count));
        Assert.Equal(1, narrow.Declarations.StaleDrafts);
        Assert.Equal(draft.Id, Assert.Single(narrow.Declarations.StaleSample).Id);
        Assert.Equal(2, wide.Declarations.StaleDrafts);
        Assert.Equal(new[] { hiddenDraft.Id, draft.Id }.Order(), wide.Declarations.StaleSample.Select(x => x.Id).Order());

        var timeline = (await scoped.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?sources=warehouse.customs-declarations"))!;
        Assert.Equal(["PNO-2", "PNO-3"], timeline.Items.Select(i => i.Title).Order());

        // Devir yalnız taslakları taşır.
        Guid leaver = await factory.GetMembershipIdAsync(s.Mate.Id, s.TenantId);
        Guid receiver = await factory.GetMembershipIdAsync(s.Own.Id, s.TenantId);
        var owned = (await admin.GetFromJsonAsync<List<OwnedRecordsDto>>($"/api/users/{leaver}/owned-records"))!;
        Assert.Equal(1, owned.Single(o => o.Label == "taslak beyanname").Count);
        var disabled = await admin.PostAsJsonAsync($"/api/users/{leaver}/disable", new DisableUserRequest(receiver));
        Assert.True(disabled.StatusCode == HttpStatusCode.NoContent, await disabled.Content.ReadAsStringAsync());
        Assert.Equal(s.Own.Id, Owner(await GetAsync(manager, $"{Declarations}/{draft.Id}")));
        var kept = await GetAsync(manager, $"{Declarations}/{closed.Id}");
        Assert.Equal(s.Mate.Id, Owner(kept));

        // Sorumlusu artık etkin olmayan beyanname, sorumlu değiştirilmeden güncellenebilir.
        await PutAsync(manager, Declarations, kept, new JsonObject { ["ownerId"] = s.Mate.Id.ToString(), ["description"] = "arşiv" });
    }

    [Fact]
    public async Task Files_and_notes_of_hidden_declarations_are_not_readable()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        Guid importer = await ImporterAsync(manager);
        var theirs = await ChainAsync(manager, "DSY-1", importer);
        var mine = await ChainAsync(own, "DSY-2", importer);
        var hidden = await AttachAsync(manager, "warehouse.customs-declaration", theirs.Declaration.Id);
        var visible = await AttachAsync(own, "warehouse.customs-declaration", mine.Declaration.Id);

        Assert.Equal(HttpStatusCode.NotFound,
            (await own.GetAsync($"/api/files?entityKey=warehouse.customs-declaration&recordId={theirs.Declaration.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/files/{hidden.FileId}/content")).StatusCode);
        // Not listesi bağlı kaydı göremeyene boş sayfa döner (NoteRecordStore): kaydın ya da notların varlığı sızmaz.
        var hiddenNotes = await PageAsync(own, $"{Notes}?parentEntityKey=warehouse.customs-declaration&parentId={theirs.Declaration.Id}");
        Assert.Empty(hiddenNotes.Items);
        Assert.Equal(0, hiddenNotes.TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Notes}/{hidden.NoteId}")).StatusCode);

        var files = await own.GetAsync($"/api/files?entityKey=warehouse.customs-declaration&recordId={mine.Declaration.Id}");
        Assert.True(files.StatusCode == HttpStatusCode.OK, await files.Content.ReadAsStringAsync());
        Assert.Equal(visible.FileId, Assert.Single((await files.Content.ReadFromJsonAsync<List<StoredFileDto>>())!).Id);
        Assert.Equal(HttpStatusCode.OK, (await own.GetAsync($"/api/files/{visible.FileId}/content")).StatusCode);
        var notes = await PageAsync(own, $"{Notes}?parentEntityKey=warehouse.customs-declaration&parentId={mine.Declaration.Id}");
        Assert.Equal(visible.NoteId, Assert.Single(notes.Items).Id);
    }

    [Fact]
    public async Task Hidden_declarations_still_protect_the_party_from_delete_and_merge()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        var companies = new List<CompanyDto>();
        for (int i = 0; i < 2; i++)
        {
            var created = await admin.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Firma {i} {Guid.NewGuid():N}"[..20]));
            Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            companies.Add((await created.Content.ReadFromJsonAsync<CompanyDto>())!);
        }

        Guid importer = companies[0].PartyId!.Value;
        await GiveImporterRoleAsync(admin, importer);
        var hidden = await PostAsync(manager, Declarations, Declaration("KOR-1", importer));

        await OverrideAsync(s, Scope.All, s.Own, [(RecordScopeOperation.Read, Scope.Own)],
            CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.CompaniesWrite, CrmModule.Permissions.CompaniesMerge);
        using var narrow = await LoginAsync(s.Own);
        Assert.Equal(HttpStatusCode.NotFound, (await narrow.GetAsync($"{Declarations}/{hidden.Id}")).StatusCode);

        var party = await GetAsync(narrow, $"{Parties}/{importer}");
        var delete = await narrow.DeleteAsync($"{Parties}/{importer}?version={party.Version}");
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Contains("gümrük beyannamesi (ithalatçı)", await delete.Content.ReadAsStringAsync());

        var preview = await narrow.PostAsJsonAsync($"/api/crm/companies/{companies[1].Id}/merge/preview",
            new MergeRecordsRequest(companies[0].Id, companies[0].Version, companies[1].Version, null));
        string body = await preview.Content.ReadAsStringAsync();
        Assert.True(preview.StatusCode == HttpStatusCode.OK, body);
        var plan = (await preview.Content.ReadFromJsonAsync<MergePreviewDto>())!;
        Assert.Contains(plan.Blockers.Concat(plan.Impacts.Select(i => i.Label)), x => x.Contains("gümrük beyannamesi", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stock_balances_are_the_same_for_narrow_and_wide_readers()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        Guid importer = await ImporterAsync(manager);
        var chain = await ChainAsync(manager, "STK-1", importer);
        var facility = await PostAsync(admin, "/api/records/warehouse.facility", new JsonObject { ["code"] = "STK", ["name"] = "Stok tesisi" });
        await PostAsync(admin, "/api/records/warehouse.location-level", new JsonObject
        {
            ["facilityId"] = facility.Id.ToString(), ["position"] = 1, ["key"] = "bin", ["name"] = "Göz",
            ["characterSet"] = "alphanumeric", ["minLength"] = 1, ["maxLength"] = 8,
        });
        var location = await PostAsync(admin, "/api/records/warehouse.location", new JsonObject { ["facilityId"] = facility.Id.ToString(), ["value"] = "A1" });
        var item = await PostAsync(admin, "/api/records/warehouse.stock-item", new JsonObject { ["code"] = "STK-URUN", ["name"] = "Ürün" });
        var lot = await PostAsync(admin, Lots, new JsonObject
        {
            ["lotNo"] = "LOT-STK", ["stockItemId"] = item.Id.ToString(), ["ownerPartyId"] = importer.ToString(), ["declarationLineId"] = chain.Line.Id.ToString(),
        });
        await PostAsync(admin, Movements, new JsonObject
        {
            ["typeKey"] = "Receipt", ["lotId"] = lot.Id.ToString(), ["toLocationId"] = location.Id.ToString(), ["quantity"] = 25,
        });

        await OverrideAsync(s, Scope.All, s.Own, [(RecordScopeOperation.Read, Scope.Own)], LotsRead, MovementsRead);
        using var narrow = await LoginAsync(s.Own);
        foreach (string url in new[] { Balances, Movements, Lots })
        {
            var wide = await PageAsync(admin, url);
            var seen = await PageAsync(narrow, url);
            Assert.Equal(1, wide.TotalCount);
            Assert.Equal(wide.Items.Select(i => i.Values.ToJsonString()), seen.Items.Select(i => i.Values.ToJsonString()));
        }

        // Parti bağı görünür; beyanname içeriği bu yoldan açılmaz.
        Assert.Equal(HttpStatusCode.NotFound, (await narrow.GetAsync($"{Lines}/{chain.Line.Id}")).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_reaches_nothing_and_cannot_be_made_owner()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        using var managerB = await LoginAsync(b.Manager);
        var chain = await ChainAsync(managerA, "IZO-1", await ImporterAsync(managerA));
        Guid importerB = await ImporterAsync(managerB);

        foreach (var (url, record) in new[] { (Declarations, chain.Declaration), (Lines, chain.Line) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await managerB.GetAsync($"{url}/{record.Id}")).StatusCode);
            Assert.Equal(0, (await PageAsync(managerB, url)).TotalCount);
        }

        var values = Declaration("IZO-2", importerB);
        values["ownerId"] = a.Manager.Id.ToString();
        Assert.Contains("ownerId", (await ValidationAsync(await managerB.PostAsJsonAsync(Declarations, new RecordWriteRequest(values)))).Errors.Keys);
        var own = await PostAsync(managerB, Declarations, Declaration("IZO-3", importerB));
        Assert.Contains("ownerId", (await ValidationAsync(await managerB.PutAsJsonAsync($"{Declarations}/{own.Id}",
            new RecordWriteRequest(new JsonObject { ["ownerId"] = a.Manager.Id.ToString() }, own.Version)))).Errors.Keys);
    }

    // --- yardımcılar ---

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Manager, ModulixUser Own, ModulixUser Mate, ModulixUser Outsider);

    private sealed record Chain(RecordResponse Declaration, RecordResponse Line);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "warehouse", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var own = await factory.CreateUserAsync(tenant);
        var mate = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id, [.. All, FacilitiesRead, CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.CompaniesWrite], Scope.All, manager);
        await factory.CreateRoleAsync(tenant.Id, All, Scope.Own, own, mate);
        return new Setup(tenant.Id, admin, manager, own, mate, outsider);
    }

    /// <summary>Beyanname izinli (ve ek izinli) rol verir; beyanname kapsamını işlem bazında daraltır.</summary>
    private Task OverrideAsync(Setup s, Scope scope, ModulixUser user, params (RecordScopeOperation Operation, Scope Scope)[] overrides) =>
        OverrideAsync(s, scope, user, overrides, []);

    private async Task OverrideAsync(
        Setup s, Scope scope, ModulixUser user, (RecordScopeOperation Operation, Scope Scope)[] overrides, params string[] extra)
    {
        var role = await factory.CreateRoleAsync(s.TenantId, [.. All, .. extra], scope, user);
        using var services = factory.OpenScope(s.TenantId);
        var db = services.ServiceProvider.GetRequiredService<ModulixDbContext>();
        foreach (var (operation, narrowed) in overrides)
        {
            // Okuma düzeyi rolün tür kapsamıdır; yazma işlemleri ayrı tabloda tutulur.
            if (operation == RecordScopeOperation.Read)
            {
                db.RoleScopeOverrides.Add(new RoleScopeOverride(role.Id, "warehouse.customs-declaration", narrowed));
            }
            else
            {
                db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(role.Id, "warehouse.customs-declaration", operation, narrowed));
            }
        }

        await db.SaveChangesAsync();
    }

    private async Task TeamAsync(HttpClient admin, Guid tenantId, params ModulixUser[] users)
    {
        var created = await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Gümrük ekibi", null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var team = (await created.Content.ReadFromJsonAsync<TeamDetailDto>())!;
        var members = new List<Guid>();
        foreach (var user in users)
        {
            members.Add(await factory.GetMembershipIdAsync(user.Id, tenantId));
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([.. members]))).StatusCode);
    }

    private static async Task<Guid> ImporterAsync(HttpClient client) =>
        (await PostAsync(client, Parties, new JsonObject
        {
            ["name"] = "Kapsam ithalatçısı", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10], ["relationshipRoles"] = new JsonArray("ithalatci-malik"),
        })).Id;

    private static async Task GiveImporterRoleAsync(HttpClient client, Guid partyId)
    {
        var party = await GetAsync(client, $"{Parties}/{partyId}");
        await PutAsync(client, Parties, party, new JsonObject { ["relationshipRoles"] = new JsonArray("ithalatci-malik") });
    }

    private static async Task<Chain> ChainAsync(HttpClient client, string number, Guid importer)
    {
        var declaration = await PostAsync(client, Declarations, Declaration(number, importer));
        return new Chain(declaration, await PostAsync(client, Lines, Line(declaration.Id, 1)));
    }

    private static JsonObject Declaration(string number, Guid importer) => new()
    {
        ["registrationNo"] = number, ["registrationDate"] = "2026-03-10", ["importerPartyId"] = importer.ToString(),
    };

    private static JsonObject Line(Guid declarationId, int lineNo) => new()
    {
        ["declarationId"] = declarationId.ToString(), ["lineNo"] = lineNo, ["gtip"] = "0902.30.00", ["description"] = "Siyah çay",
        ["containerTypeKey"] = "Pallet", ["containerCount"] = 1, ["grossKg"] = 100, ["netKg"] = 90,
        ["originCountryKey"] = "CN", ["quantity"] = 10, ["unitKey"] = "Kilogram",
    };

    private static Guid? Owner(RecordResponse record) => record.Values["ownerId"] is { } node ? Guid.Parse(node.GetValue<string>()) : null;

    /// <summary>Kayda bir dosya ve bir not ekler.</summary>
    private static async Task<(Guid FileId, Guid NoteId)> AttachAsync(HttpClient client, string entityKey, Guid recordId)
    {
        var upload = await UploadAsync(client, entityKey, recordId);
        Assert.True(upload.StatusCode == HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        var file = (await upload.Content.ReadFromJsonAsync<StoredFileDto>())!;
        var note = await PostAsync(client, Notes, new JsonObject
        {
            ["parentEntityKey"] = entityKey, ["parentId"] = recordId.ToString(), ["body"] = "Not",
        });
        return (file.Id, note.Id);
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string entityKey, Guid recordId)
    {
        var file = new ByteArrayContent([.. Encoding.ASCII.GetBytes("%PDF-1.4\n" + Guid.NewGuid())]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var form = new MultipartFormDataContent
        {
            { new StringContent(entityKey), "entityKey" },
            { new StringContent(recordId.ToString()), "recordId" },
            { file, "file", "belge.pdf" },
        };
        return client.PostAsync("/api/files", form);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordPageResponse> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordPageResponse>())!;
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<RecordResponse> PutAsync(HttpClient client, string url, RecordResponse record, JsonObject values)
    {
        var response = await client.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(values, record.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
