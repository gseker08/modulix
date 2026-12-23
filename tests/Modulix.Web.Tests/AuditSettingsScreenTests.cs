using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Denetim ayarları ekranının (ADR-0075) istemci mantığı: değer ayrıştırma/birleştirme, metinler ve ekran kaynağı.</summary>
public class AuditSettingsScreenTests
{
    private static readonly string[] Shown = ["crm.company", "crm.contact"];

    private static HashSet<string> Set(params string[] keys) => new(keys, StringComparer.Ordinal);

    [Fact]
    public void Deger_VirgulluListeAyristirilir()
    {
        Assert.Empty(AuditSettingsText.Parse(null));
        Assert.Empty(AuditSettingsText.Parse(""));
        Assert.Equal(Set("crm.company", "crm.contact"), AuditSettingsText.Parse(" crm.company, ,crm.contact ,crm.company"));
    }

    [Fact]
    public void Birlestirme_YalnizGorunenSecilenleriYazar()
    {
        Assert.Equal("crm.company,crm.contact", AuditSettingsText.Merge(Shown, Set("crm.contact", "crm.company")));
        Assert.Equal("crm.contact", AuditSettingsText.Merge(Shown, Set("crm.contact")));
        Assert.Equal("", AuditSettingsText.Merge(Shown, Set()));

        // Başka modülün seçimi bu modülün değerine karışmaz.
        Assert.Equal("crm.company", AuditSettingsText.Merge(Shown, Set("crm.company", "hr.employee")));
    }

    [Fact]
    public void Degisiklik_YalnizSecimFarkindaSayilir()
    {
        Assert.False(AuditSettingsText.IsChanged("crm.contact,crm.company", Shown, Set("crm.company", "crm.contact")));
        Assert.False(AuditSettingsText.IsChanged("crm.quote", Shown, Set()));
        Assert.True(AuditSettingsText.IsChanged("", Shown, Set("crm.company")));
        Assert.True(AuditSettingsText.IsChanged("crm.company", Shown, Set()));
    }

    [Fact]
    public void Metinler_AnahtarVeBilgiKartlari()
    {
        Assert.Equal("crm.audit.viewed", AuditSettingsText.ViewedKey("crm"));
        Assert.Equal("24 ay", AuditSettingsText.Retention(24));
        Assert.Equal("2 alan", AuditSettingsText.SensitiveFields(2));
        Assert.Equal("—", AuditSettingsText.SensitiveFields(0));
    }

    [Fact]
    public void Ekran_SekmeSaltOkunurlukVeCakismaKurallari()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modulix.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        string web = Path.Combine(directory.FullName, "src", "Modulix.Web");
        string page = File.ReadAllText(Path.Combine(web, "Pages", "Admin", "AuditLog.razor"));
        string panel = File.ReadAllText(Path.Combine(web, "Components", "AuditSettingsPanel.razor"));

        Assert.Contains("<AuditSettingsPanel", page);
        Assert.Contains("admin.audit.tab.settings", page);
        Assert.Contains("<LoadingState", panel);
        Assert.Contains("Collapsible InitiallyCollapsed ForceOpen=\"@IsOpen(module)\"", panel);
        Assert.Contains("CoreAccess.ManageSettings", panel);
        Assert.Contains("HttpStatusCode.Conflict", panel);
        Assert.Contains("aria-busy=", panel);
        Assert.Contains("Toasts.Success", panel);
        Assert.DoesNotContain("Yükleniyor", panel);
        Assert.DoesNotContain("style=", panel);
    }
}
