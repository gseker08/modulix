using System.Net;
using Modulix.Core.Contracts.Communication;

namespace Modulix.Modules.Crm.Sequences;

/// <summary>Sıra e-postasının iletişim tercihi kararı ve ret bağlantısı alt bilgisi.</summary>
public static class SequenceEmailConsentRules
{
    /// <summary>Kuyruğun HTML ve düz metin gövdesi için sınırı; alt bilgi eklenmiş gövdeye uygulanır.</summary>
    public const int BodyMaxLength = 500_000;

    /// <summary>Yalnızca açık ret ya da engel gönderimi durdurur; izin bilinmiyorsa gönderilir.</summary>
    public static bool Allows(CommunicationDecision decision) => decision.Outcome != CommunicationOutcome.Denied;

    /// <summary>
    /// Ret bağlantısını gövdelerin sonuna ekler; HTML'de son <c>&lt;/body&gt;</c> varsa onun önüne. Düz metin boşsa ayırıcı yazılmaz.
    /// </summary>
    public static (string Html, string Text) AppendFooter(string html, string text, string footerText, string url)
    {
        string link = WebUtility.HtmlEncode(url);
        string footer = $"<hr /><p>{WebUtility.HtmlEncode(footerText)} <a href=\"{link}\">{link}</a></p>";
        int bodyEnd = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        string line = $"{footerText} {url}";
        return (
            bodyEnd < 0 ? html + footer : html.Insert(bodyEnd, footer),
            string.IsNullOrWhiteSpace(text) ? line : $"{text}\n\n--\n{line}");
    }
}
