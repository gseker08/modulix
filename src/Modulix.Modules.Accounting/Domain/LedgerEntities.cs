using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Modules.Accounting.Domain;

/// <summary>
/// Hesap planı hesabı (dilim 3): bir işletici şirketin muhasebe hesabı (ör. Tekdüzen <c>120 Alıcılar</c>, alt hesap <c>120.01</c>). Kod şirket
/// içinde tektir ve oluşturulduktan sonra değişmez. Hareket görmüş hesap silinmez, pasife alınır; pasif ya da "hareket görmez" (grup) hesaba
/// fiş kesinleştirilemez.
/// </summary>
public sealed class LedgerAccount : AccountingEntity
{
    public const int CodeMaxLength = 30;
    public const int NameMaxLength = 200;

    /// <summary>Kod biçimi: üç haneli ana hesap, isteğe bağlı nokta ile ayrılmış en çok dört alt düzey (ör. <c>120</c>, <c>120.01.003</c>).</summary>
    public const string CodePattern = @"^[0-9]{3}(\.[0-9]{1,6}){0,4}$";

    public static class Statuses
    {
        public const string Active = "active";
        public const string Passive = "passive";

        public static IReadOnlyList<string> All { get; } = [Active, Passive];
    }

    public string Code { get; internal set; } = string.Empty;

    public string Name { get; internal set; } = string.Empty;

    /// <summary>Fişte kullanılabilir mi? Yalnızca alt hesaplarla çalışılan grup hesabı için kapatılır.</summary>
    public bool AllowsPosting { get; internal set; } = true;

    public string Status { get; internal set; } = Statuses.Active;
}

/// <summary>
/// Yevmiye fişi (dilim 3). Elle hazırlanan fiş taslak olarak düzenlenir; kesinleştirilirken borç ve alacak toplamı eşit olmalıdır ve şirket
/// başına yıllık seriden numara alır (<c>YF-2026-00001</c>). Kesinleşmiş fiş değişmez ve silinmez: yanlış fiş gerekçeyle ters kayıtla iptal
/// edilir (aynı satırlar borç/alacak yer değiştirerek yeni bir kesinleşmiş fişe yazılır, asıl fiş "ters kaydı alındı" olur). Fatura, tahsilat ve
/// ödemeden otomatik oluşan fişler doğrudan kesinleşmiş olarak yazılır ve kaynak belgeyi taşır. Tutarlar yerel para birimindedir (TRY).
/// </summary>
public sealed class JournalEntry : AccountingEntity
{
    public const int NumberMaxLength = 30;
    public const int DescriptionMaxLength = 500;
    public const int SourceNumberMaxLength = 50;
    public const int ReasonMinLength = 3;
    public const int ReasonMaxLength = 500;
    public const int MaxLines = 200;

    public static class Statuses
    {
        public const string Draft = "draft";
        public const string Posted = "posted";
        public const string Reversed = "reversed";

        public static IReadOnlyList<string> All { get; } = [Draft, Posted, Reversed];
    }

    /// <summary>Fişin kaynağı: elle, otomatik (belge türü) ya da ters kayıt.</summary>
    public static class Sources
    {
        public const string Manual = "manual";
        public const string SalesInvoice = "sales-invoice";
        public const string PurchaseInvoice = "purchase-invoice";
        public const string SalesReturn = "sales-return";
        public const string PurchaseReturn = "purchase-return";
        public const string Receipt = "receipt";
        public const string Disbursement = "disbursement";

        public const string SalesRefund = "sales-refund";
        public const string PurchaseRefund = "purchase-refund";

        /// <summary>Bordro dönemi tahakkuk fişi (İK; <c>SourceId</c> = dönem kimliği).</summary>
        public const string Payroll = "payroll";
        public const string PayrollPayment = "payroll-payment";
        public const string Reversal = "reversal";

