using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;

namespace Modulix.Core.Authorization;

/// <summary>
/// Rolün belirli bir kayıt türünde belirli bir işlemdeki (güncelleme, silme, atama) kapsamı. Okuma düzeyi bu tabloda tutulmaz:
/// o <see cref="RoleScopeOverride"/> / <see cref="Role.Scope"/>'tur. Etkin düzey = (rol, tür, işlem) hücresi varsa o; yoksa
/// (atamada) güncelleme hücresi; o da yoksa rolün o türdeki okuma düzeyi. İşlem düzeyi okuma düzeyiyle kesilir (yazma okumayı aşamaz).
/// Ayrı tablodur: işlem sütunlu tek tablo olsaydı eski kod işlemli satırı "bütün işlemler" sanıp yetkiyi yükseltirdi.
/// Tenant verisidir; Row-Level Security ile korunur ve rolle aynı tenant'tadır (bileşik yabancı anahtar).
/// </summary>
public sealed class RoleScopeOperationOverride : ITenantEntity, ICompanyShared
{
    private RoleScopeOperationOverride()
    {
        // EF Core için
    }

    public RoleScopeOperationOverride(Guid roleId, string entityKey, RecordScopeOperation operation, RecordScope scope)
    {
        if (roleId == Guid.Empty)
        {
            throw new ArgumentException("RoleId boş olamaz.", nameof(roleId));
        }

        if (!AccessKeys.IsValidEntityKey(entityKey))
        {
            throw new ArgumentException($"Geçersiz kayıt türü anahtarı: '{entityKey}'.", nameof(entityKey));
        }

        EnsureWriteOperation(operation);

        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentException("Geçersiz kayıt kapsamı.", nameof(scope));
        }

        Id = Guid.CreateVersion7();
        RoleId = roleId;
        EntityKey = entityKey;
        Operation = operation;
        Scope = scope;
    }

    public Guid Id { get; private set; }

    /// <summary>Kaydederken aktif tenant'tan atanır; uygulama kodu yazmaz.</summary>
    public Guid TenantId { get; private set; }

    public Guid RoleId { get; private set; }

    /// <summary>Düzeyi değişen kayıt türü (ör. "crm.opportunity"); sahip alanı olan bir tür olmalıdır.</summary>
    public string EntityKey { get; private set; } = string.Empty;

    /// <summary>Güncelleme, silme ya da atama; okuma hücre olmaz.</summary>
    public RecordScopeOperation Operation { get; private set; }

    public RecordScope Scope { get; private set; }

    public void SetScope(RecordScope scope)
    {
        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentException("Geçersiz kayıt kapsamı.", nameof(scope));
        }

        Scope = scope;
    }

    private static void EnsureWriteOperation(RecordScopeOperation operation)
    {
        if (operation is not (RecordScopeOperation.Update or RecordScopeOperation.Delete or RecordScopeOperation.Assign))
        {
            throw new ArgumentException("Yalnızca güncelleme, silme ve atama için düzey tanımlanır; okuma düzeyi rolün kapsamıdır.", nameof(operation));
        }
    }
}
