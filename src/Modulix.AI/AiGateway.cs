using System.Diagnostics;
using System.Text.RegularExpressions;
using Modulix.Core.Contracts.Ai;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;

namespace Modulix.AI;

/// <summary>
/// Model geçidi (ADR-0047 dilim 1). Sıra: tenant bağlamı, lisans, etkin üyelik, izin, firma ayarı, sağlayıcı, kota ayırma, çağrı,
/// sonuç ve denetim. Kota ayrılmadan önceki retler defter satırı yazmaz; lisans, yetki ve
/// firma ayarı retleri yalnızca denetime yazılır. Sağlayıcının hata metni hiçbir yere yazılmaz.
/// </summary>
internal sealed partial class AiGateway(
    ITenantContextAccessor tenantAccessor,
    IModuleWriteAccess license,
    ITenantMembers members,
    ICurrentAccess access,
    ITenantSettingReader settings,
    IAiModelProvider provider,
    IAiUsageLedger ledger,
    AiGatewayLimits limits) : IAiGateway
{
    // Çekirdeğin "Yapay zekâ özellikleri açık" ayarı (core.ai.enabled): kapalıyken hiçbir verinin modele gitmeyeceğini söyler.
    private const string CoreAiEnabled = "core.ai.enabled";
    private const string Yes = "true";

    public async Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Input);
        ArgumentNullException.ThrowIfNull(request.Instructions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.MaxOutputTokens);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.MaxOutputTokens, AiRequest.OutputTokensLimit);
        if (request.Purpose is not { Length: <= AiRequest.PurposeMaxLength } purpose || !PurposePattern().IsMatch(purpose))
        {
            // Serbest metin deftere girmesin: amaç kodda sabit bir anahtardır.
            throw new ArgumentException("Amaç küçük harf, rakam, nokta ve tireden oluşan kısa bir anahtar olmalıdır.", nameof(request));
        }

        if (await GuardAsync(cancellationToken) is { } refused)
        {
            // Sağlayıcısız kurulum denetime yazılmaz: çağıran yokken yalnızca gürültü olur. İstek iptal edilse de ret yazılır.
            if (refused != AiResultCode.NotConfigured)
            {
                await ledger.AuditRefusedAsync(purpose, provider.Model, refused, CancellationToken.None);
            }

            return new AiResponse(refused);
        }

        Guid? usageId;
        try
        {
            usageId = await ledger.TryReserveAsync(new AiUsageReservation(purpose, provider.Model, request.MaxOutputTokens), cancellationToken);
        }
        catch (AiUsageBusyException)
        {
            return new AiResponse(AiResultCode.Busy);
        }

        if (usageId is not { } reserved)
        {
            return new AiResponse(AiResultCode.QuotaExceeded);
        }

        long started = Stopwatch.GetTimestamp();
        AiModelCompletion? completion = null;
        AiCallStatus status;
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(limits.Timeout);

            // WaitAsync: iptali dikkate almayan sağlayıcı da süreyi aşamaz.
            completion = await provider
                .CompleteAsync(new AiModelRequest(request.Instructions, request.Input, request.MaxOutputTokens), timeout.Token)
                .WaitAsync(timeout.Token);
            status = completion?.Text is null ? AiCallStatus.ProviderError : AiCallStatus.Ok;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await RecordAsync(reserved, AiCallStatus.Cancelled, null, started);
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            status = AiCallStatus.Timeout;
        }
        catch (Exception)
        {
            status = AiCallStatus.ProviderError;
        }

        await RecordAsync(reserved, status, completion, started);
        return status switch
        {
            AiCallStatus.Ok => new AiResponse(AiResultCode.Ok, completion!.Text, completion.InputTokens, completion.OutputTokens),
            AiCallStatus.Timeout => new AiResponse(AiResultCode.Timeout),
            _ => new AiResponse(AiResultCode.ProviderError),
        };
    }

    private async Task<AiResultCode?> GuardAsync(CancellationToken cancellationToken)
    {
        if (tenantAccessor.Current is not { ReadOnly: false } tenant)
        {
            return AiResultCode.Forbidden;
        }

        if (!await license.IsWritableAsync(tenant.TenantId, AiModule.ModuleKey, cancellationToken))
        {
            return AiResultCode.NotLicensed;
        }

        // Destek üyeliği etkin üye sayılmaz (ADR-0028).
        if (!await members.IsActiveMemberAsync(tenant.UserId, cancellationToken)
            || !await access.HasPermissionAsync(AiModule.Permissions.AssistantUse, cancellationToken))
        {
            return AiResultCode.Forbidden;
        }

        if (await settings.GetValueAsync(CoreAiEnabled, cancellationToken) != Yes)
        {
            return AiResultCode.Disabled;
        }

        return provider.IsConfigured ? null : AiResultCode.NotConfigured;
    }

    // İstek iptal edilse de sonuç yazılır.
    private Task RecordAsync(Guid usageId, AiCallStatus status, AiModelCompletion? completion, long started) =>
        ledger.CompleteAsync(
            usageId,
            new AiUsageResult(
                status, completion?.InputTokens ?? 0, completion?.OutputTokens ?? 0, (int)Math.Min(Stopwatch.GetElapsedTime(started).TotalMilliseconds, int.MaxValue)),
            CancellationToken.None);

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex PurposePattern();
}
