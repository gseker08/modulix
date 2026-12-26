namespace Modulix.Modules.Accounting.Contracts;

/// <summary>
/// Bordro dönemi maaş ödemesinin muhasebe fişi sözleşmesi (ADR-0063 dilim 4). Çağıranın işlemi içinde çalışır ve kendisi kaydetmez; çağıran işlemi
/// geri alırsa fiş de yazılmamış olur. Yalnızca dönem net toplamı gider, çalışan bilgisi gitmez. Tahakkuk fişinin varlığını çağıran denetler.
/// </summary>
public interface IPayrollPaymentJournalPoster
{
    /// <summary>Dönemin kesinleşmiş ve ters kaydı alınmamış tahakkuk ve ödeme fişlerini okur.</summary>
    Task<PayrollPeriodJournals> FindAsync(Guid periodId, CancellationToken cancellationToken);

    /// <summary>Dönemin ödeme fişini yazar (aynı dönem için ikinci kez yazmaz).</summary>
    Task<PayrollJournalResult> PostPaymentAsync(PayrollPaymentJournalRequest request, CancellationToken cancellationToken);

    /// <summary>Dönemin kesinleşmiş ödeme fişini ters kayıtla sıfırlar; fiş yoksa bir şey yapmaz.</summary>
    Task<PayrollJournalResult> ReversePaymentAsync(Guid periodId, string reason, CancellationToken cancellationToken);
}

/// <summary>Ödeme fişi isteği: dönemin şirketi, etiketi, ödeme tarihi, yöntemi (<c>bank</c> ya da <c>cash</c>) ve net toplamı (TRY).</summary>
public sealed record PayrollPaymentJournalRequest(Guid CompanyId, Guid PeriodId, string PeriodLabel, DateOnly PaymentDate, string Method, decimal NetPay);

/// <summary>Dönemin fiş durumu; <see cref="Available"/> muhasebe modülünün açık olduğunu söyler.</summary>
public sealed record PayrollPeriodJournals(bool Available, PayrollJournalRef? Accrual, PayrollJournalRef? Payment);

/// <summary>Kesinleşmiş fişin kimliği ve numarası.</summary>
public sealed record PayrollJournalRef(Guid EntryId, string? Number);
