using System.Xml.Linq;
using Modulix.Core.Contracts.Sanctions;

namespace Modulix.Core.Sanctions.Parsing;

/// <summary>
/// AB FSF <c>xmlFullSanctionsList_1_1</c> (<c>export/sanctionEntity</c>) ayrıştırıcısı. Bilinen genel şemaya göre yazıldı;
/// <b>gerçek dosyayla doğrulanmadı</b>. Ad alanı farkına dayanıklıdır.
/// </summary>
public static class EuListParser
{
    public static SanctionsParseResult Parse(Stream stream, CancellationToken cancellationToken = default) => SanctionsXml.Read(
        stream, "export", ["sanctionEntity"], Entry, root => SanctionsXml.Date(root.Attr("generationDate")), cancellationToken);

    private static ParsedSanctionsEntry? Entry(XElement element)
    {
        XElement? subject = element.Children("subjectType").FirstOrDefault();
        SanctionsEntryKind kind = subject?.Attr("code")?.ToLowerInvariant() switch
        {
            "person" => SanctionsEntryKind.Person,
            "enterprise" or "entity" => SanctionsEntryKind.Organization,
            _ => SanctionsEntryKind.Unknown,
        };
        IEnumerable<string> names = element.Children("nameAlias")
            .Select(a => a.Attr("wholeName") ?? $"{a.Attr("firstName")} {a.Attr("middleName")} {a.Attr("lastName")}".Trim());
        List<SanctionsIdentifier> identifiers = [];
        foreach (XElement id in element.Children("identification"))
        {
            string? number = id.Attr("number") ?? id.Attr("latinNumber");
            if (number is not null)
            {
                identifiers.Add(new SanctionsIdentifier(IdentifierType(id.Attr("identificationTypeCode")?.ToLowerInvariant(), number), number));
            }
        }

        string program = string.Join(", ", element.Children("regulation").Select(r => r.Attr("programme")).OfType<string>().Distinct());
        return SanctionsXml.Entry(element.Attr("logicalId"), kind, names, identifiers, program);
    }

    private static SanctionsIdentifierType IdentifierType(string? code, string number)
    {
        if (number.StartsWith("IMO", StringComparison.OrdinalIgnoreCase) || code == "imo")
        {
            return SanctionsIdentifierType.Imo;
        }

        return code switch
        {
            "passport" => SanctionsIdentifierType.Passport,
            "id" or "ssn" => SanctionsIdentifierType.NationalId,
            "fiscalcode" or "taxid" => SanctionsIdentifierType.TaxNumber,
            "regnumber" or "tradelic" => SanctionsIdentifierType.Registration,
            _ => SanctionsIdentifierType.Other,
        };
    }
}
