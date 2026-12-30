using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Satış belgesi (Dynamics "Sales literature"): "crm.sales-document". Sahipsizdir (kapsam yoktur): okuma izni tenant'ın bütün belgelerini
/// gösterir; ad tenant içinde tekil değildir. Kalıcı silinmez (Delete 409), arşivlenir; arşivli belge değiştirilemez, ona dosya eklenemez
/// (<see cref="IRecordWriteGuard"/>) ve yalnızca arşivden çıkarılabilir. Geçerlilik bitişi başlangıçtan önce olamaz.
/// </summary>
internal sealed class SalesDocumentRecordStore(CrmStoreContext context) : CrmRecordStore<SalesDocument>(context), IRecordStore, IRecordWriteGuard
{
    public override string EntityKey => CrmModule.Entities.SalesDocument;

    protected override string ReadPermission => CrmModule.Permissions.SalesDocumentsRead;

    protected override string WritePermission => CrmModule.Permissions.SalesDocumentsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<SalesDocument>> Fields { get; } =
    [
        Field.Text<SalesDocument>("name", SalesDocument.NameMaxLength, d => d.Name, (d, v) => d.Name = v!, required: true),
        Field.Choice<SalesDocument>("documentType", SalesDocumentType.All, d => d.DocumentType, (d, v) => d.DocumentType = v),
        Field.Text<SalesDocument>("subject", SalesDocument.SubjectMaxLength, d => d.Subject, (d, v) => d.Subject = v),
        Field.Text<SalesDocument>("description", SalesDocument.DescriptionMaxLength, d => d.Description, (d, v) => d.Description = v),
        Field.Date<SalesDocument>("validFrom", d => d.ValidFrom, (d, v) => d.ValidFrom = v),
        Field.Date<SalesDocument>("validTo", d => d.ValidTo, (d, v) => d.ValidTo = v),
        Field.Choice<SalesDocument>("status", SalesDocumentStatus.All, d => d.Status, (d, v) => d.Status = v),
        CatalogFields.ReadOnlyCount<SalesDocument>("linkCount", d => d.LinkCount),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<SalesDocument>> Filters { get; } =
        new Dictionary<string, RecordFilter<SalesDocument>>
        {
            ["ids"] = (q, v, _) => FilterValue.Ids(v) is { } ids ? q.Where(d => ids.Contains(d.Id)) : null,
            ["type"] = (q, v, _) => SalesDocumentType.All.Contains(v) ? q.Where(d => d.DocumentType == v) : null,
            // status=active|archived|all; verilmezse hepsi.
            ["status"] = (q, v, _) => v switch
            {
                "active" => q.Where(d => d.Status == SalesDocumentStatus.Active),
                "archived" => q.Where(d => d.Status == SalesDocumentStatus.Archived),
                "all" => q,
                _ => null,
            },
            // Bitişi bugün ile bugün + 30 gün arasındaki etkin belgeler.
            ["expiring"] = (q, v, ctx) =>
            {
                if (FilterValue.Bool(v) is not true)
                {
                    return null;
                }

                DateOnly today = DateOnly.FromDateTime(ctx.Now.UtcDateTime);
                DateOnly limit = today.AddDays(SalesDocument.ExpiringDays);
                return q.Where(d => d.Status == SalesDocumentStatus.Active && d.ValidTo != null && d.ValidTo >= today && d.ValidTo <= limit);
            },
            ["competitorId"] = (q, v, ctx) => LinkedTo(q, v, ctx, SalesDocumentLinkType.Competitor),
            ["productId"] = (q, v, ctx) => LinkedTo(q, v, ctx, SalesDocumentLinkType.Product),
        };

    private static IQueryable<SalesDocument>? LinkedTo(IQueryable<SalesDocument> source, string value, CrmStoreContext ctx, string linkType)
    {
        if (FilterValue.Id(value) is not { } id)
        {
            return null;
        }

        var links = ctx.Data.Set<SalesDocumentLink>();
        return source.Where(d => links.Any(l => l.SalesDocumentId == d.Id && l.LinkType == linkType && l.TargetId == id));
    }

    // Ürün ve rakip bağı sayısı: sayfadaki bütün belgeler için tek GROUP BY sorgusu.
    protected override async Task LoadDerivedAsync(IReadOnlyList<SalesDocument> items, CancellationToken cancellationToken)
    {
        List<Guid> ids = items.Select(d => d.Id).ToList();
        Dictionary<Guid, int> counts = await Context.Data.Set<SalesDocumentLink>().AsNoTracking()
            .Where(l => ids.Contains(l.SalesDocumentId))
            .GroupBy(l => l.SalesDocumentId)
            .Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Id, g => g.Count, cancellationToken);
        foreach (SalesDocument document in items)
        {
            document.LinkCount = counts.GetValueOrDefault(document.Id);
        }
    }

