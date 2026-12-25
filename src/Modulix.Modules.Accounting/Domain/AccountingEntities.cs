using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Modules.Accounting.Domain;

/// <summary>
/// Muhasebe tablolarının ortak tabanı. Tenant verisidir (<see cref="ITenantEntity"/>): sorgu filtresi ve Row-Level Security uygulanır.
/// Cari ve fatura bir işletici şirkete aittir (<see cref="ICompanyScoped"/>, ADR-0008): yalnızca o şirkete erişimi olan kullanıcı görür ve yazar.
/// </summary>
public abstract class AccountingEntity : ITenantEntity, ICompanyScoped
{
    protected AccountingEntity()
    {
        Id = Guid.CreateVersion7();
        CreatedAt = DateTimeOffset.UtcNow;
        UpdatedAt = CreatedAt;
        Version = 1;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>Kaydın işletici şirketi; oluştururken belirlenir, sonra değişmez (boru hattı denetler).</summary>
    public Guid CompanyId { get; internal set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Guid? CreatedBy { get; internal set; }

    public Guid? UpdatedBy { get; internal set; }

    /// <summary>Her değişiklikte artar; eşzamanlı güncellemeleri yakalamak için kullanılır (409).</summary>
    public long Version { get; private set; }

    /// <summary>Firmanın tanımladığı özel alanların değerleri (Y9a), JSON nesnesi; boşsa null.</summary>
    public string? CustomFields { get; internal set; }

    internal void Touch()
    {
        UpdatedAt = DateTimeOffset.UtcNow;
        Version++;
    }
}

/// <summary>
/// Cari hesap (yol haritası M5.1): ortak taraf kartının (<c>core.Party</c>, ADR-0006) bir işletici şirketteki muhasebe uzantısı. Aynı taraf
/// farklı şirketlerde ayrı cariye bağlanabilir; bir şirkette bir tarafın para birimi başına bir carisi vardır. Faturası olan carinin para birimi değişmez;
/// cari silinmez, pasife alınır (pasif cariye yeni fatura kesilmez).
/// </summary>
public sealed class Account : AccountingEntity
{
    public const int CodeMaxLength = 30;
    public const int NotesMaxLength = 1000;
    public const int MaxPaymentTermDays = 365;
    public const decimal MaxRiskLimit = 999_999_999_999m;

    public static class Statuses
    {
        public const string Active = "active";
        public const string Passive = "passive";

        public static IReadOnlyList<string> All { get; } = [Active, Passive];
    }

    public Guid PartyId { get; internal set; }

    /// <summary>Firmanın kendi cari kodu (isteğe bağlı); şirket içinde benzersiz.</summary>
    public string? Code { get; internal set; }

    public bool IsCustomer { get; internal set; } = true;

    public bool IsSupplier { get; internal set; }

    /// <summary>Carinin para birimi (ISO 4217); faturalar bu para biriminde açılır.</summary>
    public string Currency { get; internal set; } = "TRY";

    /// <summary>Vade (gün): faturanın vade tarihi verilmezse fatura tarihine eklenir.</summary>
    public int PaymentTermDays { get; internal set; }

    /// <summary>Risk limiti (cari para biriminde). Dilim 1'de yalnızca bilgidir: aşan kesim uyarı alır, engellenmez.</summary>
    public decimal? RiskLimit { get; internal set; }

    public string Status { get; internal set; } = Statuses.Active;

    public string? Notes { get; internal set; }

    /// <summary>Firma ünvanı (saklanmaz; okurken firma kartından doldurulur).</summary>
    public string? PartyName { get; internal set; }

    /// <summary>Firmanın vergi numarası (saklanmaz; okurken firma kartından doldurulur).</summary>
    public string? PartyTaxNumber { get; internal set; }

    /// <summary>
    /// Cari bakiye (saklanmaz; okurken hesaplanır, cari para biriminde): kesilmiş satış faturaları + ödemeler − tahsilatlar − kesinleşmiş alış
    /// faturaları. Pozitif: cari bize borçlu; negatif: biz cariye borçluyuz.
    /// </summary>
    public decimal? Balance { get; internal set; }
}

/// <summary>
/// Satış ya da alış faturası (yol haritası M5.2 alt kümesi). Taslak serbestçe düzenlenir; kesildiğinde cari, kur, kalem ve vergi bilgileri belgede
/// donar (ana kart sonradan değişse de belge değişmez). Satış faturası kesilirken boşluksuz seriden numara alır; alış faturası tedarikçinin belge
/// numarasını taşır. Kesilmiş fatura düzenlenemez ve silinemez, yalnızca gerekçeyle iptal edilir; iptal edilen fatura numarasını korur.
/// Satıştan iade ve alıştan iade aynı tablodadır (Kind): kesilmiş asıl faturadan, kalem bazında miktarla açılır; fiyat, iskonto ve KDV asıl
/// kalemden gelir. Bu belge ön muhasebe kaydıdır; e-Fatura/e-Arşiv yerine geçmez.
/// </summary>
public sealed class Invoice : AccountingEntity
{
    public const int NumberMaxLength = 30;
    public const int SupplierDocumentNoMaxLength = 50;
    public const int NotesMaxLength = 2000;
    public const int ReasonMinLength = 3;
    public const int ReasonMaxLength = 500;
    public const int MaxLines = 200;

    public static class Kinds
    {
        public const string Sales = "sales";
        public const string Purchase = "purchase";

        /// <summary>Satıştan iade (müşteriden gelen iade): asıl satış faturasına bağlı; cari bakiyeyi düşürür.</summary>
        public const string SalesReturn = "sales-return";

        /// <summary>Alıştan iade (tedarikçiye giden iade): asıl alış faturasına bağlı; cari bakiyeyi artırır.</summary>
        public const string PurchaseReturn = "purchase-return";
    }

    public static class Statuses
    {
        public const string Draft = "draft";
        public const string Issued = "issued";
        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = [Draft, Issued, Cancelled];
    }

    public string Kind { get; internal set; } = Kinds.Sales;

    public Guid AccountId { get; internal set; }

    /// <summary>Satış faturasının numarası; taslakta boştur, kesimde seriden verilir ve bir daha değişmez.</summary>
    public string? Number { get; internal set; }

    /// <summary>
    /// Alış faturasında tedarikçinin, satıştan iadede müşterinin belge numarası; aynı caride ve aynı türde tekrar edemez (iptal edilmiş olsa da).
    /// </summary>
    public string? SupplierDocumentNo { get; internal set; }

    public string Status { get; internal set; } = Statuses.Draft;

    public DateOnly InvoiceDate { get; internal set; }

    public DateOnly? DueDate { get; internal set; }

    public string Currency { get; internal set; } = "TRY";

    /// <summary>Kesimde uygulanan kur (1 belge para birimi = ? TRY); TRY belgede boştur.</summary>
    public decimal? ExchangeRate { get; internal set; }

    public DateOnly? ExchangeRateDate { get; internal set; }

    public decimal NetTotal { get; internal set; }

    public decimal TaxTotal { get; internal set; }

    public decimal GrossTotal { get; internal set; }

    /// <summary>Genel toplamın TRY karşılığı; kesimde kurla hesaplanır.</summary>
    public decimal? GrossTotalLocal { get; internal set; }

    /// <summary>Kesimde carinin kartından kopyalanan ünvan ve vergi bilgileri (snapshot).</summary>
    public string? AccountName { get; internal set; }

    public string? TaxNumber { get; internal set; }

    public string? TaxOffice { get; internal set; }

    public string? Address { get; internal set; }

    /// <summary>Faturanın sorumlusu (kullanıcı); veri kapsamı ve rapor kırılımı (departman/ekip) buna göre çözülür.</summary>
    public Guid? OwnerId { get; internal set; }

    public string? Notes { get; internal set; }

    public DateTimeOffset? IssuedAt { get; internal set; }

    public Guid? IssuedBy { get; internal set; }

    public DateTimeOffset? CancelledAt { get; internal set; }

    public Guid? CancelledBy { get; internal set; }

    public string? CancelReason { get; internal set; }

    /// <summary>
    /// Kesilmiş faturaya eşlenen tahsilat/ödeme toplamı (dilim 2). Yalnızca tahsilat/ödeme kaydı ve iptali yazar; her değişiklik faturanın
    /// sürümünü artırır, böylece aynı faturaya eşzamanlı eşleme 409 ile durur ve fatura fazla ödenmiş görünmez.
    /// </summary>
    public decimal PaidAmount { get; internal set; }

    /// <summary>
    /// İade faturalarında asıl fatura (aynı şirket ve cari); iade dışındaki faturada boştur. Kesimde cari, kur ve kalem fiyatları asıl faturadan gelir.
    /// </summary>
    public Guid? OriginalInvoiceId { get; internal set; }

    /// <summary>
    /// Asıl faturaya karşı kesilmiş (iptal edilmemiş) iadelerin genel toplamı (belge para biriminde). Yalnızca iade kesimi ve iptali yazar; her
    /// değişiklik asıl faturanın sürümünü artırır (eşzamanlı iade 409 ile durur). Açık tutarı düşürür.
    /// </summary>
    public decimal ReturnedAmount { get; internal set; }

    /// <summary>
    /// İadeden müşteriye/tedarikçiden geri ödenebilecek kalan tutar (saklanmaz; iade okunurken <see cref="RefundRules"/> ile doldurulur).
    /// Geri ödenen tutar iadenin <see cref="PaidAmount"/> alanındadır.
    /// </summary>
    public decimal RefundableAmount { get; internal set; }

    /// <summary>Asıl faturanın numarası (saklanmaz; iade okunurken doldurulur).</summary>
    public string? OriginalInvoiceNumber { get; internal set; }

    /// <summary>Faturanın oluşturulduğu sipariş (dilim 5); siparişten oluşmadıysa boştur. Kimlik anlık referanstır, siparişe bağ yoktur (ADR-0044).</summary>
    public Guid? SourceOrderId { get; internal set; }

    /// <summary>Kaynak siparişin numarası (oluşturma anındaki anlık görüntü).</summary>
    public string? SourceOrderNumber { get; internal set; }

    public List<InvoiceLine> Lines { get; } = [];

    /// <summary>Açık (ödenmemiş) tutar: genel toplam − eşlenen tahsilat/ödeme − iade; taslak, iptal ve iade belgelerinde sıfır.</summary>
    public decimal OpenAmount =>
        Status == Statuses.Issued && !InvoiceRules.IsReturnKind(Kind) ? Math.Max(0m, GrossTotal - PaidAmount - ReturnedAmount) : 0m;
}

/// <summary>Fatura kalemi. Tutarlar sunucuda hesaplanır (<see cref="InvoiceCalculator"/>); istemciden gelen toplam kullanılmaz.</summary>
public sealed class InvoiceLine : ITenantEntity, ICompanyScoped
{
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 500;
    public const int UnitMaxLength = 20;
    public const decimal MaxQuantity = 1_000_000_000m;
    public const decimal MaxUnitPrice = 1_000_000_000_000m;

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid TenantId { get; private set; }

    public Guid CompanyId { get; internal set; }

    public Guid InvoiceId { get; internal set; }

    public int Position { get; internal set; }

    public string Name { get; internal set; } = string.Empty;

    public string? Description { get; internal set; }

    public decimal Quantity { get; internal set; }

    public string? UnitName { get; internal set; }

    public decimal UnitPrice { get; internal set; }

    public decimal DiscountPercent { get; internal set; }

    public decimal TaxRatePercent { get; internal set; }

    public decimal Net { get; internal set; }

    public decimal Tax { get; internal set; }

    public decimal Gross { get; internal set; }

    /// <summary>İade kaleminde asıl faturanın kalemi; iade dışında boştur.</summary>
    public Guid? OriginalLineId { get; internal set; }

    /// <summary>Siparişten oluşan faturada kaynak sipariş kalemi (dilim 5); faturalama defteri bu kalem üzerinden tutulur.</summary>
    public Guid? SourceOrderLineId { get; internal set; }
}

/// <summary>
/// Tahsilat (müşteriden) ya da ödeme (tedarikçiye), dilim 2; iadeden doğan para iadeleri (müşteriye ya da tedarikçiden) aynı tablodadır. Kaydedilince şirket başına seriden makbuz numarası alır ve tutarı açık faturalara
/// eşlenir (verilmezse vadesi en eski faturadan başlayarak otomatik); eşlenmeyen kısım cari bakiyede avans olarak kalır. Kayıt değişmez
/// (yalnızca not ve referans düzeltilir): yanlış kayıt gerekçeyle iptal edilir, iptal eşlemeleri geri alır ve numara korunur.
/// </summary>
public sealed class Payment : AccountingEntity
{
    public const int NumberMaxLength = 30;
    public const int ReferenceMaxLength = 100;
    public const int NotesMaxLength = 1000;
    public const int ReasonMinLength = 3;
    public const int ReasonMaxLength = 500;
    public const int MaxAllocations = 200;
    public const decimal MaxAmount = 1_000_000_000_000m;

    public static class Kinds
    {
        public const string Receipt = "receipt";
        public const string Disbursement = "disbursement";

        /// <summary>Müşteriye para iadesi (satıştan iadeye karşılık para çıkışı).</summary>
        public const string SalesRefund = "sales-refund";

        /// <summary>Tedarikçiden para iadesi (alıştan iadeye karşılık para girişi).</summary>
        public const string PurchaseRefund = "purchase-refund";

        /// <summary>Kasadan/bankadan para çıkar mı (ödeme, müşteriye para iadesi)? Bilinmeyen tür açık hatadır.</summary>
        public static bool IsMoneyOut(string kind) => kind switch
        {
            Disbursement or SalesRefund => true,
            Receipt or PurchaseRefund => false,
            _ => throw Unknown(kind),
        };

        /// <summary>Tedarikçi tarafı mı (ödeme, tedarikçiden para iadesi; cari hesabı 320)? Bilinmeyen tür açık hatadır.</summary>
        public static bool IsSupplierSide(string kind) => kind switch
        {
            Disbursement or PurchaseRefund => true,
            Receipt or SalesRefund => false,
            _ => throw Unknown(kind),
        };

        /// <summary>İadeden doğan para iadesi mi? Bilinmeyen tür açık hatadır.</summary>
        public static bool IsRefund(string kind) => kind switch
        {
            SalesRefund or PurchaseRefund => true,
            Receipt or Disbursement => false,
            _ => throw Unknown(kind),
        };

        private static ArgumentOutOfRangeException Unknown(string kind) => new(nameof(kind), kind, "Bilinmeyen tahsilat/ödeme türü.");
    }

    public static class Statuses
    {
        public const string Recorded = "recorded";
        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = [Recorded, Cancelled];
    }

    public static class Methods
    {
        public const string Cash = "cash";
        public const string Bank = "bank";
        public const string Card = "card";
        public const string Check = "check";
        public const string Other = "other";

        public static IReadOnlyList<string> All { get; } = [Cash, Bank, Card, Check, Other];
    }

    public string Kind { get; internal set; } = Kinds.Receipt;

    public string? Number { get; internal set; }

    public Guid AccountId { get; internal set; }

    public DateOnly PaymentDate { get; internal set; }

    /// <summary>Tutar carinin para birimindedir (dilim 2: dövizli tahsilatın kur farkı yoktur).</summary>
    public decimal Amount { get; internal set; }

    public string Currency { get; internal set; } = "TRY";

    public string Method { get; internal set; } = Methods.Bank;

    /// <summary>Dekont, çek ya da slip numarası gibi dış referans.</summary>
    public string? Reference { get; internal set; }

    public string? Notes { get; internal set; }

    public string Status { get; internal set; } = Statuses.Recorded;

    /// <summary>Faturalara eşlenen toplam; kalan avanstır.</summary>
    public decimal AllocatedAmount { get; internal set; }

    /// <summary>Kayıt anında carinin ünvanı (listede gösterim).</summary>
    public string? AccountName { get; internal set; }

    public Guid? OwnerId { get; internal set; }

    /// <summary>Dövizli kayıtta belge günü kuru (TRY karşılığı); otomatik fiş yazılmadıysa boş.</summary>
    public decimal? ExchangeRate { get; internal set; }

    public DateOnly? ExchangeRateDate { get; internal set; }

    public DateTimeOffset? CancelledAt { get; internal set; }

    public Guid? CancelledBy { get; internal set; }

    public string? CancelReason { get; internal set; }

    public List<PaymentAllocation> Allocations { get; } = [];
}

/// <summary>Tahsilat/ödemenin bir faturaya eşlenen kısmı. Fatura aynı cariye ve uygun türe (tahsilatta satış, ödemede alış) aittir.</summary>
public sealed class PaymentAllocation : ITenantEntity, ICompanyScoped
{
    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid TenantId { get; private set; }

    public Guid CompanyId { get; internal set; }

    public Guid PaymentId { get; internal set; }

    public Guid InvoiceId { get; internal set; }

    /// <summary>Eşleme anında faturanın numarası (satışta seri numarası, alışta tedarikçi belge numarası); listede gösterim için.</summary>
    public string? InvoiceNumber { get; internal set; }

    public decimal Amount { get; internal set; }

    /// <summary>Eşleme anında faturanın kesim kuru (TRY faturada boş).</summary>
    public decimal? InvoiceExchangeRate { get; internal set; }

    /// <summary>Realize kur farkı (TRY; kâr +, zarar −); fiş yazılmadıysa boş.</summary>
    public decimal? FxDifferenceLocal { get; internal set; }
}
