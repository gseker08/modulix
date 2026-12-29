namespace Modulix.Infrastructure.Persistence;

/// <summary>
/// AddCampaignDynamicsFields migration'ının veri adımı (kampanya kartı): eski "Draft" durumu "Proposed" olur, "Amaç" (<c>Purpose</c>) boş
/// "Teklif"e (<c>Offer</c>), elle girilen maliyet (<c>ActualCost</c>) boş "Çeşitli maliyet"e (<c>MiscCost</c>) kopyalanır. Eski sütunlar silinmez
/// (kesintisiz yayın; sonraki sürümde kaldırılacak). Tablo Row-Level Security altında olduğu için her tenant'ın oturum değeri sırayla yazılır;
/// her komut <c>TenantId</c> ile eşleşir. Tekrar çalıştırmak güvenlidir (dolu hedefe dokunmaz); kayıt sürümü artmaz.
/// </summary>
public static class CampaignBackfillSql
{
    public static string Script { get; } = $"""
        DECLARE @TenantId uniqueidentifier;
        DECLARE tenant_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT [Id] FROM [platform].[Tenants];
        OPEN tenant_cursor;
        FETCH NEXT FROM tenant_cursor INTO @TenantId;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = @TenantId;

            UPDATE [marketing].[Campaigns] SET [Status] = N'Proposed' WHERE [TenantId] = @TenantId AND [Status] = N'Draft';

            UPDATE [marketing].[Campaigns] SET [Offer] = [Purpose] WHERE [TenantId] = @TenantId AND [Offer] IS NULL AND [Purpose] IS NOT NULL;

            UPDATE [marketing].[Campaigns] SET [MiscCost] = [ActualCost] WHERE [TenantId] = @TenantId AND [MiscCost] IS NULL AND [ActualCost] IS NOT NULL;

            FETCH NEXT FROM tenant_cursor INTO @TenantId;
        END
        CLOSE tenant_cursor;
        DEALLOCATE tenant_cursor;
        EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = NULL;
        """;
}
