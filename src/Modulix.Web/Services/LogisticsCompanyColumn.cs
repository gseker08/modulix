using Modulix.Shared.Records;

namespace Modulix.Web.Services;

/// <summary>Lojistik listelerinde şirket sütunu ve süzgeci (ADR-0008): yalnızca birden fazla şirkete erişimi olan kullanıcıda gösterilir.</summary>
public static class LogisticsCompanyColumn
{
    public const string Key = "company";

    /// <summary>Kaydın şirket adı; kayıt ya da şirket bulunamazsa "—".</summary>
    public static string NameOf(SessionState session, RecordResponse record)
    {
        Guid? id = WarehouseLabels.Id(record, "companyId");
        return id is { } value && session.Companies.FirstOrDefault(c => c.Id == value)?.Name is { } name ? name : "—";
    }

    /// <summary>Liste sorgusuna eklenecek şirket süzgeci (seçili değilse boş).</summary>
    public static string Query(string? companyId) =>
        Guid.TryParse(companyId, out Guid id) ? $"&companyId={id}" : string.Empty;
}
