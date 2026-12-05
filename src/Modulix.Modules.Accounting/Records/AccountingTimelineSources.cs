using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Crm.Contracts.Timeline;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Müşteri zaman çizelgesinin muhasebe kaynakları (ADR-0053, dilim 2e): müşterinin carisine kesilmiş satış/alış faturaları, tahsilatlar ve
/// ödemeler, oluşturulma anıyla. Belgeler cari üzerinden ortak taraf kaydına (<c>partyId</c>) bağlanır; satırlar kayıt boru hattından okunur,
/// izin, veri kapsamı ve lisans orada uygulanır. Boru hattı oluşturulma anını vermediği için o an modülün kendi tablosundan okunur. Tutar
/// çizelgeye taşınmaz; satır yalnızca belge numarası, durum ve tür bilgisini taşır. Kişi çizelgesi desteklenmez.
/// </summary>
internal abstract class AccountingTimelineSource(IRecordPipeline pipeline, IModuleData data) : ICustomerTimelineSource
{
    protected IModuleData Data => data;

    public bool SupportsPerson => false;

    public abstract string Key { get; }

    protected abstract string EntityKey { get; }

    /// <summary>Satırın başlığı (belge numarası; taslakta boş).</summary>
    protected abstract string? TitleOf(JsonObject values);

    /// <summary>Satırın türü: faturada ödeme durumu, makbuzda yöntem.</summary>
    protected abstract string? TypeOf(JsonObject values);

    /// <summary>Kaynağın kayıtlarının oluşturulma anları (kimliğe göre).</summary>
    protected abstract Task<Dictionary<Guid, DateTimeOffset>> CreatedAsync(List<Guid> ids, CancellationToken cancellationToken);

    public async Task<CustomerTimelineSlice?> ReadAsync(CustomerTimelineQuery query, CancellationToken cancellationToken)
    {
        if (query.SharedRecordScope is not { } scope)
        {
            // Ortak taraf kaydı olmayan firmanın carisi olamaz: okunabilir, boş kaynak.
            return new CustomerTimelineSlice([], false);
        }

        Dictionary<string, string> filters = new() { [scope.Field] = scope.Id.ToString(), ["sort"] = "-createdAt" };
        if (query.Before is { } before)
        {
            filters["createdBefore"] = before.ToString("O", CultureInfo.InvariantCulture);
        }

        int take = Math.Clamp(query.Take, 1, RecordQuery.MaxPageSize);
        var page = await pipeline.QueryAsync(new RecordQuery(EntityKey, 1, take, Filters: filters), cancellationToken);
        if (!page.IsSuccess)
        {
            // Çağıran okuyamıyorsa (izin yok, bölüm kapalı ya da lisans) kaynak yoktur; başka hata sessizce boş çizelgeye çevrilmez.
            return page.Error!.Code is RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed
                ? null
                : throw new InvalidOperationException($"Zaman çizelgesi okunamadı ({Key}): {page.Error.Message}");
        }

        var items = page.Value!.Items;
        List<Guid> ids = [.. items.Select(i => i.Id)];
        Dictionary<Guid, DateTimeOffset> created = await CreatedAsync(ids, cancellationToken);
        return new CustomerTimelineSlice(
            [
                .. items.Select(i => new CustomerTimelineEntry(
                    EntityKey,
                    i.Id,
                    created[i.Id],
                    TitleOf(i.Values) ?? string.Empty,
                    Text(i.Values, "status"),
                    TypeOf(i.Values),
                    OwnerId: Guid.TryParse(Text(i.Values, OwnedRecordType.OwnerField), out Guid owner) ? owner : null,
                    Reference: Text(i.Values, "number"))),
            ],
            page.Value.TotalCount > items.Count);
    }

    public virtual Task<int?> CountOpenAsync(CustomerTimelineQuery query, CancellationToken cancellationToken) => Task.FromResult<int?>(null);

    protected static string? Text(JsonObject values, string name) => values[name]?.GetValue<string>();

