using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Currency;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Numbering;
using Modulix.Core.Contracts.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Accounting.EDocuments;
using Modulix.Modules.Orders.Contracts.Billing;

namespace Modulix.Modules.Accounting.Records;

/// <summary>Kayıt depolarının ihtiyaç duyduğu servisler: veri, seçim listeleri, isteği yapan kullanıcı, firma saati, kur, numara ve iş akışı kapısı.</summary>
internal sealed class AccountingStoreContext(
    IModuleData data, IChoiceLists choiceLists, ITenantMembers members, ITenantContextAccessor tenant, IServiceProvider services,
    IDocumentNumbers numbers, InvoiceWorkflowGate gate)
{
    public IModuleData Data => data;

    /// <summary>Kayıt boru hattı (başka kaydı çağıranın izni, bölümü ve kapsamıyla okumak için); döngüsel bağımlılık olmasın diye istendiğinde çözülür.</summary>
    public IRecordPipeline Pipeline => services.GetRequiredService<IRecordPipeline>();

    public IChoiceLists ChoiceLists => choiceLists;

    public ITenantMembers Members => members;

    // Firma saati ve kur okuyucu çağrı anında çözülür: saat → ayarlar → kayıt boru hattı → kayıt depoları → bu bağlam döngüsü kurucuda kurulamaz.
    public ITenantClock Clock => services.GetRequiredService<ITenantClock>();

    public IExchangeRateReader Rates => services.GetRequiredService<IExchangeRateReader>();

    /// <summary>Cari bakiyesini görebilir mi (dört hareket türünün hepsi okunabilir ve kapsam "tümü")? Çağrı anında çözülür.</summary>
    public BalanceVisibility Balances => services.GetRequiredService<BalanceVisibility>();

    /// <summary>Otomatik yevmiye fişi (dilim 3): ayar ve bölüm okuyucuları çağrı anında çözülür (aynı döngü).</summary>
    public AutoJournal AutoJournal => services.GetRequiredService<AutoJournal>();

    /// <summary>Ortak belge numaralama (ADR-0049): satış faturası numarası kesimde ve kesim işlemi içinde alınır.</summary>
    public IDocumentNumbers Numbers => numbers;

    /// <summary>İş akışı kapısı: durum, numara, kur ve kesim bilgileri yalnızca kapı açıkken yazılır.</summary>
    public InvoiceWorkflowGate Gate => gate;

    /// <summary>e-belge oluşturma kapısı ve kayıtlı sağlayıcılar (dilim 7); çağrı anında çözülür.</summary>
    public EDocumentGate EDocumentDrafts => services.GetRequiredService<EDocumentGate>();

    public IEDocumentProviders EDocumentProviders => services.GetRequiredService<IEDocumentProviders>();

    /// <summary>Kullanıcı e-belgeleri görebilir mi (bölüm açık, ADR-0062, ve okuma izni var)? Çağrı anında çözülür.</summary>
    public async Task<bool> CanSeeEDocumentsAsync(CancellationToken cancellationToken) =>
        await services.GetRequiredService<IFeatureAccess>().IsEntityOpenAsync(AccountingModule.Entities.EDocument, cancellationToken)
        && await services.GetRequiredService<ICurrentAccess>().HasPermissionAsync(AccountingModule.Permissions.EDocumentsRead, cancellationToken);

    /// <summary>Sipariş kalemi faturalama defteri (dilim 5); çağıranın işleminde yazar.</summary>
    public OrderBillingLedger Billing => new(data);

    /// <summary>Siparişler modülünün anahtarı (isteğe bağlı bağımlılık, ADR-0051).</summary>
    public const string OrdersModuleKey = "orders";

    /// <summary>
    /// Faturalanabilir siparişi okur (dilim 5). Siparişler modülü kapalıysa ya da sözleşme çözülemezse anlamlı hata; görünürlük ve tutar görme
    /// izni sipariş tarafında boru hattıyla denetlenir.
    /// </summary>
    public async Task<RecordResult<BillableOrder>> LoadBillableOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        IBillableOrderSource? source = services.GetService<IBillableOrderSource>();
        if (source is null || !await services.GetRequiredService<ICurrentAccess>().IsModuleEnabledAsync(OrdersModuleKey, cancellationToken))
        {
            return RecordResult<BillableOrder>.Fail(RecordErrorCode.FeatureNotLicensed, AccountingMessages.OrderBilling.OrdersUnavailable);
        }

        // Faturalanamayan durum (taslak, iptal) sipariş tarafında çakışma sayılır; fatura isteğinde doğrulama hatasıdır.
        RecordResult<BillableOrder> order = await source.GetAsync(orderId, cancellationToken);
        return !order.IsSuccess && order.Error!.Code == RecordErrorCode.Conflict
            ? RecordResult<BillableOrder>.Fail(RecordErrorCode.ValidationFailed, order.Error.Message,
                [new RecordFieldError("orderId", order.Error.Message) { MessageKey = order.Error.MessageKey, MessageArgs = order.Error.MessageArgs }])
            : order;
    }

    /// <summary>
    /// Sipariş başına faturalama kilidi (sipariş iptali ve değişiklik onayıyla ortak). İşlem içinde ve izlenen kayıt yüklenmeden ya da eklenmeden
    /// önce çağrılır: kilit değişiklik izleyiciyi temizler.
    /// </summary>
    public Task LockOrderBillingAsync(Guid orderId, CancellationToken cancellationToken) =>
        services.GetRequiredService<ITransactionLock>().AcquireAsync(
            OrderBillingLock.Resource(tenant.Current?.TenantId ?? throw new InvalidOperationException("Aktif tenant yok."), orderId), cancellationToken);

    /// <summary>Firma ayarı "siparişten faturada yalnızca teslim edilen" açık mı? Her çağrıda güncel değer okunur.</summary>
    public async Task<bool> DeliveredOnlyAsync(CancellationToken cancellationToken) =>
        string.Equals(
            await services.GetRequiredService<ITenantSettingReader>().GetValueAsync(AccountingModule.SettingKeys.DeliveredOnlyBilling, cancellationToken),
            "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Kesim denetimi: kaynak sipariş doğrulanamıyorsa, onaylı ya da kapalı değilse (iptal edilmiş dahil) ya da bir kalemde faturalanan miktar etkin miktarı aşıyorsa
    /// çakışma fırlatır. Teslim ayarı açıksa teslim sınırı olan kalemde faturalanan miktar (diğer taslaklar dahil) sınırı aşamaz; sınır
    /// okunamıyorsa da kesim reddedilir. Siparişler modülünün açık olmasına ve kullanıcının sipariş iznine bakılmaz.
    /// </summary>
    public async Task EnsureSourceOrderBillableAsync(Guid? orderId, IReadOnlyDictionary<Guid, decimal> quantities, CancellationToken cancellationToken)
    {
        IOrderBillingState? reader = services.GetService<IOrderBillingState>();
        if (reader is null || orderId is not { } id || await reader.GetAsync(id, cancellationToken) is not { } state
            || state.Status is not ("Approved" or "Closed"))
        {
            throw new RecordConflictException(AccountingMessages.OrderBilling.SourceOrderChanged);
        }

        Dictionary<Guid, decimal> billed = await Billing.BilledAsync(id, cancellationToken);
        if (quantities.Any(q => Math.Max(billed.GetValueOrDefault(q.Key), q.Value) > state.EffectiveQuantities.GetValueOrDefault(q.Key)))
        {
            throw new RecordConflictException(AccountingMessages.OrderBilling.SourceOrderChanged);
        }

        if (!await DeliveredOnlyAsync(cancellationToken))
        {
            return;
        }

        if (state.DeliveredLimits is not { } limits
            || quantities.Any(q => limits.TryGetValue(q.Key, out decimal limit) && Math.Max(billed.GetValueOrDefault(q.Key), q.Value) > limit))
        {
            throw new RecordConflictException(AccountingMessages.OrderBilling.DeliveredNotReached);
        }
    }

    /// <summary>
    /// İade iptali: iade edilen miktarı deftere yeniden ekler. Siparişler modülünün açık olmasına ve kullanıcının sipariş iznine bakılmaz; sipariş
    /// doğrulanamıyorsa, onaylı ya da kapalı değilse veya miktar kalan faturalanabilir miktarı aşıyorsa doğrulama hatası fırlatır.
    /// </summary>
    public async Task ReserveReturnedQuantityAsync(Guid companyId, Guid orderId, IReadOnlyDictionary<Guid, decimal> quantities, CancellationToken cancellationToken)
    {
        IOrderBillingState? reader = services.GetService<IOrderBillingState>();
        if (reader is null || await reader.GetAsync(orderId, cancellationToken) is not { } state
            || state.Status is not ("Approved" or "Closed")
            || (await Billing.ReserveAsync(companyId, orderId, quantities, state.EffectiveQuantities, cancellationToken)).Count > 0)
        {
            throw new RecordValidationException([new RecordFieldError("lines", AccountingMessages.OrderBilling.ReturnCancelExceeds)]);
        }
    }

    /// <summary>İsteği yapan kullanıcı; aktif tenant yoksa null.</summary>
    public Guid? CurrentUserId => tenant.Current?.UserId;
}