    protected override IOrderedQueryable<SalesDocument> Order(IQueryable<SalesDocument> source) => source.OrderBy(d => d.Name);

    protected override IReadOnlyCollection<string>? SortKeys { get; } =
    [
        "name", "-name", "type", "-type", "subject", "-subject", "validFrom", "-validFrom", "validTo", "-validTo",
        "status", "-status", "createdAt", "-createdAt",
    ];

    protected override IOrderedQueryable<SalesDocument> Order(IQueryable<SalesDocument> source, string? sort) => sort switch
    {
        "-name" => source.OrderByDescending(d => d.Name),
        "type" => source.OrderBy(d => d.DocumentType).ThenBy(d => d.Name),
        "-type" => source.OrderByDescending(d => d.DocumentType).ThenBy(d => d.Name),
        "subject" => source.OrderBy(d => d.Subject == null).ThenBy(d => d.Subject).ThenBy(d => d.Name),
        "-subject" => source.OrderBy(d => d.Subject == null).ThenByDescending(d => d.Subject).ThenBy(d => d.Name),
        "validFrom" => source.OrderBy(d => d.ValidFrom == null).ThenBy(d => d.ValidFrom).ThenBy(d => d.Name),
        "-validFrom" => source.OrderBy(d => d.ValidFrom == null).ThenByDescending(d => d.ValidFrom).ThenBy(d => d.Name),
        "validTo" => source.OrderBy(d => d.ValidTo == null).ThenBy(d => d.ValidTo).ThenBy(d => d.Name),
        "-validTo" => source.OrderBy(d => d.ValidTo == null).ThenByDescending(d => d.ValidTo).ThenBy(d => d.Name),
        "status" => source.OrderBy(d => d.Status).ThenBy(d => d.Name),
        "-status" => source.OrderByDescending(d => d.Status).ThenBy(d => d.Name),
        "createdAt" => source.OrderBy(d => d.CreatedAt).ThenBy(d => d.Name),
        "-createdAt" => source.OrderByDescending(d => d.CreatedAt).ThenBy(d => d.Name),
        _ => Order(source),
    };

    protected override IQueryable<SalesDocument> Search(IQueryable<SalesDocument> source, string term) =>
        source.Where(d => d.Name.Contains(term) || (d.Subject != null && d.Subject.Contains(term)));

    /// <summary>Arşivli belgeye dosya eklenemez ve silinemez (ADR-0040 yazma kuralı); belge bulunamazsa karar okuma denetimine kalır.</summary>
    public async Task<ServerMessage?> WriteDeniedAsync(Guid id, CancellationToken cancellationToken)
    {
        string? status = await Context.Data.Set<SalesDocument>().AsNoTracking().Where(d => d.Id == id)
            .Select(d => d.Status).SingleOrDefaultAsync(cancellationToken);
        return status == SalesDocumentStatus.Archived ? CrmMessages.SalesDocuments.Archived : null;
    }

    protected override async Task AppliedAsync(SalesDocument entity, JsonObject values, CancellationToken cancellationToken)
    {
        entity.Name = entity.Name.Trim();
        if (entity.Name.Length == 0)
        {
            throw new RecordValidationException([new RecordFieldError("name", ServerMessages.Validation.Required)]);
        }

        if (entity.ValidFrom is { } from && entity.ValidTo is { } to && to < from)
        {
            throw new RecordValidationException([new RecordFieldError("validTo", CrmMessages.SalesDocuments.DateRange)]);
        }

        // Kaydın veritabanındaki hali: arşivli belge yalnızca arşivden çıkarılabilir (aynı istekte diğer alanlar da değişebilir).
        string? stored = await Context.Data.Set<SalesDocument>().AsNoTracking().Where(d => d.Id == entity.Id)
            .Select(d => d.Status).SingleOrDefaultAsync(cancellationToken);
        if (stored == SalesDocumentStatus.Archived && entity.Status == SalesDocumentStatus.Archived)
        {
            throw new RecordConflictException(CrmMessages.SalesDocuments.Archived);
        }
    }

    protected override Task BeforeDeleteAsync(SalesDocument entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(CrmMessages.SalesDocuments.DeleteNotAllowed);
}
