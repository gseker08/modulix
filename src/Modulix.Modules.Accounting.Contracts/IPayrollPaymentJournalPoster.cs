namespace Modulix.Modules.Accounting.Contracts;

/// <summary>
/// Bordro dönemi maaş ödemesinin muhasebe fişi sözleşmesi (ADR-0063 dilim 4). Çağıranın işlemi içinde çalışır ve kendisi kaydetmez; çağıran işlemi
/// geri alırsa fiş de yazılmamış olur. Yalnızca ödemenin toplamı gider, çalışan bilgisi gitmez. Tahakkuk fişinin varlığını çağıran denetler.
/// Fişin kaynak kimliği ödeme kimliğidir; ödeme kaydından önceki (eski) tam ödemede dönem kimliğidir.
/// </summary>
public interface IPayrollPaymentJournalPoster
{
    /// <summary>Dönemin kesinleşmiş ve ters kaydı alınmamış tahakkuk ve (eski, dönem kimlikli) ödeme fişlerini okur.</summary>
    Task<PayrollPeriodJournals> FindAsync(Guid periodId, CancellationToken cancellationToken);

    /// <summary>Verilen kaynak kimliklerinin kesinleşmiş ve ters kaydı alınmamış ödeme fişleri.</summary>
    Task<IReadOnlyDictionary<Guid, PayrollJournalRef>> FindPaymentsAsync(IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken);

    /// <summary>Ödemenin fişini yazar (aynı kaynak kimliği için ikinci kez yazmaz).</summary>
    Task<PayrollJournalResult> PostPaymentAsync(PayrollPaymentJournalRequest request, CancellationToken cancellationToken);

    /// <summary>Kaynağın (ödeme ya da eski dönem kimliği) kesinleşmiş ödeme fişini ters kayıtla sıfırlar; fiş yoksa bir şey yapmaz.</summary>
    Task<PayrollJournalResult> ReversePaymentAsync(Guid sourceId, string reason, CancellationToken cancellationToken);
}

/// <summary>Ödeme fişi isteği: dönemin şirketi, etiketi, ödeme tarihi, yöntemi (<c>bank</c> ya da <c>cash</c>) ve o ödemenin toplamı (TRY).</summary>
public sealed record PayrollPaymentJournalRequest(Guid CompanyId, Guid PeriodId, string PeriodLabel, DateOnly PaymentDate, string Method, decimal NetPay)
{
    /// <summary>Ödeme kaydı; boşsa fiş dönem kimliğiyle yazılır.</summary>
    public Guid? PaymentId { get; init; }
}

/// <summary>Dönemin fiş durumu; <see cref="Available"/> muhasebe modülünün açık olduğunu söyler.</summary>
public sealed record PayrollPeriodJournals(bool Available, PayrollJournalRef? Accrual, PayrollJournalRef? Payment);

/// <summary>Kesinleşmiş fişin kimliği ve numarası.</summary>
public sealed record PayrollJournalRef(Guid EntryId, string? Number);
