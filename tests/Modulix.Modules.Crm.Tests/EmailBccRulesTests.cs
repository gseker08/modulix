using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Tests;

/// <summary>BCC adresi jetonu ve gelen başlık yorumu kuralları (saf fonksiyonlar).</summary>
public class EmailBccRulesTests
{
    [Fact]
    public void New_token_has_fixed_length_alphabet_and_is_random()
    {
        string a = EmailBccRules.NewToken();
        string b = EmailBccRules.NewToken();

        Assert.Equal(EmailBccRules.TokenLength, a.Length);
        Assert.True(EmailBccRules.LooksValid(a));
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Hash_is_stable_sha256_hex_and_hint_is_the_tail()
    {
        string token = EmailBccRules.NewToken();

        Assert.Equal(EmailBccRules.Hash(token), EmailBccRules.Hash(token));
        Assert.Equal(EmailBccAddress.TokenHashLength, EmailBccRules.Hash(token).Length);
        Assert.NotEqual(EmailBccRules.Hash(token), EmailBccRules.Hash(EmailBccRules.NewToken()));
        Assert.Equal(token[^EmailBccRules.HintLength..], EmailBccRules.Hint(token));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kisa")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZABCDEFGHIJKLMNOPQRSTUVWXYZ")]
    public void Malformed_tokens_are_not_valid(string? value) => Assert.False(EmailBccRules.LooksValid(value));

    [Fact]
    public void Token_is_extracted_from_plain_named_and_listed_addresses()
    {
        string token = EmailBccRules.NewToken();

        Assert.Equal(token, EmailBccRules.ExtractToken([$"eposta+{token}@kutu.example"]));
        Assert.Equal(token, EmailBccRules.ExtractToken([$"Ali <EPOSTA+{token}@KUTU.example>"]));
        Assert.Equal(token, EmailBccRules.ExtractToken(["baska@x.example, " + $"eposta+{token}@kutu.example"]));
    }

    [Fact]
    public void Forged_or_malformed_forms_yield_no_token()
    {
        string token = EmailBccRules.NewToken();

        Assert.Null(EmailBccRules.ExtractToken(null));
        Assert.Null(EmailBccRules.ExtractToken([]));
        Assert.Null(EmailBccRules.ExtractToken([$"eposta@kutu.example"]));
        Assert.Null(EmailBccRules.ExtractToken([$"eposta+{token}"]));
        Assert.Null(EmailBccRules.ExtractToken([$"eposta+{token}x@kutu.example"]));
        Assert.Null(EmailBccRules.ExtractToken([$"eposta+{token[..^1]}@kutu.example"]));
        Assert.Null(EmailBccRules.ExtractToken([$"a@b@kutu.example+{token}@c"]));
        Assert.Null(EmailBccRules.ExtractToken([$"+{token}@kutu.example"]));
        Assert.Null(EmailBccRules.ExtractToken([new string('a', 2500) + $"+{token}@kutu.example"]));
    }

    [Fact]
    public void Mailbox_domain_restricts_where_the_token_is_accepted()
    {
        string token = EmailBccRules.NewToken();

        Assert.Equal(token, EmailBccRules.ExtractToken([$"e+{token}@kutu.example"], "Kutu.Example"));
        Assert.Null(EmailBccRules.ExtractToken([$"e+{token}@baska.example"], "kutu.example"));
    }

    [Fact]
    public void StripPlus_removes_only_the_plus_tag()
    {
        Assert.Equal("e@kutu.example", EmailBccRules.StripPlus("e+abc@kutu.example"));
        Assert.Equal("e@kutu.example", EmailBccRules.StripPlus("e@kutu.example"));
    }

    [Theory]
    [InlineData(null, EmailBccAuthVerdict.Unverified)]
    [InlineData("", EmailBccAuthVerdict.Unverified)]
    [InlineData("mx.example; none", EmailBccAuthVerdict.Unverified)]
    [InlineData("mx.example; spf=pass; dkim=pass; dmarc=pass", EmailBccAuthVerdict.Passed)]
    [InlineData("mx.example; spf=pass; dkim=fail", EmailBccAuthVerdict.Passed)]
    [InlineData("mx.example; spf=fail; dkim=fail", EmailBccAuthVerdict.Failed)]
    [InlineData("mx.example; DMARC=FAIL; spf=pass", EmailBccAuthVerdict.Failed)]
    [InlineData("mx.example; spf=fail; dkim=pass", EmailBccAuthVerdict.Passed)]
    [InlineData("mx.example; spf=softfail", EmailBccAuthVerdict.Unverified)]
    public void Authentication_results_are_interpreted(string? header, EmailBccAuthVerdict expected) =>
        Assert.Equal(expected, EmailBccRules.Evaluate(header));

    [Fact]
    public void Only_unmatched_messages_expire_after_thirty_days()
    {
        var received = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        Assert.Equal(received.AddDays(30), EmailBccMessage.ExpiryFor(EmailBccStatus.Unmatched, received));
        Assert.Null(EmailBccMessage.ExpiryFor(EmailBccStatus.Matched, received));
        Assert.Null(EmailBccMessage.ExpiryFor(EmailBccStatus.Assigned, received));
    }

    [Fact]
    public void Address_is_active_until_revoked_or_expired()
    {
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var address = EmailBccAddress.Issue(Guid.NewGuid(), Guid.NewGuid(), EmailBccRules.Hash("x"), "abcd", now.AddDays(1));

        Assert.True(address.IsActive(now));
        Assert.False(address.IsActive(now.AddDays(2)));
        address.Revoke(now);
        Assert.False(address.IsActive(now));
    }

    [Fact]
    public void Addresses_match_exactly_and_never_by_domain()
    {
        // Eşleşme tam küçük harfli adrestir; ortak alan adı iki adresi eşleştirmez.
        string[] a = [.. EmailBccRules.Addresses("Ali <ALI@Firma.example>")];
        string[] b = [.. EmailBccRules.Addresses("veli@firma.example")];

        Assert.Equal(["ali@firma.example"], a);
        Assert.NotEqual(a[0], b[0]);
        Assert.Empty(EmailBccRules.Addresses("boşluklu adres@x.example"));
    }
}
