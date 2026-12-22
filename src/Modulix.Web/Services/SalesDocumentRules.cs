using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Satış belgesi ekranları için saf yardımcılar: görünür durum türetimi, rozet sınıfı ve tür etiketi anahtarı.</summary>
public static class SalesDocumentRules
{
    /// <summary>"Süresi doluyor" eşiği (gün); sunucudaki <c>SalesDocument.ExpiringDays</c> ile aynıdır.</summary>
    public const int ExpiringDays = 30;

    public const string Active = "active";
    public const string Expiring = "expiring";
    public const string Expired = "expired";
    public const string Archived = "archived";

    /// <summary>Görünür durum: arşivli, süresi geçmiş, bitişe en çok 30 gün kalmış ya da etkin.</summary>
    public static string DisplayStatus(string status, DateOnly? validTo, DateOnly today)
    {
        if (status == "Archived")
        {
            return Archived;
        }

        if (validTo is not { } end)
        {
            return Active;
        }

        if (end < today)
        {
            return Expired;
        }

        return end <= today.AddDays(ExpiringDays) ? Expiring : Active;
    }

    public static string DisplayStatus(SalesDocumentDto document, DateOnly today) => DisplayStatus(document.Status, document.ValidTo, today);

    /// <summary>Durum rozetinin CSS sınıfı (mevcut rozet tonları).</summary>
    public static string BadgeClass(string displayStatus) => displayStatus switch
    {
        Active => "status-customer",
        Expiring => "status-prospect",
        _ => "status-inactive"
    };

    /// <summary>Durum etiketinin sözlük anahtarı.</summary>
    public static string StatusTextKey(string displayStatus) => $"crm.salesDocs.status.{displayStatus}";

    /// <summary>Belge türü etiketinin sözlük anahtarı; bilinmeyen tür "Diğer" olur.</summary>
    public static string TypeTextKey(string documentType) => documentType switch
    {
        "Brochure" or "PriceSheet" or "Presentation" or "CompetitorComparison" => $"crm.salesDocs.type.{documentType}",
        _ => "crm.salesDocs.type.Other"
    };

    /// <summary>Belgeye bağ eklenebilir mi: arşivli belgede bağ eklenmez ve silinmez.</summary>
    public static bool CanEditLinks(string status) => status != "Archived";
}
