using Modulix.Shared.Access;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Lojistik listelerindeki şirket süzgeci: sorgu parçası ve kayıtlı görünümden gelen değerin doğrulanması.</summary>
public class LogisticsCompanyColumnTests
{
    private static readonly OperatingCompanyDto First = new(Guid.NewGuid(), "Ana Şirket", true);
    private static readonly OperatingCompanyDto Second = new(Guid.NewGuid(), "İkinci Şirket", false);

    [Fact]
    public void Query_adds_the_company_only_for_a_valid_id()
    {
        Assert.Equal($"&companyId={First.Id}", LogisticsCompanyColumn.Query(First.Id.ToString()));
        Assert.Equal(string.Empty, LogisticsCompanyColumn.Query(null));
        Assert.Equal(string.Empty, LogisticsCompanyColumn.Query(string.Empty));
        Assert.Equal(string.Empty, LogisticsCompanyColumn.Query("x&status=open"));
    }

    [Fact]
    public void Saved_view_company_is_kept_when_the_user_reaches_several_companies_including_it()
    {
        Assert.Equal(Second.Id.ToString(), LogisticsCompanyColumn.FromView([First, Second], Second.Id.ToString().ToUpperInvariant()));
    }

    [Fact]
    public void Saved_view_company_is_dropped_for_a_single_company_user()
    {
        // Tek şirketli kullanıcıda süzgeç satırı görünmez; kayıtlı değer listeyi sessizce daraltmamalı.
        Assert.Null(LogisticsCompanyColumn.FromView([First], First.Id.ToString()));
    }

    [Fact]
    public void Saved_view_company_is_dropped_when_it_is_no_longer_accessible_or_not_an_id()
    {
        Assert.Null(LogisticsCompanyColumn.FromView([First, Second], Guid.NewGuid().ToString()));
        Assert.Null(LogisticsCompanyColumn.FromView([First, Second], "bozuk"));
        Assert.Null(LogisticsCompanyColumn.FromView([First, Second], null));
    }
}
