using Modulix.Shared.Marketing;

namespace Modulix.Web.Services;

/// <summary>Kampanya dağıtımı ve segmentten hızlı kampanya başlatma için saf yardımcılar (dilim 6b).</summary>
public static class CampaignDistribution
{
    /// <summary>Segment hedefinden (Company/Person/Lead) hızlı kampanya hedef türü (company/contact/lead); desteklenmeyen hedefte null.</summary>
    public static string? QuickTargetType(string? segmentTarget) => segmentTarget switch
    {
        "Company" => "company",
        "Person" => "contact",
        "Lead" => "lead",
        _ => null
    };

    /// <summary>Etkinlik dağıtılabilir mi: tamamlanmış ya da iptal edilmiş etkinlik dağıtılmaz.</summary>
    public static bool CanDistribute(string activityStatus) => activityStatus is not ("Done" or "Cancelled");

    /// <summary>Dağıtım sonucundaki hata iletilerinden ilk <paramref name="max"/> tanesi.</summary>
    public static IReadOnlyList<string> FirstErrors(DistributeResult result, int max = 5) => result.Errors.Take(max).ToList();
}
