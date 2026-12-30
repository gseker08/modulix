using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>Depo kayıtlarının (parti) beyanname satırına bağ denetimi: depo çekirdeği gümrük tablosunu doğrudan okumaz.</summary>
internal interface ICustomsLineReference
{
    /// <summary>Satır aktif tenant'ta var mı?</summary>
    Task<bool> ExistsAsync(Guid lineId, CancellationToken cancellationToken);
}

internal sealed class CustomsLineReference(IModuleData data) : ICustomsLineReference
{
    public Task<bool> ExistsAsync(Guid lineId, CancellationToken cancellationToken) =>
        data.Set<CustomsDeclarationLine>().AnyAsync(l => l.Id == lineId, cancellationToken);
}

internal static partial class Field
{
    /// <summary>
    /// Beyannameye zorunlu bağ (satır). Okuma kapsamına uyar (ADR-0083): kapsam dışı beyanname "bulunamadı" sayılır.
    /// </summary>
    public static RecordField<T> DeclarationRef<T>(
        string name, ServerMessage notFoundMessage, Func<T, Guid?> get, Action<T, Guid?> set, bool required = false, bool createOnly = false) =>
        new(name, required, nullable: !required, ParseId, e => get(e) is { } value ? value.ToString() : null, (e, v) => set(e, (Guid?)v))
        {
            Exists = WarehouseOwnerScope.CanReadAsync,
            NotFoundMessage = notFoundMessage,
            CreateOnly = createOnly,
        };
}
