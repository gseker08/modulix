using System.Text;
using Modulix.Core.Contracts.Sanctions;
using Modulix.Core.Sanctions;
using Modulix.Core.Sanctions.Parsing;

namespace Modulix.Core.Tests.Sanctions;

public class SanctionsParserTests
{
    private const string Ofac = """
        <?xml version="1.0" encoding="utf-8"?>
        <sdnList xmlns="http://ornek.test/sdn">
          <publshInformation><Publish_Date>12/01/2026</Publish_Date><Record_Count>3</Record_Count></publshInformation>
          <sdnEntry><uid>1</uid><firstName>Zorvan</firstName><lastName>KELMAR</lastName><sdnType>Individual</sdnType>
            <programList><program>PRG1</program></programList>
            <akaList><aka><uid>9</uid><firstName>Dastu</firstName><lastName>PIRLAN</lastName></aka></akaList>
            <idList><id><idType>Passport</idType><idNumber>P1234567</idNumber></id></idList>
          </sdnEntry>
          <sdnEntry><uid>2</uid><lastName>KELMAR TRADING</lastName><sdnType>Entity</sdnType>
            <idList><id><idType>Tax ID No.</idType><idNumber>1234567890</idNumber></id></idList></sdnEntry>
          <sdnEntry><uid>3</uid><lastName>ZORVAN STAR</lastName><sdnType>Vessel</sdnType>
            <idList><id><idType>Vessel Registration Identification</idType><idNumber>IMO 9999991</idNumber></id></idList></sdnEntry>
        </sdnList>
        """;

    private const string Eu = """
        <export xmlns="http://ornek.test/fsf" generationDate="2026-12-01T10:00:00Z">
          <sanctionEntity logicalId="11">
            <regulation programme="PRG2"/>
            <subjectType code="person"/>
            <nameAlias wholeName="Zorvan Kelmar"/><nameAlias wholeName="Dastu Pirlan"/>
            <identification identificationTypeCode="passport" number="P7654321"/>
          </sanctionEntity>
          <sanctionEntity logicalId="12">
            <subjectType code="enterprise"/>
            <nameAlias wholeName="Kelmar Trading"/>
            <identification identificationTypeCode="regnumber" number="REG-000123456"/>
          </sanctionEntity>
        </export>
        """;

    private const string Un = """
        <CONSOLIDATED_LIST dateGenerated="2026-12-01T10:00:00Z">
          <INDIVIDUALS>
            <INDIVIDUAL><DATAID>21</DATAID><FIRST_NAME>ZORVAN</FIRST_NAME><SECOND_NAME>KELMAR</SECOND_NAME>
              <UN_LIST_TYPE>PRG3</UN_LIST_TYPE><REFERENCE_NUMBER>XX.001</REFERENCE_NUMBER>
              <INDIVIDUAL_ALIAS><ALIAS_NAME>Dastu Pirlan</ALIAS_NAME></INDIVIDUAL_ALIAS><INDIVIDUAL_ALIAS><ALIAS_NAME/></INDIVIDUAL_ALIAS>
              <INDIVIDUAL_DOCUMENT><TYPE_OF_DOCUMENT>National Identification Number</TYPE_OF_DOCUMENT><NUMBER>10000000146</NUMBER></INDIVIDUAL_DOCUMENT>
            </INDIVIDUAL>
          </INDIVIDUALS>
          <ENTITIES>
            <ENTITY><DATAID>22</DATAID><FIRST_NAME>KELMAR TRADING</FIRST_NAME><ENTITY_ALIAS><ALIAS_NAME>KT Group</ALIAS_NAME></ENTITY_ALIAS></ENTITY>
          </ENTITIES>
        </CONSOLIDATED_LIST>
        """;

    private static MemoryStream Stream(string xml) => new(Encoding.UTF8.GetBytes(xml));

    private static ParsedSanctionsList Ok(SanctionsParseResult result)
    {
        Assert.Null(result.ErrorCode);
        return Assert.IsType<ParsedSanctionsList>(result.List);
    }

