using System.Xml.Linq;
using Modulix.Core.Contracts.Sanctions;

namespace Modulix.Core.Sanctions.Parsing;

/// <summary>
/// BM <c>consolidated.xml</c> (<c>CONSOLIDATED_LIST</c>: <c>INDIVIDUAL</c> ve <c>ENTITY</c>) ayrıştırıcısı. Bilinen genel şemaya göre yazıldı;
/// <b>gerçek dosyayla doğrulanmadı</b>.
/// </summary>
public static class UnListParser
{
    // INDIVIDUALS ve ENTITIES kapları kayıt adı olmadığı için okuyucu içlerine iner.
    public static SanctionsParseResult Parse(Stream stream, CancellationToken cancellationToken = default) => SanctionsXml.Read(
        stream, "CONSOLIDATED_LIST", ["INDIVIDUAL", "ENTITY"], Entry, root => SanctionsXml.Date(root.Attr("dateGenerated")), cancellationToken);

    private static ParsedSanctionsEntry? Entry(XElement element)
    {
        bool person = element.Name.LocalName == "INDIVIDUAL";
        List<string> names =
        [
            string.Join(' ', new[] { "FIRST_NAME", "SECOND_NAME", "THIRD_NAME", "FOURTH_NAME" }.Select(element.Text).OfType<string>()),
        ];
        names.AddRange(element.Children(person ? "INDIVIDUAL_ALIAS" : "ENTITY_ALIAS").Select(a => a.Text("ALIAS_NAME")).OfType<string>());
        List<SanctionsIdentifier> identifiers = [];
        foreach (XElement document in element.Children("INDIVIDUAL_DOCUMENT"))
        {
            string? number = document.Text("NUMBER");
            if (number is not null)
            {
                string type = document.Text("TYPE_OF_DOCUMENT") ?? string.Empty;
                identifiers.Add(new SanctionsIdentifier(
                    type.Contains("Passport", StringComparison.OrdinalIgnoreCase) ? SanctionsIdentifierType.Passport
                    : type.Contains("National", StringComparison.OrdinalIgnoreCase) ? SanctionsIdentifierType.NationalId
                    : SanctionsIdentifierType.Other,
                    number));
            }
        }

        string program = string.Join(", ", new[] { element.Text("UN_LIST_TYPE"), element.Text("REFERENCE_NUMBER") }.OfType<string>());
        return SanctionsXml.Entry(
            element.Text("DATAID"), person ? SanctionsEntryKind.Person : SanctionsEntryKind.Organization, names, identifiers, program);
    }
}
