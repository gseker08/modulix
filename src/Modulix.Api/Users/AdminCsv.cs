using System.Text;
using Modulix.Core.Hosting;

namespace Modulix.Api.Users;

/// <summary>
/// Yönetim listelerinin (kullanıcılar, ekipler) CSV dışa aktarması: noktalı virgülle ayrılmış, UTF-8 BOM'lu (Türkçe Excel doğrudan açar).
/// Hücre kaçışı <see cref="CsvText.Escape"/>'tir (formül enjeksiyonu); ayraç noktalı virgül olduğu için onu içeren hücre de tırnağa alınır.
/// </summary>
internal static class AdminCsv
{
    /// <summary>Bir dışa aktarmadaki en fazla satır; fazlası için süzgeç daraltılır.</summary>
    public const int RowLimit = 50_000;

    public static string Row(IEnumerable<string?> cells) => string.Join(';', cells.Select(Cell)) + "\r\n";

    public static IResult File(string csv, string fileName) =>
        Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv; charset=utf-8", fileName);

    private static string Cell(string? value)
    {
        string escaped = CsvText.Escape(value);
        return escaped.Contains(';') && !escaped.StartsWith('"')
            ? "\"" + escaped.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : escaped;
    }
}
