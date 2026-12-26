using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Lojistik sefer kapsamı soruları tek yerde sorulur. Şimdilik yalnızca "kullanıcı kısıtsız mı" denetimi vardır: sürücü kartına kullanıcı
/// bağlamak o kullanıcının sefer erişimini genişleteceğinden bunu yalnız bütün seferleri gören yapabilir.
/// </summary>
internal static class LogisticsOwnerScope
{
    /// <summary>Kullanıcının sefer okuma kapsamı "Tümü" mü (sorumlu süzgeci yok mu)?</summary>
    public static async Task<bool> SeesAllTripsAsync(IRecordAccess access, CancellationToken cancellationToken) =>
        await access.GetOwnersAsync(LogisticsModule.Entities.Trip, RecordScopeOperation.Read, cancellationToken) is null;
}
