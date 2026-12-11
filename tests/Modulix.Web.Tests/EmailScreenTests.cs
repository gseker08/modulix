using Modulix.Shared.Email;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>E-posta yönetim ekranının istemci mantığı (ADR-0067): durum tonu, görünüm anahtarları, yeniden deneme görünürlüğü.</summary>
public class EmailScreenTests
{
    [Theory]
    [InlineData("Sent", "stage-won")]
    [InlineData("Failed", "stage-lost")]
    [InlineData("Pending", "stage-open")]
    [InlineData("Bilinmeyen", "stage-open")]
    public void StatusBadge_DurumuTonaCevirir(string status, string expected) => Assert.Equal(expected, EmailAdminText.StatusBadge(status));

    [Fact]
    public void ShowRetry_YalnizDenenebilirVeYonetimIzniVarken()
    {
        Assert.True(EmailAdminText.ShowRetry(true, true));
        Assert.False(EmailAdminText.ShowRetry(true, false));
        Assert.False(EmailAdminText.ShowRetry(false, true));
    }

    [Fact]
    public void NormalizeView_BilinmeyeniTumuneDusurur()
    {
        Assert.Equal("failed", EmailAdminText.NormalizeView("failed"));
        Assert.Equal("all", EmailAdminText.NormalizeView("x"));
        Assert.Equal("all", EmailAdminText.NormalizeView(null));
    }

    [Fact]
    public void SourceLabel_BosuTireYapar()
    {
        Assert.Equal("—", EmailAdminText.SourceLabel(null));
        Assert.Equal("—", EmailAdminText.SourceLabel("  "));
        Assert.Equal("crm.quote", EmailAdminText.SourceLabel(" crm.quote "));
    }

    [Fact]
    public void RecipientName_AdYoksaAdresiKullanir()
    {
        Assert.Equal("Ayşe", EmailAdminText.RecipientName("Ayşe", "a@x.com"));
        Assert.Equal("a@x.com", EmailAdminText.RecipientName(null, "a@x.com"));
    }

    [Fact]
    public void ShowFailedLink_Ve_NullIfBlank()
    {
        Assert.True(EmailAdminText.ShowFailedLink(1));
        Assert.False(EmailAdminText.ShowFailedLink(0));
        Assert.Null(EmailAdminText.NullIfBlank("  "));
        Assert.Equal("a", EmailAdminText.NullIfBlank(" a "));
    }

    private static SmtpSettingsDto Smtp(string? host = "smtp.firma.com", bool enabled = false, string state = "None", bool needsTest = false) =>
        new(host, 587, "StartTls", "info@firma.com", "kullanici", true, enabled, state, null, false, needsTest, 0, 1);

    [Fact]
    public void UsesOwnServer_YalnizSunucuAdiVarken()
    {
        Assert.True(EmailAdminText.UsesOwnServer(Smtp()));
        Assert.False(EmailAdminText.UsesOwnServer(Smtp(host: null)));
        Assert.False(EmailAdminText.UsesOwnServer(Smtp(host: " ")));
        Assert.False(EmailAdminText.UsesOwnServer(null));
    }

    [Fact]
    public void CanEnable_KayitVarEtkinDegilVeSinamaGuncelken()
    {
        Assert.True(EmailAdminText.CanEnable(Smtp()));
        Assert.False(EmailAdminText.CanEnable(Smtp(enabled: true)));
        Assert.False(EmailAdminText.CanEnable(Smtp(needsTest: true)));
        Assert.False(EmailAdminText.CanEnable(Smtp(host: null)));
        Assert.False(EmailAdminText.CanEnable(null));
    }

    [Theory]
    [InlineData(true, "Ok", false, "ok", "stage-won")]
    [InlineData(true, "Error", false, "error", "stage-lost")]
    [InlineData(false, "Error", false, "error", "stage-lost")]
    [InlineData(false, "None", true, "needstest", "stage-open")]
    [InlineData(false, "Ok", false, "disabled", "stage-open")]
    public void SmtpStatus_DurumuAnahtaraVeTonaCevirir(bool enabled, string state, bool needsTest, string key, string badge)
    {
        SmtpSettingsDto dto = Smtp(enabled: enabled, state: state, needsTest: needsTest);
        Assert.Equal(key, EmailAdminText.SmtpStatusKey(dto));
        Assert.Equal(badge, EmailAdminText.SmtpStatusBadge(dto));
    }

    [Fact]
    public void SmtpStatusKey_KayitYoksaNone() => Assert.Equal("none", EmailAdminText.SmtpStatusKey(null));

    private static InboundMailboxDto Mailbox(string state = "Draft", bool needsTest = false) =>
        new(Guid.NewGuid(), "Destek", "destek@firma.com", "imap.firma.com", 993, "Ssl", "destek", true, "support.ticket", null, Guid.NewGuid(), state,
            null, false, needsTest, 0, null, null, 0, 0, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    [Theory]
    [InlineData("Active", "stage-won")]
    [InlineData("Error", "stage-lost")]
    [InlineData("Draft", "stage-open")]
    [InlineData("Disabled", "stage-open")]
    public void MailboxStatusBadge_DurumuTonaCevirir(string state, string expected) => Assert.Equal(expected, EmailAdminText.MailboxStatusBadge(state));

    [Fact]
    public void CanEnableMailbox_EtkinDegilVeSinamaGuncelken()
    {
        Assert.True(EmailAdminText.CanEnableMailbox(Mailbox()));
        Assert.True(EmailAdminText.CanEnableMailbox(Mailbox("Disabled")));
        Assert.False(EmailAdminText.CanEnableMailbox(Mailbox("Active")));
        Assert.False(EmailAdminText.CanEnableMailbox(Mailbox(needsTest: true)));
        Assert.False(EmailAdminText.CanEnableMailbox(null));
    }

    [Fact]
    public void CanDisableMailbox_YalnizEtkinKutuda()
    {
        Assert.True(EmailAdminText.CanDisableMailbox(Mailbox("Active")));
        Assert.False(EmailAdminText.CanDisableMailbox(Mailbox("Disabled")));
        Assert.False(EmailAdminText.CanDisableMailbox(null));
    }

    [Fact]
    public void ResolveMailboxTarget_HedefYoksaVarsayilan_VarsaSeciliyiYaDaIlkini()
    {
        Assert.Equal(EmailAdminText.DefaultMailboxTarget, EmailAdminText.ResolveMailboxTarget(null, []));
        InboundMailboxTargetDto[] targets = [new("a", "A"), new("b", "B")];
        Assert.Equal("b", EmailAdminText.ResolveMailboxTarget("b", targets));
        Assert.Equal("a", EmailAdminText.ResolveMailboxTarget("x", targets));
    }
}
