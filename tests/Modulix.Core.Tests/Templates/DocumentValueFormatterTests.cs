using System.Text.Json.Nodes;
using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;

namespace Modulix.Core.Tests.Templates;

public sealed class DocumentValueFormatterTests
{
    [Fact]
    public void Money_uses_turkish_format_and_appends_the_currency_code_when_known()
    {
        Assert.Equal("1.234,50 TRY", DocumentValueFormatter.Money(JsonValue.Create(1234.5m), JsonValue.Create("try")));
        Assert.Equal("1.234,50", DocumentValueFormatter.Money(JsonValue.Create(1234.5m), null));
    }

    [Fact]
    public void Numbers_and_dates_are_formatted_in_the_given_time_zone()
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(3), "test", "test");

        Assert.Equal("1.234.567,25", DocumentValueFormatter.Number(JsonValue.Create(1234567.25m)));
        Assert.Equal("31.12.2026", DocumentValueFormatter.Date(JsonValue.Create("2026-12-31")));
        Assert.Equal("01.01.2027 01:30", DocumentValueFormatter.DateTime(JsonValue.Create("2026-12-31T22:30:00Z"), zone));
    }

    [Fact]
    public void Missing_values_are_empty()
    {
        Assert.Equal(string.Empty, DocumentValueFormatter.Money(null, JsonValue.Create("TRY")));
        Assert.Equal(string.Empty, DocumentValueFormatter.Number(null));
        Assert.Equal(string.Empty, DocumentValueFormatter.Date(null));
        Assert.Equal(string.Empty, DocumentValueFormatter.DateTime(null, TimeZoneInfo.Utc));
        Assert.Null(DocumentValueFormatter.Text(null));
    }

    [Fact]
    public void Fill_encodes_html_values_and_turns_line_breaks_into_br_only_in_html()
    {
        static string? Resolve(string key) => "<b>a\r\nb\nc";

        Assert.Equal("&lt;b&gt;a<br>b<br>c", DocumentRenderModel.Fill("{{alan.x}}", Resolve, html: true));
        Assert.Equal("<b>a\r\nb\nc", DocumentRenderModel.Fill("{{alan.x}}", Resolve, html: false));
    }

    [Fact]
    public void Fill_rejects_a_result_longer_than_the_limit()
    {
        static string? Resolve(string key) => new('x', 100);

        Assert.Equal(200, DocumentRenderModel.Fill("{{alan.x}}{{alan.x}}", Resolve, html: true, maxLength: 200).Length);
        Assert.Throws<TemplateValidationException>(() => DocumentRenderModel.Fill("{{alan.x}}{{alan.x}}", Resolve, html: true, maxLength: 199));
    }
}
