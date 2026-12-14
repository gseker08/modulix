using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Pricing;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Fiyatlandırma uç noktaları (ADR-0018): fiyat listesi, satır, vergi, kur, paket bileşeni ve indirim politikası CRUD'u ortak kayıt
/// boru hattından geçer. <c>POST /api/crm/pricing/calculate</c> tek sunucu tarafı fiyat hesabıdır (fiyat seçimi, birim dönüşümü,
/// indirim, vergi, yuvarlama, isteğe bağlı kur); hata kararlı bir <c>code</c> ile 422 döner. Hesap veri değiştirmez, maliyet dönmez.
/// </summary>
internal static class PricingEndpoints
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public static void Map(RouteGroupBuilder crm)
    {
        ResourceEndpoints.MapResource<TaxRateDto, SaveTaxRateRequest>(crm, "/api/crm", "tax-rates", CrmModule.Entities.TaxRate,
            CrmModule.Permissions.PricesRead, CrmModule.Permissions.PricesWrite);
        ResourceEndpoints.MapResource<PriceListDto, SavePriceListRequest>(crm, "/api/crm", "price-lists", CrmModule.Entities.PriceList,
            CrmModule.Permissions.PricesRead, CrmModule.Permissions.PricesWrite);
        ResourceEndpoints.MapResource<PriceListItemDto, SavePriceListItemRequest>(crm, "/api/crm", "price-list-items", CrmModule.Entities.PriceListItem,
            CrmModule.Permissions.PricesRead, CrmModule.Permissions.PricesWrite);
        ResourceEndpoints.MapResource<SurchargeRuleDto, SaveSurchargeRuleRequest>(crm, "/api/crm", "surcharge-rules", CrmModule.Entities.SurchargeRule,
            CrmModule.Permissions.PricesRead, CrmModule.Permissions.PricesWrite);
        ResourceEndpoints.MapResource<ProductComponentDto, SaveProductComponentRequest>(crm, "/api/crm", "product-components", CrmModule.Entities.ProductComponent,
            CrmModule.Permissions.ProductsRead, CrmModule.Permissions.ProductsWrite);
        ResourceEndpoints.MapResource<ProductRelationshipDto, SaveProductRelationshipRequest>(crm, "/api/crm", "product-relationships", CrmModule.Entities.ProductRelationship,
            CrmModule.Permissions.ProductsRead, CrmModule.Permissions.ProductsWrite);
        ResourceEndpoints.MapResource<ProductFamilyPropertyDto, SaveProductFamilyPropertyRequest>(crm, "/api/crm", "product-family-properties", CrmModule.Entities.ProductFamilyProperty,
            CrmModule.Permissions.ProductsRead, CrmModule.Permissions.ProductsWrite);
        ResourceEndpoints.MapResource<ProductFamilyPropertyOptionDto, SaveProductFamilyPropertyOptionRequest>(crm, "/api/crm", "product-family-property-options", CrmModule.Entities.ProductFamilyPropertyOption,
            CrmModule.Permissions.ProductsRead, CrmModule.Permissions.ProductsWrite);
        ResourceEndpoints.MapResource<ProductFamilyPropertyOverrideDto, SaveProductFamilyPropertyOverrideRequest>(crm, "/api/crm", "product-family-property-overrides", CrmModule.Entities.ProductFamilyPropertyOverride,
            CrmModule.Permissions.ProductsRead, CrmModule.Permissions.ProductsWrite);
        ResourceEndpoints.MapResource<DiscountPolicyDto, SaveDiscountPolicyRequest>(crm, "/api/crm", "discount-policies", CrmModule.Entities.DiscountPolicy,
            CrmModule.Permissions.PricesRead, CrmModule.Permissions.PricesWrite);
        ResourceEndpoints.MapResource<DiscountListDto, SaveDiscountListRequest>(crm, "/api/crm", "discount-lists", CrmModule.Entities.DiscountList,
            CrmModule.Permissions.PricesRead, CrmModule.Permissions.PricesWrite);
        ResourceEndpoints.MapResource<DiscountListRangeDto, SaveDiscountListRangeRequest>(crm, "/api/crm", "discount-list-ranges", CrmModule.Entities.DiscountListRange,
            CrmModule.Permissions.PricesRead, CrmModule.Permissions.PricesWrite);

        crm.MapPost("/pricing/calculate", CalculateAsync).RequirePermission(CrmModule.Permissions.PricesRead);

        // Yazmaz (yolu /preview ile biter; salt okunur lisansta da çalışır). Maliyet tabanlı yöntemde maliyet izni ayrıca serviste denetlenir.
        crm.MapPost("/pricing/price-list-items/preview", PreviewItemAsync).RequirePermission(CrmModule.Permissions.PricesRead);
    }

    private static async Task<IResult> PreviewItemAsync(
        PriceItemPreviewRequestDto request, IPriceItemResolver resolver, ICurrentAccess access, CancellationToken ct)
    {
        if (!PricingRules.PricingMethods.Contains(request.PricingMethod) || request.PricingMethod == PricingRules.PricingAmount)
        {
            return Results.Json(new PriceCalculationErrorDto(PricingErrors.InvalidRule, "Önizleme için hesaplanabilir bir fiyat yöntemi seçin."), Json,
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        bool costBased = PricingRules.IsCostBased(request.PricingMethod);
        if (costBased && !await access.HasPermissionAsync(CrmModule.Permissions.ProductCostsRead, ct))
        {
            return Results.Json(new PriceCalculationErrorDto("forbidden", "Maliyet tabanlı yöntem için maliyet görme izni gerekir."), Json,
                statusCode: StatusCodes.Status403Forbidden);
        }

        string? currency = await resolver.ListCurrencyAsync(request.PriceListId, ct);
        if (currency is null)
        {
            return Results.Json(new PriceCalculationErrorDto("price-list-not-found", "Fiyat listesi bulunamadı."), Json, statusCode: StatusCodes.Status404NotFound);
        }

        PriceItemResult result = await resolver.ResolveAsync(
            new PriceItemRequest(currency, request.ProductId, request.UnitId, request.PricingMethod, costBased ? request.CostPercent : request.Percent,
                request.RoundingPolicy, request.RoundingOption, request.RoundingAmount),
            ct);
        if (!result.IsSuccess)
        {
            int status = result.ErrorCode == PriceCalculationErrors.ProductNotFound ? StatusCodes.Status404NotFound : StatusCodes.Status422UnprocessableEntity;
            return Results.Json(new PriceCalculationErrorDto(result.ErrorCode!, result.ErrorMessage!), Json, statusCode: status);
        }

        return Results.Ok(new PriceItemPreviewDto(result.ItemUnitPrice!.Value, result.BaseUnitPrice!.Value, result.RoundingDifference!.Value, result.MethodDescription!));
    }

    private static async Task<IResult> CalculateAsync(PriceCalculationRequestDto request, IPriceCalculator calculator, CancellationToken ct)
    {
        var outcome = await calculator.CalculateAsync(
            new PriceCalculationRequest(
                request.ProductId, request.Quantity, request.Currency, request.UnitId, request.At, request.PriceListId, request.CompanyId,
                request.Segment, request.DiscountPolicyIds, request.ManualDiscountPercent, request.DisplayCurrency),
            ct);

        if (!outcome.IsSuccess)
        {
            var status = outcome.Code == PriceCalculationErrors.ProductNotFound ? StatusCodes.Status404NotFound : StatusCodes.Status422UnprocessableEntity;
            return Results.Json(new PriceCalculationErrorDto(outcome.Code!, outcome.Message!), Json, statusCode: status);
        }

        return Results.Ok(JsonSerializer.Deserialize<PriceCalculationDto>(JsonSerializer.Serialize(outcome.Line, Json), Json));
    }
}
