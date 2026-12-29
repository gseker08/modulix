namespace Modulix.Web.Tests;

/// <summary>Raporlarım ekranı, ortak rapor listesi ve Ekip performansı tablosunun kaynak denetimleri (bileşen test altyapısı yoktur).</summary>
public class ReportScreenRulesTests
{
    [Fact]
    public void My_reports_requires_the_read_permission_and_new_report_requires_manage()
    {
        Assert.Contains("<AuthGate Module=\"@CrmAccess.ModuleKey\" Permission=\"@ReportAccess.Read\">", Read("Pages/Crm/MyReports.razor"), StringComparison.Ordinal);

        string list = Read("Components/SavedReportList.razor");
        int guard = list.IndexOf("@if (Session.Can(ReportAccess.Manage))", StringComparison.Ordinal);
        int button = list.IndexOf("reports.center.newReport", StringComparison.Ordinal);
        Assert.True(guard >= 0 && button > guard && button - guard < 300);
        Assert.Contains("var canEdit = item.IsOwner && Session.Can(ReportAccess.Manage);", list, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<ViewTabs ")]
    [InlineData("class=\"list-toolbar\"")]
    [InlineData("class=\"search\"")]
    [InlineData("<SortHeader ")]
    [InlineData("<RowMenu ")]
    [InlineData("<RowMenuDelete ")]
    [InlineData("<Pager ")]
    [InlineData("<LoadingState ")]
    [InlineData("<EmptyState ")]
    [InlineData("class=\"table-frame\"")]
    public void Saved_report_list_follows_the_list_template(string part) =>
        Assert.Contains(part, Read("Components/SavedReportList.razor"), StringComparison.Ordinal);

    [Fact]
    public void Sales_team_has_no_data_quality_button_and_amounts_are_not_clipped()
    {
        string source = Read("Pages/Crm/SalesTeam.razor");

        Assert.DoesNotContain("href=\"crm/veri-kalitesi\"", source, StringComparison.Ordinal);
        Assert.Contains("<div class=\"table-frame\">", source, StringComparison.Ordinal);
        Assert.DoesNotContain("table-responsive", source, StringComparison.Ordinal);
        foreach (string column in new[] { "crm.sales-card.realized", "crm.sales-card.openpipeline", "crm.opportunityReport.col.weighted", "crm.salesTeam.col.target" })
        {
            // text-end hücreleri ortak "Tek satır kuralı"nın genişlik üst sınırından muaftır.
            Assert.Contains($"<td data-label=\"@Texts.Get(\"{column}\")\" class=\"text-end\">", source, StringComparison.Ordinal);
        }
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
