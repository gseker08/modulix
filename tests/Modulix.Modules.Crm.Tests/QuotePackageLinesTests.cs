using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Paket bileşen satırı miktar kuralları (veritabanı gerektirmez).</summary>
public class QuotePackageLinesTests
{
    [Theory]
    [InlineData(2, 3, 6)]
    [InlineData(0.5, 3, 1.5)]
    [InlineData(1, 1, 1)]
    [InlineData(2.5, 0, 0)]
    public void ChildQuantity_multiplies_component_by_package_quantity(double component, double package, double expected) =>
        Assert.Equal((decimal)expected, QuotePackageLines.ChildQuantity((decimal)component, (decimal)package));

    [Theory]
    [InlineData(6, 3, 5, 10)]
    [InlineData(1.5, 3, 6, 3)]
    [InlineData(4, 0, 5, 4)]
    [InlineData(4, -1, 5, 4)]
    public void ScaledQuantity_scales_proportionally_and_keeps_quantity_when_old_package_quantity_is_not_positive(double child, double oldPackage, double newPackage, double expected) =>
        Assert.Equal((decimal)expected, QuotePackageLines.ScaledQuantity((decimal)child, (decimal)oldPackage, (decimal)newPackage));
}
