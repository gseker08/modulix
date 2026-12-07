using Modulix.Core.Contracts.Localization;
using Modulix.Modules.Logistics.Lifecycle;

namespace Modulix.Modules.Logistics.Tests;

public sealed class TrackingEmailTests
{
    /// <summary>Anahtarı ve bağımsız değişkenleri olduğu gibi döndüren sözlük (çeviri içeriği bu testin konusu değil).</summary>
    private sealed class EchoCatalog : ITextCatalog
    {
        public string Get(string language, string key, params object?[] args) => args.Length == 0 ? key : $"{key}|{string.Join("|", args)}";

        public IReadOnlyDictionary<string, string> Bundle(string language) => new Dictionary<string, string>();
    }

    private static readonly LocalizedTexts Texts = new("tr", new EchoCatalog());

    [Theory]
    [InlineData("inTransit")]
    [InlineData("delivered")]
    [InlineData("partial")]
    [InlineData("failed")]
    public void Build_HerDurumIcinKonuVeBaglantiyiKurar(string status)
    {
        var content = TrackingEmail.Build(Texts, status, "İstanbul", "Ankara", "https://x.test/takip/a#tok");

        Assert.Equal($"email.tracking.headline.{status}", content.Subject);
        Assert.Contains($"email.tracking.headline.{status}", content.Html);
        Assert.Contains("İstanbul", content.Html);
        Assert.Contains("Ankara", content.Html);
        Assert.Contains("href=\"https://x.test/takip/a#tok\"", content.Html);
        Assert.Contains("https://x.test/takip/a#tok", content.Text);
    }

    [Fact]
    public void Build_SehirAdiniHtmlKodlar()
    {
        var content = TrackingEmail.Build(Texts, "delivered", "<script>alert(1)</script>", "Ankara", "https://x.test/takip/a#tok");

        Assert.DoesNotContain("<script>", content.Html);
        Assert.Contains("&lt;script&gt;", content.Html);
    }

    [Fact]
    public void Build_SehirYoksaGuzergahSatiriYok()
    {
        var content = TrackingEmail.Build(Texts, "inTransit", null, " ", "https://x.test/takip/a#tok");

        Assert.DoesNotContain("email.tracking.route", content.Html);
        Assert.DoesNotContain("email.tracking.route", content.Text);
    }

    [Theory]
    [InlineData("inTransit", true)]
    [InlineData("delivered", true)]
    [InlineData("partial", true)]
    [InlineData("failed", true)]
    [InlineData("planned", false)]
    [InlineData("cancelled", false)]
    public void IsNotifiable_YalnizDortDurum(string status, bool expected) => Assert.Equal(expected, TrackingEmail.IsNotifiable(status));
}
