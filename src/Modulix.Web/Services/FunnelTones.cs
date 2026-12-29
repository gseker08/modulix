using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Satış hunisinin çubuk tonları; kazanılan ve kaybedilen aşama adından değil, aşamanın kategorisinden tanınır.</summary>
public static class FunnelTones
{
    /// <summary>Kazanılan yeşil, kaybedilen açık gri; açık aşamaların ilk ikisi gri, sonrakiler ana tondur.</summary>
    public static IReadOnlyList<string> For(IReadOnlyList<string?> categories)
    {
        int open = 0;
        return
        [
            .. categories.Select(category => category switch
            {
                CrmLists.StageCategories.Won => "bar-fill-won",
                CrmLists.StageCategories.Lost => "chart-bg-c5",
                _ => open++ < 2 ? "chart-bg-c1" : "chart-bg-c0",
            }),
        ];
    }
}
