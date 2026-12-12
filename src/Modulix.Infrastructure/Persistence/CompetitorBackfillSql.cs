namespace Modulix.Infrastructure.Persistence;

/// <summary>
/// AddCrmCompetitors migration'ının veri adımı (Dynamics satışı dilim 1, rakip kaydı). Fırsat rakibi satırlarının (<c>OpportunityCompetitors</c>)
/// adından tenant başına rakip ana kaydı (<c>Competitors</c>) açılır ve satırların <c>CompetitorId</c>'si doldurulur: aynı tenant'ta normalize adı
/// aynı olan satırlar tek rakibe bağlanır (ad = en eski satırın adı; güçlü/zayıf yön ana kayıtta boş kalır, fırsata özgü olarak satırda durur).
/// Satırın kendi alanları değişmez. Boş (boşluktan ibaret) adlı satır bağlanmaz. Normalize ad <c>CompetitorRules.Normalize</c> ile aynıdır: baştaki/sondaki
/// boşluk atılır, ardışık boşluklar tek boşluğa iner, büyük harfe çevrilir (CompetitorBackfillTests ikisinin aynı sonucu verdiğini kilitler).
/// Tablolar Row-Level Security altında olduğu için her tenant'ın oturum değeri sırayla yazılır; her komut <c>TenantId</c> ile eşleşir.
/// Tekrar çalıştırmak güvenlidir (bağlı satıra ve var olan rakibe dokunmaz; yeni eklenmiş bağsız satırları da taşır).
/// </summary>
public static class CompetitorBackfillSql
{
    // Ardışık boşlukları tek boşluğa indirir: boşluk → (1,2), (2,1) → silinir, (1,2) → boşluk. Ad bu iki denetim karakterini içermez varsayılır.
    private const string Collapse =
        "REPLACE(REPLACE(REPLACE(LTRIM(RTRIM({0})), N' ', NCHAR(1) + NCHAR(2)), NCHAR(2) + NCHAR(1), N''), NCHAR(1) + NCHAR(2), N' ')";

    // Büyük harf: Türkçe "ı"/"İ" ve "i" önce "I"ya indirilir (ikili collation: ı/i/İ/I birbirine eşitlenmez); CompetitorRules.Normalize ile aynıdır.
    private const string Fold =
        "UPPER(REPLACE(REPLACE(REPLACE({0} COLLATE Latin1_General_100_BIN2, N'ı', N'I'), N'İ', N'I'), N'i', N'I'))";

    public static string Script { get; } = $"""
        DECLARE @TenantId uniqueidentifier;
        DECLARE tenant_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT [Id] FROM [platform].[Tenants];
        OPEN tenant_cursor;
        FETCH NEXT FROM tenant_cursor INTO @TenantId;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = @TenantId;

            -- a) Bağsız satırların normalize adından rakip (ad = en eski satırın boşlukları toplanmış adı); var olan normalize ad atlanır.
            ;WITH rows AS (
                SELECT oc.[Id], oc.[CreatedAt], x.[Collapsed], {string.Format(Fold, "x.[Collapsed]")} AS [Normalized]
                FROM [crm].[OpportunityCompetitors] oc
                CROSS APPLY (SELECT {string.Format(Collapse, "oc.[Name]")} AS [Collapsed]) x
                WHERE oc.[TenantId] = @TenantId AND oc.[CompetitorId] IS NULL
            ),
            firsts AS (
                SELECT [Collapsed], [Normalized],
                    ROW_NUMBER() OVER (PARTITION BY [Normalized] ORDER BY [CreatedAt], [Id]) AS [Rank]
                FROM rows
                WHERE [Normalized] <> N''
            )
            INSERT INTO [crm].[Competitors] ([Id], [TenantId], [Name], [NormalizedName], [IsActive], [CreatedAt], [UpdatedAt], [Version])
            SELECT NEWID(), @TenantId, f.[Collapsed], f.[Normalized], 1, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1
            FROM firsts f
            WHERE f.[Rank] = 1
                AND NOT EXISTS (SELECT 1 FROM [crm].[Competitors] c WHERE c.[TenantId] = @TenantId AND c.[NormalizedName] = f.[Normalized]);

            -- b) Satırların bağı.
            UPDATE oc SET oc.[CompetitorId] = c.[Id]
            FROM [crm].[OpportunityCompetitors] oc
            CROSS APPLY (SELECT {string.Format(Fold, string.Format(Collapse, "oc.[Name]"))} AS [Normalized]) x
            JOIN [crm].[Competitors] c ON c.[TenantId] = oc.[TenantId] AND c.[NormalizedName] = x.[Normalized]
            WHERE oc.[TenantId] = @TenantId AND oc.[CompetitorId] IS NULL AND x.[Normalized] <> N'';

            FETCH NEXT FROM tenant_cursor INTO @TenantId;
        END
        CLOSE tenant_cursor;
        DEALLOCATE tenant_cursor;
        EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = NULL;
        """;
}
