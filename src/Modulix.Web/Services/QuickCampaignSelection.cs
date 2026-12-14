namespace Modulix.Web.Services;

/// <summary>
/// Liste seçiminden hızlı kampanya sihirbazına taşınan hedefler (oturum içi, scoped). TargetType: company, contact, lead.
/// </summary>
public sealed class QuickCampaignSelection
{
    /// <summary>Sunucudaki üst sınır (QuickCampaignLimits.MaxTargets).</summary>
    public const int MaxTargets = 200;

    public string TargetType { get; private set; } = string.Empty;

    public IReadOnlyList<Guid> Ids { get; private set; } = [];

    public IReadOnlyList<string> Names { get; private set; } = [];

    public bool HasTargets => Ids.Count > 0;

    public void Set(string targetType, IEnumerable<(Guid Id, string Name)> targets)
    {
        List<(Guid Id, string Name)> list = targets.Take(MaxTargets).ToList();
        TargetType = targetType;
        Ids = list.Select(t => t.Id).ToList();
        Names = list.Select(t => t.Name).ToList();
    }

    public void Clear()
    {
        TargetType = string.Empty;
        Ids = [];
        Names = [];
    }
}
