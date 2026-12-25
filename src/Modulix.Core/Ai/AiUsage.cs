using Modulix.Core.Contracts.Ai;
using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Ai;

/// <summary>
/// Yapay zekâ kullanım defteri satırı (ADR-0047 Kural 6): bir model çağrısı. ADR-0027'de <c>AutomationUsage</c> adıyla tasarlanan defterin
/// yapay zekâ karşılığıdır. İstem, yanıt ya da hata metni tutulmaz.
/// </summary>
public sealed class AiUsage : ITenantEntity, ICompanyShared
{
    public const int PurposeMaxLength = AiRequest.PurposeMaxLength;
    public const int ModelMaxLength = 100;

    private AiUsage()
    {
        // EF Core için
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid MembershipId { get; private set; }

    public string Purpose { get; private set; } = string.Empty;

    public string Model { get; private set; } = string.Empty;

    public AiCallStatus Status { get; private set; }

    public int ReservedTokens { get; private set; }

    public int InputTokens { get; private set; }

    public int OutputTokens { get; private set; }

    public int? DurationMs { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public static AiUsage Reserve(Guid membershipId, AiUsageReservation reservation, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        MembershipId = membershipId,
        Purpose = Limit(reservation.Purpose, PurposeMaxLength),
        Model = Limit(reservation.Model, ModelMaxLength),
        Status = AiCallStatus.Pending,
        ReservedTokens = Math.Max(reservation.ReservedTokens, 0),
        CreatedAt = now,
    };

    public void Complete(AiUsageResult result, DateTimeOffset now)
    {
        Status = result.Status;
        InputTokens = Math.Clamp(result.InputTokens, 0, AiQuotaRules.MaxTokensPerCall);
        OutputTokens = Math.Clamp(result.OutputTokens, 0, AiQuotaRules.MaxTokensPerCall);
        DurationMs = Math.Max(result.DurationMs, 0);
        CompletedAt = now;
    }

    private static string Limit(string value, int length) => value.Length <= length ? value : value[..length];
}
