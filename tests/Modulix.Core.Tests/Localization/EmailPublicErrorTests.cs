using Modulix.Core.Email;

namespace Modulix.Core.Tests.Localization;

/// <summary>Firma e-posta görünümünde ham SMTP hatası gösterilmez; genel kategoriye indirilir.</summary>
public sealed class EmailPublicErrorTests
{
    [Fact]
    public void Rejected_with_smtp_code_keeps_only_the_code()
    {
        EmailPublicError? error = EmailAdminRules.PublicError("PermanentEmailFailureException: SMTP sunucusu e-postayı reddetti (550): mx.ic.example 10.0.0.5");

        Assert.NotNull(error);
        Assert.Equal("email.server.error.rejected", error.Message.Key);
        Assert.Equal("550", error.Code);
    }

    [Fact]
    public void Rejected_without_code_has_no_code()
    {
        EmailPublicError? error = EmailAdminRules.PublicError("PermanentEmailFailureException: reddedildi");

        Assert.Equal("email.server.error.rejected", error!.Message.Key);
        Assert.Null(error.Code);
    }

    [Fact]
    public void Other_errors_are_temporary_and_never_carry_a_code()
    {
        EmailPublicError? error = EmailAdminRules.PublicError("SocketException: mx.ic.example (421) bağlantı kurulamadı");

        Assert.Equal("email.server.error.temporary", error!.Message.Key);
        Assert.Null(error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Missing_error_is_null(string? raw) => Assert.Null(EmailAdminRules.PublicError(raw));
}
