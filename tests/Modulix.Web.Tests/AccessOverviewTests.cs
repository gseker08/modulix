using Modulix.Shared.Access;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Kullanıcı erişim penceresinin gruplama, sayım ve süzgeç mantığı.</summary>
public class AccessOverviewTests
{
    private static readonly PermissionDto[] Assignable =
    [
        new("core.users.read", "Kullanıcıları görüntüle", CoreAccess.ModuleKey, "Yönetim"),
        new("crm.companies.read", "Firmaları görüntüle", "crm", "CRM"),
        new("crm.companies.write", "Firmaları düzenle", "crm", "CRM"),
        new("hr.employees.read", "Çalışanları görüntüle", "hr", "İK"),
    ];

    private static IReadOnlyList<AccessModule> Build(bool admin = false) =>
        AccessOverview.Build(
            Assignable,
            new Dictionary<string, IReadOnlyList<string>> { ["crm.companies.read"] = ["Satış"] },
            admin,
            "Yönetim");

    [Fact]
    public void Build_GroupsByModule_CoreLast_AndCounts()
    {
        IReadOnlyList<AccessModule> modules = Build();

        Assert.Equal(["crm", "hr", CoreAccess.ModuleKey], modules.Select(m => m.Key));
        Assert.Equal(1, modules[0].GrantedCount);
        Assert.Equal(2, modules[0].Total);
        Assert.Equal(0, modules[1].GrantedCount);
    }

    [Fact]
    public void Build_Administrator_GrantsEverything()
    {
        Assert.All(Build(admin: true), m => Assert.Equal(m.Total, m.GrantedCount));
    }

    [Fact]
    public void Filter_Search_IsCaseInsensitive()
    {
        IReadOnlyList<AccessModule> result = AccessOverview.Filter(Build(), "KULLAN", null, false);

        Assert.Equal(CoreAccess.ModuleKey, Assert.Single(result).Key);
        Assert.Empty(AccessOverview.Filter(Build(), "yok böyle", null, false));
    }

    [Fact]
    public void Filter_OnlyGranted_And_Module()
    {
        IReadOnlyList<AccessModule> granted = AccessOverview.Filter(Build(), null, null, true);
        Assert.Equal("crm", Assert.Single(granted).Key);
        Assert.Single(granted[0].Rows);

        IReadOnlyList<AccessModule> hr = AccessOverview.Filter(Build(), null, "hr", false);
        Assert.Equal("hr", Assert.Single(hr).Key);
    }
}
