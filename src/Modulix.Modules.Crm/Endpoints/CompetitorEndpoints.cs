using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Rakip uç noktaları (/api/crm/competitors). CRUD kayıt boru hattındandır (silme ayrı izinle); etkin/pasif durumu <c>isActive</c> ile PUT'ta değişir.
/// Özet (<c>/{id}/summary</c>) fırsat sayılarını ve listesini yine kayıt boru hattı üzerinden, yani çağıranın fırsat okuma izni, veri kapsamı ve
/// tutar alanı güvenliğiyle üretir; doğrudan veritabanı sayımı yoktur.
/// </summary>
internal static class CompetitorEndpoints
{
    private static readonly IReadOnlySet<string> AmountFields = new HashSet<string> { "amount", "currency" };

    public static void Map(RouteGroupBuilder crm)
    {
        ResourceEndpoints.MapResource<CompetitorDto, SaveCompetitorRequest>(crm, "/api/crm", "competitors", CrmModule.Entities.Competitor,
            CrmModule.Permissions.CompetitorsRead, CrmModule.Permissions.CompetitorsWrite, deletePermission: CrmModule.Permissions.CompetitorsDelete);
        crm.MapGet("/competitors/{id:guid}/summary", SummaryAsync).RequirePermission(CrmModule.Permissions.CompetitorsRead);
    }

    // Bölüm okunamıyorsa (fırsat izni/lisans) null; beklenmeyen hata sessizce sıfır gösterilmez.
    private static bool Readable<T>(RecordResult<T> result) =>
        result.IsSuccess
            ? true
            : result.Error!.Code is RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed
                ? false
                : throw new InvalidOperationException($"Özet hesaplanamadı: {result.Error.Message}");

    private static Task<RecordResult<RecordPage>> QueryAsync(IRecordPipeline pipeline, Dictionary<string, string> filters, int pageSize, CancellationToken ct) =>
        pipeline.QueryAsync(new RecordQuery(CrmModule.Entities.Opportunity, 1, pageSize, Filters: filters), ct);

    private static async Task<int?> CountAsync(IRecordPipeline pipeline, string filterName, string filterValue, string? extraName, string? extraValue, CancellationToken ct)
    {
        var filters = new Dictionary<string, string> { [filterName] = filterValue };
        if (extraName is not null)
        {
            filters[extraName] = extraValue!;
        }

        var result = await QueryAsync(pipeline, filters, 1, ct);
        return Readable(result) ? result.Value!.TotalCount : null;
    }

    public static async Task<IResult> SummaryAsync(Guid id, IRecordPipeline pipeline, IRecordAccess access, CancellationToken ct)
    {
        // Başka tenant'ın ya da olmayan rakip 404.
        var competitor = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Competitor, id), ct);
        if (!competitor.IsSuccess)
        {
            return RecordProblems.ToProblem(competitor.Error!);
        }

        string key = id.ToString();
        var encounteredFilters = new Dictionary<string, string> { ["competitorId"] = key };
        var listing = await QueryAsync(pipeline, encounteredFilters, CompetitorSummaryLimits.Opportunities, ct);
        if (!Readable(listing))
        {
            return Results.Ok(new CompetitorSummaryDto(null, null, null, null, null, false));
        }

        int? won = await CountAsync(pipeline, "competitorId", key, "status", "Won", ct);
        int? lost = await CountAsync(pipeline, "lostToCompetitorId", key, null, null, ct);
        int? open = await CountAsync(pipeline, "competitorId", key, "live", "true", ct);

        // Tutar hassas alandır (Y8b): izin yoksa alan hiç dönmez (sıfır gösterilmez).
        var hidden = await access.GetHiddenFieldsAsync(CrmModule.Entities.Opportunity, AmountFields, ct);
        bool amountsVisible = !hidden.Contains("amount");

        // "Kazanan" bayrağı yalnızca listelenen fırsatlar için sorulur; rakibe kaybedilen kayıt sayısı sayfa sınırını aşsa da doğru kalır.
        HashSet<Guid> lostToThis = [];
        if (listing.Value!.Items.Count > 0)
        {
            var lostFilters = new Dictionary<string, string>
            {
                ["lostToCompetitorId"] = key,
                ["ids"] = string.Join(',', listing.Value.Items.Select(i => i.Id)),
            };
            var lostListing = await QueryAsync(pipeline, lostFilters, CompetitorSummaryLimits.Opportunities, ct);
            lostToThis = Readable(lostListing) ? [.. lostListing.Value!.Items.Select(i => i.Id)] : [];
        }

        var items = listing.Value!.Items.Select(i => new CompetitorOpportunityDto(
            i.Id,
            Text(i.Values, "opportunityNumber"),
            Text(i.Values, "title") ?? string.Empty,
            Guid.TryParse(Text(i.Values, "companyId"), out var companyId) ? companyId : Guid.Empty,
            Text(i.Values, "stage") ?? string.Empty,
            Text(i.Values, "status") ?? string.Empty,
            DateOnly.TryParse(Text(i.Values, "expectedCloseDate"), out var close) ? close : null,
            amountsVisible && i.Values["amount"] is JsonValue amount && amount.TryGetValue(out decimal value) ? value : null,
            amountsVisible ? Text(i.Values, "currency") : null,
            lostToThis.Contains(i.Id))).ToList();

        return Results.Ok(new CompetitorSummaryDto(
            listing.Value.TotalCount, won, lost, open, items, listing.Value.TotalCount > items.Count));
    }

    private static string? Text(JsonObject values, string name) =>
        values[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
