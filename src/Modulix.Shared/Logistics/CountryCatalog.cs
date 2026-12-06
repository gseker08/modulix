namespace Modulix.Shared.Logistics;

/// <summary>Ülke kataloğu satırı: ISO 3166-1 alfa-2 kodu ile Türkçe, İngilizce ve Azerbaycan Türkçesi ad.</summary>
public sealed record CountryInfo(string Code, string NameTr, string NameEn, string NameAz)
{
    /// <summary>Arayüz diline göre ad ("en" İngilizce, "az" Azerbaycan Türkçesi; bilinmeyen dilde Türkçe).</summary>
    public string Name(string? language) => language?.ToLowerInvariant() switch
    {
        "en" => NameEn,
        "az" => NameAz,
        _ => NameTr,
    };
}

/// <summary>
/// Ülke kataloğu (ADR-0043 K3): ISO 3166-1 alfa-2'deki 249 ülke ve bölge. Salt okunur platform kataloğudur; tenant ülke eklemez. Kod hiçbir yerde
/// ada bakmaz, yalnızca koda bakar. Sunucu doğrulaması aynı kod kümesini <c>Modulix.Core.Contracts.Records.IsoCountryCodes</c> ile yapar (proje
/// referans kuralı iki projenin birbirini görmesine izin vermez); iki listenin aynı olduğu entegrasyon testlerinde denetlenir.
/// </summary>
public static class CountryCatalog
{
    public const int CodeLength = 2;

    /// <summary>Yeni kayıtta ön seçili ülke (firma ayarı <c>logistics.default-country</c> sunucuda uygulanır; bu yalnızca formun ilk değeridir).</summary>
    public const string DefaultCode = "TR";

