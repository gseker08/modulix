namespace Modulix.Modules.Crm.Domain;

/// <summary>
/// Rakip (Dynamics "Competitor"): tenant'ın rakip firma ana kaydı. Ad tenant içinde benzersizdir (<see cref="NormalizedName"/>,
/// yalnızca sunucuda yazılır). Fırsattaki rakip satırı (<see cref="OpportunityCompetitor"/>) isteğe bağlı olarak buna bağlanır.
/// Fırsata bağlı rakip silinemez, pasifleştirilir; pasif rakip yeni fırsata eklenemez.
/// </summary>
public sealed class Competitor : CrmEntity
{
    public const int NameMaxLength = CompetitorRules.NameMaxLength;
    public const int WebsiteMaxLength = 500;
    public const int PlaceMaxLength = 100;
    public const int TextMaxLength = 4000;

    public string Name { get; internal set; } = string.Empty;

    public string NormalizedName { get; internal set; } = string.Empty;

    public string? Website { get; internal set; }

    public string? City { get; internal set; }

    public string? Country { get; internal set; }

    /// <summary>Faaliyet notu (kısa tanıtım).</summary>
    public string? Description { get; internal set; }

    // SWOT: Güçlü yönler, zayıf yönler, fırsatlar, tehditler.
    public string? Strengths { get; internal set; }

    public string? Weaknesses { get; internal set; }

    public string? Opportunities { get; internal set; }

    public string? Threats { get; internal set; }

    public string? Notes { get; internal set; }

    public bool IsActive { get; internal set; } = true;
}
