using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Access;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Segmentasyon ayarı: okuma, yazma (kayıt boru hattı) ve fiyat alanı değişiminin önizlemesi ayar iznine bağlıdır; seçenekler (fiyat
/// alanı ve sınıf adları) firma ya da fiyat okuyanlara açıktır.
/// </summary>
internal static class SegmentationEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        crm.MapGet("/segmentation", GetAsync).RequirePermission(CoreAccess.ManageSettings);
        crm.MapPut("/segmentation", SaveAsync).RequirePermission(CoreAccess.ManageSettings);

        // Yazmaz (yolu /preview ile biter; salt okunur lisansta da çalışır).
        crm.MapPost("/segmentation/preview", PreviewAsync).RequirePermission(CoreAccess.ManageSettings);
        crm.MapGet("/segmentation/options", OptionsAsync)
            .RequireAnyPermission(CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.PricesRead);
    }

    private static async Task<IResult> GetAsync(SegmentationReader reader, CancellationToken ct) =>
        Results.Ok(await ReadAsync(reader, ct));

    private static async Task<IResult> SaveAsync(
        SaveSegmentationRequest request, SegmentationReader reader, IRecordPipeline pipeline, CancellationToken ct)
    {
        var state = await reader.ReadAsync(ct);
        if (state.Id is not null && request.Version is null)
        {
            return RecordRequests.VersionRequired();
        }

        var values = JsonSerializer.SerializeToNode(new { request.PricingField, request.Classes }, JsonSerializerOptions.Web)!.AsObject();
        var command = new RecordCommand(CrmModule.Entities.SegmentationPolicy, state.Id, values, state.Id is null ? null : request.Version);
        var result = state.Id is null ? await pipeline.CreateAsync(command, ct) : await pipeline.UpdateAsync(command, ct);
        return result.IsSuccess ? Results.Ok(await ReadAsync(reader, ct)) : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> PreviewAsync(SegmentationPreviewRequest request, SegmentationReader reader, CancellationToken ct) =>
        SegmentationRules.PricingFields.Contains(request.PricingField)
            ? Results.Ok(await reader.PreviewAsync(request.PricingField, ct))
            : Results.UnprocessableEntity();

    private static async Task<IResult> OptionsAsync(SegmentationReader reader, CancellationToken ct)
    {
        var state = await reader.ReadAsync(ct);
        return Results.Ok(new SegmentationOptionsDto(state.PricingField, Dtos(state)));
    }

    private static async Task<SegmentationSettingsDto> ReadAsync(SegmentationReader reader, CancellationToken ct)
    {
        var state = await reader.ReadAsync(ct);
        return new SegmentationSettingsDto(state.PricingField, Dtos(state), state.Version, await reader.PublishedListCountsAsync(ct));
    }

    private static IReadOnlyList<CustomerClassDto> Dtos(SegmentationState state) =>
        [.. state.Classes.Select(c => new CustomerClassDto(c.Key, c.Name, c.Active))];
}
