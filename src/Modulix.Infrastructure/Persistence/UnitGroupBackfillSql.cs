namespace Modulix.Infrastructure.Persistence;

/// <summary>
/// AddCrmUnitGroups migration'ının veri adımı (katalog dilimi 1, birim grupları). Eski sürümün altı sabit <c>GroupKey</c> değerinden
/// tenant başına birim grubu satırı açılır, birimlerin <c>UnitGroupId</c>'si doldurulur; katsayısı 1 olan (en küçük koda sahip) birim
/// grubun temel birimi olur, diğerleri temel birimin katı olur (<c>ParentUnitId</c> = temel birim, <c>Quantity</c> = katsayı).
/// <c>FactorToBase</c> ve <c>GroupKey</c> değişmez: fiyat ve dönüşüm hesabı aynı kalır. Katsayısı 1 olan birimi olmayan grup temel birimsiz
/// kalır (birimleri üstsüzdür, eski kurallarla düzenlenir). Tablolar Row-Level Security altında olduğu için her tenant'ın oturum değeri
/// sırayla yazılır; her komut <c>TenantId</c> ile eşleşir. Tekrar çalıştırmak güvenlidir (yeni eklenmiş eski biçim satırları da taşır).
/// </summary>
public static class UnitGroupBackfillSql
{
    public static string Script { get; } = $"""
        DECLARE @TenantId uniqueidentifier;
        DECLARE tenant_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT [Id] FROM [platform].[Tenants];
        OPEN tenant_cursor;
        FETCH NEXT FROM tenant_cursor INTO @TenantId;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = @TenantId;

            -- a) Kullanılan her GroupKey için grup (Türkçe ad; aynı ad başka anahtarla doluysa anahtar eklenir).
            INSERT INTO [crm].[UnitGroups] ([Id], [TenantId], [Key], [Name], [IsActive], [CreatedAt], [UpdatedAt], [Version])
            SELECT NEWID(), @TenantId, k.[GroupKey],
                CASE WHEN EXISTS (SELECT 1 FROM [crm].[UnitGroups] g2 WHERE g2.[TenantId] = @TenantId AND g2.[Name] = k.[LegacyName])
                    THEN LEFT(k.[LegacyName], 90) + N' (' + k.[GroupKey] + N')'
                    ELSE k.[LegacyName] END,
                1, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1
            FROM (
                SELECT d.[GroupKey],
                    CASE d.[GroupKey]
                        WHEN N'count' THEN N'Adet' WHEN N'weight' THEN N'Ağırlık' WHEN N'length' THEN N'Uzunluk'
                        WHEN N'time' THEN N'Süre' WHEN N'volume' THEN N'Hacim' WHEN N'area' THEN N'Alan'
                        ELSE d.[GroupKey] END AS [LegacyName]
                FROM (SELECT DISTINCT [GroupKey] FROM [crm].[MeasureUnits] WHERE [TenantId] = @TenantId AND [UnitGroupId] IS NULL) d
            ) k
            WHERE NOT EXISTS (SELECT 1 FROM [crm].[UnitGroups] g WHERE g.[TenantId] = @TenantId AND g.[Key] = k.[GroupKey]);

            -- b) Birimlerin grubu.
            UPDATE u SET u.[UnitGroupId] = g.[Id]
            FROM [crm].[MeasureUnits] u
            JOIN [crm].[UnitGroups] g ON g.[TenantId] = u.[TenantId] AND g.[Key] = u.[GroupKey]
            WHERE u.[TenantId] = @TenantId AND u.[UnitGroupId] IS NULL;

            -- c) Temel birimi olmayan grupta katsayısı 1 olan en küçük kodlu birim temel birim olur.
            UPDATE u SET u.[IsBase] = 1
            FROM [crm].[MeasureUnits] u
            WHERE u.[TenantId] = @TenantId AND u.[UnitGroupId] IS NOT NULL AND u.[IsBase] = 0 AND u.[ParentUnitId] IS NULL AND u.[FactorToBase] = 1
                AND NOT EXISTS (SELECT 1 FROM [crm].[MeasureUnits] b WHERE b.[TenantId] = @TenantId AND b.[UnitGroupId] = u.[UnitGroupId] AND b.[IsBase] = 1)
                AND u.[Id] = (SELECT TOP 1 c.[Id] FROM [crm].[MeasureUnits] c
                              WHERE c.[TenantId] = @TenantId AND c.[UnitGroupId] = u.[UnitGroupId] AND c.[FactorToBase] = 1 AND c.[ParentUnitId] IS NULL
                              ORDER BY c.[Code], c.[Id]);

            -- d) Diğer birimler temel birimin katıdır.
            UPDATE u SET u.[ParentUnitId] = b.[Id], u.[Quantity] = u.[FactorToBase]
            FROM [crm].[MeasureUnits] u
            JOIN [crm].[MeasureUnits] b ON b.[TenantId] = u.[TenantId] AND b.[UnitGroupId] = u.[UnitGroupId] AND b.[IsBase] = 1
            WHERE u.[TenantId] = @TenantId AND u.[IsBase] = 0 AND u.[ParentUnitId] IS NULL;

            FETCH NEXT FROM tenant_cursor INTO @TenantId;
        END
        CLOSE tenant_cursor;
        DEALLOCATE tenant_cursor;
        EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = NULL;
        """;
}
