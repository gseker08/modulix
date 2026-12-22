using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Rakip ana kaydı (Dynamics "Competitor"): "crm.competitor". Ad tenant içinde benzersizdir (normalize ada göre: boşluk ve büyük/küçük harf
/// farkı sayılmaz); <c>NormalizedName</c> yalnızca sunucuda yazılır. Fırsat rakibi satırına bağlı rakip silinemez (409), pasifleştirilir.
/// Silme izni ayrıdır (<c>crm.competitors.delete</c>). Rakip sahipsizdir (kapsam yoktur): tenant'ın tüm rakipleri okuma izniyle görünür.
/// </summary>
internal sealed class CompetitorRecordStore(CrmStoreContext context) : CrmRecordStore<Competitor>(context), IRecordStore
{
    public override string EntityKey => CrmModule.Entities.Competitor;

    protected override string ReadPermission => CrmModule.Permissions.CompetitorsRead;

    protected override string WritePermission => CrmModule.Permissions.CompetitorsWrite;

    string? IRecordStore.PermissionFor(RecordOperation operation) => operation switch
    {
        RecordOperation.Read => ReadPermission,
        RecordOperation.Delete => CrmModule.Permissions.CompetitorsDelete,
        _ => WritePermission,
    };

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<Competitor>> Fields { get; } =
    [
        Field.Text<Competitor>("name", Competitor.NameMaxLength, c => c.Name, (c, v) => c.Name = v!, required: true),
        Field.Url<Competitor>("website", Competitor.WebsiteMaxLength, c => c.Website, (c, v) => c.Website = v),
        Field.Text<Competitor>("city", Competitor.PlaceMaxLength, c => c.City, (c, v) => c.City = v),
        Field.Text<Competitor>("country", Competitor.PlaceMaxLength, c => c.Country, (c, v) => c.Country = v),
        Field.Text<Competitor>("description", Competitor.TextMaxLength, c => c.Description, (c, v) => c.Description = v),
        Field.Text<Competitor>("strengths", Competitor.TextMaxLength, c => c.Strengths, (c, v) => c.Strengths = v),
        Field.Text<Competitor>("weaknesses", Competitor.TextMaxLength, c => c.Weaknesses, (c, v) => c.Weaknesses = v),
        Field.Text<Competitor>("opportunities", Competitor.TextMaxLength, c => c.Opportunities, (c, v) => c.Opportunities = v),
        Field.Text<Competitor>("threats", Competitor.TextMaxLength, c => c.Threats, (c, v) => c.Threats = v),
        Field.Text<Competitor>("notes", Competitor.TextMaxLength, c => c.Notes, (c, v) => c.Notes = v),
        Field.Flag<Competitor>("isActive", c => c.IsActive, (c, v) => c.IsActive = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Competitor>> Filters { get; } =
        new Dictionary<string, RecordFilter<Competitor>>
        {
            ["active"] = (q, v, _) => FilterValue.Bool(v) is { } active ? q.Where(c => c.IsActive == active) : null,
            // view=active|inactive|all (liste sekmeleri); verilmezse hepsi.
            ["view"] = (q, v, _) => v switch
            {
                "active" => q.Where(c => c.IsActive),
                "inactive" => q.Where(c => !c.IsActive),
                "all" => q,
                _ => null,
            },
        };

    protected override IOrderedQueryable<Competitor> Order(IQueryable<Competitor> source) => source.OrderBy(c => c.Name);

    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        ["name", "-name", "city", "-city", "country", "-country", "isActive", "-isActive", "createdAt", "-createdAt"];

    protected override IOrderedQueryable<Competitor> Order(IQueryable<Competitor> source, string? sort) => sort switch
    {
        "-name" => source.OrderByDescending(c => c.Name),
        "city" => source.OrderBy(c => c.City == null).ThenBy(c => c.City).ThenBy(c => c.Name),
        "-city" => source.OrderBy(c => c.City == null).ThenByDescending(c => c.City).ThenBy(c => c.Name),
        "country" => source.OrderBy(c => c.Country == null).ThenBy(c => c.Country).ThenBy(c => c.Name),
        "-country" => source.OrderBy(c => c.Country == null).ThenByDescending(c => c.Country).ThenBy(c => c.Name),
        "isActive" => source.OrderByDescending(c => c.IsActive).ThenBy(c => c.Name),
        "-isActive" => source.OrderBy(c => c.IsActive).ThenBy(c => c.Name),
        "createdAt" => source.OrderBy(c => c.CreatedAt).ThenBy(c => c.Name),
        "-createdAt" => source.OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Name),
        _ => Order(source),
    };

    protected override IQueryable<Competitor> Search(IQueryable<Competitor> source, string term) =>
        source.Where(c => c.Name.Contains(term) || (c.City != null && c.City.Contains(term)) || (c.Country != null && c.Country.Contains(term)));

    protected override async Task AppliedAsync(Competitor entity, JsonObject values, CancellationToken cancellationToken)
    {
        entity.Name = entity.Name.Trim();
        string normalized = CompetitorRules.Normalize(entity.Name);
        if (normalized.Length == 0)
        {
            throw new RecordValidationException([new RecordFieldError("name", ServerMessages.Validation.Required)]);
        }

        if (await Context.Data.Set<Competitor>().AnyAsync(c => c.Id != entity.Id && c.NormalizedName == normalized, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("name", CrmMessages.Opportunity.CompetitorNameTaken)]);
        }

        entity.NormalizedName = normalized;
    }

    protected override async Task BeforeDeleteAsync(Competitor entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<OpportunityCompetitor>().AnyAsync(c => c.CompetitorId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Opportunity.CompetitorInUse);
        }

        if (await Context.Data.Set<SalesDocumentLink>().AnyAsync(
                l => l.LinkType == SalesDocumentLinkType.Competitor && l.TargetId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.SalesDocuments.CompetitorHasDocuments);
        }
    }
}
