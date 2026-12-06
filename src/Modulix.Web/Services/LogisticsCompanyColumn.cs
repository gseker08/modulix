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

    /// <summary>
    /// Kayıtlı görünümden gelen şirket süzgeci: yalnızca kullanıcı birden fazla şirkete erişiyorsa ve o şirket hâlâ erişilebilirse geçerlidir.
    /// Aksi hâlde yok sayılır; yoksa süzgeç satırı görünmeyen (tek şirketli) ya da şirkete erişimi kalkmış kullanıcının listesi sessizce daralırdı.
    /// </summary>
    public static string? FromView(IReadOnlyList<Modulix.Shared.Access.OperatingCompanyDto> companies, string? saved) =>
        companies.Count > 1 && Guid.TryParse(saved, out Guid id) && companies.Any(c => c.Id == id) ? id.ToString() : null;

    /// <summary>Liste sorgusuna eklenecek şirket süzgeci (seçili değilse boş).</summary>
    public static string Query(string? companyId) =>
        Guid.TryParse(companyId, out Guid id) ? $"&companyId={id}" : string.Empty;
}
