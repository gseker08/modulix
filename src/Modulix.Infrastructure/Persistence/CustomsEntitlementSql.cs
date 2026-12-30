namespace Modulix.Infrastructure.Persistence;

/// <summary>
/// Gümrük modülünün veri adımı: Depo (<c>warehouse</c>) hakkı olan her firmaya aynı durum, bitiş, kaynak ve notla <c>customs</c> hakkı; Depo'yu
/// içeren her plana <c>customs</c> satırı yazılır. İkisi birlikte yazılmalıdır: plan eşitlemesi planda olmayan plan kaynaklı hakkı kapatır.
/// Tablolar <c>platform</c> şemasındadır (Row-Level Security dışında), tenant döngüsü gerekmez. Yalnız eksik satırı eklediği için tekrar
/// çalıştırmak güvenlidir; var olan <c>customs</c> satırı (ör. sonradan kapatılmış hak) değişmez.
/// </summary>
public static class CustomsEntitlementSql
{
    public const string CopyFromWarehouse = """
        INSERT INTO [platform].[ModuleEntitlements] ([Id], [TenantId], [ModuleKey], [IsEnabled], [UpdatedAt], [Source], [ValidUntil], [Note])
        SELECT NEWID(), w.[TenantId], N'customs', w.[IsEnabled], SYSDATETIMEOFFSET(), w.[Source], w.[ValidUntil], w.[Note]
        FROM [platform].[ModuleEntitlements] AS w
        WHERE w.[ModuleKey] = N'warehouse'
            AND NOT EXISTS (
                SELECT 1 FROM [platform].[ModuleEntitlements] AS c
                WHERE c.[TenantId] = w.[TenantId] AND c.[ModuleKey] = N'customs');

        INSERT INTO [platform].[PlanModules] ([PlanId], [ModuleKey])
        SELECT w.[PlanId], N'customs'
        FROM [platform].[PlanModules] AS w
        WHERE w.[ModuleKey] = N'warehouse'
            AND NOT EXISTS (
                SELECT 1 FROM [platform].[PlanModules] AS c
                WHERE c.[PlanId] = w.[PlanId] AND c.[ModuleKey] = N'customs');
        """;
}
