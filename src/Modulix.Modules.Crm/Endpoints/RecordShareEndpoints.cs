using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Kayıt paylaşımı uçları (ADR-0069): her ana kayıt türü için <c>GET|PUT /{tür}/{id}/shares</c> ve <c>DELETE /{tür}/{id}/shares/{shareId}</c>.
/// Tür izni <c>crm.&lt;tür&gt;.share</c> (GET dahil) uçta denetlenir; kaydın okunabilirliği (404), paylaşma yetkisi (403), hak yükseltme (403) ve
/// hedef doğrulaması (422) <see cref="IRecordShareService"/>'tedir. Kimlik ve tenant oturumdandır.
/// </summary>
internal static class RecordShareEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        MapType(crm, "companies", CrmModule.Entities.Company, CrmModule.Permissions.CompaniesShare);
        MapType(crm, "contacts", CrmModule.Entities.Contact, CrmModule.Permissions.ContactsShare);
        MapType(crm, "leads", CrmModule.Entities.Lead, CrmModule.Permissions.LeadsShare);
        MapType(crm, "opportunities", CrmModule.Entities.Opportunity, CrmModule.Permissions.OpportunitiesShare);
        MapType(crm, "quotes", CrmModule.Entities.Quote, CrmModule.Permissions.QuotesRecordShare);
        MapType(crm, "activities", CrmModule.Entities.Activity, CrmModule.Permissions.ActivitiesShare);
    }

    private static void MapType(RouteGroupBuilder crm, string route, string entityKey, string permission)
    {
        var shares = crm.MapGroup($"/{route}/{{id:guid}}/shares");

        shares.MapGet(string.Empty, async (Guid id, IRecordShareService service, CancellationToken ct) =>
        {
            var result = await service.ListAsync(entityKey, id, ct);
            return result.IsSuccess
                ? Results.Ok(result.Value!.Select(ToDto).ToList())
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(permission);

        shares.MapPut(string.Empty, async (Guid id, SaveRecordShareRequest request, IRecordShareService service, CancellationToken ct) =>
        {
            // Bilinmeyen hedef türü ve geçersiz hak servise ham taşınır; servis 422 üretir (enum dönüşümü değeri bozmaz).
            var result = await service.SetAsync(
                entityKey, id, (RecordShareTargetKind)request.TargetKind, request.TargetId, (RecordShareRights)request.Rights, ct);
            return result.IsSuccess ? Results.Ok(ToDto(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(permission);

        shares.MapDelete("/{shareId:guid}", async (Guid id, Guid shareId, IRecordShareService service, CancellationToken ct) =>
        {
            var result = await service.RemoveAsync(entityKey, id, shareId, ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(permission);
    }

    private static RecordShareDto ToDto(RecordShareEntryDto entry) =>
        new(entry.Id, (int)entry.TargetKind, entry.TargetId, entry.TargetName, (int)entry.Rights, entry.GrantedByName, entry.CreatedAt);
}
