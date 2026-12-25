using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Ai;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Ai;

/// <summary>Öneri isteği: öneren erişim anahtarı, aksiyon, hedef kayıt ve beyaz listedeki parametreler.</summary>
public sealed record AiProposalRequest(Guid AccessKeyId, string ActionKey, RecordRef Target, JsonObject Parameters);

public enum AiProposalError
{
    /// <summary>Öneri yok ya da başkasının.</summary>
    NotFound = 1,

    /// <summary>Firma ayarlarından biri kapalı.</summary>
    Disabled = 2,

    /// <summary>Kimlik bu işi yapamaz (erişim anahtarı, destek üyeliği, izin, lisans, anahtar kapsamı).</summary>
    Forbidden = 3,

    /// <summary>Aksiyon, hedef ya da parametre geçersiz.</summary>
    Invalid = 4,

    LimitReached = 5,
    Expired = 6,

    /// <summary>Hedef, plan ya da öneri değişti; güncel hali görüp yeniden onaylayın.</summary>
    Changed = 7,
    AlreadyDecided = 8,

    /// <summary>Öneriyi bırakan erişim anahtarı iptal edilmiş (kaydı yoksa da öyle sayılır); öneri yalnızca reddedilebilir.</summary>
    KeyRevoked = 9,
}

/// <summary>İşlemin sonucu: başarıda <see cref="Proposal"/>, hatada <see cref="Error"/> ve varsa aksiyonun açıklaması <see cref="Reason"/>.</summary>
public sealed record AiProposalResult(AiProposal? Proposal, AiProposalError? Error = null, string? Reason = null)
{
    public bool IsSuccess => Error is null;
}

