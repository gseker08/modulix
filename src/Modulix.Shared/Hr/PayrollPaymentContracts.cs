namespace Modulix.Shared.Hr;

/// <summary>Eski toplu ödeme gövdesi (ekran yenilenene kadar korunur; yeni uç <see cref="PayrollPaymentCreateRequest"/> ile aynı alanları okur).</summary>
public sealed record PayrollPaymentRequest(long Version, DateOnly? PaidOn, string? Method);

/// <summary>Ödemede bir bordro satırı ve ödenecek tutar.</summary>
public sealed record PayrollPaymentLineAmount(Guid LineId, decimal Amount);

/// <summary>
/// Ödeme gövdesi: okunan dönem sürümü, tarih, yöntem (<c>bank</c> ya da <c>cash</c>) ve satırlar. <c>Lines</c> boş bırakılırsa (null) bütün
/// kalanlar ödenir; boş liste geçersizdir.
/// </summary>
public sealed record PayrollPaymentCreateRequest(long Version, DateOnly? PaidOn, string? Method, IReadOnlyList<PayrollPaymentLineAmount>? Lines = null);

/// <summary>Kesinleşmiş muhasebe fişi (tutar taşımaz).</summary>
public sealed record PayrollJournalRefDto(string? Number);

/// <summary>Bordro satırının ödeme durumu; <c>IsOwn</c> oturum kullanıcısının kendi satırıdır (ödeyemez).</summary>
public sealed record PayrollPaymentLineDto(Guid LineId, string EmployeeName, decimal Payable, decimal Paid, decimal Remaining, bool IsOwn);

/// <summary>
/// Ödeme geçmişi kaydı. <c>Legacy</c> ödeme kaydından önceki tam ödemedir (<c>Id</c> dönem kimliğidir). <c>JournalNumber</c> geçerli ödeme fişi.
/// </summary>
public sealed record PayrollPaymentEntryDto(
    Guid Id, DateOnly PaidOn, string Method, int PeopleCount, decimal Amount, bool Cancelled, string? CancelReason, string? JournalNumber, bool Legacy);

/// <summary>
/// Dönemin ödeme ve fiş durumu. <c>Status</c> dönem durumu, <c>State</c> ödeme durumu (<c>none</c>, <c>partial</c>, <c>paid</c>).
/// <c>PaidOn</c>/<c>Method</c> yalnız tamamı ödenince doludur. <c>AccountingAvailable</c> false ise muhasebe bağlı değildir. <c>Payment</c> son geçerli
/// ödemenin fişidir. <c>MissingIban</c> yalnızca banka listesi iznine sahip kullanıcıya döner (kalanı olup IBAN'ı eksik çalışanlar).
/// <c>Today</c> tenant saat dilimine göre bugündür.
/// </summary>
public sealed record PayrollPaymentDto(
    string Status,
    DateOnly? PaidOn,
    string? Method,
    bool AccountingAvailable,
    PayrollJournalRefDto? Accrual,
    PayrollJournalRefDto? Payment,
    bool CanGenerate,
    IReadOnlyList<string>? MissingIban,
    DateOnly Today,
    string State,
    long Version,
    int Revision,
    decimal Total,
    decimal Paid,
    decimal Remaining,
    IReadOnlyList<PayrollPaymentLineDto> Lines,
    IReadOnlyList<PayrollPaymentEntryDto> Payments);

/// <summary>Bir fişin üretme sonucu: <c>posted</c> (numarasıyla) ya da <c>skipped</c> (nedeniyle).</summary>
public sealed record PayrollJournalOutcomeDto(string Status, string? Number, string? Reason, string? ReasonKey);

/// <summary>"Fiş üret" yanıtı: tahakkuk ve her geçerli ödeme için sonuç (ödeme yoksa boş).</summary>
public sealed record PayrollJournalGenerationDto(PayrollJournalOutcomeDto Accrual, IReadOnlyList<PayrollJournalOutcomeDto> Payments);
