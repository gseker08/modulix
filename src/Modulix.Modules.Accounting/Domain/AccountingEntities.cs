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
/// farklı şirketlerde ayrı cariye bağlanabilir; bir şirkette bir tarafın tek carisi vardır. Faturası olan carinin para birimi değişmez;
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
}

/// <summary>
/// Satış ya da alış faturası (yol haritası M5.2 alt kümesi). Taslak serbestçe düzenlenir; kesildiğinde cari, kur, kalem ve vergi bilgileri belgede
/// donar (ana kart sonradan değişse de belge değişmez). Satış faturası kesilirken boşluksuz seriden numara alır; alış faturası tedarikçinin belge
/// numarasını taşır. Kesilmiş fatura düzenlenemez ve silinemez, yalnızca gerekçeyle iptal edilir; iptal edilen fatura numarasını korur.
/// Bu belge ön muhasebe kaydıdır; e-Fatura/e-Arşiv yerine geçmez.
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

    /// <summary>Alış faturasında tedarikçinin belge numarası; aynı caride tekrar edemez (iptal edilmiş olsa da).</summary>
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

    public List<InvoiceLine> Lines { get; } = [];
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
}
