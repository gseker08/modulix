using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Modulix.Core.Contracts.Sanctions;

namespace Modulix.Core.Sanctions.Parsing;

/// <summary>
/// OFAC SDN.XML (<c>sdnList/sdnEntry</c>) ayrıştırıcısı. Bilinen genel şemaya göre yazıldı; <b>gerçek dosyayla doğrulanmadı</b>.
/// Ad alanı farkına dayanıklıdır (yerel adla okur).
/// </summary>
public static class OfacListParser
{
    public static SanctionsParseResult Parse(Stream stream, CancellationToken cancellationToken = default)
    {
        DateTimeOffset? published = null;
        return SanctionsXml.Read(
            stream,
            "sdnList",
            ["sdnEntry", "publshInformation"],
            element =>
            {
                if (element.Name.LocalName == "publshInformation")
                {
                    published = DateTimeOffset.TryParseExact(
                        element.Text("Publish_Date"), "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date)
                        ? date
                        : null;
                    return null;
                }

                return Entry(element);
            },
            _ => published,
            cancellationToken);
    }

    private static ParsedSanctionsEntry? Entry(XElement element)
    {
        List<string> names = [FullName(element)];
        names.AddRange(element.Children("akaList").SelectMany(l => l.Children("aka")).Select(FullName));
        List<SanctionsIdentifier> identifiers = [];
        foreach (XElement id in element.Children("idList").SelectMany(l => l.Children("id")))
        {
            string? number = id.Text("idNumber");
            if (number is not null)
            {
                identifiers.Add(new SanctionsIdentifier(IdentifierType(id.Text("idType") ?? string.Empty, number), number));
            }
        }

        SanctionsEntryKind kind = element.Text("sdnType")?.ToUpperInvariant() switch
        {
            "INDIVIDUAL" => SanctionsEntryKind.Person,
            "ENTITY" => SanctionsEntryKind.Organization,
            "VESSEL" => SanctionsEntryKind.Vessel,
            "AIRCRAFT" => SanctionsEntryKind.Aircraft,
            _ => SanctionsEntryKind.Unknown,
        };
        string program = string.Join(", ", element.Children("programList").SelectMany(l => l.Children("program")).Select(p => p.Value.Trim()));
        return SanctionsXml.Entry(element.Text("uid"), kind, names, identifiers, program);
    }

    private static string FullName(XElement element) => $"{element.Text("firstName")} {element.Text("lastName")}".Trim();

    private static SanctionsIdentifierType IdentifierType(string type, string number)
    {
        if (number.StartsWith("IMO", StringComparison.OrdinalIgnoreCase) || type.Contains("IMO", StringComparison.Ordinal))
        {
            return SanctionsIdentifierType.Imo;
        }

        if (type.Contains("Passport", StringComparison.OrdinalIgnoreCase))
        {
            return SanctionsIdentifierType.Passport;
        }

        if (type.Contains("Tax", StringComparison.OrdinalIgnoreCase) || type.Contains("V.K.N", StringComparison.OrdinalIgnoreCase))
        {
            return SanctionsIdentifierType.TaxNumber;
        }

        if (type.Contains("National ID", StringComparison.OrdinalIgnoreCase) || type.Contains("Identification Number", StringComparison.OrdinalIgnoreCase))
        {
            return SanctionsIdentifierType.NationalId;
        }

        return type.Contains("Registration", StringComparison.OrdinalIgnoreCase) ? SanctionsIdentifierType.Registration : SanctionsIdentifierType.Other;
    }
}

/// <summary>XML listelerinin ortak okuyucusu: DTD yasak, boyut sınırlı, kayıt kayıt akışla okur.</summary>
internal static class SanctionsXml
{
    private const long MaxCharacters = 200_000_000;

    public static SanctionsParseResult Read(
        Stream stream,
        string rootName,
        string[] recordNames,
        Func<XElement, ParsedSanctionsEntry?> map,
        Func<XElement, DateTimeOffset?> published,
        CancellationToken cancellationToken)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxCharacters,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        try
        {
            using XmlReader reader = XmlReader.Create(stream, settings);
            if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != rootName)
            {
                return SanctionsParseResult.Failure(SanctionsParseErrors.InvalidFormat);
            }

            // Kök belge okunmadan yalnız öznitelikleriyle taşınır (liste tarihi); ad alanı bildirimleri alınmaz.
            XElement root = new(reader.LocalName);
            while (reader.MoveToNextAttribute())
            {
                if (reader.Prefix.Length == 0 && reader.LocalName != "xmlns")
                {
                    root.SetAttributeValue(reader.LocalName, reader.Value);
                }
            }

            reader.MoveToElement();
            Dictionary<string, ParsedSanctionsEntry> entries = new(StringComparer.Ordinal);
            reader.Read();
            while (!reader.EOF)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.Element && recordNames.Contains(reader.LocalName))
                {
                    // ReadFrom okuyucuyu kaydın sonrasına taşır; ayrıca Read çağrılmaz.
                    ParsedSanctionsEntry? entry = map((XElement)XNode.ReadFrom(reader));
                    if (entry is not null)
                    {
                        entries.TryAdd(entry.ExternalKey, entry);
                    }
                }
                else
                {
                    reader.Read();
                }
            }

            return entries.Count == 0
                ? SanctionsParseResult.Failure(SanctionsParseErrors.EmptyList)
                : SanctionsParseResult.Success(new ParsedSanctionsList(published(root), [.. entries.Values]));
        }
        catch (XmlException)
        {
            return SanctionsParseResult.Failure(SanctionsParseErrors.InvalidFormat);
        }
    }

    /// <summary>Anahtarı ya da adı olmayan kayıt atlanır. İlk Latin harfli ad birincil ad, ötekiler takma addır.</summary>
    public static ParsedSanctionsEntry? Entry(
        string? key, SanctionsEntryKind kind, IEnumerable<string> names, IReadOnlyList<SanctionsIdentifier> identifiers, string? program)
    {
        List<string> distinct = [.. names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.Ordinal)];
        if (string.IsNullOrWhiteSpace(key) || distinct.Count == 0)
        {
            return null;
        }

        string primary = distinct.FirstOrDefault(n => n.Any(c => c < 'Ͱ' && char.IsLetter(c))) ?? distinct[0];
        distinct.Remove(primary);
        return new ParsedSanctionsEntry(key.Trim(), kind, primary, distinct, identifiers, string.IsNullOrWhiteSpace(program) ? null : program.Trim());
    }

    public static IEnumerable<XElement> Children(this XElement element, string name) => element.Elements().Where(e => e.Name.LocalName == name);

    public static string? Text(this XElement element, string name)
    {
        string? value = element.Children(name).FirstOrDefault()?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public static string? Attr(this XElement element, string name)
    {
        string? value = element.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public static DateTimeOffset? Date(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date)
            ? date.ToUniversalTime()
            : null;
}
