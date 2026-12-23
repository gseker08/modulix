using Modulix.Modules.Crm.Contracts.Duplicates;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Mükerrer denetimi sözleşmesinin bağımlılık gerektirmeyen davranışı: tanınmayan tür eski denetime bırakılır, motor çağrılmaz.</summary>
public class CrmDuplicateCheckTests
{
    private static CrmDuplicateCheck Create() => new(null!, null!, null!);

    [Fact]
    public async Task An_unknown_entity_key_is_not_applicable_and_touches_no_dependency()
    {
        CrmDuplicateCheck check = Create();

        Assert.False(await check.IsApplicableAsync("orders.order", CancellationToken.None));
        CrmDuplicateCheckResult result = await check.CheckImportRowAsync(
            new CrmDuplicateQuery("orders.order", new Dictionary<string, string?> { ["name"] = "x" }), CancellationToken.None);

        Assert.False(result.Applicable);
        Assert.Empty(result.Matches);
        Assert.Null(result.Error);
    }
}