/// <summary>
/// Yapay zekâ önerileri (ADR-0047 dilim 4). <see cref="ProposeAsync"/> yalnızca öneri satırı ve denetim kaydı yazar, iş kaydı yazmaz; aksiyon
/// <see cref="ApproveAsync"/> ile, yalnızca sahibin kendi oturumunda (erişim anahtarıyla değil) ve onun yetkisiyle çalışır. Ayarlar, üyelik,
/// izin ve lisans iki aşamada da denetlenir. Öneri satırı kayıt boru hattının dışındadır: kayıt türü değildir ve salt okunur anahtar isteğinde
/// de yazılabilmelidir.
/// </summary>
public sealed class AiProposalService(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    IMembershipDirectory memberships,
    ITenantSettingReader settings,
    ICurrentAccess access,
    IModuleLicense license,
    ModuleCatalog catalog,
    IRecordPipeline pipeline,
    IAuditWriter audit,
    TimeProvider time,
    IServiceProvider services)
{
    public const int MaxPending = 20;
    private const int ListLimit = 100;

    /// <summary>Kişinin bundan eski önerileri yeni öneri bırakırken silinir.</summary>
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    public async Task<AiProposalResult> ProposeAsync(AiProposalRequest request, CancellationToken cancellationToken)
    {
        var tenant = Tenant();
        if (catalog.FindAutomationAction(request.ActionKey) is not { } registration
            || registration.Action.Definition is not { AllowsAiProposal: true, SupportsDryRun: true } definition)
        {
            return Fail(AiProposalError.Invalid, "Bu aksiyon için öneri bırakılamaz.");
        }

        // Hedef türü çağırandan gelir: yalnızca beyan edilmiş tür denetime yazılır.
        string? auditEntity = definition.AiProposalTargets.Contains(request.Target.EntityKey, StringComparer.Ordinal) ? request.Target.EntityKey : null;
        if (await GuardAsync(tenant, registration.ModuleKey, definition, cancellationToken) is { } blocked)
        {
            await AuditDeniedAsync(tenant, "proposal.create", auditEntity, null, request.AccessKeyId, blocked.Error!.Value, cancellationToken);
            return blocked;
        }

        DateTimeOffset now = time.GetUtcNow();
        var keyValid = await db.AccessKeys.AsNoTracking().AnyAsync(
            k => k.Id == request.AccessKeyId && k.UserId == tenant.UserId && k.TenantId == tenant.TenantId
                && k.RevokedAt == null && k.ExpiresAt > now && k.Scope == AccessKeyScopes.McpPropose,
            cancellationToken);
        if (!keyValid)
        {
            await AuditDeniedAsync(tenant, "proposal.create", auditEntity, null, request.AccessKeyId, AiProposalError.Forbidden, cancellationToken);
            return Fail(AiProposalError.Forbidden, "Erişim anahtarı öneri bırakamaz.");
        }

        if (!definition.AiProposalTargets.Contains(request.Target.EntityKey, StringComparer.Ordinal))
        {
            return Fail(AiProposalError.Invalid, "Bu kayıt türü için öneri bırakılamaz.");
        }

        if (ParameterError(definition, request.Parameters) is { } invalid)
        {
            return Fail(AiProposalError.Invalid, invalid);
        }

        // Sahibin 30 günden eski satırları bu fırsatta silinir (ayrı bir iş yoktur).
        DateTimeOffset cutoff = now - Retention;
        await db.AiProposals.Where(p => p.MembershipId == tenant.MembershipId && p.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        int open = await db.AiProposals.CountAsync(
            p => p.MembershipId == tenant.MembershipId && (p.Status == AiProposalStatus.Pending || p.Status == AiProposalStatus.Applying) && p.ExpiresAt > now,
            cancellationToken);
        if (open >= MaxPending)
        {
            return Fail(AiProposalError.LimitReached);
        }

        var planned = await PlanAsync(registration.Action, request.Target, request.Parameters, "ai:plan", tenant, cancellationToken);
        if (planned.Error is { } planError)
        {
            return Fail(AiProposalError.Invalid, planError);
        }

        var proposal = AiProposal.Create(
            tenant.MembershipId, request.AccessKeyId, definition.Key, request.Parameters.ToJsonString(), request.Target.EntityKey, request.Target.Id,
            planned.Version, planned.Json, now);
        db.AiProposals.Add(proposal);
        Audit(tenant, "proposal.create", proposal, "ok");
        await db.SaveChangesAsync(cancellationToken);
        return new AiProposalResult(proposal);
    }

    /// <summary>Kişinin kendi önerileri, yeniden eskiye.</summary>
    public async Task<IReadOnlyList<AiProposal>> ListAsync(CancellationToken cancellationToken)
    {
        var tenant = Tenant();
        return await db.AiProposals.AsNoTracking()
            .Where(p => p.MembershipId == tenant.MembershipId)
            .OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id)
            .Take(ListLimit)
            .ToListAsync(cancellationToken);
    }

    public async Task<AiProposalResult> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var tenant = Tenant();
        var proposal = await db.AiProposals.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == id && p.MembershipId == tenant.MembershipId, cancellationToken);
        return proposal is null ? Fail(AiProposalError.NotFound) : new AiProposalResult(proposal);
    }

    /// <summary><paramref name="rowVersion"/> kişinin ekranda gördüğü öneri sürümüdür.</summary>
    public async Task<AiProposalResult> ApproveAsync(Guid id, byte[] rowVersion, CancellationToken cancellationToken)
    {
        var tenant = Tenant();
        var (proposal, stop) = await LoadForDecisionAsync(tenant, id, rowVersion, cancellationToken);
        if (stop is not null)
        {
            return stop;
        }

        if (!proposal!.IsOpen)
        {
            return Fail(AiProposalError.AlreadyDecided, current: proposal);
        }

        if (proposal.ExpiresAt <= time.GetUtcNow())
        {
            Audit(tenant, "proposal.approve", proposal, "expired");
            await db.SaveChangesAsync(cancellationToken);
            return Fail(AiProposalError.Expired, current: proposal);
        }

        if (catalog.FindAutomationAction(proposal.ActionKey) is not { } registration
            || registration.Action.Definition is not { AllowsAiProposal: true, SupportsDryRun: true } definition)
        {
            return Fail(AiProposalError.Invalid, "Bu aksiyon için öneri artık uygulanamaz.", proposal);
        }

        if (await GuardAsync(tenant, registration.ModuleKey, definition, cancellationToken) is { } blocked)
        {
            await AuditDeniedAsync(
                tenant, "proposal.approve", proposal.TargetEntityKey, proposal.Id, proposal.AccessKeyId, blocked.Error!.Value, cancellationToken);
            return blocked;
        }

        // Sızan anahtarın bıraktığı öneri iptalden sonra onaylanamaz. Süresi dolan anahtar engel değildir; kaydı bulunamayan anahtar iptal sayılır.
        if (!await db.AccessKeys.AsNoTracking().AnyAsync(
                k => k.Id == proposal.AccessKeyId && k.UserId == tenant.UserId && k.TenantId == tenant.TenantId && k.RevokedAt == null,
                cancellationToken))
        {
            await AuditDeniedAsync(
                tenant, "proposal.approve", proposal.TargetEntityKey, proposal.Id, proposal.AccessKeyId, AiProposalError.KeyRevoked, cancellationToken);
            return Fail(AiProposalError.KeyRevoked, current: proposal);
        }

        var target = new RecordRef(proposal.TargetEntityKey, proposal.TargetRecordId);
        var parameters = JsonNode.Parse(proposal.ParametersJson)!.AsObject();
        string idempotencyKey = $"ai:{proposal.Id:N}";
        var planned = await PlanAsync(registration.Action, target, parameters, idempotencyKey, tenant, cancellationToken);
        if (planned.Error is { } planError)
        {
            return Fail(AiProposalError.Invalid, planError, proposal);
        }

        if (planned.Version != proposal.TargetVersion || planned.Json != proposal.PlanJson)
        {
            proposal.Refresh(planned.Version, planned.Json);
            return await TrySaveAsync(cancellationToken)
                ? Fail(AiProposalError.Changed, current: proposal)
                : Fail(AiProposalError.Changed);
        }

        // Kilit: eşzamanlı ikinci onay rowversion'a takılır.
        proposal.BeginApplying();
        db.Entry(proposal).Property(p => p.Status).IsModified = true;
        if (!await TrySaveAsync(cancellationToken))
        {
            return Fail(AiProposalError.Changed);
        }

        var handler = (IAutomationAction)services.GetRequiredService(registration.Action.Handler);
        var result = await handler.ExecuteAsync(
            new AutomationActionRequest(definition.Key, parameters, target, idempotencyKey),
            new AutomationCallContext(AutomationCallerKind.Agent, tenant.UserId),
            cancellationToken);

        // Yeniden denenebilir hata: öneri "uygulanıyor" kalır, kişi yeniden onaylayabilir.
        if (result is { Status: AutomationActionStatus.Failed, Retryable: true })
        {
            Audit(tenant, "proposal.approve", proposal, "retry");
            await db.SaveChangesAsync(cancellationToken);
            return Fail(AiProposalError.Changed, result.Summary, proposal);
        }

        var status = result.Status switch
        {
            AutomationActionStatus.Succeeded or AutomationActionStatus.Skipped => result.Warning is null ? AiProposalStatus.Applied : AiProposalStatus.AppliedPartially,
            _ => AiProposalStatus.Failed,
        };
        proposal.Complete(status, result.Effect?.EntityKey, result.Effect?.Id, result.Warning ?? (status == AiProposalStatus.Failed ? result.Summary : null), time.GetUtcNow());
        Audit(tenant, "proposal.approve", proposal, status.ToString());
        if (await TrySaveAsync(cancellationToken))
        {
            return new AiProposalResult(proposal);
        }

        // Aksiyon çalıştı ama satır bu arada değişti: atılan denetim girdisinin yerine çakışma kaydı yazılır.
        Audit(tenant, "proposal.approve", proposal, "conflict");
        await db.SaveChangesAsync(cancellationToken);
        return Fail(AiProposalError.Changed);
    }

    /// <summary>
    /// Bekleyen öneri reddedilir. Yarıda kalan (<see cref="AiProposalStatus.Applying"/>) öneri de kapatılabilir ama iş yapılmış olabileceği için
    /// reddedilmiş değil <see cref="AiProposalStatus.Unknown"/> olur. Ayarlar ya da izinler kapalıyken de çalışır.
    /// </summary>
    public async Task<AiProposalResult> RejectAsync(Guid id, byte[] rowVersion, CancellationToken cancellationToken)
    {
        var tenant = Tenant();
        var (proposal, stop) = await LoadForDecisionAsync(tenant, id, rowVersion, cancellationToken);
        if (stop is not null)
        {
            return stop;
        }

        if (!proposal!.IsOpen)
        {
            return Fail(AiProposalError.AlreadyDecided, current: proposal);
        }

        if (proposal.Status == AiProposalStatus.Applying)
        {
            proposal.Abandon("Uygulama yarıda kaldı: sonuç belirsiz. İşlem yapılmış olabilir, kayıttan kontrol edin.", time.GetUtcNow());
            Audit(tenant, "proposal.reject", proposal, nameof(AiProposalStatus.Unknown));
        }
        else
        {
            proposal.Reject(time.GetUtcNow());
            Audit(tenant, "proposal.reject", proposal, "ok");
        }

        return await TrySaveAsync(cancellationToken) ? new AiProposalResult(proposal) : Fail(AiProposalError.Changed);
    }

    private static AiProposalResult Fail(AiProposalError error, string? reason = null, AiProposal? current = null) => new(current, error, reason);

    private TenantContext Tenant() => tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan öneri işlemi yapılamaz.");

    /// <summary>Karar (onay/ret) için satır: erişim anahtarı karar veremez, yalnızca sahibi görür, gördüğü sürüm güncel olmalıdır.</summary>
    private async Task<(AiProposal? Proposal, AiProposalResult? Stop)> LoadForDecisionAsync(
        TenantContext tenant, Guid id, byte[] rowVersion, CancellationToken cancellationToken)
    {
        if (tenant.ReadOnly)
        {
            return (null, Fail(AiProposalError.Forbidden, "Öneri yalnızca arayüzden onaylanır."));
        }

        var proposal = await db.AiProposals.SingleOrDefaultAsync(p => p.Id == id && p.MembershipId == tenant.MembershipId, cancellationToken);
        if (proposal is null)
        {
            return (null, Fail(AiProposalError.NotFound));
        }

        return proposal.RowVersion.AsSpan().SequenceEqual(rowVersion)
            ? (proposal, null)
            : (null, Fail(proposal.IsOpen ? AiProposalError.Changed : AiProposalError.AlreadyDecided, current: proposal));
    }

    /// <summary>Öneride ve onayda aynı koşullar: etkin (destek olmayan) üyelik, iki firma ayarı, modül, lisans ve aksiyonun izinleri.</summary>
    private async Task<AiProposalResult?> GuardAsync(
        TenantContext tenant, string moduleKey, AutomationActionDefinition definition, CancellationToken cancellationToken)
    {
        if (await memberships.FindActiveAsync(tenant.UserId, tenant.TenantId, cancellationToken) is not { IsSupport: false } membership
            || membership.MembershipId != tenant.MembershipId)
        {
            return Fail(AiProposalError.Forbidden, "Destek erişimiyle öneri işlemi yapılamaz.");
        }

        if (await settings.GetValueAsync(CoreModule.SettingKeys.AiConnectorEnabled, cancellationToken) != CoreModule.SettingValues.Yes
            || await settings.GetValueAsync(CoreModule.SettingKeys.AiProposalsEnabled, cancellationToken) != CoreModule.SettingValues.Yes)
        {
            return Fail(AiProposalError.Disabled);
        }

        foreach (string module in definition.RequiredModules.Append(moduleKey).Distinct(StringComparer.Ordinal))
        {
            if (!await access.IsModuleEnabledAsync(module, cancellationToken)
                || !await license.AllowsAsync(tenant.TenantId, module, write: true, cancellationToken))
            {
                return Fail(AiProposalError.Forbidden, "Modül kapalı ya da salt okunur.");
            }
        }

        foreach (string permission in definition.RequiredPermissions)
        {
            if (!await access.HasPermissionAsync(permission, cancellationToken))
            {
                return Fail(AiProposalError.Forbidden, "Bu işlem için yetkiniz yok.");
            }
        }

        return null;
    }

    /// <summary>Beyaz liste ve tür denetimi; aralık gibi iş kurallarını aksiyonun dry-run'ı denetler.</summary>
    private static string? ParameterError(AutomationActionDefinition definition, JsonObject parameters)
    {
        foreach (var (name, _) in parameters)
        {
            if (!definition.AiProposalParameters.Contains(name, StringComparer.Ordinal))
            {
                return $"Öneride verilemeyen parametre: {name}.";
            }
        }

        foreach (var parameter in definition.Parameters.Where(p => definition.AiProposalParameters.Contains(p.Name, StringComparer.Ordinal)))
        {
            var node = parameters[parameter.Name];
            if (node is null)
            {
                if (parameter.Required)
                {
                    return $"Zorunlu parametre eksik: {parameter.Name}.";
                }

                continue;
            }

            bool valid = parameter.Type switch
            {
                AutomationFieldType.Text => node is JsonValue text && text.GetValueKind() == JsonValueKind.String
                    && text.GetValue<string>() is var s && s.Length <= parameter.MaxLength && (!parameter.Required || !string.IsNullOrWhiteSpace(s)),
                AutomationFieldType.Number => node is JsonValue number && number.GetValueKind() == JsonValueKind.Number
                    && int.TryParse(number.ToJsonString(), out _),
                _ => false,
            };
            if (!valid)
            {
                return $"Geçersiz parametre: {parameter.Name}.";
            }
        }

        return null;
    }

    /// <summary>Hedefi kişinin yetkisiyle okur ve aksiyonu yazmadan çalıştırır.</summary>
    private async Task<(long Version, string Json, string? Error)> PlanAsync(
        AutomationActionRegistration registration, RecordRef target, JsonObject parameters, string idempotencyKey, TenantContext tenant,
        CancellationToken cancellationToken)
    {
        var record = await pipeline.GetAsync(target, cancellationToken);
        if (!record.IsSuccess)
        {
            return (0, string.Empty, "Hedef kayıt bulunamadı.");
        }

        var handler = (IAutomationAction)services.GetRequiredService(registration.Handler);
        var result = await handler.ExecuteAsync(
            new AutomationActionRequest(registration.Definition.Key, parameters.DeepClone().AsObject(), target, idempotencyKey, DryRun: true),
            new AutomationCallContext(AutomationCallerKind.Agent, tenant.UserId),
            cancellationToken);
        return result.Status == AutomationActionStatus.Planned
            ? (record.Value!.Version, JsonSerializer.Serialize(result.Changes, JsonSerializerOptions.Web), null)
            : (0, string.Empty, result.Summary);
    }

    private async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>Yetki, ayar, lisans ya da üyelik nedeniyle reddedilen deneme de denetime yazılır (sonuç = hata kodu).</summary>
    private async Task AuditDeniedAsync(
        TenantContext tenant, string tool, string? entityKey, Guid? proposalId, Guid accessKeyId, AiProposalError error,
        CancellationToken cancellationToken)
    {
        Audit(tenant, tool, entityKey, proposalId, accessKeyId, error.ToString());
        await db.SaveChangesAsync(cancellationToken);
    }

    private void Audit(TenantContext tenant, string tool, AiProposal proposal, string result) =>
        Audit(tenant, tool, proposal.TargetEntityKey, proposal.Id, proposal.AccessKeyId, result);

    // Konu ve açıklama denetim kaydına yazılmaz; yalnızca öneri kimliği, anahtar ve sonuç.
    private void Audit(TenantContext tenant, string tool, string? entityKey, Guid? proposalId, Guid accessKeyId, string result)
    {
        var details = new JsonObject
        {
            ["tool"] = tool,
            ["entity"] = entityKey,
            ["proposalId"] = proposalId?.ToString(),
            ["accessKeyId"] = accessKeyId.ToString(),
            ["result"] = result,
        };
        audit.Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            CoreModule.AuditedEntityKeys.Account,
            tenant.UserId,
            AuditAction.AiToolCalled,
            RecordDiff.Compute(null, details),
            ExecutionSource.AiTool,
            System.Diagnostics.Activity.Current?.TraceId.ToString()));
    }
}
