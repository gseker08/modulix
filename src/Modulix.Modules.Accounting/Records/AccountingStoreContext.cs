using Modulix.Core.Contracts.Currency;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Numbering;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Modulix.Modules.Accounting.Records;

/// <summary>Kayıt depolarının ihtiyaç duyduğu servisler: veri, seçim listeleri, isteği yapan kullanıcı, firma saati, kur, numara ve iş akışı kapısı.</summary>
internal sealed class AccountingStoreContext(
    IModuleData data, IChoiceLists choiceLists, ITenantMembers members, ITenantContextAccessor tenant, IServiceProvider services,
    IDocumentNumbers numbers, InvoiceWorkflowGate gate)
{
    public IModuleData Data => data;

    public IChoiceLists ChoiceLists => choiceLists;

    public ITenantMembers Members => members;

    // Firma saati ve kur okuyucu çağrı anında çözülür: saat → ayarlar → kayıt boru hattı → kayıt depoları → bu bağlam döngüsü kurucuda kurulamaz.
    public ITenantClock Clock => services.GetRequiredService<ITenantClock>();

    public IExchangeRateReader Rates => services.GetRequiredService<IExchangeRateReader>();

    /// <summary>Ortak belge numaralama (ADR-0049): satış faturası numarası kesimde ve kesim işlemi içinde alınır.</summary>
    public IDocumentNumbers Numbers => numbers;

    /// <summary>İş akışı kapısı: durum, numara, kur ve kesim bilgileri yalnızca kapı açıkken yazılır.</summary>
    public InvoiceWorkflowGate Gate => gate;

    /// <summary>İsteği yapan kullanıcı; aktif tenant yoksa null.</summary>
    public Guid? CurrentUserId => tenant.Current?.UserId;
}

/// <summary>
/// Fatura iş akışı kapısı (istek ömürlü): durum ve kesim alanları genel kayıt uçlarından yazılamaz; yalnızca iş akışı servisi kapıyı açarak
/// boru hattı üzerinden yazar. Kapı açıkken güncelleme, eylemin izniyle yapılır (kesen kullanıcının fatura yazma izni olmak zorunda değildir).
/// </summary>
internal sealed class InvoiceWorkflowGate
{
    public IReadOnlyList<string>? Permissions { get; private set; }

    public bool IsOpen => Permissions is not null;

    /// <summary>Kapı açıkken depoda, alanlar yazıldıktan sonra çalışan iş akışı adımı (kesim ya da iptal). Faturanın sürüm denetimine bağlıdır.</summary>
    public Func<AccountingStoreContext, Domain.Invoice, CancellationToken, Task>? Effect { get; private set; }

    public IDisposable Open(IReadOnlyList<string> permissions, Func<AccountingStoreContext, Domain.Invoice, CancellationToken, Task> effect)
    {
        Permissions = permissions;
        Effect = effect;
        return new Closer(this);
    }

    private sealed class Closer(InvoiceWorkflowGate gate) : IDisposable
    {
        public void Dispose()
        {
            gate.Permissions = null;
            gate.Effect = null;
        }
    }
}

/// <summary>Liste filtresi: değeri okuyup sorguya uygular. Değer geçersizse null döner (doğrulama hatası olur).</summary>
internal delegate IQueryable<TEntity>? RecordFilter<TEntity>(IQueryable<TEntity> source, string value);

/// <summary>Filtre değerlerini okuma yardımcıları.</summary>
internal static class FilterValue
{
    public static Guid? Id(string value) => Guid.TryParse(value, out Guid id) && id != Guid.Empty ? id : null;

    public static DateOnly? Day(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateOnly day) ? day : null;
}
