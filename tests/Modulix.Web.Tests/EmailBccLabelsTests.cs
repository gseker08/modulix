using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>BCC e-posta panelinin durum seçimi ve eşleşmeyen ileti konusu.</summary>
public class EmailBccLabelsTests
{
    [Theory]
    [InlineData(false, true, false, "disabled")]
    [InlineData(true, false, false, "no-mailbox")]
    [InlineData(true, true, false, "none")]
    [InlineData(true, true, true, "active")]
    public void State_DurumuSecer(bool enabled, bool mailbox, bool hasAddress, string expected) =>
        Assert.Equal(expected, EmailBccLabels.State(new EmailBccAddressStatusDto(enabled, mailbox, hasAddress, null, null)));

    [Fact]
    public void State_AyarKapaliysaAdresVarsaDaKapaliDoner() =>
        Assert.Equal("disabled", EmailBccLabels.State(new EmailBccAddressStatusDto(false, true, true, "ab12", DateTimeOffset.UtcNow)));

    [Theory]
    [InlineData("Passed", "crm.email-bcc.auth.passed", "stage-won")]
    [InlineData("Unverified", "crm.email-bcc.auth.unverified", "stage-onhold")]
    [InlineData(null, "crm.email-bcc.auth.unverified", "stage-onhold")]
    public void Auth_DurumAdiVeTonuSecer(string? state, string key, string badge)
    {
        Assert.Equal(Texts.Get(key), EmailBccLabels.AuthName(state));
        Assert.Equal(badge, EmailBccLabels.AuthBadge(state));
    }

    [Fact]
    public void Subject_BosuYerTutucuyaCevirir()
    {
        Assert.Equal(Texts.Get("crm.email-bcc.unmatched.no-subject"), EmailBccLabels.Subject("  "));
        Assert.Equal("Teklif", EmailBccLabels.Subject("Teklif"));
    }
}
