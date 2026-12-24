using System.Reflection;
using Modulix.Shared.Access;
using Modulix.Shared.Announcements;
using Modulix.Shared.Auth;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Sistem duyurusu ekranlarının istemci mantığı: menü görünürlüğü, Türkiye saati, istek ve sekme eşlemesi, onaylar.</summary>
public class SystemAnnouncementScreenTests
{
    private static AppNavigation Nav(bool platformAdmin, params string[] permissions)
    {
        var session = new SessionState(new ApiClient(new HttpClient()));
        Set(session, nameof(SessionState.Access), new MyAccessResponse([], permissions));
        Set(session, nameof(SessionState.User), new MeResponse(Guid.NewGuid(), "a@example.com", "Test", Guid.NewGuid(), [], platformAdmin));
        return new AppNavigation(session);
    }

    private static void Set(SessionState session, string property, object value) =>
        typeof(SessionState).GetProperty(property, BindingFlags.Public | BindingFlags.Instance)!.SetValue(session, value);

    [Fact]
    public void Bant_KisaMetniOlduguGibiBirakir()
    {
        string exact = new('a', SystemAnnouncementText.BannerMaxLength);

        Assert.False(SystemAnnouncementText.IsLongBody(exact));
        Assert.False(SystemAnnouncementText.IsLongBody("bir\r\niki\r\n"));
        Assert.Equal("bir\niki", SystemAnnouncementText.ShortBody("bir\niki"));
    }

    [Fact]
    public void Bant_UzunMetniKarakterVeSatirSinirindaKisaltir()
    {
        Assert.Equal("bir\niki…", SystemAnnouncementText.ShortBody("bir\niki\nüç"));
        Assert.Equal(new string('a', 200) + "…", SystemAnnouncementText.ShortBody(new string('a', 201)));

        string words = string.Join(' ', Enumerable.Repeat("duyuru", 60));
        string shortened = SystemAnnouncementText.ShortBody(words);
        Assert.EndsWith("duyuru…", shortened);
        Assert.True(shortened.Length <= SystemAnnouncementText.BannerMaxLength + 1);

        // Vekil çift sınıra denk gelirse ikiye bölünmez.
        Assert.Equal(new string('a', 199) + "…", SystemAnnouncementText.ShortBody(new string('a', 199) + "😀 son"));
    }

    [Fact]
    public void Menu_FirmaEkraniYonetimIzniyle_PlatformEkraniYalnizPlatformda()
    {
        Assert.Equal("admin.system-announcements", Nav(false, CoreAccess.ManageUsers).Context("yonetim/sistem-duyurulari")!.Active.Id);
        Assert.DoesNotContain(Nav(false).Roots(), r => r.Id == AppCatalog.Admin);
        Assert.Contains(Nav(true).Children(AppCatalog.Platform), c => c.Id == "platform.system-announcements");
        Assert.DoesNotContain(Nav(false, CoreAccess.ManageUsers).Children(AppCatalog.Platform), c => c.Id == "platform.system-announcements");
    }

    [Fact]
    public void Form_TurkiyeSaatiniUtcyeCevirir()
    {
        var form = new SystemAnnouncementForm { StartsAt = new DateTime(2027, 1, 5, 9, 30, 0) };

        SaveSystemAnnouncementRequest request = form.ToRequest(published: false, version: null);

        Assert.Equal(new DateTimeOffset(2027, 1, 5, 6, 30, 0, TimeSpan.Zero), request.StartsAt!.Value.ToUniversalTime());
        Assert.Equal("05.01.2027 09:30", SystemAnnouncementText.TurkeyTime(request.StartsAt));
    }

    [Fact]
    public void Form_YayindaBaslangicGondermez_HedefeAitOlmayanAlanlariBosaltir()
    {
        var form = new SystemAnnouncementForm
        {
            StartsAt = new DateTime(2027, 1, 5, 9, 30, 0),
            TargetKind = SystemAnnouncementTargetKindDto.All,
            ModuleKey = "crm",
            TenantIds = [Guid.NewGuid()],
        };

        SaveSystemAnnouncementRequest request = form.ToRequest(published: true, version: 3);

        Assert.Null(request.StartsAt);
        Assert.Null(request.ModuleKey);
        Assert.Empty(request.TargetTenantIds!);
        Assert.Equal(3, request.Version);
    }

    [Fact]
    public void AlanHatalari_SekmelereDagilir()
    {
        var errors = new Dictionary<string, string[]> { ["title"] = ["x"], ["endsAt"] = ["y"], ["targetTenantIds"] = ["z"] };

        Assert.Equal(1, SystemAnnouncementText.ErrorsIn(SystemAnnouncementText.ContentTab, errors));
        Assert.Equal(2, SystemAnnouncementText.ErrorsIn(SystemAnnouncementText.TargetTab, errors));
        Assert.Equal(0, SystemAnnouncementText.ErrorsIn(SystemAnnouncementText.ContentTab, null));
    }

    [Fact]
    public void Ekranlar_OnayBeklemeVeBosDurumKullanir_MetniHtmlBasmaz()
    {
        string platform = Read("Pages", "Platform", "SystemAnnouncements.razor");
        string inbox = Read("Pages", "Admin", "SystemAnnouncements.razor");
        string banner = Read("Components", "SystemAnnouncementBanner.razor");

        Assert.Contains("<ConfirmBox", platform);
        Assert.Contains("<RowMenuDelete", platform);
        Assert.All(new[] { platform, inbox }, razor =>
        {
            Assert.Contains("LoadingKind.Table", razor);
            Assert.Contains("<EmptyState", razor);
        });
        Assert.All(new[] { platform, inbox, banner }, razor => Assert.DoesNotContain("MarkupString", razor));
        Assert.Contains("<SystemAnnouncementBanner />", Read("Layout", "MainLayout.razor"));
    }

    [Fact]
    public void Liste_YalnizSonIsteginYanitiniUygular()
    {
        var requests = new LatestRequest();
        int first = requests.Next();
        int second = requests.Next();

        Assert.False(requests.IsLatest(first));
        Assert.True(requests.IsLatest(second));
    }

    [Theory]
    [InlineData(2, 0, true)]
    [InlineData(1, 0, false)]
    [InlineData(3, 1, false)]
    public void Liste_BosKalanSayfadanOncekineDoner(int page, int count, bool expected) =>
        Assert.Equal(expected, SystemAnnouncementText.ShouldStepBack(page, count));

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modulix.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine([directory.FullName, "src", "Modulix.Web", .. parts]));
    }
}
