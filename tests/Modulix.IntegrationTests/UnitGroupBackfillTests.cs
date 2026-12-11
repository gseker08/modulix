using Modulix.Infrastructure.Persistence;

namespace Modulix.IntegrationTests;

/// <summary>
/// AddCrmUnitGroups veri taşıma betiği (<see cref="UnitGroupBackfillSql.Script"/>): önceki sürümün yazdığı biçimdeki birimlerden (grup bağı yok,
/// yalnız <c>GroupKey</c> ve <c>FactorToBase</c>) grup, temel birim ve üst birim bağları kurulur; tekrar çalıştırmak güvenlidir;
/// <c>FactorToBase</c> ve <c>GroupKey</c> değişmez; başka tenant'ın satırları etkilenmez.
/// </summary>
public class UnitGroupBackfillTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task Old_format_units_get_groups_a_base_unit_and_parents_without_changing_factors()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        // Tenant A: adet grubunda iki katsayısı 1 birim (en küçük kod temel olur) ve kutu; ağırlıkta temel birimsiz (yalnız kg); özel anahtar.
        await InsertOldAsync(a.Id, "B-ADT", "Adet", "count", 1m);
        await InsertOldAsync(a.Id, "A-ADT", "Adet 2", "count", 1m);
        await InsertOldAsync(a.Id, "KUTU", "Kutu", "count", 12m);
        await InsertOldAsync(a.Id, "KG", "Kilogram", "weight", 1000m);
        await InsertOldAsync(a.Id, "XX", "Özel", "custom-key", 1m);
        await InsertOldAsync(b.Id, "B-GR", "Gram", "weight", 1m);

        await RunScriptAsync();

        Assert.Equal(3, await ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[UnitGroups]"));
        Assert.Equal("Adet", await ScalarAsync<string>(a.Id, "SELECT [Name] FROM [crm].[UnitGroups] WHERE [Key] = N'count'"));
        Assert.Equal("Ağırlık", await ScalarAsync<string>(a.Id, "SELECT [Name] FROM [crm].[UnitGroups] WHERE [Key] = N'weight'"));
        Assert.Equal("custom-key", await ScalarAsync<string>(a.Id, "SELECT [Name] FROM [crm].[UnitGroups] WHERE [Key] = N'custom-key'"));
        Assert.Equal(0, await ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[MeasureUnits] WHERE [UnitGroupId] IS NULL"));

        // Adet grubunda en küçük kodlu (A-ADT) temel; B-ADT ve KUTU onun katı, miktar = eski katsayı.
        Assert.Equal(1, await ScalarAsync<int>(a.Id, "SELECT [IsBase] FROM [crm].[MeasureUnits] WHERE [Code] = N'A-ADT'"));
        Assert.Equal(0, await ScalarAsync<int>(a.Id, "SELECT [IsBase] FROM [crm].[MeasureUnits] WHERE [Code] = N'B-ADT'"));
        Assert.Equal(1, await ScalarAsync<int>(a.Id,
            "SELECT COUNT(*) FROM [crm].[MeasureUnits] k JOIN [crm].[MeasureUnits] p ON p.[Id] = k.[ParentUnitId] AND p.[TenantId] = k.[TenantId] " +
            "WHERE k.[Code] = N'KUTU' AND p.[Code] = N'A-ADT' AND k.[Quantity] = 12 AND k.[FactorToBase] = 12"));
        Assert.Equal(1, await ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[MeasureUnits] WHERE [Code] = N'B-ADT' AND [ParentUnitId] IS NOT NULL AND [Quantity] = 1"));

        // Temel birimi olmayan grup (kg) eski kurallarla kalır; katsayısı 1 olan tek birim özel grupta temeldir.
        Assert.Equal(1, await ScalarAsync<int>(a.Id,
            "SELECT COUNT(*) FROM [crm].[MeasureUnits] WHERE [Code] = N'KG' AND [IsBase] = 0 AND [ParentUnitId] IS NULL AND [FactorToBase] = 1000 AND [GroupKey] = N'weight'"));
        Assert.Equal(1, await ScalarAsync<int>(a.Id, "SELECT [IsBase] FROM [crm].[MeasureUnits] WHERE [Code] = N'XX'"));

        // Başka tenant kendi grubunu alır.
        Assert.Equal(1, await ScalarAsync<int>(b.Id, "SELECT COUNT(*) FROM [crm].[UnitGroups]"));
        Assert.Equal(1, await ScalarAsync<int>(b.Id, "SELECT [IsBase] FROM [crm].[MeasureUnits] WHERE [Code] = N'B-GR'"));
    }

    [Fact]
    public async Task Running_the_script_again_changes_nothing()
    {
        var tenant = await factory.CreateTenantAsync();
        await InsertOldAsync(tenant.Id, "R-ADT", "Adet", "count", 1m);
        await InsertOldAsync(tenant.Id, "R-KUTU", "Kutu", "count", 6m);
        await RunScriptAsync();
        const string state = "SELECT CHECKSUM_AGG(CHECKSUM([Id], [UnitGroupId], [ParentUnitId], [Quantity], [IsBase], [FactorToBase], [GroupKey], [Version])) FROM [crm].[MeasureUnits]";
        int before = await ScalarAsync<int>(tenant.Id, state);
        int groups = await ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [crm].[UnitGroups]");

        await RunScriptAsync();

        Assert.Equal(before, await ScalarAsync<int>(tenant.Id, state));
        Assert.Equal(groups, await ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [crm].[UnitGroups]"));
        Assert.Equal(6m, await ScalarAsync<decimal>(tenant.Id, "SELECT [FactorToBase] FROM [crm].[MeasureUnits] WHERE [Code] = N'R-KUTU'"));
    }

    [Fact]
    public async Task A_group_name_already_taken_by_another_key_gets_the_key_appended()
    {
        var tenant = await factory.CreateTenantAsync();
        await ScalarAsync<int>(tenant.Id,
            "INSERT INTO [crm].[UnitGroups] ([Id],[TenantId],[Key],[Name],[IsActive],[CreatedAt],[UpdatedAt],[Version]) " +
            "VALUES (NEWID(), @t, N'adet', N'Adet', 1, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1); SELECT 1;", ("@t", tenant.Id));
        await InsertOldAsync(tenant.Id, "N-ADT", "Adet", "count", 1m);

        await RunScriptAsync();

        Assert.Equal("Adet (count)", await ScalarAsync<string>(tenant.Id, "SELECT [Name] FROM [crm].[UnitGroups] WHERE [Key] = N'count'"));
    }

    private Task RunScriptAsync() => factory.ScalarAsync<int>(null, UnitGroupBackfillSql.Script + "\nSELECT 1;");

    private async Task<T> ScalarAsync<T>(Guid tenantId, string sql, params (string Name, object Value)[] parameters) =>
        (await factory.ScalarAsync<T>(tenantId, sql, parameters))!;

    // Önceki sürümün yazdığı biçim: yeni sütunlar (UnitGroupId, ParentUnitId, Quantity, IsBase) hiç yazılmaz, varsayılanlarında kalır.
    private Task InsertOldAsync(Guid tenantId, string code, string name, string groupKey, decimal factor) =>
        ScalarAsync<int>(tenantId,
            "INSERT INTO [crm].[MeasureUnits] ([Id],[TenantId],[Code],[Name],[GroupKey],[FactorToBase],[CreatedAt],[UpdatedAt],[Version]) " +
            "VALUES (NEWID(), @t, @c, @n, @g, @f, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1); SELECT 1;",
            ("@t", tenantId), ("@c", code), ("@n", name), ("@g", groupKey), ("@f", factor));
}
