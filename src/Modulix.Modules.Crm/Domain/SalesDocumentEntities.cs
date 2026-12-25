namespace Modulix.Modules.Crm.Domain;

/// <summary>Satış belgesi türleri (sabit liste).</summary>
public static class SalesDocumentType
{
    public const string Brochure = "Brochure";
    public const string PriceSheet = "PriceSheet";
    public const string Presentation = "Presentation";
    public const string CompetitorComparison = "CompetitorComparison";
    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = [Brochure, PriceSheet, Presentation, CompetitorComparison, Other];
}

/// <summary>Satış belgesi durumu: arşivlenen belge değiştirilemez, bağ eklenemez; yalnızca arşivden çıkarılabilir.</summary>
public static class SalesDocumentStatus
{
    public const string Active = "Active";
    public const string Archived = "Archived";

    public static IReadOnlyList<string> All { get; } = [Active, Archived];
}

/// <summary>Satış belgesinin bağlanabileceği kayıt türleri: ürün ya da rakip.</summary>
public static class SalesDocumentLinkType
{
    public const string Product = "Product";
    public const string Competitor = "Competitor";

    public static IReadOnlyList<string> All { get; } = [Product, Competitor];
}

/// <summary>
/// Satış belgesi (Dynamics "Sales literature"): broşür, fiyat föyü, sunum ya da rakip karşılaştırması. Sahipsizdir (kapsam yoktur): okuma izni
/// tenant'ın bütün belgelerini gösterir. Kalıcı silinmez, arşivlenir. Dosyalar <c>/api/files</c> ile <c>crm.sales-document</c> kaydına eklenir;
/// ürün ve rakip bağları <see cref="SalesDocumentLink"/> satırlarıdır.
/// </summary>
public sealed class SalesDocument : CrmEntity
{
    public const int NameMaxLength = 200;
    public const int SubjectMaxLength = 200;
    public const int DescriptionMaxLength = 2000;
    public const int TypeMaxLength = 30;
    public const int StatusMaxLength = 20;

    /// <summary>"Süresi doluyor" uyarısının eşiği (gün): geçerlilik bitişi bugünden bu kadar gün içindeyse.</summary>
    public const int ExpiringDays = 30;

    public string Name { get; internal set; } = string.Empty;

    public string DocumentType { get; internal set; } = SalesDocumentType.Other;

    public string? Subject { get; internal set; }

    public string? Description { get; internal set; }

    public DateOnly? ValidFrom { get; internal set; }

    public DateOnly? ValidTo { get; internal set; }

    public string Status { get; internal set; } = SalesDocumentStatus.Active;

    /// <summary>Ürün ve rakip bağı sayısı; tabloda tutulmaz, okurken doldurulur.</summary>
    internal int LinkCount { get; set; }
}

/// <summary>
/// Satış belgesinin bir ürüne ya da rakibe bağı. Hedef çok biçimlidir (<see cref="LinkType"/>), bu yüzden hedefe yabancı anahtar yoktur; hedefin
/// aynı tenant'ta var olduğu kayıt deposunda doğrulanır. Aynı belge-hedef çifti tekrar bağlanamaz.
/// </summary>
public sealed class SalesDocumentLink : CrmEntity
{
    public const int LinkTypeMaxLength = 20;

    public Guid SalesDocumentId { get; internal set; }

    public string LinkType { get; internal set; } = SalesDocumentLinkType.Product;

    public Guid TargetId { get; internal set; }
}