    protected async Task<int?> CountAsync(CustomerTimelineQuery query, Dictionary<string, string> extra, CancellationToken cancellationToken)
    {
        if (query.SharedRecordScope is not { } scope)
        {
            return 0;
        }

        Dictionary<string, string> filters = new(extra) { [scope.Field] = scope.Id.ToString() };
        var page = await pipeline.QueryAsync(new RecordQuery(EntityKey, 1, 1, Filters: filters), cancellationToken);
        return page.IsSuccess
            ? page.Value!.TotalCount
            : page.Error!.Code is RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed
                ? null
                : throw new InvalidOperationException($"Açık iş sayılamadı ({Key}): {page.Error.Message}");
    }
}

/// <summary>Faturaların ortak tabanı: oluşturulma anı fatura tablosundan, tür ödeme durumudur.</summary>
internal abstract class InvoiceTimelineSource(IRecordPipeline pipeline, IModuleData data) : AccountingTimelineSource(pipeline, data)
{
    protected override string? TypeOf(JsonObject values) => Text(values, "paymentStatus");

    protected override async Task<Dictionary<Guid, DateTimeOffset>> CreatedAsync(List<Guid> ids, CancellationToken cancellationToken) =>
        await Data.Set<Invoice>().AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.CreatedAt, cancellationToken);
}

/// <summary>Satış faturaları. Açık iş: kesilmiş ve henüz tamamen tahsil edilmemiş faturalar.</summary>
internal sealed class SalesInvoiceTimelineSource(IRecordPipeline pipeline, IModuleData data) : InvoiceTimelineSource(pipeline, data)
{
    public override string Key => "accounting.sales-invoices";

    protected override string EntityKey => AccountingModule.Entities.SalesInvoice;

    protected override string? TitleOf(JsonObject values) => Text(values, "number");

    public override Task<int?> CountOpenAsync(CustomerTimelineQuery query, CancellationToken cancellationToken) =>
        CountAsync(query, new Dictionary<string, string> { ["paymentStatus"] = "open" }, cancellationToken);
}

/// <summary>Alış faturaları (açık iş bildirmez). Başlık tedarikçi belge numarasını, yoksa kendi numarasını gösterir.</summary>
internal sealed class PurchaseInvoiceTimelineSource(IRecordPipeline pipeline, IModuleData data) : InvoiceTimelineSource(pipeline, data)
{
    public override string Key => "accounting.purchase-invoices";

    protected override string EntityKey => AccountingModule.Entities.PurchaseInvoice;

    protected override string? TitleOf(JsonObject values) => Text(values, "supplierDocumentNo") is { Length: > 0 } document ? document : Text(values, "number");
}

/// <summary>Tahsilat ve ödemelerin ortak tabanı: oluşturulma anı makbuz tablosundan, tür ödeme yöntemidir.</summary>
internal abstract class PaymentTimelineSource(IRecordPipeline pipeline, IModuleData data) : AccountingTimelineSource(pipeline, data)
{
    protected override string? TitleOf(JsonObject values) => Text(values, "number");

    protected override string? TypeOf(JsonObject values) => Text(values, "method");

    protected override async Task<Dictionary<Guid, DateTimeOffset>> CreatedAsync(List<Guid> ids, CancellationToken cancellationToken) =>
        await Data.Set<Payment>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.CreatedAt, cancellationToken);
}

/// <summary>Tahsilatlar.</summary>
internal sealed class ReceiptTimelineSource(IRecordPipeline pipeline, IModuleData data) : PaymentTimelineSource(pipeline, data)
{
    public override string Key => "accounting.receipts";

    protected override string EntityKey => AccountingModule.Entities.Receipt;
}

/// <summary>Ödemeler.</summary>
internal sealed class DisbursementTimelineSource(IRecordPipeline pipeline, IModuleData data) : PaymentTimelineSource(pipeline, data)
{
    public override string Key => "accounting.disbursements";

    protected override string EntityKey => AccountingModule.Entities.Disbursement;
}
