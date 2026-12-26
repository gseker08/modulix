namespace Modulix.Web.Tests;

/// <summary>
/// Sipariş teslimatından depodan çıkış ekranları (ADR-0032): düğme ve bilgi Depo modülü ile izne bağlıdır, teslim formu çıkıştan ön dolmaz,
/// kayıt tekrar anahtarıyla gönderilir. Bileşen test altyapısı olmadığı için kural kaynak metinden denetlenir.
/// </summary>
public class OrderStockIssueScreenTests
{
    private const string Fulfillment = "src/Modulix.Web/Pages/Orders/OrderFulfillment.razor";
    private const string Issue = "src/Modulix.Web/Pages/Warehouse/OrderStockIssue.razor";

    private static string Source(string file)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, file)))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!.FullName, file)).ReplaceLineEndings("\n");
    }

    private static string Between(string source, string start, string end)
    {
        int from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        int to = source.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(to > from, end);
        return source[from..to];
    }

    [Fact]
    public void Issues_are_loaded_only_with_the_warehouse_module_and_read_permission()
    {
        string source = Source(Fulfillment);

        Assert.Contains("private bool CanReadStockIssues => Session.IsModuleEnabled(WarehouseAccess.ModuleKey) && Session.Can(WarehouseAccess.MovementsRead);", source);
        Assert.Contains("!CanReadStockIssues", Between(source, "private async Task LoadStockIssuesAsync()", "/api/warehouse/order-issues/"));
    }

    [Fact]
    public void The_issue_button_needs_an_approved_order_an_open_delivery_the_module_and_the_permissions()
    {
        string source = Source(Fulfillment);

        string rule = Between(source, "private bool CanIssueStock(", ";");
        Assert.Contains("d.Status is \"Planned\" or \"Delivered\"", rule);
        Assert.Contains("orderApproved", rule);
        Assert.Contains("HasStockIssuePermissions", rule);
        string permissions = Between(source, "private bool HasStockIssuePermissions", ";");
        Assert.Contains("Session.IsModuleEnabled(WarehouseAccess.ModuleKey)", permissions);
        foreach (string permission in new[] { "MovementsWrite", "MovementsRead", "LotsRead", "StockItemsRead", "LocationsRead" })
        {
            Assert.Contains($"Session.Can(WarehouseAccess.{permission})", permissions);
        }
        Assert.Contains("@if (CanIssueStock(d))", source);
    }

    [Fact]
    public void The_deliver_form_is_not_prefilled_from_stock_issues()
    {
        string choose = Between(Source(Fulfillment), "private void ChooseDelivery(", "private async Task RunDeliveryAsync()");

        Assert.DoesNotContain("stockIssues", choose);
        Assert.DoesNotContain("IssuesOf", choose);
    }

    [Fact]
    public void The_issue_page_requires_the_write_permission_and_keeps_one_idempotency_key()
    {
        string source = Source(Issue);

        Assert.Contains("<AuthGate Module=\"@WarehouseAccess.ModuleKey\" Permission=\"@WarehouseAccess.MovementsWrite\">", source);
        Assert.Contains("idempotencyKey = Guid.NewGuid();", source);
        Assert.Equal(source.IndexOf("Guid.NewGuid()", StringComparison.Ordinal), source.LastIndexOf("Guid.NewGuid()", StringComparison.Ordinal));
        Assert.DoesNotContain("Guid.NewGuid()", source[source.IndexOf("private async Task SaveAsync()", StringComparison.Ordinal)..]);
    }
}
