namespace Modulix.Modules.Hr.Domain;

// Bordro kayıt türleri (ADR-0063): ücret kartı ve mevzuat tablosu çalışana/tenant'a bağlıdır (ICompanyShared); dönem, satır ve kalem şirket
// kapsamlıdır (ICompanyScoped). Ücret ve hesap sonuçları Employee'ye yazılmaz; bu tablolar yalnızca hr.payroll.* izniyle okunur.

/// <summary>
/// Çalışanın tarihli ücret kartı: geçerlilik başlangıcından itibaren brüt ya da net aylık ücret. Silinmez; bordroda kullanılmamışsa iptal edilir.
/// </summary>
public sealed class SalaryCard : HrEntity
{
    public const int CancelReasonMaxLength = 500;
    public const decimal MaxAmount = 999_999_999_999m;
    public const string CurrencyTry = "TRY";
    public const string FrequencyMonthly = "monthly";

    public static class Kinds
    {
        public const string Gross = "gross";
        public const string Net = "net";

        public static IReadOnlyList<string> All { get; } = [Gross, Net];
    }

    public static class Statuses
    {
        public const string Active = "active";
        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = [Active, Cancelled];
    }

    public Guid EmployeeId { get; internal set; }

    /// <summary>Kartın geçerli olmaya başladığı gün; bir ay için dönemin son gününe göre geçerli tek kart seçilir.</summary>
    public DateOnly EffectiveFrom { get; internal set; }

    public string Kind { get; internal set; } = Kinds.Gross;

    public decimal Amount { get; internal set; }

    /// <summary>Dilim 1'de yalnızca TRY.</summary>
    public string Currency { get; internal set; } = CurrencyTry;

    public string Frequency { get; internal set; } = FrequencyMonthly;

    public string Status { get; internal set; } = Statuses.Active;

    public string? CancelReason { get; internal set; }
}

/// <summary>
/// Yıllık mevzuat parametreleri (geçerlilik başlangıcı = ay başı). Değerler koda yazılmaz; tenant bu kaydı "2026 değerlerini yükle" şablonuyla
/// açar ve düzenler. Oranlar kesir olarak tutulur (%14 = 0,14). Yıl içi değişiklik yeni geçerlilik tarihli kayıtla yapılır.
/// </summary>
public sealed class PayrollParameterSet : HrEntity
{
    public const int NotesMaxLength = 1000;
    public const int BracketsMaxLength = 2000;
    public const decimal MaxAmount = 999_999_999_999m;

    public DateOnly EffectiveFrom { get; internal set; }

    public decimal MinWageGross { get; internal set; }

    public decimal SgkEmployeeRate { get; internal set; }

    public decimal UnemploymentEmployeeRate { get; internal set; }

    public decimal SgkEmployerRate { get; internal set; }

    /// <summary>İşveren SGK indirimi (oran puanı; %2 = 0,02).</summary>
    public decimal EmployerDiscountRate { get; internal set; }

    public decimal UnemploymentEmployerRate { get; internal set; }

    /// <summary>SGK tavanı = asgari ücret × bu katsayı.</summary>
    public decimal SgkCeilingMultiplier { get; internal set; }

    public decimal StampTaxRate { get; internal set; }

    /// <summary>Gelir vergisi dilimleri: JSON dizisi <c>[{"upTo":190000,"rate":0.15},...]</c>, son dilimde <c>upTo</c> yok (sınırsız).</summary>
    public string IncomeTaxBrackets { get; internal set; } = "[]";

    public string? Notes { get; internal set; }
}

/// <summary>
/// Bordro dönemi (yıl + ay): taslak → kilitli → iptal. Kilit açılmaz; düzeltme iptal + yeni dönemle yapılır. İptal olmayanlar arasında
/// (tenant, şirket, yıl, ay) tekildir. Kilitte kullanılan parametre kaydı saklanır.
/// </summary>
public sealed class PayrollPeriod : HrCompanyScopedEntity
{
    public const int NotesMaxLength = 1000;
    public const int CancelReasonMaxLength = 500;

    public static class Statuses
    {
        public const string Draft = "draft";
        public const string Locked = "locked";
        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = [Draft, Locked, Cancelled];
    }

    public static class PaymentMethods
    {
        public const string Bank = "bank";
        public const string Cash = "cash";

        public static IReadOnlyList<string> All { get; } = [Bank, Cash];
    }

    public int Year { get; internal set; }

    public int Month { get; internal set; }

    public string Status { get; internal set; } = Statuses.Draft;

    public string? Notes { get; internal set; }

    public DateTimeOffset? LockedAt { get; internal set; }

    public Guid? LockedByUserId { get; internal set; }

    /// <summary>Kilitte kullanılan mevzuat parametre kaydı.</summary>
    public Guid? ParameterSetId { get; internal set; }

    public string? CancelReason { get; internal set; }

    /// <summary>
    /// Özet: dönemin tamamı ödendiyse en geç ödeme günü, aksi halde boş (durum kilitli kalır). Ödeme kaydı olmadan dolu olan eski dönem tek
    /// "tam ödeme" sayılır.
    /// </summary>
    public DateOnly? PaidOn { get; internal set; }

