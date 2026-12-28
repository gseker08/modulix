using Xunit;

namespace Modulix.Web.Tests;

/// <summary>Kayıt detayının üst alanı (28.12.2026 kararı): iki sekme sırası alt alta gelmez, işlemler başlıktaki menüdedir.</summary>
public class RecordHeaderLayoutTests
{
    [Theory]
    [InlineData("Components/CompanyEditor.razor", "Embedded")]
    [InlineData("Components/ContactEditor.razor", "Embedded")]
    [InlineData("Components/LeadEditor.razor", "Embedded")]
    [InlineData("Components/OpportunityEditor.razor", "Embedded")]
    [InlineData("Pages/Crm/QuoteDetail.razor", "quote is not null")]
    [InlineData("Pages/Crm/CompetitorDetail.razor", "ShowTabs")]
    [InlineData("Pages/Contracts/ContractDetail.razor", "contract is not null")]
    [InlineData("Pages/Accounting/PaymentDetail.razor", "true")]
    public void Form_InsideTabbedPage_DrawsSectionsOnTheSide(string file, string condition)
    {
        Assert.Contains($"<LayoutForm Nested=\"{condition}\"", Read(file), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Pages/Crm/QuoteDetail.razor")]
    [InlineData("Pages/Crm/LeadDetail.razor")]
    [InlineData("Pages/Contracts/ContractDetail.razor")]
    public void StatusActions_LiveInHeaderMenu(string file)
    {
        string source = Read(file);
        int menu = source.IndexOf("<HeaderActions", StringComparison.Ordinal);

        Assert.InRange(menu, source.IndexOf("class=\"header-actions\"", StringComparison.Ordinal), source.IndexOf("<TabBar", StringComparison.Ordinal));
        Assert.DoesNotContain("actions-title", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Pages/Orders/OrderDetail.razor", "OrderActionsPanel")]
    [InlineData("Pages/Support/TicketDetail.razor", "TicketActionsPanel")]
    public void ActionPanels_DrawHeaderMenu(string page, string panel)
    {
        string source = Read(page);

        Assert.InRange(source.IndexOf($"<{panel} ", StringComparison.Ordinal), source.IndexOf("class=\"header-actions\"", StringComparison.Ordinal), source.IndexOf("<TabBar", StringComparison.Ordinal));
        Assert.Contains("Failed=", source, StringComparison.Ordinal);
        Assert.Contains("Blocked=\"Blocked\"", Read($"Components/{panel}.razor"), StringComparison.Ordinal);
    }

    [Fact]
    public void BlockedActions_StayReadableInMenu()
    {
        Assert.Contains("Blocked=\"BlockedActions\"", Read("Pages/Crm/QuoteDetail.razor"), StringComparison.Ordinal);
        Assert.Contains("Blocked=\"BlockedActions\"", Read("Pages/Contracts/ContractDetail.razor"), StringComparison.Ordinal);
        Assert.Contains("common.blockedActions", Read("Components/HeaderActions.razor"), StringComparison.Ordinal);
    }

    private static string Read(string relative)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modulix.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory.FullName, "src", "Modulix.Web", relative));
    }
}