    private const string Data = """
        AD|Andorra|Andorra|Andorra
        AE|Birleşik Arap Emirlikleri|United Arab Emirates|Birləşmiş Ərəb Əmirlikləri
        AF|Afganistan|Afghanistan|Əfqanıstan
        AG|Antigua ve Barbuda|Antigua and Barbuda|Antiqua və Barbuda
        AI|Anguilla|Anguilla|Anqilya
        AL|Arnavutluk|Albania|Albaniya
        AM|Ermenistan|Armenia|Ermənistan
        AO|Angola|Angola|Anqola
        AQ|Antarktika|Antarctica|Antarktida
        AR|Arjantin|Argentina|Argentina
        AS|Amerikan Samoası|American Samoa|Amerika Samoası
        AT|Avusturya|Austria|Avstriya
        AU|Avustralya|Australia|Avstraliya
        AW|Aruba|Aruba|Aruba
        AX|Åland Adaları|Åland Islands|Aland adaları
        AZ|Azerbaycan|Azerbaijan|Azərbaycan
        BA|Bosna-Hersek|Bosnia and Herzegovina|Bosniya və Herseqovina
        BB|Barbados|Barbados|Barbados
        BD|Bangladeş|Bangladesh|Banqladeş
        BE|Belçika|Belgium|Belçika
        BF|Burkina Faso|Burkina Faso|Burkina-Faso
        BG|Bulgaristan|Bulgaria|Bolqarıstan
        BH|Bahreyn|Bahrain|Bəhreyn
        BI|Burundi|Burundi|Burundi
        BJ|Benin|Benin|Benin
        BL|Saint Barthélemy|Saint Barthélemy|Sen-Bartelemi
        BM|Bermuda|Bermuda|Bermud adaları
        BN|Brunei|Brunei|Bruney
        BO|Bolivya|Bolivia|Boliviya
        BQ|Karayip Hollandası|Caribbean Netherlands|Karib Niderlandı
        BR|Brezilya|Brazil|Braziliya
        BS|Bahamalar|Bahamas|Baham adaları
        BT|Bhutan|Bhutan|Butan
        BV|Bouvet Adası|Bouvet Island|Buve adası
        BW|Botsvana|Botswana|Botsvana
        BY|Belarus|Belarus|Belarus
        BZ|Belize|Belize|Beliz
        CA|Kanada|Canada|Kanada
        CC|Cocos (Keeling) Adaları|Cocos (Keeling) Islands|Kokos (Kilinq) adaları
        CD|Kongo Demokratik Cumhuriyeti|Democratic Republic of the Congo|Kongo Demokratik Respublikası
        CF|Orta Afrika Cumhuriyeti|Central African Republic|Mərkəzi Afrika Respublikası
        CG|Kongo Cumhuriyeti|Republic of the Congo|Kongo Respublikası
        CH|İsviçre|Switzerland|İsveçrə
        CI|Fildişi Sahili|Côte d'Ivoire|Kot-d'İvuar
        CK|Cook Adaları|Cook Islands|Kuk adaları
        CL|Şili|Chile|Çili
        CM|Kamerun|Cameroon|Kamerun
        CN|Çin|China|Çin
        CO|Kolombiya|Colombia|Kolumbiya
        CR|Kosta Rika|Costa Rica|Kosta-Rika
        CU|Küba|Cuba|Kuba
        CV|Yeşil Burun|Cabo Verde|Kabo-Verde
        CW|Curaçao|Curaçao|Kürasao
        CX|Christmas Adası|Christmas Island|Milad adası
        CY|Kıbrıs|Cyprus|Kipr
        CZ|Çekya|Czechia|Çexiya
        DE|Almanya|Germany|Almaniya
        DJ|Cibuti|Djibouti|Cibuti
        DK|Danimarka|Denmark|Danimarka
        DM|Dominika|Dominica|Dominika
        DO|Dominik Cumhuriyeti|Dominican Republic|Dominikan Respublikası
        DZ|Cezayir|Algeria|Əlcəzair
        EC|Ekvador|Ecuador|Ekvador
        EE|Estonya|Estonia|Estoniya
        EG|Mısır|Egypt|Misir
        EH|Batı Sahra|Western Sahara|Qərbi Sahara
        ER|Eritre|Eritrea|Eritreya
        ES|İspanya|Spain|İspaniya
        ET|Etiyopya|Ethiopia|Efiopiya
        FI|Finlandiya|Finland|Finlandiya
        FJ|Fiji|Fiji|Fici
        FK|Falkland Adaları|Falkland Islands|Folklend adaları
        FM|Mikronezya|Micronesia|Mikroneziya
        FO|Faroe Adaları|Faroe Islands|Farer adaları
        FR|Fransa|France|Fransa
        GA|Gabon|Gabon|Qabon
        GB|Birleşik Krallık|United Kingdom|Birləşmiş Krallıq
        GD|Grenada|Grenada|Qrenada
        GE|Gürcistan|Georgia|Gürcüstan
        GF|Fransız Guyanası|French Guiana|Fransa Qvianası
        GG|Guernsey|Guernsey|Gernsi
        GH|Gana|Ghana|Qana
        GI|Cebelitarık|Gibraltar|Cəbəllütariq
        GL|Grönland|Greenland|Qrenlandiya
        GM|Gambiya|Gambia|Qambiya
        GN|Gine|Guinea|Qvineya
        GP|Guadeloupe|Guadeloupe|Qvadelupa
        GQ|Ekvator Ginesi|Equatorial Guinea|Ekvatorial Qvineya
        GR|Yunanistan|Greece|Yunanıstan
        GS|Güney Georgia ve Güney Sandwich Adaları|South Georgia and the South Sandwich Islands|Cənubi Corciya və Cənubi Sendviç adaları
        GT|Guatemala|Guatemala|Qvatemala
        GU|Guam|Guam|Quam
        GW|Gine-Bissau|Guinea-Bissau|Qvineya-Bisau
        GY|Guyana|Guyana|Qayana
        HK|Hong Kong|Hong Kong|Honkonq
        HM|Heard Adası ve McDonald Adaları|Heard Island and McDonald Islands|Hörd və Makdonald adaları
        HN|Honduras|Honduras|Honduras
        HR|Hırvatistan|Croatia|Xorvatiya
        HT|Haiti|Haiti|Haiti
        HU|Macaristan|Hungary|Macarıstan
        ID|Endonezya|Indonesia|İndoneziya
        IE|İrlanda|Ireland|İrlandiya
        IL|İsrail|Israel|İsrail
        IM|Man Adası|Isle of Man|Men adası
        IN|Hindistan|India|Hindistan
        IO|Britanya Hint Okyanusu Toprakları|British Indian Ocean Territory|Britaniyanın Hind Okeanı Ərazisi
        IQ|Irak|Iraq|İraq
        IR|İran|Iran|İran
        IS|İzlanda|Iceland|İslandiya
        IT|İtalya|Italy|İtaliya
        JE|Jersey|Jersey|Cersi
        JM|Jamaika|Jamaica|Yamayka
        JO|Ürdün|Jordan|İordaniya
        JP|Japonya|Japan|Yaponiya
        KE|Kenya|Kenya|Keniya
        KG|Kırgızistan|Kyrgyzstan|Qırğızıstan
        KH|Kamboçya|Cambodia|Kamboca
        KI|Kiribati|Kiribati|Kiribati
        KM|Komorlar|Comoros|Komor adaları
        KN|Saint Kitts ve Nevis|Saint Kitts and Nevis|Sent-Kits və Nevis
        KP|Kuzey Kore|North Korea|Şimali Koreya
        KR|Güney Kore|South Korea|Cənubi Koreya
        KW|Kuveyt|Kuwait|Küveyt
        KY|Cayman Adaları|Cayman Islands|Kayman adaları
        KZ|Kazakistan|Kazakhstan|Qazaxıstan
        LA|Laos|Laos|Laos
        LB|Lübnan|Lebanon|Livan
        LC|Saint Lucia|Saint Lucia|Sent-Lusiya
        LI|Liechtenstein|Liechtenstein|Lixtenşteyn
        LK|Sri Lanka|Sri Lanka|Şri-Lanka
        LR|Liberya|Liberia|Liberiya
        LS|Lesotho|Lesotho|Lesoto
        LT|Litvanya|Lithuania|Litva
        LU|Lüksemburg|Luxembourg|Lüksemburq
        LV|Letonya|Latvia|Latviya
        LY|Libya|Libya|Liviya
        MA|Fas|Morocco|Mərakeş
        MC|Monako|Monaco|Monako
        MD|Moldova|Moldova|Moldova
        ME|Karadağ|Montenegro|Monteneqro
        MF|Saint Martin|Saint Martin|Sent-Martin
        MG|Madagaskar|Madagascar|Madaqaskar
        MH|Marshall Adaları|Marshall Islands|Marşal adaları
        MK|Kuzey Makedonya|North Macedonia|Şimali Makedoniya
        ML|Mali|Mali|Mali
        MM|Myanmar|Myanmar|Myanma
        MN|Moğolistan|Mongolia|Monqolustan
        MO|Makao|Macao|Makao
        MP|Kuzey Mariana Adaları|Northern Mariana Islands|Şimali Mariana adaları
        MQ|Martinik|Martinique|Martinika
        MR|Moritanya|Mauritania|Mavritaniya
        MS|Montserrat|Montserrat|Montserrat
        MT|Malta|Malta|Malta
        MU|Mauritius|Mauritius|Mavriki
        MV|Maldivler|Maldives|Maldiv adaları
        MW|Malavi|Malawi|Malavi
        MX|Meksika|Mexico|Meksika
        MY|Malezya|Malaysia|Malayziya
        MZ|Mozambik|Mozambique|Mozambik
        NA|Namibya|Namibia|Namibiya
        NC|Yeni Kaledonya|New Caledonia|Yeni Kaledoniya
        NE|Nijer|Niger|Niger
        NF|Norfolk Adası|Norfolk Island|Norfolk adası
        NG|Nijerya|Nigeria|Nigeriya
        NI|Nikaragua|Nicaragua|Nikaraqua
        NL|Hollanda|Netherlands|Niderland
        NO|Norveç|Norway|Norveç
        NP|Nepal|Nepal|Nepal
        NR|Nauru|Nauru|Nauru
        NU|Niue|Niue|Niue
        NZ|Yeni Zelanda|New Zealand|Yeni Zelandiya
        OM|Umman|Oman|Oman
        PA|Panama|Panama|Panama
        PE|Peru|Peru|Peru
        PF|Fransız Polinezyası|French Polynesia|Fransa Polineziyası
        PG|Papua Yeni Gine|Papua New Guinea|Papua-Yeni Qvineya
        PH|Filipinler|Philippines|Filippin
        PK|Pakistan|Pakistan|Pakistan
        PL|Polonya|Poland|Polşa
        PM|Saint Pierre ve Miquelon|Saint Pierre and Miquelon|Sen-Pyer və Mikelon
        PN|Pitcairn Adaları|Pitcairn Islands|Pitkern adaları
        PR|Porto Riko|Puerto Rico|Puerto-Riko
        PS|Filistin|Palestine|Fələstin
        PT|Portekiz|Portugal|Portuqaliya
        PW|Palau|Palau|Palau
        PY|Paraguay|Paraguay|Paraqvay
        QA|Katar|Qatar|Qətər
        RE|Réunion|Réunion|Reyunyon
        RO|Romanya|Romania|Rumıniya
        RS|Sırbistan|Serbia|Serbiya
        RU|Rusya|Russia|Rusiya
        RW|Ruanda|Rwanda|Ruanda
        SA|Suudi Arabistan|Saudi Arabia|Səudiyyə Ərəbistanı
        SB|Solomon Adaları|Solomon Islands|Solomon adaları
        SC|Seyşeller|Seychelles|Seyşel adaları
        SD|Sudan|Sudan|Sudan
        SE|İsveç|Sweden|İsveç
        SG|Singapur|Singapore|Sinqapur
        SH|Saint Helena|Saint Helena|Müqəddəs Yelena
        SI|Slovenya|Slovenia|Sloveniya
        SJ|Svalbard ve Jan Mayen|Svalbard and Jan Mayen|Svalbard və Yan-Mayen
        SK|Slovakya|Slovakia|Slovakiya
        SL|Sierra Leone|Sierra Leone|Sierra-Leone
        SM|San Marino|San Marino|San-Marino
        SN|Senegal|Senegal|Seneqal
        SO|Somali|Somalia|Somali
        SR|Surinam|Suriname|Surinam
        SS|Güney Sudan|South Sudan|Cənubi Sudan
        ST|São Tomé ve Príncipe|São Tomé and Príncipe|San-Tome və Prinsipi
        SV|El Salvador|El Salvador|Salvador
        SX|Sint Maarten|Sint Maarten|Sint-Marten
        SY|Suriye|Syria|Suriya
        SZ|Esvatini|Eswatini|Esvatini
        TC|Turks ve Caicos Adaları|Turks and Caicos Islands|Törks və Kaykos adaları
        TD|Çad|Chad|Çad
        TF|Fransız Güney Toprakları|French Southern Territories|Fransanın Cənub Əraziləri
        TG|Togo|Togo|Toqo
        TH|Tayland|Thailand|Tailand
        TJ|Tacikistan|Tajikistan|Tacikistan
        TK|Tokelau|Tokelau|Tokelau
        TL|Doğu Timor|Timor-Leste|Şərqi Timor
        TM|Türkmenistan|Turkmenistan|Türkmənistan
        TN|Tunus|Tunisia|Tunis
        TO|Tonga|Tonga|Tonqa
        TR|Türkiye|Türkiye|Türkiyə
        TT|Trinidad ve Tobago|Trinidad and Tobago|Trinidad və Tobaqo
        TV|Tuvalu|Tuvalu|Tuvalu
        TW|Tayvan|Taiwan|Tayvan
        TZ|Tanzanya|Tanzania|Tanzaniya
        UA|Ukrayna|Ukraine|Ukrayna
        UG|Uganda|Uganda|Uqanda
        UM|ABD Küçük Dış Adaları|U.S. Minor Outlying Islands|ABŞ-ın Kiçik Xarici Adaları
        US|Amerika Birleşik Devletleri|United States|Amerika Birləşmiş Ştatları
        UY|Uruguay|Uruguay|Uruqvay
        UZ|Özbekistan|Uzbekistan|Özbəkistan
        VA|Vatikan|Vatican City|Vatikan
        VC|Saint Vincent ve Grenadinler|Saint Vincent and the Grenadines|Sent-Vinsent və Qrenadin
        VE|Venezuela|Venezuela|Venesuela
        VG|Britanya Virjin Adaları|British Virgin Islands|Britaniya Virgin adaları
        VI|ABD Virjin Adaları|U.S. Virgin Islands|ABŞ Virgin adaları
        VN|Vietnam|Vietnam|Vyetnam
        VU|Vanuatu|Vanuatu|Vanuatu
        WF|Wallis ve Futuna|Wallis and Futuna|Uollis və Futuna
        WS|Samoa|Samoa|Samoa
        YE|Yemen|Yemen|Yəmən
        YT|Mayotte|Mayotte|Mayotta
        ZA|Güney Afrika|South Africa|Cənubi Afrika
        ZM|Zambiya|Zambia|Zambiya
        ZW|Zimbabve|Zimbabwe|Zimbabve
        """;

    /// <summary>Bütün ülkeler, koda göre sıralı.</summary>
    public static IReadOnlyList<CountryInfo> All { get; } = Parse();

    private static readonly Dictionary<string, CountryInfo> ByCode = All.ToDictionary(c => c.Code, StringComparer.Ordinal);

    /// <summary>Kod geçerli bir ISO 3166-1 alfa-2 kodu mu (büyük harf).</summary>
    public static bool IsValid(string? code) => code is not null && ByCode.ContainsKey(code);

    /// <summary>Koda göre ülke; bilinmeyen kod için null.</summary>
    public static CountryInfo? Find(string? code) => code is not null && ByCode.TryGetValue(code, out var country) ? country : null;

    /// <summary>Kodun görünen adı; bilinmeyen kod olduğu gibi döner (eski ya da bozuk veriyi gizlemez).</summary>
    public static string NameOf(string? code, string? language = null) => Find(code)?.Name(language) ?? code ?? string.Empty;

    private static List<CountryInfo> Parse() =>
    [
        .. Data.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|'))
            .Select(f => new CountryInfo(f[0], f[1], f[2], f[3])),
    ];
}