    [Fact]
    public void Ofac_ornegi_ayristirilir()
    {
        ParsedSanctionsList list = Ok(OfacListParser.Parse(Stream(Ofac)));

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), list.PublishedAt);
        Assert.Equal(3, list.Entries.Count);
        ParsedSanctionsEntry person = list.Entries[0];
        Assert.Equal(("1", "Zorvan KELMAR", SanctionsEntryKind.Person, "PRG1"), (person.ExternalKey, person.PrimaryName, person.Kind, person.Program));
        Assert.Equal(["Dastu PIRLAN"], person.Aliases);
        Assert.Equal(new SanctionsIdentifier(SanctionsIdentifierType.Passport, "P1234567"), Assert.Single(person.Identifiers));
        Assert.Equal(SanctionsEntryKind.Organization, list.Entries[1].Kind);
        Assert.Equal(SanctionsIdentifierType.TaxNumber, list.Entries[1].Identifiers[0].Type);
        Assert.Equal(SanctionsEntryKind.Vessel, list.Entries[2].Kind);
        Assert.Equal(SanctionsIdentifierType.Imo, list.Entries[2].Identifiers[0].Type);
    }

    [Fact]
    public void Ab_ornegi_ayristirilir()
    {
        ParsedSanctionsList list = Ok(EuListParser.Parse(Stream(Eu)));

        Assert.NotNull(list.PublishedAt);
        Assert.Equal(2, list.Entries.Count);
        Assert.Equal(("11", "Zorvan Kelmar", SanctionsEntryKind.Person, "PRG2"),
            (list.Entries[0].ExternalKey, list.Entries[0].PrimaryName, list.Entries[0].Kind, list.Entries[0].Program));
        Assert.Equal(["Dastu Pirlan"], list.Entries[0].Aliases);
        Assert.Equal(SanctionsIdentifierType.Passport, list.Entries[0].Identifiers[0].Type);
        Assert.Equal(SanctionsEntryKind.Organization, list.Entries[1].Kind);
        Assert.Equal(SanctionsIdentifierType.Registration, list.Entries[1].Identifiers[0].Type);
    }

    [Fact]
    public void Bm_ornegi_ayristirilir()
    {
        ParsedSanctionsList list = Ok(UnListParser.Parse(Stream(Un)));

        Assert.NotNull(list.PublishedAt);
        Assert.Equal(2, list.Entries.Count);
        ParsedSanctionsEntry person = list.Entries[0];
        Assert.Equal(("21", "ZORVAN KELMAR", SanctionsEntryKind.Person, "PRG3, XX.001"), (person.ExternalKey, person.PrimaryName, person.Kind, person.Program));
        Assert.Equal(["Dastu Pirlan"], person.Aliases);
        Assert.Equal(SanctionsIdentifierType.NationalId, person.Identifiers[0].Type);
        Assert.Equal(SanctionsEntryKind.Organization, list.Entries[1].Kind);
        Assert.Equal(["KT Group"], list.Entries[1].Aliases);
    }

    [Fact]
    public void Masak_satirlari_basliktan_bulunur_ve_anahtar_kararlidir()
    {
        List<IReadOnlyList<object?>> rows =
        [
            ["ÖRNEK LİSTE"],
            ["Sıra No", "Adı Soyadı / Unvanı", "Diğer Adları", "TCKN/VKN", "Pasaport No", "Doğum Tarihi"],
            [1d, "Zorvan Kelmar", "Dastu Pirlan; Z. Kelmar", 10000000146d, "-", new DateTime(1980, 1, 2)],
            [2d, "Kelmar Ticaret A.Ş.", null, "1234567890", null, null],
            [3d, "Pirlan Dastu", null, null, null, "1975"],
            [null, null],
        ];

        ParsedSanctionsList list = Ok(MasakListParser.Parse(rows, "6415 md.6"));

        Assert.Equal(3, list.Entries.Count);
        ParsedSanctionsEntry person = list.Entries[0];
        Assert.Equal(("Zorvan Kelmar", SanctionsEntryKind.Person, "6415 md.6"), (person.PrimaryName, person.Kind, person.Program));
        Assert.Equal(["Dastu Pirlan", "Z. Kelmar"], person.Aliases);
        Assert.Equal(new SanctionsIdentifier(SanctionsIdentifierType.NationalId, "10000000146"), Assert.Single(person.Identifiers));
        Assert.Equal(SanctionsEntryKind.Organization, list.Entries[1].Kind);
        Assert.Equal(SanctionsIdentifierType.TaxNumber, list.Entries[1].Identifiers[0].Type);

        // Satır sırası değişse de anahtarlar aynı kalır.
        rows.Reverse(2, 3);
        Assert.Equal(
            list.Entries.Select(e => e.ExternalKey).Order(),
            Ok(MasakListParser.Parse(rows, "6415 md.6")).Entries.Select(e => e.ExternalKey).Order());
    }

    [Fact]
    public void Masak_basliksiz_ya_da_bos_liste_basarisizdir()
    {
        Assert.Equal(SanctionsParseErrors.InvalidFormat, MasakListParser.Parse([["a", "b"]], "p").ErrorCode);
        Assert.Equal(SanctionsParseErrors.EmptyList, MasakListParser.Parse([["Adı Soyadı"]], "p").ErrorCode);
    }

    [Theory]
    [InlineData("sdnList")]
    [InlineData("export")]
    [InlineData("CONSOLIDATED_LIST")]
    public void Bozuk_bos_dtd_ve_taninmayan_belge_basarisizdir(string root)
    {
        Func<string, SanctionsParseResult> parse = root switch
        {
            "sdnList" => xml => OfacListParser.Parse(Stream(xml)),
            "export" => xml => EuListParser.Parse(Stream(xml)),
            _ => xml => UnListParser.Parse(Stream(xml)),
        };

        Assert.Equal(SanctionsParseErrors.InvalidFormat, parse($"<{root}><sdnEntry>").ErrorCode);
        Assert.Equal(SanctionsParseErrors.InvalidFormat, parse("<html><body/></html>").ErrorCode);
        Assert.Equal(SanctionsParseErrors.InvalidFormat, parse(string.Empty).ErrorCode);
        Assert.Equal(SanctionsParseErrors.InvalidFormat, parse($"<!DOCTYPE {root} [<!ENTITY a \"b\">]><{root}>&a;</{root}>").ErrorCode);
        Assert.Equal(SanctionsParseErrors.EmptyList, parse($"<{root}></{root}>").ErrorCode);
        Assert.Equal(SanctionsParseErrors.EmptyList, parse($"<{root}/>").ErrorCode);
    }
}
