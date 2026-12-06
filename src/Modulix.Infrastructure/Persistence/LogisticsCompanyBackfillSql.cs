namespace Modulix.Infrastructure.Persistence;

/// <summary>
/// LogisticsCompanyScope migration'ının veri adımı (ADR-0008, ADR-0038 bölüm 16). Talep, sevkiyat, sefer, durak, teslim kanıtı ve masraf
/// şirket kapsamlı olurken mevcut satırlar tenant'ının varsayılan şirketine yazılır: tek şirketli tenant'ta görünürlük değişmez. Tablolar
/// Row-Level Security altında olduğu için her tenant'ın oturum değeri sırayla yazılır; her güncelleme <c>TenantId</c> ile eşleşir.
/// Varsayılan şirketi olmayan tenant (ADR-0008'e göre gerçek tenant'ta olmaz; yalnızca şirketsiz kurulan test tenant'ı) satırları
/// <see cref="Guid.Empty"/> alır: şirket süzgecinde hiçbir şirkete uymaz, yalnızca yönetici ve bağlamsız arka plan işi görür (kapalı tarafa düşer).
/// Tekrar çalıştırmak güvenlidir.
/// </summary>
public static class LogisticsCompanyBackfillSql
{
    /// <summary>Şirket kapsamına geçen lojistik tabloları.</summary>
    public static readonly IReadOnlyList<string> Tables = ["TransportRequests", "Shipments", "Trips", "TripStops", "DeliveryProofs", "TripExpenses"];

    public const string DefaultCompanyFunction = "[logistics].[fn_DefaultCompanyId]";

    /// <summary>
    /// Şirketi yazılmayan satırın şirketi: oturumdaki tenant'ın varsayılan şirketi. Yalnızca eski sürüm kodun (sütunu bilmeyen) eklediği
    /// satırlar içindir; yeni kod şirketi her zaman açıkça yazar. Varsayılan şirket yoksa (oturumda tenant yok ya da şirketsiz tenant)
    /// <see cref="Guid.Empty"/> döner; bağlamsız eklemeyi Row-Level Security zaten engeller.
    /// </summary>
    public const string CreateDefaultCompanyFunction = $"""
        CREATE FUNCTION {DefaultCompanyFunction}()
        RETURNS uniqueidentifier
        AS
        BEGIN
            RETURN ISNULL((
                SELECT TOP 1 [Id] FROM [core].[Companies]
                WHERE [TenantId] = CAST(SESSION_CONTEXT(N'{TenantIsolationSql.SessionKey}') AS uniqueidentifier) AND [IsDefault] = 1),
                CAST('00000000-0000-0000-0000-000000000000' AS uniqueidentifier));
        END
        """;

    public const string DropDefaultCompanyFunction = $"DROP FUNCTION IF EXISTS {DefaultCompanyFunction};";

    public static string AllTenants { get; } = $"""
        DECLARE @TenantId uniqueidentifier;
        DECLARE @CompanyId uniqueidentifier;
        DECLARE tenant_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT [Id] FROM [platform].[Tenants];
        OPEN tenant_cursor;
        FETCH NEXT FROM tenant_cursor INTO @TenantId;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = @TenantId;
            SET @CompanyId = ISNULL(
                (SELECT TOP 1 [Id] FROM [core].[Companies] WHERE [TenantId] = @TenantId AND [IsDefault] = 1),
                CAST('00000000-0000-0000-0000-000000000000' AS uniqueidentifier));
        {string.Join("\n", Tables.Select(t => $"    UPDATE [logistics].[{t}] SET [CompanyId] = @CompanyId WHERE [TenantId] = @TenantId AND [CompanyId] IS NULL;"))}
            FETCH NEXT FROM tenant_cursor INTO @TenantId;
        END
        CLOSE tenant_cursor;
        DEALLOCATE tenant_cursor;
        EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = NULL;
        """;
}
