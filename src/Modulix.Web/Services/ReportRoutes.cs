namespace Modulix.Web.Services;

/// <summary>
/// Rapor ekranları iki yerden açılır: rapor merkezi ve CRM Satış raporlarındaki "Raporlarım" sekmesi. Aynı bileşenler her iki rota ailesini
/// kullanır; bağlantılar bulunulan adresten türeyen tabanda kalır.
/// </summary>
public static class ReportRoutes
{
    public const string Center = "raporlar";
    public const string CrmMine = "crm/raporlarim";

    /// <summary>Göreli adresin ait olduğu taban (sorgu ve parça yok sayılır).</summary>
    public static string BaseOf(string relativePath)
    {
        string path = relativePath.Split('?', '#')[0].TrimEnd('/');
        return path.Equals(CrmMine, StringComparison.OrdinalIgnoreCase) || path.StartsWith(CrmMine + "/", StringComparison.OrdinalIgnoreCase)
            ? CrmMine
            : Center;
    }
}
