using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Modulix.Api.Auth;

/// <summary>
/// Tam içerik güvenlik politikası. Betikler yalnızca aynı kaynaktan ve sunulan <c>index.html</c>'deki satır içi betiklerin
/// (Blazor import map'i) karmasıyla çalışır. Karma, her ortamda o ortamın gerçekten sunduğu dosyadan açılışta bir kez
/// hesaplanır; import map içeriği derlemeden derlemeye değişir.
/// </summary>
public static partial class ContentSecurityPolicy
{
    /// <summary><c>Security:Csp:ReportOnly=true</c>: tam politika uygulanmaz, yalnızca raporlanır (geri dönüş anahtarı).</summary>
    public const string ReportOnlyKey = "Security:Csp:ReportOnly";

    private const string IndexFile = "index.html";

    /// <summary>
    /// Politikayı kurar. <paramref name="scriptHashes"/> <c>'sha256-…'</c> biçimindedir. <paramref name="development"/>
    /// ise yerel geliştirme araçlarının (tarayıcı yenileme, Browser Link) localhost betik ve bağlantılarına izin verilir.
    /// </summary>
    public static string Build(IEnumerable<string> scriptHashes, bool development)
    {
        // Geliştirmede Visual Studio / dotnet watch araçları (tarayıcı yenileme, Browser Link) başka bir yerel porttan
        // betik yükler ve WebSocket açar; yalnız Development'ta ve yalnız localhost için izin verilir.
        const string LocalTools = "http://localhost:* https://localhost:* ws://localhost:* wss://localhost:*";
        string script = string.Join(' ', ["'self'", "'wasm-unsafe-eval'", .. scriptHashes]);
        if (development)
        {
            script += " http://localhost:* https://localhost:*";
        }

        string connect = development ? $"'self' {LocalTools}" : "'self'";

        // img-src https: e-posta şablonu ve imza önizlemeleri dış adresli görsel gösterebilir (HtmlSanitizer izin verir).
        return $"default-src 'self'; script-src {script}; connect-src {connect}; img-src 'self' data: https:; "
            + "style-src 'self' 'unsafe-inline'; font-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'self'; form-action 'self'";
    }

    /// <summary>
    /// HTML'deki satır içi (src'siz, boş olmayan) betiklerin <c>'sha256-…'</c> karmaları. Tarayıcı, HTML ayrıştırıcısının
    /// verdiği metni karmalar: satır sonları LF'ye çevrilmiş olur, başka hiçbir boşluk değişmez.
    /// </summary>
    public static IReadOnlyList<string> InlineScriptHashes(string html)
    {
        string text = html.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        List<string> hashes = [];
        foreach (Match match in CommentOrScript().Matches(text))
        {
            string body = match.Groups["body"].Value;
            if (body.Length == 0 || HasSource(match.Groups["attributes"].Value))
            {
                continue;
            }

            string hash = $"'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(body)))}'";
            if (!hashes.Contains(hash))
            {
                hashes.Add(hash);
            }
        }

        return hashes;
    }

    /// <summary>
    /// Sunulan <c>index.html</c>'in satır içi betik karmaları. Dosya yoksa ya da okunamazsa boş döner ve uyarı yazılır
    /// (açılış engellenmez).
    /// </summary>
    public static IReadOnlyList<string> ReadScriptHashes(IWebHostEnvironment environment, ILogger logger)
    {
        try
        {
            var file = environment.WebRootFileProvider.GetFileInfo(IndexFile);
            if (file.Exists)
            {
                using var reader = new StreamReader(file.CreateReadStream(), Encoding.UTF8);
                return InlineScriptHashes(reader.ReadToEnd());
            }

            logger.LogWarning("index.html bulunamadı: içerik güvenlik politikası betik karması olmadan gönderilecek.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "index.html okunamadı: içerik güvenlik politikası betik karması olmadan gönderilecek.");
        }

        return [];
    }

    private static bool HasSource(string attributes) =>
        Attribute().Matches(attributes).Any(a => a.Groups["name"].Value.Equals("src", StringComparison.OrdinalIgnoreCase));

    // Yorum ile betik aynı taramada: yorum içindeki betik sayılmaz, betik içindeki "<!--" betiğin parçasıdır.
    [GeneratedRegex("""<!--.*?-->|<script(?=[\s/>])(?<attributes>(?:"[^"]*"|'[^']*'|[^'">])*)>(?<body>.*?)</script\s*>""",
        RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex CommentOrScript();

    [GeneratedRegex("""(?<name>[^\s=/"'>]+)(?:\s*=\s*(?:"[^"]*"|'[^']*'|[^\s"'>]+))?""")]
    private static partial Regex Attribute();
}
