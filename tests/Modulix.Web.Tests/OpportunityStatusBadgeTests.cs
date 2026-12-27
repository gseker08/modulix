using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>
/// Fırsatta durum rozeti aşama rozetinin yanında yalnız yeni bilgi taşıyorsa gösterilir: kazanılan aşamada "Kazanıldı",
/// kaybedilen aşamada "Kaybedildi" yinelemedir; Beklemede ve İptal aşamanın yanında kalır.
/// </summary>
public class OpportunityStatusBadgeTests
{
    [Theory]
    [InlineData(CrmLists.StageCategories.Won, OpportunityStatus.Won)]
    [InlineData(CrmLists.StageCategories.Lost, OpportunityStatus.Lost)]
    public void Status_that_repeats_the_stage_category_is_a_repeat(string category, string status) =>
        Assert.True(CrmLookups.StatusRepeatsCategory(category, status));

    [Theory]
    [InlineData(CrmLists.StageCategories.Open, OpportunityStatus.OnHold)]
    [InlineData(CrmLists.StageCategories.Open, OpportunityStatus.Cancelled)]
    [InlineData(CrmLists.StageCategories.Open, OpportunityStatus.Open)]
    [InlineData(CrmLists.StageCategories.Won, OpportunityStatus.Cancelled)]
    [InlineData(CrmLists.StageCategories.Won, OpportunityStatus.Lost)]
    [InlineData(CrmLists.StageCategories.Lost, OpportunityStatus.Won)]
    [InlineData(null, OpportunityStatus.Won)]
    public void Status_that_adds_information_is_not_a_repeat(string? category, string status) =>
        Assert.False(CrmLookups.StatusRepeatsCategory(category, status));
}
