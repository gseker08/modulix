using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using System.Text.Json.Nodes;
using Modulix.Shared.Crm;
using Microsoft.AspNetCore.Http;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Mükerrer algılama kuralı tanım uçları (ADR-0013 eki): <c>/api/crm/duplicate-rules</c> ve <c>/duplicate-rule-conditions</c>. Kayıt boru
/// hattındandır; okuma <c>crm.duplicate-rules.read</c>, yazma <c>crm.duplicate-rules.manage</c>. Yayınlama ve geri alma
/// <c>POST /duplicate-rules/{id}/publish|unpublish</c> uçlarıdır; yayın sınırı ve koşul doğrulaması kayıt deposundadır.
/// </summary>
internal static class DuplicateRuleEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        ResourceEndpoints.MapResource<DuplicateRuleDto, SaveDuplicateRuleRequest>(crm, "/api/crm", "duplicate-rules",
            CrmModule.Entities.DuplicateRule, CrmModule.Permissions.DuplicateRulesRead, CrmModule.Permissions.DuplicateRulesManage);
        ResourceEndpoints.MapResource<DuplicateRuleConditionDto, SaveDuplicateRuleConditionRequest>(crm, "/api/crm", "duplicate-rule-conditions",
            CrmModule.Entities.DuplicateRuleCondition, CrmModule.Permissions.DuplicateRulesRead, CrmModule.Permissions.DuplicateRulesManage);

        crm.MapPost("/duplicate-rules/{id:guid}/publish", (Guid id, DuplicateRuleActionRequest request, IRecordPipeline pipeline, ITransactionLock locks, ITenantContextAccessor tenant, DuplicateRuleStatusGate gate, CancellationToken ct) =>
            SetStatusAsync(id, DuplicateRuleStatus.Published, request, pipeline, locks, tenant, gate, ct)).RequirePermission(CrmModule.Permissions.DuplicateRulesManage);
        crm.MapPost("/duplicate-rules/{id:guid}/unpublish", (Guid id, DuplicateRuleActionRequest request, IRecordPipeline pipeline, ITransactionLock locks, ITenantContextAccessor tenant, DuplicateRuleStatusGate gate, CancellationToken ct) =>
            SetStatusAsync(id, DuplicateRuleStatus.Draft, request, pipeline, locks, tenant, gate, ct)).RequirePermission(CrmModule.Permissions.DuplicateRulesManage);
    }

    private static async Task<IResult> SetStatusAsync(Guid id, string status, DuplicateRuleActionRequest request, IRecordPipeline pipeline, ITransactionLock locks, ITenantContextAccessor tenant, DuplicateRuleStatusGate gate, CancellationToken ct)
    {
        // Yayın sınırı sayımı ile yazma aynı işlemde ve tür kilidi altındadır (eşzamanlı iki yayın sınırı aşamaz).
        RecordResult<RecordData> result = await pipeline.RunAtomicAsync(async token =>
        {
            // Kilit kayıt yüklenmeden önce alınır (kilit izleyiciyi temizler); kilidi bekleyen yayın öncekinin yazdığını görerek sayar.
            await locks.AcquireAsync($"crm.duplicate-rules:{tenant.Current?.TenantId:N}", token);
            // Durum yalnızca bu kapı açıkken değişir (genel PUT ucu durumu değiştiremez).
            using IDisposable open = gate.Open();
            return await pipeline.UpdateAsync(
                new RecordCommand(CrmModule.Entities.DuplicateRule, id, new JsonObject { ["status"] = status }, request.Version), token);
        }, ct);
        return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<DuplicateRuleDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
    }
}