/// <summary>
/// Muhasebe iş akışı kapısı (istek ömürlü; fatura ve tahsilat/ödeme): durum ve kesim alanları genel kayıt uçlarından yazılamaz; yalnızca iş akışı servisi kapıyı açarak
/// boru hattı üzerinden yazar. Kapı açıkken güncelleme, eylemin izniyle yapılır (kesen kullanıcının fatura yazma izni olmak zorunda değildir).
/// </summary>
internal sealed class InvoiceWorkflowGate
{
    public IReadOnlyList<string>? Permissions { get; private set; }

    public bool IsOpen => Permissions is not null;

    /// <summary>
    /// Kapı açıkken depoda, alanlar yazıldıktan sonra çalışan iş akışı adımı (fatura kesim/iptal, tahsilat/ödeme iptali). Kaydın sürüm denetimine
    /// bağlıdır.
    /// </summary>
    public Func<AccountingStoreContext, AccountingEntity, CancellationToken, Task>? Effect { get; private set; }

    /// <summary>
    /// Siparişten fatura oluşturma kapsamı (dilim 5): yalnız bu kapsam açıkken yeni satış faturasına kaynak sipariş ve kalem bağı yazılır; genel
    /// kayıt uçlarından gelen <c>sourceOrderLineId</c> reddedilir.
    /// </summary>
    public SourceOrderInfo? CreationSource { get; private set; }

