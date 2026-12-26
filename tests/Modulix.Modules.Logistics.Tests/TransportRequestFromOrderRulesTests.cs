using Modulix.Modules.Logistics.Domain;
using Modulix.Modules.Logistics.Lifecycle;
using Modulix.Modules.Orders.Contracts.Shipping;

namespace Modulix.Modules.Logistics.Tests;

/// <summary>
/// ADR-0038 (siparişten taşıma talebi): köprünün saf kuralları. Dış referansın sütun sınırına sığması ve teslimat kimliğinin geri okunması,
/// yük tanımı ön dolumunun yalnızca sipariş numarası ve kalem adı, miktar, birimden kurulup sınıra kırpılması.
/// </summary>
public class TransportRequestFromOrderRulesTests
{
    private static readonly Guid Order = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Delivery = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    [Fact]
    public void External_ref_joins_order_delivery_and_suffix_and_fits_the_column()
    {
        string reference = TransportRequestFromOrderRules.ExternalRef(Order, Delivery, Guid.NewGuid());

        Assert.Equal(98, reference.Length);
        Assert.True(reference.Length <= TransportRequest.ExternalRefMaxLength);
        Assert.StartsWith(TransportRequestFromOrderRules.DeliveryPrefix(Order, Delivery), reference);
        Assert.Equal(TransportRequestFromOrderRules.DeliveryPrefixLength, TransportRequestFromOrderRules.DeliveryPrefix(Order, Delivery).Length);
        Assert.Equal(Delivery, TransportRequestFromOrderRules.DeliveryIdOf(reference));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("a/b/c")]
    public void Delivery_id_is_not_read_from_other_references(string? reference) =>
        Assert.Null(TransportRequestFromOrderRules.DeliveryIdOf(reference));

    [Fact]
    public void Cargo_description_uses_order_number_line_name_quantity_and_unit()
    {
        Assert.Equal("SP-1: Sunucu 2 adet, Kablo 1.5", TransportRequestFromOrderRules.CargoDescription(
            "SP-1", [new ShippableDeliveryLine(" Sunucu ", 2.0000m, "adet"), new ShippableDeliveryLine("Kablo", 1.5m, null), new ShippableDeliveryLine(" ", 1m, "adet")]));
        Assert.Equal("SP-1", TransportRequestFromOrderRules.CargoDescription("SP-1", []));
        Assert.Equal(CargoEntity.TextMaxLength, TransportRequestFromOrderRules.CargoDescription(
            "SP-1", [new ShippableDeliveryLine(new string('a', 3000), 1m, null)]).Length);
    }
}
