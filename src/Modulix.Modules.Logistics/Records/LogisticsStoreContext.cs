using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Customization;
using Modulix.Modules.Fleet.Contracts;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Kayıt depolarının ihtiyaç duyduğu servisler. Tenant filtresi ve RLS <see cref="IModuleData"/> üzerinden uygulanır. Araçlar Filo
/// modülündedir; lojistik araç tablosuna dokunmaz, <see cref="IVehicleDirectory"/> ile okur (ADR-0038 K1).
/// </summary>
internal sealed class LogisticsStoreContext(
    IModuleData data, IChoiceLists choiceLists, IVehicleDirectory vehicles, LogisticsWorkflowGate gate,
    Modulix.Core.Contracts.Numbering.IDocumentNumbers numbers, ICompanyContextAccessor companies, ITenantMembers members, ITenantContextAccessor tenant,
    Core.Contracts.Records.IRecordAccess access,
    Lifecycle.ILogisticsPolicyProvider? policy = null)
{
    public ITenantMembers Members => members;

    /// <summary>İsteği yapan kullanıcı; kullanıcısız sistem işinde boş.</summary>
    public Guid? CurrentUserId => tenant.Current?.UserId;

    /// <summary>İsteği yapan kullanıcının erişim bilgisi (ADR-0010).</summary>
    public Core.Contracts.Records.IRecordAccess Access => access;

    /// <summary>
    /// Sorumlusu verilmeyen yeni kaydın sorumlusu: işlemi yapan kullanıcı, yalnız etkin üyeyse (destek üyeliği ve kullanıcısız sistem işi boş kalır).
    /// </summary>
    public async Task<Guid?> DefaultOwnerAsync(CancellationToken cancellationToken) =>
        tenant.Current?.UserId is { } userId && await members.IsActiveMemberAsync(userId, cancellationToken) ? userId : null;

    /// <summary>Ortak belge numaralama (ADR-0049).</summary>
    public Modulix.Core.Contracts.Numbering.IDocumentNumbers Numbers => numbers;

    /// <summary>Ülke gönderilmediğinde kullanılan ülke: firma ayarı (<c>logistics.default-country</c>), yoksa ya da geçersizse <see cref="Domain.CargoEntity.DefaultCountry"/>.</summary>
    public async Task<string> DefaultCountryAsync(CancellationToken cancellationToken)
    {
        var configured = policy is null ? null : await policy.DefaultCountryAsync(cancellationToken);
        return configured is not null && Core.Contracts.Records.IsoCountryCodes.IsValid(configured) ? configured : Domain.CargoEntity.DefaultCountry;
    }

    public LogisticsWorkflowGate Gate => gate;

    public IModuleData Data => data;

    /// <summary>Aktif şirket bağlamı (ADR-0008); arka plan işinde ve oturumsuz yolda <c>null</c>.</summary>
    public CompanyContext? Company => companies.Current;

    /// <summary>Verilen şirketin kaydı bu oturumda okunabilir mi (yönetici ve şirket bağlamı olmayan arka plan için her zaman).</summary>
    public bool CanSeeCompany(Guid companyId) => LogisticsCompanyScope.Visible(companies.Current) is not { } visible || visible.Contains(companyId);

    /// <summary>
    /// Boru hattını atlayan okumalar için şirket süzgeçli sorgu (ADR-0008): şirket kapsamlı türde yalnızca erişilebilir şirketlerin kayıtları gelir;
    /// bağlam yoksa ya da kişi bütün şirketlere erişiyorsa süzgeç uygulanmaz. Şirket kapsamlı altı türün (<see cref="LogisticsCompanyEntity"/>)
    /// kayıt deposu dışındaki her okuması buradan geçer; <c>LogisticsCompanyScopeRulesTests</c> denetler.
    /// </summary>
    public IQueryable<TEntity> ScopedSet<TEntity>()
        where TEntity : LogisticsEntityBase =>
        LogisticsCompanyScope.Restrict(data.Set<TEntity>().AsNoTracking(), LogisticsCompanyScope.Visible(companies.Current));

    public IChoiceLists ChoiceLists => choiceLists;

    public IVehicleDirectory Vehicles => vehicles;
}

/// <summary>Liste filtresi: değeri okuyup sorguya uygular. Değer geçersizse null döner (doğrulama hatası olur).</summary>
internal delegate IQueryable<TEntity>? RecordFilter<TEntity>(IQueryable<TEntity> source, string value);

/// <summary>Filtre değerlerini okuma yardımcıları.</summary>
internal static class FilterValue
{
    public static Guid? Id(string value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    public static DateOnly? Day(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : null;

    /// <summary>ISO 8601 an; saat dilimi verilmemişse UTC sayılır.</summary>
    public static DateTimeOffset? Time(string value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var time) ? time.ToUniversalTime() : null;
}

/// <summary>
/// İş akışı kapısı (ADR-0038 K7): durum ve gerekçe alanlarını yalnızca iş akışı komutu yazar. Komut kapıyı eylemin izniyle açar, kayıt boru
/// hattından güncelleme yapar (izin, audit, olay, sürüm denetimi depoda), sonra kapatır. Kapı kapalıyken genel uçtan gelen durum değeri yok
/// sayılır; sevkiyat kapı kapalıyken oluşturulamaz (yalnızca talep onayıyla doğar).
/// </summary>
internal sealed class LogisticsWorkflowGate
{
    /// <summary>Açıksa boru hattının bu işlem için istediği izin (eylemin izni, ör. talep onayı).</summary>
    public string? Permission { get; private set; }

    /// <summary>Yazılacak durum ve gerekçe; oluşturmada boş (kayıt varsayılan durumla doğar).</summary>
    public string? Status { get; private set; }

    public string? Reason { get; private set; }

    /// <summary>Geçişle bağlanan kayıt (talep onayında açılan sevkiyat).</summary>
    public Guid? LinkedId { get; private set; }

    /// <summary>Sürücünün de yapabildiği komut mu (teslim): sevkiyat deposu yalnız-sorumlu kuralını aramaz; kapsam boru hattında uygulanır.</summary>
    public bool DriverAllowed { get; private set; }

    public bool IsOpen => Permission is not null;

    /// <summary>
    /// Birincil işlemin kademeli etkisi mi (ör. onayın açtığı sevkiyat): sorumlu sistemce devralınır; üyelik denetimi ve varsayılan sorumlu uygulanmaz,
    /// veri kapsamı aranmaz (birincil kayıt zaten yetkiyle değiştirilir).
    /// </summary>
    public bool Cascade { get; private set; }

    public IDisposable Open(string permission, string? status, string? reason, Guid? linkedId = null, bool cascade = false, bool driverAllowed = false)
    {
        Cascade = cascade;
        DriverAllowed = driverAllowed;
        Permission = permission;
        Status = status;
        Reason = reason;
        LinkedId = linkedId;
        return new Closer(this);
    }

    private sealed class Closer(LogisticsWorkflowGate gate) : IDisposable
    {
        public void Dispose()
        {
            gate.Permission = null;
            gate.Status = null;
            gate.Reason = null;
            gate.LinkedId = null;
            gate.Cascade = false;
            gate.DriverAllowed = false;
        }
    }
}
