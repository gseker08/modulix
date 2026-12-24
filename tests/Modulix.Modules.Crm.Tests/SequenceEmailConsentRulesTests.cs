using Modulix.Core.Contracts.Communication;
using Modulix.Modules.Crm.Sequences;

namespace Modulix.Modules.Crm.Tests;

public class SequenceEmailConsentRulesTests
{
    [Theory]
    [InlineData(CommunicationOutcome.Allowed, CommunicationCodes.Granted, true)]
    [InlineData(CommunicationOutcome.Unknown, CommunicationCodes.Unknown, false)]
    [InlineData(CommunicationOutcome.Denied, CommunicationCodes.Denied, false)]
    [InlineData(CommunicationOutcome.Denied, "suppressed:opt-out", false)]
    [InlineData(CommunicationOutcome.Denied, "suppressed:hard-bounce", false)]
    [InlineData(CommunicationOutcome.Denied, CommunicationCodes.InvalidAddress, false)]
    public void Only_an_explicit_consent_allows_sending(CommunicationOutcome outcome, string code, bool allowed) =>
        Assert.Equal(allowed, SequenceEmailConsentRules.Allows(new CommunicationDecision(outcome, code, "x")));

    [Fact]
    public void The_footer_is_encoded_in_html_and_plain_in_text()
    {
        var (html, text) = SequenceEmailConsentRules.AppendFooter(
            "<p>Merhaba</p>", "Merhaba", "Ret <burada>:", "https://ornek.com/abonelik/x?a=1&b=2#t=abc");

        Assert.StartsWith("<p>Merhaba</p>", html);
        Assert.Contains("Ret &lt;burada&gt;:", html);
        Assert.Contains("href=\"https://ornek.com/abonelik/x?a=1&amp;b=2#t=abc\"", html);
        Assert.Equal("Merhaba\n\n--\nRet <burada>: https://ornek.com/abonelik/x?a=1&b=2#t=abc", text);
    }

    [Theory]
    [InlineData("<html><body><p>a</p></body></html>", "<html><body><p>a</p>", "</body></html>")]
    [InlineData("<body></body><BODY>a</BODY>", "<body></body><BODY>a", "</BODY>")]
    public void The_html_footer_goes_before_the_last_body_end_tag(string html, string before, string after)
    {
        var (result, _) = SequenceEmailConsentRules.AppendFooter(html, "a", "Ret:", "https://ornek.com/x");

        Assert.StartsWith(before + "<hr />", result);
        Assert.EndsWith("</p>" + after, result);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n ")]
    public void A_blank_text_body_gets_the_footer_without_a_separator(string body)
    {
        var (_, text) = SequenceEmailConsentRules.AppendFooter("<p>a</p>", body, "Ret:", "https://ornek.com/x");

        Assert.Equal("Ret: https://ornek.com/x", text);
    }
}
