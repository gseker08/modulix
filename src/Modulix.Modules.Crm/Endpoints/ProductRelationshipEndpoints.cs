using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Ürün önerileri: <c>GET /api/crm/products/{id}/related</c> ürünün ilişkili ürünlerini tür gruplu döner (süresi dolmuş ve satışa kapalı
/// ürünler elenir). Yalnız okur; ilişki CRUD'u <c>product-relationships</c> kaynağındadır.
/// </summary>
internal static class ProductRelationshipEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        crm.MapGet("/products/{id:guid}/related", async (Guid id, ProductRelatedService service, CancellationToken ct) =>
        {
            RelatedProductsDto? result = await service.GetAsync(id, ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).RequirePermission(CrmModule.Permissions.ProductsRead);
    }
}
