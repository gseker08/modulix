using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>
/// Depo kayıt kapsamı soruları tek yerde sorulur (ADR-0083); modülde sahip kümesini (<c>GetOwnersAsync</c>) yalnız bu dosya ister. Kapsam gümrük
/// beyannamesinin sorumlusudur; beyanname satırı beyannameyi izler. Sorumlusuz beyanname yalnız "Tümü" kapsamında görünür. Diğer depo kayıtları
/// (stok, lokasyon, parti, hareket, bakiye, vekâlet, tesis) kapsamsızdır.
/// </summary>
internal static class WarehouseOwnerScope
{
    /// <summary>Sahip kümesi; <c>null</c> süzgeç yok demektir.</summary>
    public static Task<IReadOnlySet<Guid>?> OwnersAsync(IRecordAccess access, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        access.GetOwnersAsync(WarehouseModule.Entities.CustomsDeclaration, operation, cancellationToken);

    /// <summary>Sorumlusu kümede olan beyannameler.</summary>
    public static IQueryable<CustomsDeclaration> Restrict(IQueryable<CustomsDeclaration> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = [.. owners.Select(id => (Guid?)id)];
        return source.Where(d => ids.Contains(d.OwnerId));
    }

    /// <summary>Beyanname okuma kapsamında mı?</summary>
    public static Task<bool> CanReadAsync(WarehouseStoreContext context, Guid declarationId, CancellationToken cancellationToken) =>
        InScopeAsync(context, declarationId, RecordScopeOperation.Read, cancellationToken);

    /// <summary>Beyanname güncelleme kapsamında mı?</summary>
    public static Task<bool> CanUpdateAsync(WarehouseStoreContext context, Guid declarationId, CancellationToken cancellationToken) =>
        InScopeAsync(context, declarationId, RecordScopeOperation.Update, cancellationToken);

    private static async Task<bool> InScopeAsync(
        WarehouseStoreContext context, Guid declarationId, RecordScopeOperation operation, CancellationToken cancellationToken)
    {
        var source = context.Data.Set<CustomsDeclaration>().AsNoTracking().Where(d => d.Id == declarationId);
        if (await OwnersAsync(context.Access, operation, cancellationToken) is { } owners)
        {
            source = Restrict(source, owners);
        }

        return await source.AnyAsync(cancellationToken);
    }
}