    /// <summary>Özet: dönemi tamamlayan son ödemenin yöntemi (<see cref="PaymentMethods"/>).</summary>
    public string? PaymentMethod { get; internal set; }

    /// <summary>Son ödeme geri almanın gerekçesi; yeni ödemede temizlenir (denetim farkında görünür).</summary>
    public string? PaymentUndoReason { get; internal set; }

    /// <summary>Her ödeme ve geri almada artar: ödenme özeti değişmese de dönemin sürümü değişsin (eşzamanlılık, 409).</summary>
    public int PaymentRevision { get; internal set; }

    /// <summary>Komutla en son eksik muhasebe fişi üretildiği an.</summary>
    public DateTimeOffset? JournalRequestedAt { get; internal set; }
}

/// <summary>
/// Bordro satırı (dönem + çalışan tekil): girdiler (gün, fazla mesai) ve kilitte dondurulan ücret ile hesap sonuçları. Kilitlenene kadar
/// sonuç alanları sıfırdır; taslakta hesap canlı gösterilir (önizleme). Para alanları kuruşa yuvarlıdır.
/// </summary>
public sealed class PayrollLine : HrCompanyScopedEntity
{
    public const int NoteMaxLength = 500;
    public const decimal MaxOvertimeHours = 744m;

    public Guid PeriodId { get; internal set; }

    public Guid EmployeeId { get; internal set; }

    // Girdiler (adım 0,5 gün).
    public decimal WorkedDays { get; internal set; }

    public decimal PaidLeaveDays { get; internal set; }

    public decimal UnpaidLeaveDays { get; internal set; }

    public decimal OvertimeHours { get; internal set; }

    public string? Note { get; internal set; }

    // Kilitte dondurulanlar.
    public Guid? SalaryCardId { get; internal set; }

    /// <summary>Hesaba giren aylık brüt ücret (net kartta çözücüden gelen).</summary>
    public decimal MonthlyGross { get; internal set; }

    public decimal PayableDays { get; internal set; }

    public decimal GrossPay { get; internal set; }

    public decimal AdditionsTotal { get; internal set; }

    public decimal TotalGross { get; internal set; }

    public decimal SgkBase { get; internal set; }

    public decimal SgkEmployee { get; internal set; }

    public decimal UnemploymentEmployee { get; internal set; }

    public decimal GvBase { get; internal set; }

    public decimal CumulativeGvBase { get; internal set; }

    public decimal MinWageGvBase { get; internal set; }

    public decimal CumulativeMinWageBase { get; internal set; }

    public decimal IncomeTax { get; internal set; }

    public decimal IncomeTaxExemption { get; internal set; }

    public decimal StampTax { get; internal set; }

    public decimal StampTaxExemption { get; internal set; }

    public decimal DeductionsTotal { get; internal set; }

    public decimal NetPay { get; internal set; }

    public decimal SgkEmployer { get; internal set; }

    public decimal UnemploymentEmployer { get; internal set; }

    public decimal EmployerCost { get; internal set; }
}

/// <summary>Bordro satırının ek ödemesi (brüte eklenir) ya da kesintisi (netten düşer).</summary>
public sealed class PayrollLineItem : HrCompanyScopedEntity
{
    public const int DescriptionMaxLength = 200;
    public const int MaxPerLine = 50;
    public const decimal MaxAmount = 999_999_999_999m;

    public static class Kinds
    {
        public const string Addition = "addition";
        public const string Deduction = "deduction";

        public static IReadOnlyList<string> All { get; } = [Addition, Deduction];
    }

    public Guid LineId { get; internal set; }

    public string Kind { get; internal set; } = Kinds.Addition;

    public string Description { get; internal set; } = string.Empty;

    public decimal Amount { get; internal set; }
}

/// <summary>
/// Kilitli dönemin bir maaş ödemesi (toplu ya da seçili çalışanlara, kısmi olabilir). Tutar taşımaz (denetime ve olaylara gitmesin); tutarlar
/// <see cref="PayrollPaymentLine"/> satırlarındadır. Düzenlenmez ve silinmez; yalnız bütünüyle geri alınır.
/// </summary>
public sealed class PayrollPayment : HrCompanyScopedEntity
{
    public static class Statuses
    {
        public const string Active = "active";
        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = [Active, Cancelled];
    }

    public Guid PeriodId { get; internal set; }

    public DateOnly PaidOn { get; internal set; }

    /// <summary>Ödeme yöntemi (<see cref="PayrollPeriod.PaymentMethods"/>).</summary>
    public string Method { get; internal set; } = PayrollPeriod.PaymentMethods.Bank;

    public int PeopleCount { get; internal set; }

    public string Status { get; internal set; } = Statuses.Active;

    public string? CancelReason { get; internal set; }
}

/// <summary>Ödemenin bordro satırı başına tutarı (iç tablo: yalnız ödeme iş akışı yazar).</summary>
public sealed class PayrollPaymentLine : HrCompanyScopedEntity
{
    public Guid PaymentId { get; internal set; }

    public Guid PeriodId { get; internal set; }

    public Guid PayrollLineId { get; internal set; }

    public decimal Amount { get; internal set; }
}
