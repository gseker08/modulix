using System.Reflection;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Usage;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Kullanım ve plan ekranının istemci mantığı: menü görünürlüğü, durum ve kaynak metinleri, sınır hücresi.</summary>
public class UsageScreenTests
{
    private static AppNavigation Nav(params string[] permissions)
    {
        var session = new SessionState(new ApiClient(new HttpClient()));
        Set(session, nameof(SessionState.Access), new MyAccessResponse([], permissions));
        Set(session, nameof(SessionState.User), new MeResponse(Guid.NewGuid(), "a@example.com", "Test", Guid.NewGuid(), [], false));
        return new AppNavigation(session);
    }

    private static void Set(SessionState session, string property, object value) =>
        typeof(SessionState).GetProperty(property, BindingFlags.Public | BindingFlags.Instance)!.SetValue(session, value);

    [Fact]
    public void Menu_YalnizAyarYonetimiIzniyleGorunur()
    {
        var context = Nav(CoreAccess.ManageSettings).Context("yonetim/kullanim")!;
        Assert.Equal("admin.usage", context.Active.Id);

        var other = Nav(CoreAccess.ManageUsers).Context("yonetim/kullanicilar")!;
        Assert.DoesNotContain(other.Sections.SelectMany(s => s.Entries), e => e.Name == "Kullanım ve plan");
    }

    [Fact]
    public void ModulDurumuVeKaynakMetinleri()
    {
        Assert.Equal("Etkin", UsageText.StatusLabel(UsageModuleStatusDto.Active, null));
        Assert.Equal("12 gün kaldı", UsageText.StatusLabel(UsageModuleStatusDto.Expiring, 12));
        Assert.Equal("Ek sürede", UsageText.StatusLabel(UsageModuleStatusDto.Grace, null));
        Assert.Equal("Salt okunur", UsageText.StatusLabel(UsageModuleStatusDto.ReadOnly, null));
        Assert.Equal("Plan", UsageText.SourceLabel(UsageModuleSourceDto.Plan));
        Assert.Equal("Deneme", UsageText.SourceLabel(UsageModuleSourceDto.Trial));
        Assert.Equal("Ek lisans", UsageText.SourceLabel(UsageModuleSourceDto.Additional));
    }

    [Fact]
    public void SinirDurumuMetinleri()
    {
        Assert.Equal("Sınıra yakın", UsageText.LevelLabel(UsageLevelDto.Near));
        Assert.Equal("Sınıra ulaşıldı", UsageText.LevelLabel(UsageLevelDto.Reached));
    }

    [Fact]
    public void SinirHucresi_CubukVeSayi()
    {
        Assert.Equal("Sınırsız", UsageText.Limit("seats", null));
        Assert.Equal("—", UsageText.Limit("storage", null));
        Assert.Equal("10", UsageText.Limit("webhooks", 10));
        Assert.Equal(70, UsageText.Percent(7, 10));
        Assert.Equal(100, UsageText.Percent(12, 10));
        Assert.Equal(100, UsageText.Percent(0, 0));
        Assert.Equal("—", UsageText.Count(null));
        Assert.Equal("0", UsageText.Count(0));
    }

    [Fact]
    public void Ekran_BeklemeVeBosDurumBilesenleriniKullanir()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modulix.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        string razor = File.ReadAllText(Path.Combine(directory.FullName, "src", "Modulix.Web", "Pages", "Admin", "Usage.razor"));
        Assert.Contains("<LoadingState", razor);
        Assert.Contains("<EmptyState", razor);
        Assert.Contains("usage.plan.contact", razor);
        Assert.Contains("usage.note.records", razor);
        Assert.DoesNotContain("Yükleniyor", razor);
    }
}
