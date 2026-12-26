namespace Modulix.Web.Tests;

/// <summary>
/// Sipariş teslimat ekranındaki taşıma talebi köprüsü (ADR-0038): Lojistik modülü kapalıyken <c>/api/logistics/requests/from-order</c> çağrılmaz
/// ve talep düğmesi çizilmez. Bileşen test altyapısı olmadığı için kural kaynak metinden denetlenir.
/// </summary>
public class OrderTransportBridgeTests
{
    private const string Page = "src/Modulix.Web/Pages/Orders/OrderFulfillment.razor";

    private static string Source()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, Page)))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!.FullName, Page)).ReplaceLineEndings("\n");
    }

    [Fact]
    public void Requests_are_loaded_only_when_the_logistics_module_is_enabled()
    {
        string source = Source();

        Assert.Contains("private bool CanReadTransport => Session.IsModuleEnabled(LogisticsAccess.ModuleKey)", source);
        int method = source.IndexOf("private async Task LoadTransportRequestsAsync()", StringComparison.Ordinal);
        int call = source.IndexOf("/api/logistics/requests/from-order", StringComparison.Ordinal);
        Assert.True(method >= 0 && call > method);
        Assert.Contains("!CanReadTransport", source[method..call]);
        Assert.Equal(call, source.LastIndexOf("/api/logistics/requests/from-order", StringComparison.Ordinal));
    }

    [Fact]
    public void The_request_button_is_drawn_only_when_the_logistics_module_is_enabled()
    {
        string source = Source();

        int rule = source.IndexOf("private bool CanRequestTransport(", StringComparison.Ordinal);
        Assert.True(rule >= 0);
        Assert.Contains("Session.IsModuleEnabled(LogisticsAccess.ModuleKey)", source[rule..source.IndexOf(';', rule)]);
        Assert.Contains("@if (CanRequestTransport(d))", source);
    }
}
