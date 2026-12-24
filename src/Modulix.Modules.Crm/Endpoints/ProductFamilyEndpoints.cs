using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Ürün ailesi özellikleri: <c>GET /api/crm/product-categories/{id}/properties</c> ailenin etkin (kalıtılmış ve geçersiz kılınmış)
/// özelliklerini döner; <c>GET /api/crm/product-categories/product-counts</c> ailelerin doğrudan
/// ürün sayılarını verir. Yalnız okur; tanım CRUD'u <c>product-family-properties</c>, <c>-options</c> ve <c>-overrides</c> kaynaklarındadır.
/// </summary>
internal static class ProductFamilyEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        // Sayılar türetilmiş okuma verisidir (aile kaydının alanı değil); tek toplu sorguyla gelir.
        crm.MapGet("/product-categories/product-counts", async (FamilyPropertyService service, CancellationToken ct) =>
            Results.Ok(await service.ProductCountsAsync(ct)))
            .RequirePermission(CrmModule.Permissions.ProductsRead);

        crm.MapGet("/product-categories/{id:guid}/properties", async (Guid id, FamilyPropertyService service, CancellationToken ct) =>
        {
            IReadOnlyList<EffectiveFamilyPropertyDto>? result = await service.GetEffectiveAsync(id, ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).RequirePermission(CrmModule.Permissions.ProductsRead);
    }
}
