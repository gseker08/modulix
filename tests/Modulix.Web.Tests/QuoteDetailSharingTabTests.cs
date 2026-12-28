namespace Modulix.Web.Tests;

/// <summary>Teklif detayında dosya ve paylaşım tek sekmededir; "Erişimi yönet" İşlemler menüsünde kendi izniyle durur.
/// Test projesinde bUnit yoktur; kaynak metni denetlenir.</summary>
public class QuoteDetailSharingTabTests
{
    private static string Page()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modulix.slnx")))
        {
            directory = directory.Parent;
        }

        return File.ReadAllText(Path.Combine(directory!.FullName, "src", "Modulix.Web", "Pages", "Crm", "QuoteDetail.razor")).ReplaceLineEndings("\n");
    }

    [Fact]
    public void ErisimiYonet_MenudeKendiIzniyleDurur_MenuBuIzinleDeAcilir()
    {
        string page = Page();
        int item = page.IndexOf("Texts.Get(\"crm.share.manage\")", StringComparison.Ordinal);
        Assert.True(item >= 0);
        int guard = page.LastIndexOf("@if (", item, StringComparison.Ordinal);
        Assert.Contains("Session.Can(CrmAccess.QuotesRecordShare)", page[guard..item]);
        Assert.Contains("class=\"view-menu-item\"", page[guard..item]);

        int any = page.IndexOf("private bool AnyMenuAction =>", StringComparison.Ordinal);
        Assert.Contains("Session.Can(CrmAccess.QuotesRecordShare)", page[any..page.IndexOf('\n', any)]);
    }

    [Fact]
    public void DosyaVePaylasim_TekSekmededir()
    {
        string page = Page();
        Assert.DoesNotContain("TabNotes", page);
        int tab = page.IndexOf("<TabPanel State=\"tabs\" Key=\"@TabSharing\">", StringComparison.Ordinal);
        Assert.True(tab >= 0);
        string panel = page[tab..page.IndexOf("</TabPanel>", tab, StringComparison.Ordinal)];
        Assert.Contains("<QuoteSharingPanel", panel);
        Assert.Contains("<RecordFilesNotes", panel);
        Assert.Contains("CanAttach=\"Session.Can(CrmAccess.QuotesWrite)\"", panel);
    }
}
