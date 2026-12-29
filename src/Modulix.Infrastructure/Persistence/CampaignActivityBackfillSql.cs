namespace Modulix.Infrastructure.Persistence;

/// <summary>
/// AddCampaignActivityDynamics migration'ının veri adımı: kampanya etkinliğinin eski türü kanala taşınır (PhoneRound → Phone, Event → Appointment,
/// Mail → Letter). Yalnızca kanalı "Other" olan satırlara dokunur, tekrar çalıştırmak güvenlidir; tür sütunu korunur ve kayıt sürümü artmaz.
/// Tablo Row-Level Security altında olduğu için her tenant'ın oturum değeri sırayla yazılır; her komut <c>TenantId</c> ile eşleşir.
/// </summary>
public static class CampaignActivityBackfillSql
{
    public static string Script { get; } = $"""
        DECLARE @TenantId uniqueidentifier;
        DECLARE tenant_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT [Id] FROM [platform].[Tenants];
        OPEN tenant_cursor;
        FETCH NEXT FROM tenant_cursor INTO @TenantId;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = @TenantId;

            UPDATE [marketing].[CampaignActivities]
            SET [Channel] = CASE [Type] WHEN N'PhoneRound' THEN N'Phone' WHEN N'Event' THEN N'Appointment' ELSE N'Letter' END
            WHERE [TenantId] = @TenantId AND [Channel] = N'Other' AND [Type] IN (N'PhoneRound', N'Event', N'Mail');

            FETCH NEXT FROM tenant_cursor INTO @TenantId;
        END
        CLOSE tenant_cursor;
        DEALLOCATE tenant_cursor;
        EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = NULL;
        """;
}
