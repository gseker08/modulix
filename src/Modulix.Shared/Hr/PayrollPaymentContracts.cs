namespace Modulix.Shared.Hr;

/// <summary>Dönemi ödendi işaretleme gövdesi: okunan sürüm, ödeme tarihi ve yöntem (<c>bank</c> ya da <c>cash</c>).</summary>
public sealed record PayrollPaymentRequest(long Version, DateOnly? PaidOn, string? Method);

/// <summary>Kesinleşmiş muhasebe fişi (tutar taşımaz).</summary>
public sealed record PayrollJournalRefDto(string? Number);

/// <summary>
/// Dönemin ödeme ve fiş durumu. <c>AccountingAvailable</c> false ise muhasebe bağlı değildir. <c>MissingIban</c> yalnızca banka listesi iznine
/// sahip kullanıcıya döner (IBAN'ı eksik, net ücreti sıfırdan büyük çalışanların adları). <c>Today</c> tenant saat dilimine göre bugündür.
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
    DateOnly Today);

/// <summary>Bir fişin üretme sonucu: <c>posted</c> (numarasıyla) ya da <c>skipped</c> (nedeniyle).</summary>
public sealed record PayrollJournalOutcomeDto(string Status, string? Number, string? Reason, string? ReasonKey);

/// <summary>"Fiş üret" yanıtı; dönem ödenmemişse <c>Payment</c> boştur.</summary>
public sealed record PayrollJournalGenerationDto(PayrollJournalOutcomeDto Accrual, PayrollJournalOutcomeDto? Payment);
