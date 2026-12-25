namespace Modulix.Shared.Crm;

// Rakip ana kaydı (Dynamics "Competitor"). Ad tenant içinde benzersizdir (boşluk ve harf büyüklüğü farkı sayılmaz).
// Fırsata bağlı rakip silinemez (409), pasifleştirilir; pasif rakip yeni fırsata eklenemez.

public sealed record CompetitorDto(
    Guid Id, long Version, string Name, string? Website, string? City, string? Country, string? Description,
    string? Strengths, string? Weaknesses, string? Opportunities, string? Threats, string? Notes, bool IsActive);

public sealed record SaveCompetitorRequest(
    string Name, string? Website = null, string? City = null, string? Country = null, string? Description = null,
    string? Strengths = null, string? Weaknesses = null, string? Opportunities = null, string? Threats = null, string? Notes = null,
    bool IsActive = true, long? Version = null);

/// <summary>
/// GET /api/crm/competitors/{id}/summary: rakibin fırsatlardaki izi. Sayılar ve liste çağıranın fırsat okuma izni ve veri kapsamıyla sınırlıdır;
/// fırsat okuma izni yoksa <c>null</c> döner (sıfır değil). <paramref name="Encountered"/> rakibin eklendiği fırsatlar, <paramref name="Won"/> bunlardan
/// bizim kazandıklarımız, <paramref name="Lost"/> kazanan rakip satırı bu rakibe bağlı olarak kaybettiklerimiz, <paramref name="Open"/> açık ya da beklemede
/// olanlar. Liste en çok <see cref="CompetitorSummaryLimits.Opportunities"/> fırsat içerir (<paramref name="Truncated"/>).
/// </summary>
public sealed record CompetitorSummaryDto(
    int? Encountered, int? Won, int? Lost, int? Open, IReadOnlyList<CompetitorOpportunityDto>? Opportunities, bool Truncated);

/// <summary>Özet listesindeki fırsat. <c>Amount</c> ve <c>Currency</c> tutar izni yoksa gelmez (null).</summary>
public sealed record CompetitorOpportunityDto(
    Guid Id, string? Number, string Title, Guid CompanyId, string Stage, string Status, DateOnly? ExpectedCloseDate,
    decimal? Amount, string? Currency, bool LostToCompetitor);

public static class CompetitorSummaryLimits
{
    public const int Opportunities = 50;
}

// Satış belgeleri (Dynamics "Sales literature"): belge ve ürün/rakip bağları. Kalıcı silme yoktur; belge arşivlenir (Status=Archived),
// arşivli belgede yalnızca arşivden çıkarma yapılır, bağ eklenip silinemez ve dosya eklenemez (409).

public sealed record SalesDocumentDto(
    Guid Id, long Version, string Name, string DocumentType, string? Subject, string? Description,
    DateOnly? ValidFrom, DateOnly? ValidTo, string Status, int LinkCount = 0);

public sealed record SaveSalesDocumentRequest(
    string Name, string? DocumentType = null, string? Subject = null, string? Description = null,
    DateOnly? ValidFrom = null, DateOnly? ValidTo = null, string? Status = null, long? Version = null);

/// <summary>Belgenin ürün ya da rakip bağı; <paramref name="LinkType"/> Product | Competitor.</summary>
public sealed record SalesDocumentLinkDto(Guid Id, long Version, Guid SalesDocumentId, string LinkType, Guid TargetId);

public sealed record SaveSalesDocumentLinkRequest(Guid SalesDocumentId, string LinkType, Guid TargetId, long? Version = null);
