using Modulix.Shared.Orders;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

public class OrderPackageLinesTests
{
    [Fact]
    public void Components_are_arranged_right_below_their_package()
    {
        OrderLineDto package = Line(1, 100m);
        OrderLineDto other = Line(2, 50m);
        OrderLineDto component = Line(3, 0m, package.SourceQuoteLineKey);
        // Finans yetkisi olmayan kullanıcıda tutarlar boş gelir.
        OrderLineDto hidden = Line(4, null, package.SourceQuoteLineKey);
        List<OrderLineDto> lines = [package, other, component, hidden];

        HashSet<Guid> components = OrderPackageLines.Components(lines);

        Assert.Equal([component.Id, hidden.Id], components.OrderBy(id => id == hidden.Id));
        Assert.Equal([1, 3, 4, 2], OrderPackageLines.Arrange(lines, components).Select(l => l.Position));
    }

    [Fact]
    public void Lines_without_their_package_or_with_an_amount_are_not_components()
    {
        OrderLineDto package = Line(1, 100m);
        OrderLineDto priced = Line(2, 10m, package.SourceQuoteLineKey);
        OrderLineDto orphan = Line(3, 0m, Guid.NewGuid());
        List<OrderLineDto> lines = [package, priced, orphan];

        HashSet<Guid> components = OrderPackageLines.Components(lines);

        Assert.Empty(components);
        Assert.Equal([1, 2, 3], OrderPackageLines.Arrange(lines, components).Select(l => l.Position));
    }

    private static OrderLineDto Line(int position, decimal? amount, Guid? parent = null) => new(
        Guid.NewGuid(), 1, Guid.Empty, position, "Product", parent, null, null, null, $"Satır {position}", null, 1m, 1m, null,
        amount, amount, amount, 20m, amount, amount, amount, null, Guid.Empty, Guid.NewGuid(), 0m, 0m, false, null);
}
