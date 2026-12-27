namespace Modulix.Modules.Accounting.Contracts;

/// <summary>
/// Bordro dönemi kilitlenince tahakkuk fişini muhasebe yevmiyesine yazan sözleşme (ADR-0063 dilim 3). Çağıranın işlemi içinde çalışır ve
/// kendisi kaydetmez; çağıran işlemi geri alırsa fiş de yazılmamış olur. Yalnızca dönem toplamları gider, çalışan bilgisi gitmez.
/// </summary>
public interface IPayrollJournalPoster
{
    /// <summary>Dönemin tahakkuk fişini yazar (aynı dönem için ikinci kez yazmaz).</summary>
    Task<PayrollJournalResult> PostPayrollAsync(PayrollJournalRequest request, CancellationToken cancellationToken);

    /// <summary>Dönemin kesinleşmiş tahakkuk fişini ters kayıtla sıfırlar; fiş yoksa bir şey yapmaz.</summary>
    Task<PayrollJournalResult> ReversePayrollAsync(Guid periodId, string reason, CancellationToken cancellationToken);
}

/// <summary>Tahakkuk fişi isteği: dönemin şirketi, etiketi ("2026/11"), fiş tarihi (ayın son günü) ve dönem toplamları (TRY).</summary>
public sealed record PayrollJournalRequest(
    Guid CompanyId,
    Guid PeriodId,
    string PeriodLabel,
    DateOnly EntryDate,
    decimal TotalGross,
    decimal SgkEmployee,
    decimal UnemploymentEmployee,
    decimal IncomeTaxPayable,
    decimal StampTax,
    decimal DeductionsTotal,
    decimal NetPay,
    decimal SgkEmployer,
    decimal UnemploymentEmployer);

/// <summary>Fiş sonucu: yazıldı (Posted), bilerek atlandı (Skipped) ya da yazılamadı (Failed; çağıran işlemi geri almalıdır).</summary>
public sealed record PayrollJournalResult
{
    public PayrollJournalOutcome Outcome { get; private init; }

    /// <summary>Posted: fiş kimliği; ters kayıtta ters fişin kimliği.</summary>
    public Guid? EntryId { get; private init; }

    /// <summary>Posted: fiş numarası (ör. YF-2026-00001).</summary>
    public string? Number { get; private init; }

    /// <summary>Skipped: atlama nedeni; Failed: hata iletisi.</summary>
    public string? Message { get; private init; }

    /// <summary>İletinin sözlük anahtarı (çevrilebilir iletide); çağıran kendi dilinde göstermek için kullanabilir. Boşsa ileti olduğu gibi gösterilir.</summary>
    public string? MessageKey { get; private init; }

    /// <summary>Sözlük iletisindeki yer tutucuların değerleri (ör. eksik hesabın kodu); çağıran iletiyi yeniden kurarken birlikte verir.</summary>
    public IReadOnlyList<object?> MessageArgs { get; private init; } = [];

    /// <summary>Failed: hatalı alan (ör. "journal").</summary>
    public string? Field { get; private init; }

    public static PayrollJournalResult Posted(Guid entryId, string? number) =>
        new() { Outcome = PayrollJournalOutcome.Posted, EntryId = entryId, Number = number };

    public static PayrollJournalResult Skipped(string reason, string? messageKey = null) =>
        new() { Outcome = PayrollJournalOutcome.Skipped, Message = reason, MessageKey = messageKey };

    public static PayrollJournalResult Failed(string field, string message, string? messageKey = null, IReadOnlyList<object?>? messageArgs = null) =>
        new() { Outcome = PayrollJournalOutcome.Failed, Field = field, Message = message, MessageKey = messageKey, MessageArgs = messageArgs ?? [] };
}

public enum PayrollJournalOutcome
{
    Posted,
    Skipped,
    Failed,
}
