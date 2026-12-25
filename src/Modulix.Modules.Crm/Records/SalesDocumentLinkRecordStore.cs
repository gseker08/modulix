using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Satış belgesinin ürün ya da rakip bağı: "crm.sales-document-link". İzinleri belgeyle aynıdır, sahipsizdir. Bağ yalnızca eklenir ya da
/// silinir (alanlar oluşturma anında yazılır). Hedef (ürün/rakip) aynı tenant'ta var olmalıdır; pasif rakibe de bağlanır. Arşivli belgede bağ
/// eklenemez ve silinemez; aynı belge-hedef çifti bir kez bağlanır.
/// </summary>
internal sealed class SalesDocumentLinkRecordStore(CrmStoreContext context) : CrmRecordStore<SalesDocumentLink>(context)
{
    public override string EntityKey => CrmModule.Entities.SalesDocumentLink;

    protected override string ReadPermission => CrmModule.Permissions.SalesDocumentsRead;

    protected override string WritePermission => CrmModule.Permissions.SalesDocumentsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<SalesDocumentLink>> Fields { get; } =
    [
        Field.SharedId<SalesDocumentLink>("salesDocumentId", l => l.SalesDocumentId),
        Field.Choice<SalesDocumentLink>("linkType", SalesDocumentLinkType.All, l => l.LinkType, (l, v) => l.LinkType = v, createOnly: true),
        Field.SharedId<SalesDocumentLink>("targetId", l => l.TargetId),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<SalesDocumentLink>> Filters { get; } =
        new Dictionary<string, RecordFilter<SalesDocumentLink>>
        {
            ["salesDocumentId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(l => l.SalesDocumentId == id) : null,
            ["linkType"] = (q, v, _) => SalesDocumentLinkType.All.Contains(v) ? q.Where(l => l.LinkType == v) : null,
            ["targetId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(l => l.TargetId == id) : null,
        };

    protected override IOrderedQueryable<SalesDocumentLink> Order(IQueryable<SalesDocumentLink> source) =>
        source.OrderBy(l => l.LinkType).ThenBy(l => l.CreatedAt);

    // Bağın aranabilir metni yoktur (hedef adı ayrı kayıttadır).
    protected override IQueryable<SalesDocumentLink> Search(IQueryable<SalesDocumentLink> source, string term) => source.Where(_ => false);

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        SalesDocumentLink entity, JsonObject values, CancellationToken cancellationToken)
    {
        Guid? documentId = values["salesDocumentId"] is { } rawDocument ? FieldNamed("salesDocumentId").Parse(rawDocument).Value as Guid? : null;
        if (documentId is null)
        {
            throw new RecordValidationException([new RecordFieldError("salesDocumentId", ServerMessages.Validation.Required)]);
        }

        Guid? targetId = values["targetId"] is { } rawTarget ? FieldNamed("targetId").Parse(rawTarget).Value as Guid? : null;
        if (targetId is null)
        {
            throw new RecordValidationException([new RecordFieldError("targetId", ServerMessages.Validation.Required)]);
        }

        // Oluşturma anı alanı (createOnly) ApplyAsync'te atlanır; bu yüzden burada okunur ve doğrulanır.
        string? linkType = values["linkType"] is { } rawType ? FieldNamed("linkType").Parse(rawType).Value as string : null;
        if (linkType is null)
        {
            throw new RecordValidationException([new RecordFieldError("linkType", ServerMessages.Validation.Required)]);
        }

        // Rakip kaydı Fırsatlar bölümüne aittir (ADR-0062): bölüm kapalıyken rakip "yok" sayılır. Ürün bağı etkilenmez, mevcut bağ silinebilir.
        if (linkType == SalesDocumentLinkType.Competitor
            && !await Context.IsFeatureOpenAsync(CrmModule.Features.Opportunities, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("targetId", CrmMessages.SalesDocuments.TargetNotFound)]);
        }

        string? status = await Context.Data.Set<SalesDocument>().AsNoTracking().Where(d => d.Id == documentId.Value)
            .Select(d => d.Status).SingleOrDefaultAsync(cancellationToken);
        if (status is null)
        {
            throw new RecordValidationException([new RecordFieldError("salesDocumentId", CrmMessages.SalesDocuments.DocumentNotFound)]);
        }

        if (status == SalesDocumentStatus.Archived)
        {
            throw new RecordConflictException(CrmMessages.SalesDocuments.Archived);
        }

        entity.LinkType = linkType;
        entity.SalesDocumentId = documentId.Value;
        entity.TargetId = targetId.Value;
        return (values, false);
    }

    protected override async Task AppliedAsync(SalesDocumentLink entity, JsonObject values, CancellationToken cancellationToken)
    {
        // Bağ değiştirilemez; yalnızca yeni kayıtta hedef ve yinelenme denetlenir (alanlar oluşturma anında yazılır).
        bool exists = await Context.Data.Set<SalesDocumentLink>().AsNoTracking().AnyAsync(l => l.Id == entity.Id, cancellationToken);
        if (exists)
        {
            return;
        }

        bool targetFound = entity.LinkType == SalesDocumentLinkType.Competitor
            ? await Context.Data.Set<Competitor>().AnyAsync(c => c.Id == entity.TargetId, cancellationToken)
            : await Context.Data.Set<Product>().AnyAsync(p => p.Id == entity.TargetId, cancellationToken);
        if (!targetFound)
        {
            throw new RecordValidationException([new RecordFieldError("targetId", CrmMessages.SalesDocuments.TargetNotFound)]);
        }

        if (await Context.Data.Set<SalesDocumentLink>().AnyAsync(
                l => l.SalesDocumentId == entity.SalesDocumentId && l.LinkType == entity.LinkType && l.TargetId == entity.TargetId, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.SalesDocuments.LinkExists);
        }
    }

    protected override async Task BeforeDeleteAsync(SalesDocumentLink entity, CancellationToken cancellationToken)
    {
        string? status = await Context.Data.Set<SalesDocument>().AsNoTracking().Where(d => d.Id == entity.SalesDocumentId)
            .Select(d => d.Status).SingleOrDefaultAsync(cancellationToken);
        if (status == SalesDocumentStatus.Archived)
        {
            throw new RecordConflictException(CrmMessages.SalesDocuments.Archived);
        }
    }
}
