namespace Modulix.Modules.Accounting.Contracts;

/// <summary>
/// Modüllerin masraf kaydından (İK masrafı, sefer masrafı, filo bakımı) muhasebe yevmiye fişi yazan sözleşme. Çağıranın işlemi içinde çalışır ve
/// kendisi kaydetmez; çağıran işlemi geri alırsa fiş de yazılmamış olur. Fişe kişisel veri gitmez.
/// </summary>
public interface IExpenseJournalPoster
{
    /// <summary>Kaydın masraf fişini yazar; geçerli fişi varsa ikincisini yazmaz, onu döndürür.</summary>
    Task<ExpenseJournalResult> PostAsync(ExpenseJournalRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Masraf ödemesinin fişini yazar: borç tahakkuk fişinin alacak hesabı, alacak banka ya da kasa. Tahakkuk fişi yoksa <c>Skipped</c>; geçerli ödeme
    /// fişi varsa ikincisi yazılmaz. Yalnızca <c>hr-expense</c> kaynağı desteklenir.
    /// </summary>
    Task<ExpenseJournalResult> PostPaymentAsync(ExpensePaymentJournalRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Kaydın geçerli fişlerini asıl fiş tarihiyle tersler, sonra yenisini yazar. Yenisi atlanabilir (<c>Skipped</c>); ters kayıt yine kalır.
    /// Aynı işlemde bir kayıt için bir kez çağrılır.
    /// Kayıt için hiç fiş yazılmamışsa (geçerli ya da terslenmiş) hiçbir şey yazmaz ve <c>Skipped</c> döner.
    /// </summary>
    Task<ExpenseJournalResult> ReplaceAsync(ExpenseJournalRequest request, CancellationToken cancellationToken);

    /// <summary>Kaydın geçerli fişlerini ters kayıtla sıfırlar; fiş yoksa bir şey yapmaz.</summary>
    Task<ExpenseJournalResult> ReverseAsync(string source, Guid sourceId, string reason, CancellationToken cancellationToken);
}

/// <summary>Masraf fişinin kaynak anahtarları (yevmiye fişinin kaynağıyla aynı).</summary>
public static class ExpenseJournalSources
{
    public const string HrExpense = "hr-expense";
    public const string TripExpense = "trip-expense";
    public const string FleetMaintenance = "fleet-maintenance";
}

/// <summary>
/// Masraf fişi isteği. <paramref name="SourceNumber"/> belge numarasıdır, kişisel veri içermez. <paramref name="CompanyId"/> yalnızca kaydın şirketi
/// belliyse verilir (sefer); verilmezse muhasebe belirler. <paramref name="GrossAmount"/> KDV dahil tutardır; tutar yoksa 0 verilir.
/// </summary>
public sealed record ExpenseJournalRequest(
    string Source,
    Guid SourceId,
    string? SourceNumber,
    Guid? CompanyId,
    DateOnly EntryDate,
    string Currency,
    decimal GrossAmount,
    decimal? VatAmount);

/// <summary>Masraf ödemesi fişi isteği. <paramref name="Method"/>: <c>bank</c> (banka) ya da <c>cash</c> (kasa).</summary>
public sealed record ExpensePaymentJournalRequest(string Source, Guid SourceId, DateOnly PaymentDate, string Method);

/// <summary>Fiş sonucu: yazıldı (Posted), bilerek atlandı (Skipped) ya da yazılamadı (Failed; çağıran işlemi geri almalıdır).</summary>
public sealed record ExpenseJournalResult
{
    public ExpenseJournalOutcome Outcome { get; private init; }

    /// <summary>Posted: fiş kimliği; ters kayıtta ters fişin kimliği.</summary>
    public Guid? EntryId { get; private init; }

    /// <summary>Posted: fiş numarası (ör. YF-2026-00001).</summary>
    public string? Number { get; private init; }

    /// <summary>Skipped: atlama nedeni; Failed: hata iletisi.</summary>
    public string? Message { get; private init; }

    /// <summary>İletinin sözlük anahtarı; boşsa ileti olduğu gibi gösterilir.</summary>
    public string? MessageKey { get; private init; }

    /// <summary>Sözlük iletisindeki yer tutucuların değerleri (ör. eksik hesabın kodu); çağıran iletiyi yeniden kurarken birlikte verir.</summary>
    public IReadOnlyList<object?> MessageArgs { get; private init; } = [];

    /// <summary>Failed: hatalı alan (ör. "journal").</summary>
    public string? Field { get; private init; }

    public static ExpenseJournalResult Posted(Guid entryId, string? number) =>
        new() { Outcome = ExpenseJournalOutcome.Posted, EntryId = entryId, Number = number };

    public static ExpenseJournalResult Skipped(string reason, string? messageKey = null) =>
        new() { Outcome = ExpenseJournalOutcome.Skipped, Message = reason, MessageKey = messageKey };

    public static ExpenseJournalResult Failed(string field, string message, string? messageKey = null, IReadOnlyList<object?>? messageArgs = null) =>
        new() { Outcome = ExpenseJournalOutcome.Failed, Field = field, Message = message, MessageKey = messageKey, MessageArgs = messageArgs ?? [] };
}

public enum ExpenseJournalOutcome
{
    Posted,
    Skipped,
    Failed,
}
