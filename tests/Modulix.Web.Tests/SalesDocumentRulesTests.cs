using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Satış belgesi görünür durum, rozet ve tür etiketi eşlemesi.</summary>
public class SalesDocumentRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 21);

    [Theory]
    [InlineData("Archived", null, "archived")]
    [InlineData("Archived", "2027-12-31", "archived")]
    [InlineData("Active", null, "active")]
    [InlineData("Active", "2027-12-31", "active")]
    [InlineData("Active", "2027-01-20", "expiring")]
    [InlineData("Active", "2027-01-21", "active")]
    [InlineData("Active", "2026-12-21", "expiring")]
    [InlineData("Active", "2026-12-20", "expired")]
    public void DisplayStatus_derives_state(string status, string? validTo, string expected)
    {
        DateOnly? end = validTo is null ? null : DateOnly.Parse(validTo);
        Assert.Equal(expected, SalesDocumentRules.DisplayStatus(status, end, Today));
    }

    [Fact]
    public void BadgeClass_and_text_keys_map()
    {
        Assert.Equal("status-customer", SalesDocumentRules.BadgeClass("active"));
        Assert.Equal("status-prospect", SalesDocumentRules.BadgeClass("expiring"));
        Assert.Equal("status-inactive", SalesDocumentRules.BadgeClass("archived"));
        Assert.Equal("crm.salesDocs.status.expiring", SalesDocumentRules.StatusTextKey("expiring"));
        Assert.Equal("crm.salesDocs.type.PriceSheet", SalesDocumentRules.TypeTextKey("PriceSheet"));
        Assert.Equal("crm.salesDocs.type.Other", SalesDocumentRules.TypeTextKey("???"));
    }

    [Fact]
    public void CanEditLinks_false_when_archived()
    {
        Assert.False(SalesDocumentRules.CanEditLinks("Archived"));
        Assert.True(SalesDocumentRules.CanEditLinks("Active"));
    }
}
