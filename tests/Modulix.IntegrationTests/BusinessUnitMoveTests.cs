using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Users;
using static Modulix.Core.Modules.CoreModule.Permissions;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using SharedScope = Modulix.Shared.Access.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0026: üst departmanı değiştirme (alt ağacıyla taşıma), derinlik sınırı (sekiz seviye), iletişim alanları ve departman
/// yöneticisi. Önizleme yazmaz; her red kuralı veri değiştirmez; taşıma gerekçe ister, denetime yazılır; "departman ve altı" ile
/// "alt departmanlara da uygula" rolleri yeni yola göre çalışır; tenant ve kapsam sınırı sunucuda uygulanır.
/// </summary>
public class BusinessUnitMoveTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Reason = "Bayi yeniden yapılandırıldı";

    [Fact]
    public async Task Move_changes_the_subtree_paths_roles_and_scope_and_the_preview_writes_nothing()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);

        // B'ye "alt departmanlara da uygula" ile bir rol verilir; A altındaki kullanıcı bunu henüz devralmaz.
        var role = await CreateRoleAsync(admin, "B rolü", [CompaniesRead], SharedScope.Own, RoleAssignLevel.Both);
        await AssignRoleAsync(admin, t.UnitB.Id, role.Id, inherit: true);
        var u1Membership = await factory.GetMembershipIdAsync(t.U1.Id, t.Tenant.Id);
        Assert.DoesNotContain(
            (await admin.GetFromJsonAsync<UserAccessDto>($"/api/users/{u1Membership}/access"))!.Roles!, r => r.Name == "B rolü");

        // Önizleme: 2 departman (A, A1), 3 kullanıcı (A'da iki yönetici adayı, A1'de u1), kazanılan rol; hiçbir şey yazılmaz.
        var treeBefore = await TreeAsync(admin);
        var auditBefore = await AuditCountAsync(t.Tenant.Id);
        var preview = await PreviewAsync(admin, t.UnitA.Id, t.UnitB.Id);
        Assert.True(preview.IsChange);
        Assert.Equal(2, preview.MovedUnitCount);
        Assert.Equal(3, preview.AffectedUserCount);
        Assert.Equal(["B rolü"], preview.GainedRoles);
        Assert.Empty(preview.LostRoles);
        Assert.Equal($"{t.Root.Name} › Bayi B › Bayi A", preview.NewPath);
        Assert.Equal($"{t.Root.Name} › Bayi A", preview.CurrentPath);
        Assert.Equal(treeBefore, await TreeAsync(admin));
        Assert.Equal(auditBefore, await AuditCountAsync(t.Tenant.Id));

        // Taşıma: A (alt ağacıyla) B'nin altına gider.
        var moved = await MoveAsync(admin, t.UnitA.Id, t.UnitB.Id, Reason);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var detail = (await moved.Content.ReadFromJsonAsync<BusinessUnitDetailDto>())!;
        Assert.Equal(t.UnitB.Id, detail.Unit.ParentId);
        Assert.Equal(2, detail.Unit.Depth);
        var tree = (await admin.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!;
        var a1 = tree.Single(u => u.Id == t.UnitA1.Id);
        Assert.Equal(3, a1.Depth);
        Assert.Equal($"{t.Root.Name} › Bayi B › Bayi A › Bayi A Alt", a1.PathNames);

        // Veritabanında yol ve derinlik tutarlıdır (kimlik yolu önekiyle).
        using (var scope = factory.OpenScope(t.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            var units = await db.BusinessUnits.AsNoTracking().ToDictionaryAsync(u => u.Id);
            Assert.Equal($"{units[t.UnitB.Id].Path}{t.UnitA.Id:N}/", units[t.UnitA.Id].Path);
            Assert.Equal($"{units[t.UnitA.Id].Path}{t.UnitA1.Id:N}/", units[t.UnitA1.Id].Path);
            Assert.Equal(3, units[t.UnitA1.Id].Depth);
        }

        // Alt departmanlara da uygula: u1 artık B'nin rolünü B üzerinden devralır (yetki önbelleği geçersiz kılınmıştır).
        var access = (await admin.GetFromJsonAsync<UserAccessDto>($"/api/users/{u1Membership}/access"))!;
        Assert.Equal("Bayi B", Assert.Single(access.Roles!, r => r.Name == "B rolü").ViaBusinessUnit);

        // Departman ve altı: B'nin ağaç yöneticisi artık A ve A1'i de görür; eski üst departman (kök dışı) yöneticisi bayi A ağacını görmeye devam eder.
        using var bTree = await LoginAsync(t.TreeManagerB);
        Assert.Equal(["Bayi A", "Bayi A Alt", "Bayi B"], (await bTree.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!.Select(u => u.Name).Order());

        // Denetim: taşıma ayrı bir güncelleme kaydıdır; gerekçe, önceki/sonraki üst ve yol, taşınan sayı yazılır.
        using (var scope = factory.OpenScope(t.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            var entry = await db.AuditLog.AsNoTracking().SingleAsync(a =>
                a.EntityKey == CoreModule.AuditedEntityKeys.BusinessUnit && a.RecordId == t.UnitA.Id
                && a.Action == AuditAction.Updated && a.Changes.Contains("parentChangeReason"));
            // Denetim farkı JSON'dur; Türkçe harfler kaçışlı yazılabildiği için gerekçe çözülerek karşılaştırılır.
            Assert.Contains(Reason, System.Text.RegularExpressions.Regex.Unescape(entry.Changes));
            Assert.Contains("movedUnitCount", entry.Changes);
            Assert.Contains("Bayi B", entry.Changes);
        }

        // Hedef zaten mevcut üst departmansa işlem yoktur: 200, denetim kaydı yok.
        var auditAfterMove = await AuditCountAsync(t.Tenant.Id);
        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(admin, t.UnitA.Id, t.UnitB.Id, Reason)).StatusCode);
        Assert.Equal(auditAfterMove, await AuditCountAsync(t.Tenant.Id));
        Assert.False((await PreviewAsync(admin, t.UnitA.Id, t.UnitB.Id)).IsChange);

        // Geri taşıma: B'nin rolü kaybedilir ve A artık B'nin ağaç yöneticisine görünmez.
        var lost = await PreviewAsync(admin, t.UnitA.Id, t.Root.Id);
        Assert.Equal(["B rolü"], lost.LostRoles);
        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(admin, t.UnitA.Id, t.Root.Id, "Geri alındı")).StatusCode);
        Assert.DoesNotContain(
            (await admin.GetFromJsonAsync<UserAccessDto>($"/api/users/{u1Membership}/access"))!.Roles!, r => r.Name == "B rolü");
        Assert.Equal(["Bayi B"], (await bTree.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!.Select(u => u.Name));
    }

    [Fact]
    public async Task Every_rejected_move_leaves_the_tree_unchanged()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        var closed = (await CreateAsync(admin, t.Root.Id, "Kapalı Bayi")).Unit;
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/business-units/{closed.Id}/active", new SetBusinessUnitActiveRequest(false))).StatusCode);
        // B altında "Bayi A" adlı bir departman var; A'yı B'nin altına taşımak aynı ad çakışmasıdır.
        await CreateAsync(admin, t.UnitB.Id, "Bayi A");
        var before = await TreeAsync(admin);
        var audit = await AuditCountAsync(t.Tenant.Id);

        var cases = new (Guid Unit, Guid Target)[]
        {
            (t.Root.Id, t.UnitB.Id),        // kök taşınamaz
            (t.UnitA.Id, t.UnitA.Id),       // kendi altına
            (t.UnitA.Id, t.UnitA1.Id),      // torun altına
            (t.UnitA.Id, closed.Id),        // kapalı hedef
            (t.UnitA.Id, t.UnitB.Id),       // hedefte aynı ad
        };
        foreach (var (unit, target) in cases)
        {
            Assert.Equal(HttpStatusCode.Conflict, (await MoveAsync(admin, unit, target, Reason)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.GetAsync(PreviewUrl(unit, target))).StatusCode);
        }

        // Gerekçe zorunludur (400): boş, boşluk ve çok uzun.
        foreach (var reason in new[] { null, "", "   ", new string('a', 501) })
        {
            var response = await MoveAsync(admin, t.UnitA1.Id, t.UnitB.Id, reason);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("reason", await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(before, await TreeAsync(admin));
        Assert.Equal(audit, await AuditCountAsync(t.Tenant.Id));

        // Olmayan departman ya da hedef 404.
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(admin, Guid.NewGuid(), t.UnitB.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(admin, t.UnitA.Id, Guid.NewGuid(), Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(PreviewUrl(t.UnitA.Id, Guid.NewGuid()))).StatusCode);
    }

    [Fact]
    public async Task Tree_depth_is_limited_to_eight_levels_for_moves_too()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);

        // Kök(0) → B(1) → ... → derinlik 6'ya kadar zincir.
        var chain = t.UnitB;
        for (var depth = 2; depth <= BusinessUnit.MaxDepth - 1; depth++)
        {
            chain = (await CreateAsync(admin, chain.Id, $"Zincir {depth}")).Unit;
        }

        Assert.Equal(BusinessUnit.MaxDepth - 1, chain.Depth);
        var before = await TreeAsync(admin);

        // A'nın alt ağacı iki seviyedir (A, A1): derinlik 6 hedefe taşımak 8. seviyeyi (derinlik 8) üretir ve reddedilir.
        Assert.Equal(HttpStatusCode.Conflict, (await MoveAsync(admin, t.UnitA.Id, chain.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.GetAsync(PreviewUrl(t.UnitA.Id, chain.Id))).StatusCode);
        Assert.Equal(before, await TreeAsync(admin));

        // Yaprak (A1) derinlik 7'ye taşınır; 8. seviye olur, 9. olmaz.
        var moved = await MoveAsync(admin, t.UnitA1.Id, chain.Id, Reason);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(BusinessUnit.MaxDepth, (await moved.Content.ReadFromJsonAsync<BusinessUnitDetailDto>())!.Unit.Depth);
        Assert.Equal(HttpStatusCode.Conflict, (await MoveAsync(admin, t.UnitB.Id, t.UnitA1.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Create(admin, t.UnitA1.Id, "Dokuzuncu")).StatusCode);

        // Kimlik yolu sütuna sığar (8 x 33 + 1 = 265 <= 400).
        using var scope = factory.OpenScope(t.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.True(await db.BusinessUnits.AsNoTracking().MaxAsync(u => u.Path.Length) <= BusinessUnit.PathMaxLength);
    }

    [Fact]
    public async Task One_tenant_cannot_preview_or_move_the_departments_of_another()
    {
        var t = await SetUpAsync();
        var other = await factory.CreateTenantAsync();
        var otherAdmin = await factory.CreateUserAsync(other);
        await factory.MakeAdministratorAsync(other.Id, otherAdmin);
        using var otherClient = await LoginAsync(otherAdmin);
        var otherRoot = (await otherClient.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!.Single();
        using var admin = await LoginAsync(t.Admin);
        var before = await TreeAsync(admin);

        // Başka tenant'ın departmanı (kaynak ya da hedef) "bulunamadı" döner; hiçbir şey değişmez.
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(otherClient, t.UnitA.Id, otherRoot.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.GetAsync(PreviewUrl(t.UnitA.Id, otherRoot.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(admin, t.UnitA.Id, otherRoot.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(PreviewUrl(t.UnitA.Id, otherRoot.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(admin, otherRoot.Id, t.UnitB.Id, Reason)).StatusCode);
        Assert.Equal(before, await TreeAsync(admin));
        Assert.Single((await otherClient.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!);
    }

    [Fact]
    public async Task Only_user_managers_can_preview_or_move_and_scoped_operators_stay_within_their_scope()
    {
        var t = await SetUpAsync();
        using var member = await LoginAsync(t.U1);
        Assert.Equal(HttpStatusCode.Forbidden, (await MoveAsync(member, t.UnitA1.Id, t.UnitB.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(PreviewUrl(t.UnitA1.Id, t.UnitB.Id))).StatusCode);
        using var anonymous = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(PreviewUrl(t.UnitA1.Id, t.UnitB.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await MoveAsync(anonymous, t.UnitA1.Id, t.UnitB.Id, Reason)).StatusCode);

        using var admin = await LoginAsync(t.Admin);
        var before = await TreeAsync(admin);

        // A'nın ağaç yöneticisi A ve A1'i görür, B'yi görmez: B hedefli taşıma ve önizleme 404, kendi ağacı içindeki taşıma serbest.
        using var aTree = await LoginAsync(t.TreeManagerA);
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(aTree, t.UnitA1.Id, t.UnitB.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aTree.GetAsync(PreviewUrl(t.UnitA1.Id, t.UnitB.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(aTree, t.UnitB.Id, t.UnitA.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(aTree, t.UnitA.Id, t.Root.Id, Reason)).StatusCode);
        Assert.Equal(before, await TreeAsync(admin));

        var sibling = (await CreateAsync(aTree, t.UnitA.Id, "A Kardeş")).Unit;
        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(aTree, t.UnitA1.Id, sibling.Id, Reason)).StatusCode);

        // Yalnızca departman kapsamlı yönetici alt departmanı göremez; taşıyamaz.
        using var aUnit = await LoginAsync(t.UnitManagerA);
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(aUnit, t.UnitA1.Id, t.UnitA.Id, Reason)).StatusCode);
    }

    [Fact]
    public async Task Contact_fields_and_manager_are_saved_validated_and_audited()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        var manager = await factory.GetMembershipIdAsync(t.U1.Id, t.Tenant.Id);

        var saved = await UpdateAsync(admin, t.UnitA.Id, new UpdateBusinessUnitRequest(
            "Bayi A", "A1", BusinessUnitKindLabels.Dealer, " Marmara ", "0212 000 00 00", "a@acme.com.tr", "https://acme.com.tr", "İstanbul", manager));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var unit = (await saved.Content.ReadFromJsonAsync<BusinessUnitDetailDto>())!.Unit;
        Assert.Equal("Marmara", unit.Division);
        Assert.Equal("0212 000 00 00", unit.Phone);
        Assert.Equal("a@acme.com.tr", unit.Email);
        Assert.Equal("https://acme.com.tr", unit.Website);
        Assert.Equal("İstanbul", unit.Address);
        Assert.Equal(manager, unit.ManagerMembershipId);
        Assert.Equal(t.U1.DisplayName, unit.ManagerName);
        Assert.Equal(unit.ManagerName, (await admin.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!.Single(u => u.Id == t.UnitA.Id).ManagerName);

        using (var scope = factory.OpenScope(t.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Contains(await db.AuditLog.AsNoTracking()
                .Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.BusinessUnit && a.RecordId == t.UnitA.Id && a.Action == AuditAction.Updated)
                .Select(a => a.Changes).ToListAsync(), c => c.Contains("managerMembershipId") && c.Contains("email"));
        }

        // Doğrulama (400, alan adıyla): e-posta, web sitesi, uzunluk.
        var bad = new[]
        {
            (new UpdateBusinessUnitRequest("Bayi A", null, BusinessUnitKindLabels.Dealer, Email: "yanlis"), "email"),
            (new UpdateBusinessUnitRequest("Bayi A", null, BusinessUnitKindLabels.Dealer, Website: "acme.com"), "website"),
            (new UpdateBusinessUnitRequest("Bayi A", null, BusinessUnitKindLabels.Dealer, Phone: new string('1', BusinessUnit.PhoneMaxLength + 1)), "phone"),
            (new UpdateBusinessUnitRequest("Bayi A", null, BusinessUnitKindLabels.Dealer, Address: new string('a', BusinessUnit.AddressMaxLength + 1)), "address"),
        };
        foreach (var (request, field) in bad)
        {
            var response = await UpdateAsync(admin, t.UnitA.Id, request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(field, await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }

        // Yönetici: başka tenant'ın üyeliği, devre dışı, davet bekleyen ve destek üyeliği reddedilir; kayıt değişmez.
        var other = await factory.CreateTenantAsync();
        var otherUser = await factory.CreateUserAsync(other);
        var disabledUser = await factory.CreateUserAsync(t.Tenant);
        await factory.DisableMembershipAsync(disabledUser.Id, t.Tenant.Id);
        var supportMembership = await AddMembershipAsync(t.Tenant.Id, Core.Platform.Membership.CreateSupport(t.Tenant.Id, (await factory.CreateUserAsync()).Id));
        var invitedMembership = await AddMembershipAsync(
            t.Tenant.Id, Core.Platform.Membership.CreateInvited(t.Tenant.Id, (await factory.CreateUserAsync()).Id, awaitsAcceptance: true, DateTimeOffset.UtcNow));
        foreach (var invalidManager in new[]
        {
            await factory.GetMembershipIdAsync(otherUser.Id, other.Id),
            await factory.GetMembershipIdAsync(disabledUser.Id, t.Tenant.Id),
            supportMembership,
            invitedMembership,
            Guid.NewGuid(),
        })
        {
            var response = await UpdateAsync(admin, t.UnitB.Id, new UpdateBusinessUnitRequest(
                "Bayi B", null, BusinessUnitKindLabels.Dealer, ManagerMembershipId: invalidManager));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("managerMembershipId", await response.Content.ReadAsStringAsync());
        }

        Assert.Null((await admin.GetFromJsonAsync<BusinessUnitDetailDto>($"/api/business-units/{t.UnitB.Id}"))!.Unit.ManagerMembershipId);

        // İletişim alanlarını tanımayan eski istemcinin isteği (alan yok, ProfileIncluded kapalı) onları silmez.
        var legacy = await UpdateAsync(admin, t.UnitA.Id, new UpdateBusinessUnitRequest("Bayi A", "A1", BusinessUnitKindLabels.Dealer));
        Assert.Equal("a@acme.com.tr", (await legacy.Content.ReadFromJsonAsync<BusinessUnitDetailDto>())!.Unit.Email);

        // Yönetici isteğe bağlıdır; ProfileIncluded açıkken boş gönderilen alanlar temizlenir.
        var cleared = await UpdateAsync(admin, t.UnitA.Id, new UpdateBusinessUnitRequest("Bayi A", "A1", BusinessUnitKindLabels.Dealer, ProfileIncluded: true));
        var clearedUnit = (await cleared.Content.ReadFromJsonAsync<BusinessUnitDetailDto>())!.Unit;
        Assert.Null(clearedUnit.Email);
        Assert.Null(clearedUnit.Phone);
        Assert.Null(clearedUnit.ManagerMembershipId);
        Assert.Null(clearedUnit.ManagerName);
    }

    private sealed record Setup(
        Core.Platform.Tenant Tenant,
        ModulixUser Admin,
        ModulixUser U1,
        ModulixUser TreeManagerA,
        ModulixUser UnitManagerA,
        ModulixUser TreeManagerB,
        BusinessUnitDto Root,
        BusinessUnitDto UnitA,
        BusinessUnitDto UnitA1,
        BusinessUnitDto UnitB);

    // Kök → Bayi A → Bayi A Alt; kök → Bayi B. A'da iki yönetici (ağaç, departman), A Alt'ta u1, B'de ağaç yöneticisi.
    [Fact]
    public async Task Non_administrator_cannot_move_a_department_under_a_parent_whose_inherited_roles_they_lack()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        using var aTree = await LoginAsync(t.TreeManagerA);
        var strong = (await CreateAsync(admin, t.UnitA.Id, "A Güçlü")).Unit;
        var plain = (await CreateAsync(admin, t.UnitA.Id, "A Rolsüz")).Unit;
        var wide = await CreateRoleAsync(admin, "Geniş devralınan rol", [ManageUsers, CompaniesRead, CompaniesWrite], SharedScope.All, RoleAssignLevel.Unit);
        await AssignRoleAsync(admin, strong.Id, wide.Id, inherit: true);
        var before = await TreeAsync(admin);

        // Taşınan dalın üyeleri yeni üstün devralınan rolünü alır: taşıyanda olmayan izin ve kapsam bu yoldan verilemez.
        Assert.Equal(HttpStatusCode.Forbidden, (await MoveAsync(aTree, t.UnitA1.Id, strong.Id, Reason)).StatusCode);
        Assert.Equal(before, await TreeAsync(admin));

        // Devralınan rolü olmayan üste taşıma serbesttir; yönetici güçlü üste taşıyabilir, oradan çıkarmak da aynı kurala bağlıdır.
        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(aTree, t.UnitA1.Id, plain.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(admin, t.UnitA1.Id, strong.Id, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MoveAsync(aTree, t.UnitA1.Id, plain.Id, Reason)).StatusCode);
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        var u1 = await factory.CreateUserAsync(tenant);
        var treeA = await factory.CreateUserAsync(tenant);
        var unitA = await factory.CreateUserAsync(tenant);
        var treeB = await factory.CreateUserAsync(tenant);

        using var client = await LoginAsync(admin);
        var root = (await client.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!.Single(u => u.ParentId is null);
        var a = (await CreateAsync(client, root.Id, "Bayi A")).Unit;
        var a1 = (await CreateAsync(client, a.Id, "Bayi A Alt")).Unit;
        var b = (await CreateAsync(client, root.Id, "Bayi B")).Unit;
        foreach (var (user, unit) in new[] { (u1, a1), (treeA, a), (unitA, a), (treeB, b) })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(
                $"/api/users/{await factory.GetMembershipIdAsync(user.Id, tenant.Id)}/business-unit",
                new SetMembershipBusinessUnitRequest(unit.Id))).StatusCode);
        }

        var treeRole = await CreateRoleAsync(client, "Ağaç yöneticisi", [ManageUsers, CompaniesRead], SharedScope.UnitAndBelow, RoleAssignLevel.User);
        var unitRole = await CreateRoleAsync(client, "Dep yöneticisi", [ManageUsers, CompaniesRead], SharedScope.Unit, RoleAssignLevel.User);
        await SetRolesAsync(client, treeA, tenant, treeRole.Id);
        await SetRolesAsync(client, treeB, tenant, treeRole.Id);
        await SetRolesAsync(client, unitA, tenant, unitRole.Id);
        return new Setup(tenant, admin, u1, treeA, unitA, treeB, root, a, a1, b);
    }

    private static string PreviewUrl(Guid unitId, Guid targetId) => $"/api/business-units/{unitId}/parent-change-preview?newParentId={targetId}";

    private static Task<HttpResponseMessage> MoveAsync(HttpClient client, Guid unitId, Guid targetId, string? reason) =>
        client.PutAsJsonAsync($"/api/business-units/{unitId}/parent", new ChangeBusinessUnitParentRequest(targetId, reason));

    private static async Task<BusinessUnitParentChangePreviewDto> PreviewAsync(HttpClient client, Guid unitId, Guid targetId)
    {
        var response = await client.GetAsync(PreviewUrl(unitId, targetId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BusinessUnitParentChangePreviewDto>())!;
    }

    private static Task<HttpResponseMessage> UpdateAsync(HttpClient client, Guid unitId, UpdateBusinessUnitRequest request) =>
        client.PutAsJsonAsync($"/api/business-units/{unitId}", request);

    // Ağacın karşılaştırılabilir özeti: kimlik, üst, derinlik ve yol adları.
    private static async Task<List<string>> TreeAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!
            .OrderBy(u => u.Id)
            .Select(u => $"{u.Id}|{u.ParentId}|{u.Depth}|{u.PathNames}|{u.IsActive}")];

    private async Task<int> AuditCountAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.AuditLog.AsNoTracking().CountAsync(a => a.EntityKey == CoreModule.AuditedEntityKeys.BusinessUnit);
    }

    private async Task<Guid> AddMembershipAsync(Guid tenantId, Core.Platform.Membership membership)
    {
        using var scope = factory.OpenScope(null);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.Memberships.Add(membership);
        await db.SaveChangesAsync();
        return membership.Id;
    }

    private static async Task<BusinessUnitDetailDto> CreateAsync(HttpClient client, Guid parentId, string name)
    {
        var response = await Create(client, parentId, name);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BusinessUnitDetailDto>())!;
    }

    private static Task<HttpResponseMessage> Create(HttpClient client, Guid parentId, string name) =>
        client.PostAsJsonAsync("/api/business-units", new CreateBusinessUnitRequest(parentId, name, null, BusinessUnitKindLabels.Dealer));

    private static async Task<RoleDto> CreateRoleAsync(
        HttpClient client, string name, string[] permissions, SharedScope scope, RoleAssignLevel level)
    {
        var response = await client.PostAsJsonAsync("/api/roles", new SaveRoleRequest(name, permissions, scope, level));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RoleDto>())!;
    }

    private static async Task AssignRoleAsync(HttpClient client, Guid unitId, Guid roleId, bool inherit)
    {
        var response = await client.PutAsJsonAsync(
            $"/api/business-units/{unitId}/roles", new SetBusinessUnitRolesRequest([new BusinessUnitRoleItem(roleId, inherit)]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task SetRolesAsync(HttpClient admin, ModulixUser user, Core.Platform.Tenant tenant, Guid roleId)
    {
        var response = await admin.PutAsJsonAsync(
            $"/api/memberships/{await factory.GetMembershipIdAsync(user.Id, tenant.Id)}/roles", new SetMembershipRolesRequest([roleId]));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
