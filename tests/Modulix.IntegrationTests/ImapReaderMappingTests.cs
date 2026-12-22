using System.Reflection;
using MimeKit;
using Modulix.Core.Contracts.Communication;

namespace Modulix.IntegrationTests;

/// <summary>
/// IMAP okuyucusunun MIME iletisini <see cref="InboundMailItem"/>'a çevirmesi (BCC için alıcı ipuçları, Authentication-Results).
/// Okuyucu iç sınıftır; veritabanı gerekmez, çeviri yansıma ile çağrılır.
/// </summary>
public sealed class ImapReaderMappingTests
{
    private static InboundMailItem Map(MimeMessage message)
    {
        Type reader = typeof(Modulix.Infrastructure.Email.ImapFetchedMessage).Assembly.GetType("Modulix.Infrastructure.Email.MailKitImapReader")!;
        MethodInfo method = reader.GetMethod("ToItem", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (InboundMailItem)method.Invoke(null, [message, "kutu@firma.test"])!;
    }

    private static MimeMessage Parse(string raw)
    {
        using MemoryStream stream = new(System.Text.Encoding.UTF8.GetBytes(raw.ReplaceLineEndings("\r\n")));
        return MimeMessage.Load(stream);
    }

    private const string Base = "From: a@x.test\nSubject: Merhaba\nMessage-ID: <1@x.test>\nDate: Mon, 21 Dec 2026 10:00:00 +0000\nContent-Type: text/plain\n\ngovde\n";

    [Fact]
    public void Delivered_to_kucuk_harfe_cevrilir_ve_to_cc_listelenir()
    {
        InboundMailItem item = Map(Parse("Delivered-To: Crm+ABC123@Firma.Test\nTo: Bir <Bir@X.test>, iki@x.test\nCc: Uc@x.test\n" + Base));

        Assert.Contains("crm+abc123@firma.test", item.RecipientHints!);
        Assert.Contains("bir@x.test", item.RecipientHints!);
        Assert.Contains("uc@x.test", item.RecipientHints!);
        Assert.Equal(["bir@x.test", "iki@x.test"], item.ToAddresses!);
        Assert.Equal(["uc@x.test"], item.CcAddresses!);
        Assert.Equal("Bir@X.test", item.To); // Mevcut To davranışı değişmedi.
    }

    [Fact]
    public void Plus_adres_x_original_to_ve_envelope_to_okunur()
    {
        InboundMailItem item = Map(Parse("X-Original-To: crm+tok@firma.test\nEnvelope-To: ENV@firma.test\nTo: baska@x.test\n" + Base));

        Assert.Contains("crm+tok@firma.test", item.RecipientHints!);
        Assert.Contains("env@firma.test", item.RecipientHints!);
    }

    [Fact]
    public void Yalniz_en_ustteki_authentication_results_alinir()
    {
        InboundMailItem item = Map(Parse("Authentication-Results: mx.firma.test; spf=pass; dkim=pass\nAuthentication-Results: sahte; spf=fail\nTo: a@x.test\n" + Base));

        Assert.Equal("mx.firma.test; spf=pass; dkim=pass", item.AuthenticationResults);
    }

    [Fact]
    public void Eksik_basliklarda_bos_ya_da_null_doner()
    {
        InboundMailItem item = Map(Parse(Base));

        Assert.Empty(item.RecipientHints!);
        Assert.Empty(item.ToAddresses!);
        Assert.Empty(item.CcAddresses!);
        Assert.Null(item.AuthenticationResults);
        Assert.Equal("kutu@firma.test", item.To);
    }

    [Fact]
    public void Liste_ve_baslik_uzunluklari_sinirlanir()
    {
        string many = string.Join(", ", Enumerable.Range(0, 80).Select(i => $"u{i}@x.test"));
        string longAuth = new('a', 5000);
        InboundMailItem item = Map(Parse($"To: {many}\nAuthentication-Results: {longAuth}\n" + Base));

        Assert.Equal(50, item.ToAddresses!.Count);
        Assert.Equal(50, item.RecipientHints!.Count);
        Assert.Equal(1000, item.AuthenticationResults!.Length);
    }

    [Fact]
    public void Sahte_baslik_seli_To_ve_Cc_adreslerini_ve_ilk_basliklari_disari_itmez()
    {
        string flood = string.Join("\n", Enumerable.Range(0, 80).Select(i => $"X-Original-To: sahte{i}@x.test"));
        InboundMailItem item = Map(Parse($"Delivered-To: gercek+jeton@firma.test\n{flood}\nTo: alici@musteri.test\n" + Base));

        Assert.Contains("gercek+jeton@firma.test", item.RecipientHints!);
        Assert.Contains("alici@musteri.test", item.RecipientHints!);
        Assert.True(item.RecipientHints!.Count <= 50);
        Assert.Equal(10, item.RecipientHints!.Count(h => h.StartsWith("sahte", StringComparison.Ordinal) || h.StartsWith("gercek", StringComparison.Ordinal)));
    }

    [Fact]
    public void Eski_cagrilar_yeni_alanlar_olmadan_derlenir()
    {
        InboundMailItem item = new("id", "a@x.test", null, "k@x.test", "s", "g", null, [], DateTimeOffset.UtcNow, null, null, false, false);

        Assert.Null(item.RecipientHints);
        Assert.Null(item.AuthenticationResults);
    }
}
