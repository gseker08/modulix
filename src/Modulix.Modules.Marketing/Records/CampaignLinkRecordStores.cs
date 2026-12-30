using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Marketing.Domain;

namespace Modulix.Modules.Marketing.Records;

/// <summary>
/// Kampanyanın CRM kayıtlarına bağları (hedef ürün, satış belgesi) için ortak kurallar. Görünürlük kampanyanın sorumlusuna bağlıdır. Bağ yalnızca
/// eklenir ve kaldırılır; arşivli kampanyada ikisi de yapılmaz. Eklenen CRM kaydı çağıranın okuyabildiği ve seçilebilir bir kayıt olmalıdır.
/// </summary>
internal abstract class CampaignLinkRecordStore<TEntity>(MarketingStoreContext context, IServiceProvider services) : MarketingRecordStore<TEntity>(context)
    where TEntity : MarketingEntity, new()
{
    protected override string ReadPermission => MarketingModule.Permissions.CampaignsRead;

    protected override string WritePermission => MarketingModule.Permissions.CampaignsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override bool UsesScope => true;

    protected override string ScopeEntityKey => MarketingModule.Entities.Campaign;

    protected abstract CampaignReferenceKind Kind { get; }

    protected abstract string TargetField { get; }

    protected abstract int Limit { get; }

    protected abstract Guid CampaignOf(TEntity entity);

    protected abstract Guid TargetOf(TEntity entity);

    /// <summary>Kampanyadaki bağ sayısı.</summary>
    protected abstract Task<int> CountAsync(Guid campaignId, CancellationToken cancellationToken);

    protected abstract Task<bool> ExistsAsync(Guid campaignId, Guid targetId, CancellationToken cancellationToken);

    protected override IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source) => source.OrderBy(e => e.CreatedAt);

    protected override IQueryable<TEntity> Search(IQueryable<TEntity> source, string term) => source;

    protected override Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        CampaignChildRules.IsInScopeAsync(Context, record, owners, cancellationToken);

    protected override async Task AppliedAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (!isNew)
        {
            throw new RecordConflictException(MarketingMessages.Link.UpdateNotAllowed);
        }

        // Aşağıdaki denetimler bağın varlığını, sınırı ve arşiv durumunu yanıtla belli eder; boru hattının kapsam denetimi depodan sonra çalıştığı
        // için kapsam burada önce doğrulanır.
        Guid campaignId = CampaignOf(entity);
        await EnsureCampaignInScopeAsync(campaignId, cancellationToken);

        Guid targetId = TargetOf(entity);
        if (targetId == Guid.Empty)
        {
            throw new RecordValidationException([new RecordFieldError(TargetField, ServerMessages.Validation.Required)]);
        }

        await EnsureOpenAsync(campaignId, cancellationToken);
        if (await ExistsAsync(campaignId, targetId, cancellationToken))
        {
            throw new RecordConflictException(MarketingMessages.Link.AlreadyLinked);
        }

        if (await CountAsync(campaignId, cancellationToken) >= Limit)
        {
            throw new RecordConflictException(MarketingMessages.Link.TooMany(Limit.ToString()));
        }

        // Sözleşme boru hattına bağlı olduğundan kurucuda değil burada çözülür (döngüsel bağımlılık olmaz).
        var references = (ICampaignReferences)services.GetService(typeof(ICampaignReferences))!;
        var reference = (await references.ResolveAsync(Kind, [targetId], cancellationToken)).Single();
        if (reference.State != CampaignReferenceState.Selectable)
        {
            throw new RecordValidationException([new RecordFieldError(TargetField,
                reference.State == CampaignReferenceState.Inactive ? MarketingMessages.Link.Inactive : MarketingMessages.Link.Inaccessible)]);
        }
    }

    protected override Task BeforeDeleteAsync(TEntity entity, CancellationToken cancellationToken) => EnsureOpenAsync(CampaignOf(entity), cancellationToken);

    /// <summary>Çağıranın güncelleme kapsamı dışındaki kampanya, var olmayan kampanya ile aynı yanıtı alır.</summary>
    private async Task EnsureCampaignInScopeAsync(Guid campaignId, CancellationToken cancellationToken)
    {
        if (await Context.Access.GetOwnersAsync(MarketingModule.Entities.Campaign, RecordScopeOperation.Update, cancellationToken) is not { } owners)
        {
            return;
        }

        var ids = owners.Select(o => (Guid?)o).ToList();
        if (!await Context.Data.Set<Campaign>().AsNoTracking().AnyAsync(c => c.Id == campaignId && ids.Contains(c.OwnerId), cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("campaignId", MarketingMessages.NotFound.Campaign)]);
        }
    }

    private async Task EnsureOpenAsync(Guid campaignId, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<Campaign>().AsNoTracking().AnyAsync(c => c.Id == campaignId && c.Status == CampaignStatuses.Archived, cancellationToken))
        {
            throw new RecordConflictException(MarketingMessages.Link.ArchivedLocked);
        }
    }
}