    /// <summary>
    /// İş akışının kesinleşmiş fiş oluşturma kapsamı (kur değerlemesi): yalnız bu kapsam açıkken yeni yevmiye fişi kaynağıyla birlikte doğrudan
    /// kesinleşir; genel kayıt uçları yalnızca elle taslak açar.
    /// </summary>
    public JournalCreationInfo? JournalCreation { get; private set; }

    public IDisposable OpenJournalCreation(string source, Guid sourceId, string sourceNumber)
    {
        Permissions = [AccountingModule.Permissions.JournalPost];
        JournalCreation = new JournalCreationInfo(source, sourceId, sourceNumber);
        return new Closer(this);
    }

    public IDisposable OpenCreation(Guid orderId, string orderNumber)
    {
        CreationSource = new SourceOrderInfo(orderId, orderNumber);
        return new Closer(this);
    }

    public IDisposable Open<TEntity>(IReadOnlyList<string> permissions, Func<AccountingStoreContext, TEntity, CancellationToken, Task> effect)
        where TEntity : AccountingEntity
    {
        Permissions = permissions;
        Effect = (store, entity, ct) => entity is TEntity typed ? effect(store, typed, ct) : throw new InvalidOperationException("İş akışı kapısı başka kayıt türü için açık.");
        return new Closer(this);
    }

    private sealed class Closer(InvoiceWorkflowGate gate) : IDisposable
    {
        public void Dispose()
        {
            gate.Permissions = null;
            gate.Effect = null;
            gate.CreationSource = null;
            gate.JournalCreation = null;
        }
    }
}

/// <summary>İş akışının oluşturduğu kesinleşmiş fişin kaynağı.</summary>
internal sealed record JournalCreationInfo(string Source, Guid SourceId, string SourceNumber);

/// <summary>Faturanın kaynak siparişi (dilim 5).</summary>
internal sealed record SourceOrderInfo(Guid OrderId, string Number);

/// <summary>Liste filtresi: değeri okuyup sorguya uygular. Değer geçersizse null döner (doğrulama hatası olur).</summary>
internal delegate IQueryable<TEntity>? RecordFilter<TEntity>(IQueryable<TEntity> source, string value);

/// <summary>Filtre değerlerini okuma yardımcıları.</summary>
internal static class FilterValue
{
    public static Guid? Id(string value) => Guid.TryParse(value, out Guid id) && id != Guid.Empty ? id : null;

    public static DateOnly? Day(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateOnly day) ? day : null;

    /// <summary>ISO 8601 an (müşteri zaman çizelgesi imleci); saat dilimi verilmemişse UTC sayılır.</summary>
    public static DateTimeOffset? Time(string value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset time) ? time.ToUniversalTime() : null;
}
