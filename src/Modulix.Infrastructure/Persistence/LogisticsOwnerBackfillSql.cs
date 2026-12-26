namespace Modulix.Infrastructure.Persistence;

/// <summary>
/// LogisticsRecordOwner migration'ının veri adımı: mevcut talep ve seferin sorumlusu, "oluşturuldu" denetim kaydındaki kullanıcıdır; sevkiyat
/// talebinin sorumlusunu alır. Yalnız aynı tenant'ta destek dışı üyeliği olan kullanıcı yazılır (devre dışı kalan sorumlu kalır, ADR-0026 K7);
/// bilinmeyen ya da sistem oluşturması boş kalır. Tablolar Row-Level Security altında olduğu için her tenant'ın oturum değeri sırayla yazılır ve
/// her güncelleme <c>TenantId</c> ile eşleşir. Sürüm numarası değişmez. Yalnız boş satırları yazdığı için tekrar çalıştırmak güvenlidir.
/// </summary>
public static class LogisticsOwnerBackfillSql
{
    /// <summary>Denetim kaydının "oluşturuldu" işlemi (<c>AuditAction.Created</c>).</summary>
    private const int CreatedAction = 1;

    /// <summary>Destek üyeliği (<c>MembershipStatus.Support</c>).</summary>
    private const int SupportStatus = 4;

    public static string AllTenants { get; } = $"""
        DECLARE @TenantId uniqueidentifier;
        DECLARE tenant_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT [Id] FROM [platform].[Tenants];
        OPEN tenant_cursor;
        FETCH NEXT FROM tenant_cursor INTO @TenantId;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = @TenantId;
        {FromAudit("TransportRequests", "logistics.transport-request")}
        {FromAudit("Trips", "logistics.trip")}
            UPDATE s SET [OwnerId] = r.[OwnerId]
            FROM [logistics].[Shipments] AS s
            INNER JOIN [logistics].[TransportRequests] AS r ON r.[TenantId] = s.[TenantId] AND r.[Id] = s.[RequestId]
            WHERE s.[TenantId] = @TenantId AND s.[OwnerId] IS NULL AND r.[OwnerId] IS NOT NULL;
            FETCH NEXT FROM tenant_cursor INTO @TenantId;
        END
        CLOSE tenant_cursor;
        DEALLOCATE tenant_cursor;
        EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = NULL;
        """;

    private static string FromAudit(string table, string entityKey) => $"""
            UPDATE t SET [OwnerId] = creator.[UserId]
            FROM [logistics].[{table}] AS t
            CROSS APPLY (
                SELECT TOP 1 a.[UserId] FROM [core].[AuditLog] AS a
                WHERE a.[TenantId] = @TenantId AND a.[EntityKey] = N'{entityKey}' AND a.[RecordId] = t.[Id] AND a.[Action] = {CreatedAction}
                ORDER BY a.[OccurredAt], a.[Id]) AS creator
            WHERE t.[TenantId] = @TenantId AND t.[OwnerId] IS NULL
                AND EXISTS (
                    SELECT 1 FROM [platform].[Memberships] AS m
                    WHERE m.[TenantId] = @TenantId AND m.[UserId] = creator.[UserId] AND m.[Status] <> {SupportStatus});
        """;
}