        /// <summary>Masraf fişleri (<c>SourceId</c> = kaynak kayıt kimliği; anahtarlar <c>ExpenseJournalSources</c> ile aynı).</summary>
        public const string HrExpense = "hr-expense";
        /// <summary>İK masraf beyanının ödeme fişi (<c>SourceId</c> = beyan kimliği).</summary>
        public const string HrExpensePayment = "hr-expense-payment";
        public const string TripExpense = "trip-expense";
        public const string FleetMaintenance = "fleet-maintenance";

        /// <summary>Dönem sonu kur değerlemesi fişi ve ertesi günkü otomatik tersi (<c>SourceId</c> = değerleme kimliği, <c>SourceNumber</c> = değerleme tarihi).</summary>
        public const string FxRevaluation = "fx-revaluation";
        public const string FxRevaluationReversal = "fx-revaluation-reversal";

        public static IReadOnlyList<string> All { get; } = [Manual, SalesInvoice, PurchaseInvoice, SalesReturn, PurchaseReturn, Receipt, Disbursement, SalesRefund, PurchaseRefund, Payroll, PayrollPayment, Reversal, FxRevaluation, FxRevaluationReversal, HrExpense, HrExpensePayment, TripExpense, FleetMaintenance];

        /// <summary>Kur değerlemesi fişi mi? Ters kaydı elle alınmaz; değerleme iptal edilir.</summary>
        public static bool IsFxRevaluation(string source) => source is FxRevaluation or FxRevaluationReversal;

        /// <summary>Tahsilat/ödeme/para iadesi türünün fiş kaynağı; bilinmeyen tür açık hatadır.</summary>
        public static string OfPayment(string kind) => kind switch
        {
            Payment.Kinds.Receipt => Receipt,
            Payment.Kinds.Disbursement => Disbursement,
            Payment.Kinds.SalesRefund => SalesRefund,
            Payment.Kinds.PurchaseRefund => PurchaseRefund,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Bilinmeyen tahsilat/ödeme türü."),
        };
    }

    /// <summary>Kesinleştirmede verilir; taslakta boştur.</summary>
    public string? Number { get; internal set; }

    public DateOnly EntryDate { get; internal set; }

    public string? Description { get; internal set; }

    public string Status { get; internal set; } = Statuses.Draft;

    public string Source { get; internal set; } = Sources.Manual;

    /// <summary>Otomatik fişte kaynak belgenin kimliği ve numarası.</summary>
    public Guid? SourceId { get; internal set; }

    public string? SourceNumber { get; internal set; }

    /// <summary>Ters kayıt fişinde asıl fiş; asıl fişte ters kaydı.</summary>
    public Guid? ReversalOfId { get; internal set; }

    public Guid? ReversedById { get; internal set; }

    public string? ReverseReason { get; internal set; }

    public decimal TotalDebit { get; internal set; }

    public decimal TotalCredit { get; internal set; }

    public DateTimeOffset? PostedAt { get; internal set; }

    public Guid? PostedBy { get; internal set; }

    public List<JournalLine> Lines { get; } = [];
}

/// <summary>Yevmiye satırı: tek hesaba borç ya da alacak (ikisi birden değil). İsteğe bağlı cari bağı, cari bazlı izleme içindir.</summary>
public sealed class JournalLine : ITenantEntity, ICompanyScoped
{
    public const int DescriptionMaxLength = 200;
    public const decimal MaxAmount = 1_000_000_000_000m;

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid TenantId { get; private set; }

    public Guid CompanyId { get; internal set; }

    public Guid JournalEntryId { get; internal set; }

    public int Position { get; internal set; }

    public Guid LedgerAccountId { get; internal set; }

    public decimal Debit { get; internal set; }

    public decimal Credit { get; internal set; }

    public string? Description { get; internal set; }

    /// <summary>Cari hesap (isteğe bağlı); otomatik fişte alıcı/satıcı satırı cariyi taşır.</summary>
    public Guid? AccountId { get; internal set; }

    /// <summary>Hesap kodu ve adı (saklanmaz; okurken doldurulur).</summary>
    public string? LedgerCode { get; internal set; }

    public string? LedgerName { get; internal set; }
}