/// <summary>Kampanyanın hedef ürünü.</summary>
internal sealed class CampaignProductRecordStore(MarketingStoreContext context, IServiceProvider services)
    : CampaignLinkRecordStore<CampaignProduct>(context, services)
{
    public override string EntityKey => MarketingModule.Entities.CampaignProduct;

    protected override CampaignReferenceKind Kind => CampaignReferenceKind.Product;

    protected override string TargetField => "productId";

    protected override int Limit => CampaignProduct.MaxPerCampaign;

    protected override IReadOnlyList<RecordField<CampaignProduct>> Fields { get; } =
    [
        Field.Reference<CampaignProduct, Campaign>("campaignId", MarketingMessages.NotFound.Campaign, p => p.CampaignId, (p, v) => p.CampaignId = v ?? Guid.Empty, required: true, createOnly: true),
        Field.Id<CampaignProduct>("productId", p => p.ProductId == Guid.Empty ? null : p.ProductId, (p, v) => p.ProductId = v ?? Guid.Empty),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<CampaignProduct>> Filters { get; } = new Dictionary<string, RecordFilter<CampaignProduct>>
    {
        ["campaignId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.CampaignId == id) : null,
    };

    protected override Guid CampaignOf(CampaignProduct entity) => entity.CampaignId;

    protected override Guid TargetOf(CampaignProduct entity) => entity.ProductId;

    protected override Task<int> CountAsync(Guid campaignId, CancellationToken cancellationToken) =>
        Context.Data.Set<CampaignProduct>().CountAsync(p => p.CampaignId == campaignId, cancellationToken);

    protected override Task<bool> ExistsAsync(Guid campaignId, Guid targetId, CancellationToken cancellationToken) =>
        Context.Data.Set<CampaignProduct>().AsNoTracking().AnyAsync(p => p.CampaignId == campaignId && p.ProductId == targetId, cancellationToken);

    protected override IQueryable<CampaignProduct> ScopeToOwners(IQueryable<CampaignProduct> source, IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(o => (Guid?)o).ToList();
        var campaigns = Context.Data.Set<Campaign>().AsNoTracking();
        return source.Where(p => campaigns.Any(c => c.Id == p.CampaignId && ids.Contains(c.OwnerId)));
    }
}

/// <summary>Kampanyanın satış belgesi bağı.</summary>
internal sealed class CampaignDocumentRecordStore(MarketingStoreContext context, IServiceProvider services)
    : CampaignLinkRecordStore<CampaignDocument>(context, services)
{
    public override string EntityKey => MarketingModule.Entities.CampaignDocument;

    protected override CampaignReferenceKind Kind => CampaignReferenceKind.SalesDocument;

    protected override string TargetField => "salesDocumentId";

    protected override int Limit => CampaignDocument.MaxPerCampaign;

    protected override IReadOnlyList<RecordField<CampaignDocument>> Fields { get; } =
    [
        Field.Reference<CampaignDocument, Campaign>("campaignId", MarketingMessages.NotFound.Campaign, d => d.CampaignId, (d, v) => d.CampaignId = v ?? Guid.Empty, required: true, createOnly: true),
        Field.Id<CampaignDocument>("salesDocumentId", d => d.SalesDocumentId == Guid.Empty ? null : d.SalesDocumentId, (d, v) => d.SalesDocumentId = v ?? Guid.Empty),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<CampaignDocument>> Filters { get; } = new Dictionary<string, RecordFilter<CampaignDocument>>
    {
        ["campaignId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.CampaignId == id) : null,
    };

    protected override Guid CampaignOf(CampaignDocument entity) => entity.CampaignId;

    protected override Guid TargetOf(CampaignDocument entity) => entity.SalesDocumentId;

    protected override Task<int> CountAsync(Guid campaignId, CancellationToken cancellationToken) =>
        Context.Data.Set<CampaignDocument>().CountAsync(d => d.CampaignId == campaignId, cancellationToken);

    protected override Task<bool> ExistsAsync(Guid campaignId, Guid targetId, CancellationToken cancellationToken) =>
        Context.Data.Set<CampaignDocument>().AsNoTracking().AnyAsync(d => d.CampaignId == campaignId && d.SalesDocumentId == targetId, cancellationToken);

    protected override IQueryable<CampaignDocument> ScopeToOwners(IQueryable<CampaignDocument> source, IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(o => (Guid?)o).ToList();
        var campaigns = Context.Data.Set<Campaign>().AsNoTracking();
        return source.Where(d => campaigns.Any(c => c.Id == d.CampaignId && ids.Contains(c.OwnerId)));
    }
}
