using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Tenancy;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Birim grupları (katalog dilimi 1, Dynamics "Unit Group"): grup + temel birim tek istekte, "şu birimin katı" zinciri ve sunucuda hesaplanan
/// katsayı, doğrulama (422) ve çakışma (409) kuralları, eski API uyumu (groupKey + factorToBase), tenant izolasyonu, yetki, tenant dışa aktarma/silme.
/// </summary>
public class UnitGroupTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Groups = "/api/crm/unit-groups";
    private const string Units = "/api/crm/units";

    [Fact]
    public async Task Group_and_base_unit_are_created_together_and_chain_factors_are_computed_by_the_server()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);

        var group = await PostAsync<UnitGroupDto>(client, Groups, new SaveUnitGroupRequest("Sayılabilir", BaseUnitCode: "ADT", BaseUnitName: "Adet"));
        Assert.Equal("sayilabilir", group.Key);
        Assert.True(group.HasBase);
        Assert.Equal(1, group.UnitCount);

        var all = await UnitsOfAsync(client, group.Id);
        var adet = Assert.Single(all);
        Assert.True(adet.IsBase);
        Assert.Equal(1m, adet.FactorToBase);
        Assert.Equal(1m, adet.Quantity);
        Assert.Null(adet.ParentUnitId);
        Assert.Equal(group.Key, adet.GroupKey);

        // Kutu = 12 adet, koli = 10 kutu = 120 adet; istemcinin gönderdiği katsayı yok sayılır.
        var kutu = await PostAsync<MeasureUnitDto>(client, Units,
            new SaveMeasureUnitRequest("KUTU", "Kutu", null, 999m, UnitGroupId: group.Id, ParentUnitId: adet.Id, Quantity: 12m));
        Assert.Equal(12m, kutu.FactorToBase);
        Assert.False(kutu.IsBase);
        var koli = await PostAsync<MeasureUnitDto>(client, Units,
            new SaveMeasureUnitRequest("KOLI", "Koli", null, 1m, UnitGroupId: group.Id, ParentUnitId: kutu.Id, Quantity: 10m));
        Assert.Equal(120m, koli.FactorToBase);

        // Üst birimin miktarı değişince alt birimler aynı işlemde yeniden hesaplanır.
        var edited = await client.PutAsJsonAsync($"{Units}/{kutu.Id}",
            new SaveMeasureUnitRequest("KUTU", "Kutu", null, 12m, kutu.Version, group.Id, adet.Id, 6m));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(6m, (await edited.Content.ReadFromJsonAsync<MeasureUnitDto>())!.FactorToBase);
        Assert.Equal(60m, (await client.GetFromJsonAsync<MeasureUnitDto>($"{Units}/{koli.Id}"))!.FactorToBase);

        // Grup yeniden adlandırılır, anahtarı değişmez; pasifleştirilebilir.
        var current = (await client.GetFromJsonAsync<UnitGroupDto>($"{Groups}/{group.Id}"))!;
        var renamed = await client.PutAsJsonAsync($"{Groups}/{group.Id}", new SaveUnitGroupRequest("Sayılanlar", false, Version: current.Version));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var after = (await renamed.Content.ReadFromJsonAsync<UnitGroupDto>())!;
        Assert.Equal(("sayilabilir", "Sayılanlar", false, 3), (after.Key, after.Name, after.IsActive, after.UnitCount));
        var active = await client.GetFromJsonAsync<CrmPage<UnitGroupDto>>($"{Groups}?active=true");
        Assert.DoesNotContain(active!.Items, g => g.Id == group.Id);

        // Pasif gruba yeni birim eklenemez; mevcut birimleri kalır.
        var toInactive = await client.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("PALET", "Palet", null, 1m, UnitGroupId: group.Id, ParentUnitId: adet.Id, Quantity: 40m));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, toInactive.StatusCode);
    }

    [Fact]
    public async Task Invalid_groups_and_units_are_rejected_with_422()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var group = await PostAsync<UnitGroupDto>(client, Groups, new SaveUnitGroupRequest("Paketler", BaseUnitCode: "PKT", BaseUnitName: "Paket"));
        var other = await PostAsync<UnitGroupDto>(client, Groups, new SaveUnitGroupRequest("Ağırlık", BaseUnitCode: "GR", BaseUnitName: "Gram"));
        var paket = (await UnitsOfAsync(client, group.Id)).Single();
        var gram = (await UnitsOfAsync(client, other.Id)).Single();

        // Grup: temel birim zorunlu, ad ve temel birim kodu benzersiz.
        await AssertStatusAsync(client.PostAsJsonAsync(Groups, new SaveUnitGroupRequest("Temelsiz")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Groups, new SaveUnitGroupRequest("Paketler", BaseUnitCode: "X1", BaseUnitName: "X")), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Groups, new SaveUnitGroupRequest("Yeni", BaseUnitCode: "PKT", BaseUnitName: "X")), HttpStatusCode.UnprocessableEntity);

        // Birim: üst birim zorunlu, aynı gruptan olmalı, miktar pozitif, katsayı sınırı, kod benzersiz.
        await AssertStatusAsync(client.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("A1", "A", UnitGroupId: group.Id, Quantity: 2m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("A2", "A", UnitGroupId: group.Id, ParentUnitId: gram.Id, Quantity: 2m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("A3", "A", UnitGroupId: group.Id, ParentUnitId: paket.Id, Quantity: 0m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("A4", "A", UnitGroupId: group.Id, ParentUnitId: paket.Id, Quantity: 0.00000000001m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("PKT", "Kopya", UnitGroupId: group.Id, ParentUnitId: paket.Id, Quantity: 2m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PostAsJsonAsync(Units, new SaveMeasureUnitRequest("A5", "A", "yok-boyle-grup")), HttpStatusCode.UnprocessableEntity);

        // Katsayı üst sınırı (1e12): 999.999.999 × 1.001.
        var buyuk = await PostAsync<MeasureUnitDto>(client, Units,
            new SaveMeasureUnitRequest("BUYUK", "Büyük", UnitGroupId: group.Id, ParentUnitId: paket.Id, Quantity: 999_999_999m));
        await AssertStatusAsync(client.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("DAHABUYUK", "Daha büyük", UnitGroupId: group.Id, ParentUnitId: buyuk.Id, Quantity: 1_001m)), HttpStatusCode.UnprocessableEntity);

        // Döngü, taşıma ve temel birimin sabitliği.
        var kutu = await PostAsync<MeasureUnitDto>(client, Units,
            new SaveMeasureUnitRequest("KT", "Kutu", UnitGroupId: group.Id, ParentUnitId: paket.Id, Quantity: 4m));
        await AssertStatusAsync(client.PutAsJsonAsync($"{Units}/{paket.Id}",
            new SaveMeasureUnitRequest("PKT", "Paket", UnitGroupId: group.Id, ParentUnitId: kutu.Id, Quantity: 2m, Version: paket.Version)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PutAsJsonAsync($"{Units}/{kutu.Id}",
            new SaveMeasureUnitRequest("KT", "Kutu", UnitGroupId: other.Id, ParentUnitId: gram.Id, Quantity: 4m, Version: kutu.Version)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PutAsJsonAsync($"{Units}/{kutu.Id}",
            new SaveMeasureUnitRequest("KT", "Kutu", UnitGroupId: group.Id, Quantity: 4m, Version: kutu.Version)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PutAsJsonAsync($"{Units}/{paket.Id}",
            new SaveMeasureUnitRequest("PKT", "Paket", UnitGroupId: group.Id, Quantity: 5m, Version: paket.Version)), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task A_chain_deeper_than_eight_levels_is_rejected()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var group = await PostAsync<UnitGroupDto>(client, Groups, new SaveUnitGroupRequest("Derin", BaseUnitCode: "D1", BaseUnitName: "D1"));
        var parent = (await UnitsOfAsync(client, group.Id)).Single();
        for (int level = 2; level <= 8; level++)
        {
            parent = await PostAsync<MeasureUnitDto>(client, Units,
                new SaveMeasureUnitRequest($"D{level}", $"D{level}", UnitGroupId: group.Id, ParentUnitId: parent.Id, Quantity: 2m));
        }

        await AssertStatusAsync(client.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("D9", "D9", UnitGroupId: group.Id, ParentUnitId: parent.Id, Quantity: 2m)), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Delete_conflicts_return_409_and_a_group_with_only_its_base_unit_can_be_deleted()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var group = await PostAsync<UnitGroupDto>(client, Groups, new SaveUnitGroupRequest("Silinecek", BaseUnitCode: "SL", BaseUnitName: "Sil"));
        var baseUnit = (await UnitsOfAsync(client, group.Id)).Single();
        var kat = await PostAsync<MeasureUnitDto>(client, Units,
            new SaveMeasureUnitRequest("SL2", "Sil 2", UnitGroupId: group.Id, ParentUnitId: baseUnit.Id, Quantity: 3m));

        // Temel birim, üst birim olarak kullanılan birim ve birimi olan grup silinemez.
        await AssertStatusAsync(client.DeleteAsync($"{Units}/{baseUnit.Id}?version={baseUnit.Version}"), HttpStatusCode.Conflict);
        var groupNow = (await client.GetFromJsonAsync<UnitGroupDto>($"{Groups}/{group.Id}"))!;
        await AssertStatusAsync(client.DeleteAsync($"{Groups}/{group.Id}?version={groupNow.Version}"), HttpStatusCode.Conflict);

        // Alt birim silinince grup yalnız temel birimiyle kalır; ürün kullanıyorsa yine silinemez.
        await AssertStatusAsync(client.DeleteAsync($"{Units}/{kat.Id}?version={kat.Version}"), HttpStatusCode.NoContent);
        var product = await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("UG-1", "Ürün", baseUnit.Id));
        await AssertStatusAsync(client.DeleteAsync($"{Groups}/{group.Id}?version={groupNow.Version}"), HttpStatusCode.Conflict);
        await AssertStatusAsync(client.DeleteAsync($"/api/crm/products/{product.Id}?version={product.Version}"), HttpStatusCode.NoContent);

        await AssertStatusAsync(client.DeleteAsync($"{Groups}/{group.Id}?version={groupNow.Version}"), HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Groups}/{group.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Units}/{baseUnit.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_unit_used_by_a_product_keeps_its_parent_quantity_and_factor_and_so_does_its_chain()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var group = await PostAsync<UnitGroupDto>(client, Groups, new SaveUnitGroupRequest("Kilitli", BaseUnitCode: "KL", BaseUnitName: "Kl"));
        var baseUnit = (await UnitsOfAsync(client, group.Id)).Single();
        var kutu = await PostAsync<MeasureUnitDto>(client, Units, new SaveMeasureUnitRequest("KL-K", "Kutu", UnitGroupId: group.Id, ParentUnitId: baseUnit.Id, Quantity: 12m));
        var koli = await PostAsync<MeasureUnitDto>(client, Units, new SaveMeasureUnitRequest("KL-C", "Koli", UnitGroupId: group.Id, ParentUnitId: kutu.Id, Quantity: 10m));
        await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("KL-P", "Ürün", koli.Id));

        // Koli kullanımda: üstü olan kutunun miktarı değişirse koli katsayısı değişirdi, reddedilir; adı değişebilir.
        await AssertStatusAsync(client.PutAsJsonAsync($"{Units}/{kutu.Id}",
            new SaveMeasureUnitRequest("KL-K", "Kutu", UnitGroupId: group.Id, ParentUnitId: baseUnit.Id, Quantity: 6m, Version: kutu.Version)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PutAsJsonAsync($"{Units}/{koli.Id}",
            new SaveMeasureUnitRequest("KL-C", "Koli", UnitGroupId: group.Id, ParentUnitId: kutu.Id, Quantity: 5m, Version: koli.Version)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(client.PutAsJsonAsync($"{Units}/{kutu.Id}",
            new SaveMeasureUnitRequest("KL-K", "Kutu (yeni ad)", UnitGroupId: group.Id, ParentUnitId: baseUnit.Id, Quantity: 12m, Version: kutu.Version)), HttpStatusCode.OK);
        Assert.Equal(120m, (await client.GetFromJsonAsync<MeasureUnitDto>($"{Units}/{koli.Id}"))!.FactorToBase);
    }

    [Fact]
    public async Task The_legacy_group_key_api_still_works_and_creates_the_group_and_chain()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);

        // Eski biçim: groupKey + factorToBase. Katsayısı 1 olan ilk birim temel birim olur, diğeri onun katı.
        var gram = await PostAsync<MeasureUnitDto>(client, Units, new SaveMeasureUnitRequest("GR", "Gram", "weight"));
        var kg = await PostAsync<MeasureUnitDto>(client, Units, new SaveMeasureUnitRequest("KG", "Kilogram", "weight", 1000m));

        Assert.True(gram.IsBase);
        Assert.NotNull(gram.UnitGroupId);
        Assert.Equal(gram.UnitGroupId, kg.UnitGroupId);
        Assert.Equal((gram.Id, 1000m, 1000m, false), (kg.ParentUnitId!.Value, kg.Quantity, kg.FactorToBase, kg.IsBase));
        Assert.Equal("weight", kg.GroupKey);

        var groups = await client.GetFromJsonAsync<CrmPage<UnitGroupDto>>($"{Groups}?pageSize=100");
        var created = Assert.Single(groups!.Items, g => g.Key == "weight");
        Assert.Equal(("Ağırlık", 2, true), (created.Name, created.UnitCount, created.HasBase));

        // Eski istemci katsayıyı değiştirir: miktar yeniden hesaplanır; filtre groupKey ve unitGroupId ile çalışır.
        var put = await client.PutAsJsonAsync($"{Units}/{kg.Id}", new SaveMeasureUnitRequest("KG", "Kilogram", "weight", 1001m, kg.Version));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var updated = (await put.Content.ReadFromJsonAsync<MeasureUnitDto>())!;
        Assert.Equal((1001m, 1001m, gram.Id), (updated.FactorToBase, updated.Quantity, updated.ParentUnitId!.Value));
        Assert.Equal(2, (await client.GetFromJsonAsync<CrmPage<MeasureUnitDto>>($"{Units}?groupKey=weight"))!.TotalCount);
        Assert.Equal(2, (await UnitsOfAsync(client, created.Id)).Count);

        // Ürün kullanınca katsayı kilitlenir (eski kural).
        await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("LG-1", "Ürün", kg.Id));
        await AssertStatusAsync(client.PutAsJsonAsync($"{Units}/{kg.Id}",
            new SaveMeasureUnitRequest("KG", "Kilogram", "weight", 1m, updated.Version)), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task A_legacy_group_without_a_base_unit_is_edited_freely_until_a_factor_one_unit_is_added()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);

        var dm = await PostAsync<MeasureUnitDto>(client, Units, new SaveMeasureUnitRequest("DM", "Desimetre", "length", 10m));
        Assert.False(dm.IsBase);
        Assert.Null(dm.ParentUnitId);
        Assert.Equal(10m, dm.FactorToBase);
        var edited = await client.PutAsJsonAsync($"{Units}/{dm.Id}", new SaveMeasureUnitRequest("DM", "Desimetre", "length", 20m, dm.Version));
        Assert.Equal(20m, (await edited.Content.ReadFromJsonAsync<MeasureUnitDto>())!.FactorToBase);

        // Katsayısı 1 olan birim temel birim olur; üstsüz birimler onun katı olarak bağlanır.
        var cm = await PostAsync<MeasureUnitDto>(client, Units, new SaveMeasureUnitRequest("CM", "Santimetre", "length"));
        Assert.True(cm.IsBase);
        var relinked = (await client.GetFromJsonAsync<MeasureUnitDto>($"{Units}/{dm.Id}"))!;
        Assert.Equal((cm.Id, 20m, 20m), (relinked.ParentUnitId!.Value, relinked.Quantity, relinked.FactorToBase));
    }

    [Fact]
    public async Task One_tenant_cannot_see_or_use_another_tenants_groups_and_units()
    {
        var (tenantA, adminA) = await SetUpAsync();
        var (tenantB, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var groupA = await PostAsync<UnitGroupDto>(clientA, Groups, new SaveUnitGroupRequest("Yalnızca A", BaseUnitCode: "ONLY-A", BaseUnitName: "A"));
        var baseA = (await UnitsOfAsync(clientA, groupA.Id)).Single();
        await PostAsync<UnitGroupDto>(clientB, Groups, new SaveUnitGroupRequest("Yalnızca B", BaseUnitCode: "ONLY-B", BaseUnitName: "B"));

        Assert.Equal(["Yalnızca A"], (await clientA.GetFromJsonAsync<CrmPage<UnitGroupDto>>(Groups))!.Items.Select(g => g.Name));
        Assert.Equal(["Yalnızca B"], (await clientB.GetFromJsonAsync<CrmPage<UnitGroupDto>>(Groups))!.Items.Select(g => g.Name));
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Groups}/{groupA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PutAsJsonAsync($"{Groups}/{groupA.Id}", new SaveUnitGroupRequest("Ele geçirildi", Version: groupA.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"{Groups}/{groupA.Id}?version={groupA.Version}")).StatusCode);
        Assert.Equal(0, (await clientB.GetFromJsonAsync<CrmPage<MeasureUnitDto>>($"{Units}?unitGroupId={groupA.Id}"))!.TotalCount);

        // B, A'nın grubuna ya da biriminin altına birim ekleyemez; varlığı belli edilmez (yalnızca doğrulama hatası).
        await AssertStatusAsync(clientB.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("X-1", "X", UnitGroupId: groupA.Id, ParentUnitId: baseA.Id, Quantity: 2m)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(clientB.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("X-2", "X", UnitGroupId: Guid.NewGuid(), ParentUnitId: baseA.Id, Quantity: 2m)), HttpStatusCode.UnprocessableEntity);

        // Aynı grup adı ve temel birim kodu başka tenant'ta serbesttir (benzersizlik TenantId ile).
        await PostAsync<UnitGroupDto>(clientB, Groups, new SaveUnitGroupRequest("Yalnızca A", BaseUnitCode: "ONLY-A", BaseUnitName: "A"));

        // Veritabanı katmanı: oturum tenant'ı yalnızca kendi satırlarını görür, oturumsuz hiçbirini.
        const string count = "SELECT COUNT(*) FROM [crm].[UnitGroups] WHERE [Name] = N'Yalnızca A'";
        Assert.Equal(1, await factory.ScalarAsync<int>(tenantA.Id, count));
        Assert.Equal(1, await factory.ScalarAsync<int>(tenantB.Id, count));
        Assert.Equal(0, await factory.ScalarAsync<int>(null, count));
        Assert.Equal(0, await factory.ScalarAsync<int>(tenantB.Id, $"SELECT COUNT(*) FROM [crm].[UnitGroups] WHERE [Id] = '{groupA.Id}'"));
    }

    [Fact]
    public async Task Writing_unit_groups_needs_the_products_write_permission()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var group = await PostAsync<UnitGroupDto>(adminClient, Groups, new SaveUnitGroupRequest("Yetki", BaseUnitCode: "YT", BaseUnitName: "Yt"));

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ProductsRead], Scope.Own, reader);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead], Scope.Own, outsider);
        using var readerClient = await LoginAsync(reader);
        using var outsiderClient = await LoginAsync(outsider);

        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync(Groups)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"{Groups}/{group.Id}")).StatusCode);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Groups, new SaveUnitGroupRequest("Yasak", BaseUnitCode: "YS", BaseUnitName: "Ys")), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.PutAsJsonAsync($"{Groups}/{group.Id}", new SaveUnitGroupRequest("Yasak", Version: group.Version)), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.DeleteAsync($"{Groups}/{group.Id}?version={group.Version}"), HttpStatusCode.Forbidden);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Units,
            new SaveMeasureUnitRequest("YS-1", "Yasak", UnitGroupId: group.Id, ParentUnitId: (await UnitsOfAsync(readerClient, group.Id)).Single().Id, Quantity: 2m)), HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync(Groups)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"{Groups}/{group.Id}")).StatusCode);
        await AssertStatusAsync(outsiderClient.PostAsJsonAsync(Groups, new SaveUnitGroupRequest("Yasak", BaseUnitCode: "YS", BaseUnitName: "Ys")), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Tenant_export_and_delete_cover_unit_groups_and_the_self_referencing_unit_chain()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var group = await PostAsync<UnitGroupDto>(client, Groups, new SaveUnitGroupRequest("Dışa aktarılan", BaseUnitCode: "EX", BaseUnitName: "Ex"));
        var baseUnit = (await UnitsOfAsync(client, group.Id)).Single();
        var kutu = await PostAsync<MeasureUnitDto>(client, Units, new SaveMeasureUnitRequest("EX-K", "K", UnitGroupId: group.Id, ParentUnitId: baseUnit.Id, Quantity: 4m));
        await PostAsync<MeasureUnitDto>(client, Units, new SaveMeasureUnitRequest("EX-C", "C", UnitGroupId: group.Id, ParentUnitId: kutu.Id, Quantity: 3m));
        var directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using var scope = factory.Services.CreateScope();
            var transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();

            var export = await transfer.ExportAsync(tenant.Id, directory, CancellationToken.None);
            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "UnitGroups", Rows: 1 });
            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "MeasureUnits", Rows: 3 });
            Assert.Contains("Dışa aktarılan", await File.ReadAllTextAsync(Path.Combine(directory, "crm.UnitGroups.json")));

            var deleted = await transfer.DeleteAsync(tenant.Id, CancellationToken.None);
            Assert.Contains(deleted.Tables, t => t is { Schema: "crm", Table: "UnitGroups", Rows: 1 });
            Assert.Contains(deleted.Tables, t => t is { Schema: "crm", Table: "MeasureUnits", Rows: 3 });
            Assert.Equal(0, await factory.ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [crm].[MeasureUnits]"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static async Task<List<MeasureUnitDto>> UnitsOfAsync(HttpClient client, Guid groupId) =>
        [.. (await client.GetFromJsonAsync<CrmPage<MeasureUnitDto>>($"{Units}?unitGroupId={groupId}&pageSize=200"))!.Items];

    private static async Task AssertStatusAsync(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        var response = await request;
        Assert.True(response.StatusCode == expected, $"{expected} beklenirken {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return (tenant, admin);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
