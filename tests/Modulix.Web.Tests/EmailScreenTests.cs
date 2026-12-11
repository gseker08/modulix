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
}
