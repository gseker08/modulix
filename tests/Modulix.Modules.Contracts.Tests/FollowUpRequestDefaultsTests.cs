using Modulix.Modules.Crm.Contracts.Activities;

namespace Modulix.Modules.Contracts.Tests;

/// <summary>Takip aktivitesi isteğine eklenen tür alanı geriye uyumludur: sözleşme takipleri tür vermez, CRM varsayılanı (FollowUp) kullanılır.</summary>
public class FollowUpRequestDefaultsTests
{
    [Fact]
    public void Activity_type_defaults_to_null_for_existing_callers()
    {
        var request = new FollowUpRequest("Konu", null, new DateOnly(2026, 12, 20), null, "contracts.contract", Guid.NewGuid(), "anahtar");
        Assert.Null(request.ActivityType);
        Assert.Equal("anahtar", request.IdempotencyKey);
    }
}
