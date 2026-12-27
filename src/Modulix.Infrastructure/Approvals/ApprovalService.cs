using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Approvals;
using Modulix.Core.Contracts.Approvals;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Calendar;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Authorization;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Approvals;

/// <summary>
/// Genel onay (ADR-0027 Dilim 4a). Tanım ve talepler tenant verisidir (query filter + RLS). Dört göz kuralı sunucudadır: talep sahibi kendi
/// talebine karar veremez. Onaycı kişi ya da rol olduğu için izin tek başına yetmez; karar veren etkin adımın onaycısı olmalıdır.
/// </summary>
internal sealed class ApprovalService(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    IAuditWriter audit,
    IEmailQueue emails,
    INotificationInbox inbox,
    INotificationRecipients recipients,
    IRecordPipeline pipeline,
    ModuleCatalog modules,
    ITenantWorkCalendar workCalendar,
    IRecipientLanguage languages,
    MembershipPermissions permissions,
    IRecordAccess recordAccess,
    ICurrentAccess currentAccess,
    TimeProvider time) : IApprovalService, IApprovalStatusReader, IApprovalGate
{
    private const int TrendDays = 14;
    private const int SummaryDays = 30;
    private const int EscalationBatch = 200;
    private const string EscalationSource = "core.approval-escalation";
    private const string InvalidationSource = "core.approvals";

    // İş saatiyle sayılan süre için yüklenen tatil aralığı (gün): en uzun adım süresi (MaxWorkingDueHours) bir yıllık mesaiyi aşmaz.
    private const int WorkCalendarDays = 400;

    // Kişinin karar verebildiği kimlikler; Users kendisi ve o an vekili olduğu kişilerdir.
    private sealed record Me(List<Guid> Users, List<Guid> Roles);

    public async Task<IReadOnlyList<ApprovalDefinition>> ListDefinitionsAsync(bool activeOnly, CancellationToken cancellationToken)
    {
        IQueryable<ApprovalDefinition> definitions = db.ApprovalDefinitions.AsNoTracking();
        if (activeOnly)
        {
            definitions = definitions.Where(d => d.IsActive);
        }

        return await definitions.OrderBy(d => d.Name).ToListAsync(cancellationToken);
    }

    public async Task<ApprovalDefinition> CreateDefinitionAsync(ApprovalDefinitionInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await RequireApproversAsync(input.Steps, cancellationToken);
        RequireTarget(input.TargetEntityKey, input.GatedCommands);
        ApprovalDefinition definition = Guarded(() =>
            ApprovalDefinition.Create(
                input.Name, input.Description, input.Currency, input.Steps, tenant.UserId, time.GetUtcNow(), input.TargetEntityKey, input.GatedCommands,
                input.DueInWorkingHours));
        db.ApprovalDefinitions.Add(definition);
        Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalDefinition, definition.Id, AuditAction.Created, null, Snapshot(definition));
        await SaveAsync(cancellationToken);
        return definition;
    }

    public async Task<ApprovalDefinition?> UpdateDefinitionAsync(Guid id, ApprovalDefinitionInput input, long? expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        ApprovalDefinition? definition = await db.ApprovalDefinitions.SingleOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (definition is null)
        {
            return null;
        }

        if (expectedVersion is { } expected && expected != definition.Version)
        {
            throw new ApprovalConflictException("Süreç başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }

        await RequireApproversAsync(input.Steps, cancellationToken);
        RequireTarget(input.TargetEntityKey, input.GatedCommands);
        JsonObject before = Snapshot(definition);
        Guarded(() =>
        {
            definition.Update(
                input.Name, input.Description, input.Currency, input.Steps, tenant.UserId, time.GetUtcNow(), input.TargetEntityKey, input.GatedCommands,
                input.DueInWorkingHours);
            return definition;
        });
        Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalDefinition, id, AuditAction.Updated, before, Snapshot(definition));
        await SaveAsync(cancellationToken);
        return definition;
    }

    public async Task<ApprovalDefinition?> SetDefinitionActiveAsync(Guid id, bool active, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        ApprovalDefinition? definition = await db.ApprovalDefinitions.SingleOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (definition is null)
        {
            return null;
        }

        JsonObject before = Snapshot(definition);
        definition.SetActive(active, tenant.UserId, time.GetUtcNow());
        Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalDefinition, id, AuditAction.Updated, before, Snapshot(definition));
        await SaveAsync(cancellationToken);
        return definition;
    }

    public async Task<ApproverOptions> ApproverOptionsAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        List<ApproverOption> people = await (
            from member in db.Memberships.AsNoTracking()
            join user in db.Users.AsNoTracking() on member.UserId equals user.Id
            where member.TenantId == tenant.TenantId && member.Status == MembershipStatus.Active
            orderby user.DisplayName
            select new ApproverOption(user.Id, user.DisplayName)).ToListAsync(cancellationToken);
        List<ApproverOption> roles = await db.Roles.AsNoTracking().OrderBy(r => r.Name)
            .Select(r => new ApproverOption(r.Id, r.Name)).ToListAsync(cancellationToken);
        return new ApproverOptions(people, roles);
    }

    public async Task<ApprovalOverview> OverviewAsync(bool seeAll, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Me me = await MeAsync(tenant, cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset summaryStart = now.AddDays(-SummaryDays);
        // Sayaçlar yalnızca katılınan (ya da yöneticinin gördüğü) talepleri sayar; kapsamla görülenler girmez (ADR-0084).
        IQueryable<ApprovalRequest> visible = Participating(tenant, me, seeAll);
        IQueryable<ApprovalRequestStep> activeSteps =
            from step in db.ApprovalRequestSteps.AsNoTracking()
            join request in visible on step.RequestId equals request.Id
            where step.Status == ApprovalStepStatus.Active && request.Status == ApprovalRequestStatus.Pending
            select step;

        int waiting = await WaitingForMe(tenant, me).CountAsync(cancellationToken);
        int overdue = await activeSteps.Where(s => s.DueAt != null && s.DueAt < now).Select(s => s.RequestId).Distinct().CountAsync(cancellationToken);
        int myOpen = await db.ApprovalRequests.AsNoTracking()
            .CountAsync(r => r.RequesterId == tenant.UserId && r.Status == ApprovalRequestStatus.Pending, cancellationToken);

        var completed = await visible
            .Where(r => r.CompletedAt >= summaryStart && (r.Status == ApprovalRequestStatus.Approved || r.Status == ApprovalRequestStatus.Rejected))
            .Select(r => new { r.Status, r.SubmittedAt, CompletedAt = r.CompletedAt!.Value })
            .ToListAsync(cancellationToken);
        decimal? averageHours = completed.Count == 0
            ? null
            : Math.Round((decimal)completed.Average(c => (c.CompletedAt - c.SubmittedAt).TotalHours), 1);

        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);
        List<ApprovalDayCount> trend = Enumerable.Range(0, TrendDays)
            .Select(i => today.AddDays(i - TrendDays + 1))
            .Select(day =>
            {
                var ofDay = completed.Where(c => DateOnly.FromDateTime(c.CompletedAt.UtcDateTime) == day).ToList();
                return new ApprovalDayCount(
                    day, ofDay.Count(c => c.Status == ApprovalRequestStatus.Approved), ofDay.Count(c => c.Status == ApprovalRequestStatus.Rejected));
            }).ToList();

        var openCounts = await visible.Where(r => r.Status == ApprovalRequestStatus.Pending)
            .GroupBy(r => r.DefinitionName)
            .Select(g => new { Name = g.Key, Open = g.Count() })
            .OrderByDescending(p => p.Open).Take(6)
            .ToListAsync(cancellationToken);
        List<ApprovalProcessCount> byProcess = [.. openCounts.Select(p => new ApprovalProcessCount(p.Name, p.Open))];

        int orphaned = 0;
        if (seeAll)
        {
            List<ApprovalRequestStep> open = await activeSteps.ToListAsync(cancellationToken);
            HashSet<Guid> covered = await CoveredAsync(tenant, open, cancellationToken);
            orphaned = open.Where(s => !IsCovered(s, covered)).Select(s => s.RequestId).Distinct().Count();
        }

        return new ApprovalOverview(
            waiting, overdue, myOpen, orphaned,
            completed.Count(c => c.Status == ApprovalRequestStatus.Approved),
            completed.Count(c => c.Status == ApprovalRequestStatus.Rejected),
            averageHours, trend, byProcess);
    }

    public async Task<ApprovalRequestPage> ListRequestsAsync(ApprovalRequestQuery query, bool seeAll, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Me me = await MeAsync(tenant, cancellationToken);
        int page = Math.Clamp(query.Page, 1, 100_000);
        int pageSize = Math.Clamp(query.PageSize, 1, ApprovalRequestQuery.MaxPageSize);
        IQueryable<ApprovalRequest> requests = query.View switch
        {
            ApprovalRequestView.Waiting => WaitingForMe(tenant, me),
            ApprovalRequestView.Mine => db.ApprovalRequests.AsNoTracking().Where(r => r.RequesterId == tenant.UserId),
            _ => await VisibleAsync(tenant, me, seeAll, cancellationToken),
        };

        if (query.Status is { } status)
        {
            requests = requests.Where(r => r.Status == status);
        }

        if (query.DefinitionId is { } definitionId)
        {
            requests = requests.Where(r => r.DefinitionId == definitionId);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            string search = query.Search.Trim();
            // Yalnız kapsamla görülen talepte kayıt adından dolan başlık aranmaz: arama adı açığa çıkarmasın (ADR-0084).
            IQueryable<ApprovalRequest> participating = Participating(tenant, me, seeAll);
            requests = requests.Where(r => r.DefinitionName.Contains(search)
                || (r.Title.Contains(search)
                    && (r.TargetLabel == null || r.Title != r.TargetLabel || participating.Any(p => p.Id == r.Id))));
        }

        int total = await requests.CountAsync(cancellationToken);
        // Yalnız kapsamla görülen, kayda bağlı talepte tutar ve başlık sıralama anahtarı nötrdür: sıralama gizli değeri
        // (ikili aramayla tutarı, kayıt adını) açığa çıkarmasın (ADR-0084). Katılanın gördüğü sıra değişmez.
        IQueryable<ApprovalRequest> mine = Participating(tenant, me, seeAll);
        requests = query.Sort switch
        {
            "title" => requests.OrderBy(r => r.TargetEntityKey == null || mine.Any(p => p.Id == r.Id) ? r.Title : r.DefinitionName).ThenBy(r => r.Id),
            "-title" => requests.OrderByDescending(r => r.TargetEntityKey == null || mine.Any(p => p.Id == r.Id) ? r.Title : r.DefinitionName).ThenBy(r => r.Id),
            "process" => requests.OrderBy(r => r.DefinitionName).ThenBy(r => r.Id),
            "-process" => requests.OrderByDescending(r => r.DefinitionName).ThenBy(r => r.Id),
            "amount" => requests.OrderBy(r => r.TargetEntityKey == null || mine.Any(p => p.Id == r.Id) ? r.Amount : null).ThenBy(r => r.Id),
            "-amount" => requests.OrderByDescending(r => r.TargetEntityKey == null || mine.Any(p => p.Id == r.Id) ? r.Amount : null).ThenBy(r => r.Id),
            "submitted" => requests.OrderBy(r => r.SubmittedAt).ThenBy(r => r.Id),
            _ => requests.OrderByDescending(r => r.SubmittedAt).ThenBy(r => r.Id),
        };
        List<ApprovalRequest> items = await requests.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        List<ApprovalRequestDetail> details = await DetailsAsync(tenant, me, items, cancellationToken);
        return new ApprovalRequestPage(await MaskAsync(tenant, me, seeAll, details, cancellationToken), page, pageSize, total);
    }

    public async Task<ApprovalRequestDetail?> GetRequestAsync(Guid id, bool seeAll, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Me me = await MeAsync(tenant, cancellationToken);
        IQueryable<ApprovalRequest> visible = await VisibleAsync(tenant, me, seeAll, cancellationToken);
        ApprovalRequest? request = await visible.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (request is null)
        {
            return null;
        }

        List<ApprovalRequestDetail> details = await DetailsAsync(tenant, me, [request], cancellationToken);
        return (await MaskAsync(tenant, me, seeAll, details, cancellationToken))[0];
    }

    public async Task<ApprovalRequestDetail> OpenRequestAsync(ApprovalRequestInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        ApprovalDefinition definition = await ActiveDefinitionAsync(input.DefinitionId, cancellationToken);
        return await OpenAsync(tenant, definition, input, tenant.UserId, sourceKey: null, cancellationToken);
    }

    public async Task<ApprovalOpenResult> OpenForRecordAsync(ApprovalRecordRequest record, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();

        // İdempotency 1: aynı kural adımının yeniden teslimi ikinci talep açmaz.
        ApprovalRequest? existing = await db.ApprovalRequests.AsNoTracking()
            .FirstOrDefaultAsync(r => r.SourceKey == record.SourceKey, cancellationToken);
        if (existing is null)
        {
            ApprovalDefinition definition = await ActiveDefinitionAsync(record.Input.DefinitionId, cancellationToken);
            if (definition.TargetEntityKey is not { } entityKey || record.Input.RecordId is not { } recordId)
            {
                throw new ApprovalException("Bu süreç bir kayda bağlanmaz; kural aksiyonu yalnızca kayda bağlı süreçle çalışır.");
            }

            // İdempotency 2: aynı kayıt için hâlâ bekleyen talep varsa yenisi açılmaz (elle açılış bu durumda hata verir, kural adımı atlanır).
            existing = await db.ApprovalRequests.AsNoTracking().FirstOrDefaultAsync(
                r => r.TargetEntityKey == entityKey && r.TargetRecordId == recordId && r.Status == ApprovalRequestStatus.Pending, cancellationToken);
            if (existing is null)
            {
                ApprovalRequestDetail opened = await OpenAsync(tenant, definition, record.Input, record.RequesterId, record.SourceKey, cancellationToken);
                return new ApprovalOpenResult(opened, AlreadyExisted: false);
            }
        }

        Me me = await MeAsync(tenant, cancellationToken);
        return new ApprovalOpenResult((await DetailsAsync(tenant, me, [existing], cancellationToken))[0], AlreadyExisted: true);
    }

    private async Task<ApprovalDefinition> ActiveDefinitionAsync(Guid definitionId, CancellationToken cancellationToken) =>
        await db.ApprovalDefinitions.AsNoTracking().SingleOrDefaultAsync(d => d.Id == definitionId && d.IsActive, cancellationToken)
            ?? throw new ApprovalException("Onay süreci bulunamadı ya da kapalı.");

    // Ortak açılış: talep sahibi çağıran (elle) ya da kaydın sorumlusu (kural kaynaklı); dört göz hangisi için geçerliyse ona uygulanır.
    private async Task<ApprovalRequestDetail> OpenAsync(
        TenantContext tenant, ApprovalDefinition definition, ApprovalRequestInput input, Guid requesterId, string? sourceKey, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        ApprovalRecordTarget? target = null;
        decimal? amount = input.Amount;
        string? currency = input.Currency;
        string title = input.Title;
        if (definition.TargetEntityKey is { } entityKey)
        {
            (target, amount, currency) = await ReadTargetAsync(definition, entityKey, input.RecordId, cancellationToken);
            title = string.IsNullOrWhiteSpace(title) ? target.Label : title;
            if (await db.ApprovalRequests.AsNoTracking().AnyAsync(
                r => r.TargetEntityKey == entityKey && r.TargetRecordId == target.RecordId && r.Status == ApprovalRequestStatus.Pending, cancellationToken))
            {
                throw new ApprovalException("Bu kayıt için bekleyen bir onay talebi var.");
            }
        }
        else if (input.RecordId is not null)
        {
            throw new ApprovalException("Bu süreç bir kayda bağlanmaz.");
        }

        WorkCalendar? calendar = await DueCalendarAsync(definition.DueInWorkingHours, cancellationToken);
        (ApprovalRequest request, List<ApprovalRequestStep> steps) = Guarded(() =>
            ApprovalRequest.Open(definition, title, input.Description, amount, currency, requesterId, now, target, sourceKey, calendar));

        // Süreç açılışta sahipsiz kalmasın: her adımda talep sahibinden başka etkin bir onaycı olmalı (dört göz).
        Dictionary<Guid, List<Guid>> approvers = await ApproversAsync(tenant, steps, withDelegates: false, cancellationToken);
        foreach (ApprovalRequestStep step in steps)
        {
            if (approvers[step.Id].All(id => id == requesterId))
            {
                throw new ApprovalException($"\"{step.Name}\" adımında talep sahibinden başka etkin onaycı yok; yöneticinize başvurun.");
            }
        }

        db.ApprovalRequests.Add(request);
        db.ApprovalRequestSteps.AddRange(steps);
        Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalRequest, request.Id, AuditAction.Created, null, Snapshot(request));
        await NotifyActiveAsync(tenant, request, steps, cancellationToken);
        await SaveAsync(cancellationToken);
        Me me = await MeAsync(tenant, cancellationToken);
        return (await DetailsAsync(tenant, me, [request], cancellationToken))[0];
    }

    public async Task<ApprovalRequestDetail?> DecideAsync(Guid id, bool approve, string? comment, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Me me = await MeAsync(tenant, cancellationToken);

        // Görmediği talebin varlığını öğrenmesin: yalnızca onaycısı olduğu ya da sahibi olduğu talepler "var"dır. Kayıt kapsamıyla
        // görmek karar hakkı vermez (ADR-0084).
        ApprovalRequest? request = await Tracked(Participating(tenant, me, seeAll: false)).SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (request is null)
        {
            return null;
        }

        CheckVersion(request, expectedVersion);
        if (request.Status != ApprovalRequestStatus.Pending)
        {
            throw new ApprovalConflictException("Talep artık karar beklemiyor.");
        }

        if (request.RequesterId == tenant.UserId)
        {
            throw new ApprovalForbiddenException("Kendi talebinize karar veremezsiniz.");
        }

        List<ApprovalRequestStep> steps = await StepsAsync(id, cancellationToken);
        Me decider = Without(me, request.RequesterId);
        ApprovalRequestStep? step = steps.FirstOrDefault(s => s.Status == ApprovalStepStatus.Active && IsMine(s, decider));
        if (step is null)
        {
            throw await StaleOrAsync(request, new ApprovalForbiddenException("Bu talebin bekleyen adımında onaycı değilsiniz."), cancellationToken);
        }

        Guid? onBehalfOf = step.ApproverUserId is { } approver && approver != tenant.UserId && decider.Users.Contains(approver) ? approver : null;

        if (!approve && string.IsNullOrWhiteSpace(comment))
        {
            throw new ApprovalException("Ret için gerekçe yazın.");
        }

        JsonObject before = Snapshot(request);
        DateTimeOffset now = time.GetUtcNow();
        WorkCalendar? calendar = approve ? await DueCalendarAsync(request.DueInWorkingHours, cancellationToken) : null;
        Guarded(() =>
        {
            if (approve)
            {
                request.Approve(step, steps, tenant.UserId, comment, now, onBehalfOf, calendar);
            }
            else
            {
                request.Reject(step, steps, tenant.UserId, comment!, now, onBehalfOf);
            }

            return request;
        });

        JsonObject after = Snapshot(request);
        after["step"] = step.Name;
        after["decision"] = approve ? "Approved" : "Rejected";
        after["comment"] = step.Comment;
        after["onBehalfOf"] = onBehalfOf is { } principal ? await UserNameAsync(principal, cancellationToken) : null;
        Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalRequest, id, AuditAction.Updated, before, after);

        if (request.Status == ApprovalRequestStatus.Pending)
        {
            await NotifyActiveAsync(tenant, request, [.. steps.Where(s => s.ActivatedAt == now)], cancellationToken);
        }
        else
        {
            await NotifyRequesterAsync(request, cancellationToken);
        }

        await SaveAsync(cancellationToken);
        return (await DetailsAsync(tenant, me, [request], cancellationToken))[0];
    }

    public async Task<ApprovalRequestDetail?> WithdrawAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        ApprovalRequest? request = await db.ApprovalRequests.SingleOrDefaultAsync(r => r.Id == id && r.RequesterId == tenant.UserId, cancellationToken);
        if (request is null)
        {
            return null;
        }

        if (request.Status != ApprovalRequestStatus.Pending)
        {
            throw new ApprovalConflictException("Yalnızca bekleyen talep geri çekilebilir.");
        }

        JsonObject before = Snapshot(request);
        request.Withdraw(await StepsAsync(id, cancellationToken), time.GetUtcNow());
        Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalRequest, id, AuditAction.Updated, before, Snapshot(request));
        await SaveAsync(cancellationToken);
        return (await DetailsAsync(tenant, await MeAsync(tenant, cancellationToken), [request], cancellationToken))[0];
    }

    public async Task<ApprovalRequestDetail?> ReassignAsync(Guid id, Guid stepId, Guid? userId, Guid? roleId, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        ApprovalRequest? request = await db.ApprovalRequests.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (request is null)
        {
            return null;
        }

        // Yeniden atama yazmadır: yönetici izni yetmez, talep sahibi güncelleme kapsamında olmalı (ADR-0084).
        if (!InReassignScope(await ReassignOwnersAsync(cancellationToken), request.RequesterId))
        {
            throw new ApprovalForbiddenException("Bu talep kayıt kapsamınızın dışında; onaycısını değiştiremezsiniz.");
        }

        CheckVersion(request, expectedVersion);
        List<ApprovalRequestStep> steps = await StepsAsync(id, cancellationToken);
        ApprovalRequestStep? step = steps.FirstOrDefault(s => s.Id == stepId && s.Status == ApprovalStepStatus.Active);
        if (step is null)
        {
            throw await StaleOrAsync(request, new ApprovalException("Yalnızca bekleyen adımın onaycısı değiştirilebilir."), cancellationToken);
        }

        if (userId is null == roleId is null)
        {
            throw new ApprovalException("Bir kişi ya da bir rol seçin.");
        }

        if (userId == request.RequesterId)
        {
            throw new ApprovalException("Talep sahibi kendi talebinin onaycısı olamaz.");
        }

        await RequireApproversAsync([new ApprovalStepDefinition(step.Name, step.StepOrder, userId, roleId, null, null)], cancellationToken);
        JsonObject before = new() { ["step"] = step.Name, ["approver"] = await ApproverNameAsync(step, cancellationToken) };
        step.Reassign(userId, roleId);
        request.Touch();
        Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalRequest, id, AuditAction.Updated, before,
            new JsonObject { ["step"] = step.Name, ["approver"] = await ApproverNameAsync(step, cancellationToken) });
        await NotifyActiveAsync(tenant, request, [step], cancellationToken);
        await SaveAsync(cancellationToken);
        return (await DetailsAsync(tenant, await MeAsync(tenant, cancellationToken), [request], cancellationToken))[0];
    }

    // Yeniden atama kapsamı: yazma (ReassignAsync) ve ayrıntıdaki CanReassign bayrağı aynı kuralı kullanır.
    private Task<IReadOnlySet<Guid>?> ReassignOwnersAsync(CancellationToken cancellationToken) =>
        recordAccess.GetOwnersAsync(CoreModule.AuditedEntityKeys.ApprovalRequest, RecordScopeOperation.Update, cancellationToken);

    private static bool InReassignScope(IReadOnlySet<Guid>? owners, Guid requesterId) => owners is null || owners.Contains(requesterId);

    private static bool IsMine(ApprovalRequestStep step, Me me) =>
        Matches(step.ApproverUserId, step.ApproverRoleId, me)
        || (step.EscalatedAt is not null && Matches(step.EscalationUserId, step.EscalationRoleId, me));

    private static bool Matches(Guid? user, Guid? role, Me me) =>
        (user is { } userId && me.Users.Contains(userId)) || (role is { } roleId && me.Roles.Contains(roleId));

    // Dört göz vekâletle aşılamaz: talep sahibinin vekili, talep sahibi adına karar veremez.
    private static Me Without(Me me, Guid requesterId) => me with { Users = [.. me.Users.Where(u => u != requesterId)] };

    private static bool IsCovered(ApprovalRequestStep step, HashSet<Guid> covered) =>
        covered.Contains(step.ApproverUserId ?? step.ApproverRoleId ?? Guid.Empty)
        || (step.EscalatedAt is not null && covered.Contains(step.EscalationUserId ?? step.EscalationRoleId ?? Guid.Empty));

    public async Task<int> EscalateDueAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        DateTimeOffset now = time.GetUtcNow();
        List<ApprovalRequestStep> due = await db.ApprovalRequestSteps.AsTracking()
            .Where(s => s.Status == ApprovalStepStatus.Active && s.DueAt < now && s.EscalatedAt == null
                && db.ApprovalRequests.Any(r => r.Id == s.RequestId && r.Status == ApprovalRequestStatus.Pending))
            .OrderBy(s => s.DueAt).Take(EscalationBatch).ToListAsync(cancellationToken);
        if (due.Count == 0)
        {
            return 0;
        }

        List<Guid> ids = [.. due.Select(s => s.RequestId).Distinct()];
        List<ApprovalRequest> requests = await db.ApprovalRequests.AsTracking().Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken);
        // Eskalasyon onaycıları çözüme girsin diye adımlar önce işaretlenir; onaycılar bütün tur için tek seferde çözülür.
        foreach (ApprovalRequestStep step in due)
        {
            step.Escalate(now);
        }

        Dictionary<Guid, List<Guid>> approvers = await ApproversAsync(tenant, due, withDelegates: true, cancellationToken);
        foreach (ApprovalRequest request in requests)
        {
            foreach (ApprovalRequestStep step in due.Where(s => s.RequestId == request.Id))
            {
                bool hasTarget = (step.EscalationUserId ?? step.EscalationRoleId) is not null;
                Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalRequest, request.Id, AuditAction.Updated,
                    new JsonObject { ["step"] = step.Name },
                    new JsonObject { ["step"] = step.Name, ["escalated"] = hasTarget ? await EscalationNameAsync(step, cancellationToken) : "Hatırlatma" },
                    background: true);
                foreach (Guid userId in approvers[step.Id])
                {
                    if (userId == request.RequesterId)
                    {
                        continue;
                    }

                    await inbox.PostAsync(new InboxMessage(
                        userId, "approval.overdue", $"{request.DefinitionName} sürecinde adımın süresi geçti", CenterPath(request), $"approval:{step.Id}:overdue"), cancellationToken);
                    if (await recipients.FindAsync(userId, cancellationToken) is { } person)
                    {
                        await SendAsync(person, t => (t.Get("email.approval.overdue.subject", request.Title), t.Get("email.approval.overdue.body-html", Encode(request.Title), Encode(step.Name))),
                            recipients.Link(CenterPath(request)), request, cancellationToken);
                    }
                }
            }

            request.Touch();
        }

        await SaveAsync(cancellationToken);
        return due.Count;
    }

    public async Task<int> InvalidateForRecordAsync(RecordRef record, IReadOnlyCollection<string> changedFields, CancellationToken cancellationToken)
    {
        if (modules.FindApprovalTarget(record.EntityKey) is not { } found || !found.Target.GuardedFields.Any(changedFields.Contains))
        {
            return 0;
        }

        // Bekleyen talep de verilmiş onay da açılış anındaki tutara bağlıdır (Ç6a.3): tutar değişince onay kapıyı artık açmaz.
        TenantContext tenant = RequireTenant();
        List<ApprovalRequest> pending = await db.ApprovalRequests.AsTracking()
            .Where(r => r.TargetEntityKey == record.EntityKey && r.TargetRecordId == record.Id
                && (r.Status == ApprovalRequestStatus.Pending || r.Status == ApprovalRequestStatus.Approved))
            .ToListAsync(cancellationToken);

        // Olay sırası garanti değildir ve bir kayıt birden çok olay üretebilir (ör. teklifin birkaç kalemi): kaydın güncel tutarı ve para
        // birimi talebin bağlı olduğu değerle aynıysa talep bozulmaz. Tutar okunamıyorsa (kayıt yok, alan gizli) eski davranış: geçersizleşir.
        if (pending.Count > 0 && await CurrentAmountAsync(record, found.Target, cancellationToken) is { } current)
        {
            pending.RemoveAll(r => r.Amount == current.Amount && string.Equals(r.Currency, current.Currency, StringComparison.Ordinal));
        }

        DateTimeOffset now = time.GetUtcNow();
        foreach (ApprovalRequest request in pending)
        {
            JsonObject before = Snapshot(request);
            request.Invalidate(await StepsAsync(request.Id, cancellationToken), now);
            JsonObject after = Snapshot(request);
            after["reason"] = "Kaydın tutarı ya da para birimi değişti";
            Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalRequest, request.Id, AuditAction.Updated, before, after, background: true, source: InvalidationSource);
            await inbox.PostAsync(new InboxMessage(
                request.RequesterId, "approval.invalidated", $"{request.DefinitionName} talebiniz kayıt değiştiği için geçersizleşti", CenterPath(request),
                $"approval:{request.Id}:invalidated"), cancellationToken);
        }

        if (pending.Count > 0)
        {
            await SaveAsync(cancellationToken);
        }

        return pending.Count;
    }

    public async Task<RecordApprovalView?> RecordViewAsync(RecordRef record, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> read = await pipeline.GetAsync(record, cancellationToken);
        if (!read.IsSuccess)
        {
            return null;
        }

        List<ApproverOption> processes = await db.ApprovalDefinitions.AsNoTracking()
            .Where(d => d.IsActive && d.TargetEntityKey == record.EntityKey)
            .OrderBy(d => d.Name).Select(d => new ApproverOption(d.Id, d.Name)).ToListAsync(cancellationToken);
        List<string> gated = await db.ApprovalDefinitions.AsNoTracking()
            .Where(d => d.IsActive && d.TargetEntityKey == record.EntityKey && d.GatedCommands != null)
            .Select(d => d.GatedCommands!).ToListAsync(cancellationToken);
        List<string> requiredFor = [.. gated.SelectMany(g => g.Split(',', StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.Ordinal)
            .Select(c => CommandName(record.EntityKey, c)).Order(StringComparer.CurrentCulture)];
        return new RecordApprovalView(processes, await LatestAsync(record, cancellationToken), requiredFor);
    }

    public async Task<RecordApprovalStatus?> LatestAsync(RecordRef record, CancellationToken cancellationToken)
    {
        ApprovalRequest? latest = await db.ApprovalRequests.AsNoTracking()
            .Where(r => r.TargetEntityKey == record.EntityKey && r.TargetRecordId == record.Id)
            .OrderByDescending(r => r.SubmittedAt).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellationToken);
        if (latest is null)
        {
            return null;
        }

        string? step = await db.ApprovalRequestSteps.AsNoTracking()
            .Where(s => s.RequestId == latest.Id && s.Status == ApprovalStepStatus.Active)
            .OrderBy(s => s.StepOrder).Select(s => s.Name).FirstOrDefaultAsync(cancellationToken);
        return new RecordApprovalStatus(latest.Id, latest.DefinitionName, latest.Status.ToString(), latest.SubmittedAt, latest.CompletedAt, step);
    }

    /// <summary>Kaydın güncel tutarı ve para birimi (geçerli kimliğin yetkisiyle); kayıt ya da tutar okunamıyorsa boş.</summary>
    private async Task<(decimal Amount, string? Currency)?> CurrentAmountAsync(RecordRef record, ApprovalTargetDefinition target, CancellationToken cancellationToken)
    {
        if (target.AmountField is not { } amountField)
        {
            return null;
        }

        RecordResult<RecordData> read = await pipeline.GetAsync(record, cancellationToken);
        if (!read.IsSuccess || read.Value is null || read.Value.Values[amountField] is not JsonValue raw
            || !decimal.TryParse(raw.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out decimal amount))
        {
            return null;
        }

        return (amount, target.CurrencyField is { } currencyField ? read.Value.Values[currencyField]?.ToString() : null);
    }

    // Kayıt, talep sahibinin kendi yetkisiyle (izin, veri kapsamı, hassas alan) okunur; göremediği kayıt onaya gönderilemez.
    private async Task<(ApprovalRecordTarget Target, decimal? Amount, string? Currency)> ReadTargetAsync(
        ApprovalDefinition definition, string entityKey, Guid? recordId, CancellationToken cancellationToken)
    {
        if (recordId is null)
        {
            throw new ApprovalException("Bu süreç için kayıt seçin.");
        }

        ApprovalTargetDefinition target = modules.FindApprovalTarget(entityKey)?.Target
            ?? throw new ApprovalException("Bu kayıt türü artık onaya açık değil.");
        RecordResult<RecordData> read = await pipeline.GetAsync(new RecordRef(entityKey, recordId.Value), cancellationToken);
        if (!read.IsSuccess || read.Value is null)
        {
            throw new ApprovalException("Kayıt bulunamadı ya da görme yetkiniz yok.");
        }

        JsonObject values = read.Value.Values;
        string label = values[target.LabelField]?.ToString() is { Length: > 0 } text ? text : "—";
        decimal? amount = target.AmountField is { } amountField && values[amountField] is JsonValue raw
            && decimal.TryParse(raw.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out decimal parsed)
            ? parsed
            : null;
        string? currency = amount is not null && target.CurrencyField is { } currencyField ? values[currencyField]?.ToString() : null;
        if (definition.Currency is not null && amount is null)
        {
            throw new ApprovalException("Tutarı boş ya da görme yetkinizin olmadığı kayıt bu sürece gönderilemez.");
        }

        return (new ApprovalRecordTarget(entityKey, recordId.Value, label), amount, currency);
    }

    // Kayıt türü onaya açık olmalı; onaysız yapılamayacak işlemler o türün beyan ettiği işlemlerden seçilir.
    private void RequireTarget(string? entityKey, IReadOnlyList<string>? commands)
    {
        ApprovalTargetDefinition? target = string.IsNullOrWhiteSpace(entityKey) ? null : modules.FindApprovalTarget(entityKey.Trim())?.Target;
        if (!string.IsNullOrWhiteSpace(entityKey) && target is null)
        {
            throw new ApprovalException("Seçilen kayıt türü onaya açık değil.");
        }

        List<string> chosen = [.. (commands ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())];
        if (chosen.Count > 0 && (target is null || chosen.Any(c => target.Commands.All(d => d.Key != c))))
        {
            throw new ApprovalException(target is null
                ? "Onaysız yapılamayacak işlem seçmek için süreci bir kayıt türüne bağlayın."
                : $"Seçilen işlem {target.DisplayName} kaydında onaya bağlanamaz.");
        }
    }

    private string CommandName(string? entityKey, string command) =>
        (entityKey is null ? null : modules.FindApprovalTarget(entityKey)?.Target.Commands.FirstOrDefault(c => c.Key == command)?.DisplayName) ?? command;

    public async Task<string?> BlockReasonAsync(RecordRef record, string command, CancellationToken cancellationToken)
    {
        // Kapı yalnızca firmanın bu işleme bağladığı etkin süreçlere bakar; bağlı süreç yoksa işlem serbesttir.
        List<ApprovalDefinition> gating = [.. (await db.ApprovalDefinitions.AsNoTracking()
                .Where(d => d.IsActive && d.TargetEntityKey == record.EntityKey && d.GatedCommands != null)
                .ToListAsync(cancellationToken))
            .Where(d => d.Commands.Contains(command, StringComparer.Ordinal))];
        if (gating.Count == 0)
        {
            return null;
        }

        List<Guid> ids = [.. gating.Select(d => d.Id)];
        ApprovalRequest? latest = await db.ApprovalRequests.AsNoTracking()
            .Where(r => r.TargetEntityKey == record.EntityKey && r.TargetRecordId == record.Id && ids.Contains(r.DefinitionId))
            .OrderByDescending(r => r.SubmittedAt).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellationToken);
        string action = CommandName(record.EntityKey, command);
        string processes = string.Join(" ya da ", gating.Select(d => $"\"{d.Name}\"").Order(StringComparer.CurrentCulture));
        // Verilen onay açılış anındaki tutara bağlıdır. Geçersiz kılma olay aboneliğinde sonradan çalışır; arada tutar değiştiyse kapı
        // beklemeden kapanır (ör. onaylı teklife kalem eklenip hemen sunulması).
        if (latest?.Status == ApprovalRequestStatus.Approved && latest.Amount is not null
            && modules.FindApprovalTarget(record.EntityKey)?.Target is { } target
            && await CurrentAmountAsync(record, target, cancellationToken) is { } current
            && (current.Amount != latest.Amount || !string.Equals(current.Currency, latest.Currency, StringComparison.Ordinal)))
        {
            return $"{action} için verilen onay, tutar değiştiği için geçersizleşti; kaydı yeniden onaya gönderin.";
        }

        return latest?.Status switch
        {
            ApprovalRequestStatus.Approved => null,
            ApprovalRequestStatus.Pending => $"{action} için onay bekleniyor ({latest.DefinitionName}).",
            ApprovalRequestStatus.Invalidated => $"{action} için verilen onay, tutar değiştiği için geçersizleşti; kaydı yeniden onaya gönderin.",
            ApprovalRequestStatus.Rejected => $"{action} için onay talebi reddedildi; kaydı yeniden onaya gönderin.",
            _ => $"{action} için {processes} sürecinde onay gerekiyor; önce kaydı onaya gönderin.",
        };
    }

    private string? TargetLink(ApprovalRequest request) =>
        request.TargetEntityKey is { } entityKey && request.TargetRecordId is { } id && modules.FindApprovalTarget(entityKey) is { } found
            ? found.Target.LinkTemplate.Replace("{id}", id.ToString(), StringComparison.Ordinal)
            : null;

    public async Task<IReadOnlyList<ApprovalDelegationDetail>> ListDelegationsAsync(bool seeAll, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        IQueryable<ApprovalDelegation> delegations = db.ApprovalDelegations.AsNoTracking();
        if (!seeAll)
        {
            delegations = delegations.Where(d => d.PrincipalUserId == tenant.UserId || d.DelegateUserId == tenant.UserId);
        }

        return await DelegationDetailsAsync(await delegations.OrderByDescending(d => d.StartsAt).Take(100).ToListAsync(cancellationToken), cancellationToken);
    }

    public async Task<ApprovalDelegationDetail> CreateDelegationAsync(ApprovalDelegationInput input, bool seeAll, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Guid principal = input.PrincipalUserId ?? tenant.UserId;
        if (principal != tenant.UserId && !seeAll)
        {
            throw new ApprovalForbiddenException("Başkası adına vekâlet yalnızca yönetici açabilir.");
        }

        await RequireApproversAsync([new ApprovalStepDefinition("Vekâlet", 1, principal, null, null, null), new ApprovalStepDefinition("Vekâlet", 1, input.DelegateUserId, null, null, null)], cancellationToken);
        ApprovalDelegation delegation = Guarded(() => ApprovalDelegation.Create(
            principal, input.DelegateUserId, input.StartsAt, input.EndsAt, input.Reason, tenant.UserId, time.GetUtcNow()));
        if (await db.ApprovalDelegations.AsNoTracking().AnyAsync(
            d => d.PrincipalUserId == principal && d.RevokedAt == null && d.StartsAt < delegation.EndsAt && d.EndsAt > delegation.StartsAt, cancellationToken))
        {
            throw new ApprovalException("Bu tarihlerle çakışan bir vekâlet zaten var.");
        }

        db.ApprovalDelegations.Add(delegation);
        Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalDelegation, delegation.Id, AuditAction.Created, null, await SnapshotAsync(delegation, cancellationToken));
        await inbox.PostAsync(new InboxMessage(
            delegation.DelegateUserId, "approval.delegation", $"{await UserNameAsync(principal, cancellationToken)} size onay vekâleti verdi", "onaylar", $"delegation:{delegation.Id}"), cancellationToken);
        await SaveAsync(cancellationToken);
        return (await DelegationDetailsAsync([delegation], cancellationToken))[0];
    }

    public async Task<ApprovalDelegationDetail?> RevokeDelegationAsync(Guid id, bool seeAll, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        ApprovalDelegation? delegation = await db.ApprovalDelegations.SingleOrDefaultAsync(
            d => d.Id == id && (seeAll || d.PrincipalUserId == tenant.UserId), cancellationToken);
        if (delegation is null)
        {
            return null;
        }

        JsonObject before = await SnapshotAsync(delegation, cancellationToken);
        delegation.Revoke(time.GetUtcNow());
        Audit(tenant, CoreModule.AuditedEntityKeys.ApprovalDelegation, id, AuditAction.Updated, before, await SnapshotAsync(delegation, cancellationToken));
        await SaveAsync(cancellationToken);
        return (await DelegationDetailsAsync([delegation], cancellationToken))[0];
    }

    private async Task<List<ApprovalDelegationDetail>> DelegationDetailsAsync(IReadOnlyList<ApprovalDelegation> delegations, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. delegations.SelectMany(d => new[] { d.PrincipalUserId, d.DelegateUserId }).Distinct()];
        Dictionary<Guid, string> users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        return [.. delegations.Select(d => new ApprovalDelegationDetail(
            d.Id, d.PrincipalUserId, users.GetValueOrDefault(d.PrincipalUserId, "—"), d.DelegateUserId, users.GetValueOrDefault(d.DelegateUserId, "—"),
            d.StartsAt, d.EndsAt, d.Reason, d.RevokedAt is null && d.StartsAt <= now && d.EndsAt > now, d.RevokedAt))];
    }

    private async Task<JsonObject> SnapshotAsync(ApprovalDelegation delegation, CancellationToken cancellationToken) => new()
    {
        ["principal"] = await UserNameAsync(delegation.PrincipalUserId, cancellationToken),
        ["delegate"] = await UserNameAsync(delegation.DelegateUserId, cancellationToken),
        ["startsAt"] = delegation.StartsAt.ToUniversalTime().ToString("O"),
        ["endsAt"] = delegation.EndsAt.ToUniversalTime().ToString("O"),
        ["reason"] = delegation.Reason,
        ["revokedAt"] = delegation.RevokedAt?.ToUniversalTime().ToString("O"),
    };

    private async Task<string> EscalationNameAsync(ApprovalRequestStep step, CancellationToken cancellationToken) =>
        step.EscalationUserId is { } userId
            ? await UserNameAsync(userId, cancellationToken)
            : await db.Roles.AsNoTracking().Where(r => r.Id == step.EscalationRoleId).Select(r => r.Name).SingleOrDefaultAsync(cancellationToken) ?? "—";

    private static IQueryable<ApprovalRequest> Tracked(IQueryable<ApprovalRequest> query) => query.AsTracking();

    private static void CheckVersion(ApprovalRequest request, long expectedVersion)
    {
        if (request.Version != expectedVersion)
        {
            throw new ApprovalConflictException("Talep başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }
    }

    /// <summary>
    /// Talep ve adımları ayrı sorgularla okunur; ikisinin arasında başka bir karar işlenmişse talep eski, adımlar yeni sürümdedir
    /// ve beklenen etkin adım bulunamaz. Bu bir yetki ya da girdi hatası değil çakışmadır: sürüm veritabanından yeniden okunur,
    /// değişmişse 409 verilir, değişmemişse çağıranın hatası (<paramref name="otherwise"/>) fırlatılır.
    /// </summary>
    private async Task<Exception> StaleOrAsync(ApprovalRequest request, Exception otherwise, CancellationToken cancellationToken)
    {
        long current = await db.ApprovalRequests.AsNoTracking()
            .Where(r => r.Id == request.Id)
            .Select(r => r.Version)
            .SingleAsync(cancellationToken);
        return current != request.Version
            ? new ApprovalConflictException("Talep başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.")
            : otherwise;
    }

    private static T Guarded<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (ArgumentException ex)
        {
            throw new ApprovalException(ex.Message);
        }
    }

    private JsonObject Snapshot(ApprovalDefinition definition) => new()
    {
        ["name"] = definition.Name,
        ["description"] = definition.Description,
        ["currency"] = definition.Currency,
        ["target"] = definition.TargetEntityKey is { } target ? modules.FindApprovalTarget(target)?.Target.DisplayName ?? target : null,
        ["isActive"] = definition.IsActive,
        ["revision"] = definition.Revision,
        ["steps"] = string.Join(" → ", definition.Steps.Select(s => s.Name)),
        ["gatedCommands"] = definition.Commands.Count == 0 ? null : string.Join(", ", definition.Commands.Select(c => CommandName(definition.TargetEntityKey, c))),
        ["dueInWorkingHours"] = definition.DueInWorkingHours,
    };

    // Süre iş saatiyle sayılıyorsa firmanın iş takvimi (mesai + tatil; ADR-0049 dilim 6d); değilse null (takvim saati).
    private async Task<WorkCalendar?> DueCalendarAsync(bool dueInWorkingHours, CancellationToken cancellationToken)
    {
        if (!dueInWorkingHours)
        {
            return null;
        }

        DateOnly today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        return new WorkCalendar(await workCalendar.GetAsync(today.AddDays(-1), today.AddDays(WorkCalendarDays), cancellationToken));
    }

    private static JsonObject Snapshot(ApprovalRequest request) => new()
    {
        ["title"] = request.Title,
        ["process"] = request.DefinitionName,
        ["amount"] = request.Amount,
        ["currency"] = request.Currency,
        ["status"] = request.Status.ToString(),
        ["record"] = request.TargetLabel,
    };

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan onay işlemi yapılamaz.");

    // Kişinin karar kimlikleri: kendisi, o an vekili olduğu kişiler ve etkin rolleri (doğrudan, departman, ekip).
    // Destek üyeliği ve etkin olmayan üyelik rol onaycısı sayılmaz (ADR-0028: etkin üye değildir); bildirim ve sahipsiz adım hesabıyla aynı.
    private async Task<Me> MeAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        List<Guid> principals = await db.ApprovalDelegations.AsNoTracking()
            .Where(d => d.DelegateUserId == tenant.UserId && d.RevokedAt == null && d.StartsAt <= now && d.EndsAt > now)
            .Select(d => d.PrincipalUserId).ToListAsync(cancellationToken);
        bool active = await db.Memberships.AsNoTracking().AnyAsync(
            m => m.Id == tenant.MembershipId && m.TenantId == tenant.TenantId && m.Status == MembershipStatus.Active, cancellationToken);
        List<Guid> roles = active ? [.. await permissions.GetEffectiveRoleIdsAsync(tenant.MembershipId, cancellationToken)] : [];
        return new Me([tenant.UserId, .. principals], roles);
    }

    // Katılım sorgu seviyesindedir: talep sahibi, adımlarda onaycı (vekil dahil) ya da karar veren olanlar; yönetici hepsine katılır.
    // Karar ve sayaçlar yalnızca buna bakar.
    private IQueryable<ApprovalRequest> Participating(TenantContext tenant, Me me, bool seeAll) =>
        seeAll ? db.ApprovalRequests.AsNoTracking() : Matching(tenant, me, []);

    // Görünürlük (liste ve ayrıntı, ADR-0084): katılınan talepler ya da talep sahibi karar ya da onay yönetimi izni veren rollerin okuma kapsamında olanlar.
    private async Task<IQueryable<ApprovalRequest>> VisibleAsync(TenantContext tenant, Me me, bool seeAll, CancellationToken cancellationToken)
    {
        if (seeAll)
        {
            return db.ApprovalRequests.AsNoTracking();
        }

        IReadOnlySet<Guid>? owners = await recordAccess.GetOwnersAsync(
            CoreModule.AuditedEntityKeys.ApprovalRequest, RecordScopeOperation.Read, cancellationToken);
        return owners is null ? db.ApprovalRequests.AsNoTracking() : Matching(tenant, me, [.. owners]);
    }

    private IQueryable<ApprovalRequest> Matching(TenantContext tenant, Me me, List<Guid> scopedRequesters)
    {
        List<Guid> users = me.Users;
        List<Guid> roles = me.Roles;
        return db.ApprovalRequests.AsNoTracking().Where(r => r.RequesterId == tenant.UserId || scopedRequesters.Contains(r.RequesterId)
            || db.ApprovalRequestSteps.Any(s => s.RequestId == r.Id
                && (s.DecidedBy == tenant.UserId
                    || (s.ApproverUserId != null && users.Contains(s.ApproverUserId.Value))
                    || (s.ApproverRoleId != null && roles.Contains(s.ApproverRoleId.Value))
                    || (s.EscalatedAt != null && s.EscalationUserId != null && users.Contains(s.EscalationUserId.Value))
                    || (s.EscalatedAt != null && s.EscalationRoleId != null && roles.Contains(s.EscalationRoleId.Value)))));
    }

    // Yalnız kapsamla görülen talepte kayıt bilgisi, kaydı okuma yetkisi olmayana dönmez: ad, bağlantı ve tutar boşalır; başlık
    // kayıt adından dolmuşsa süreç adı gösterilir. Okunamayan (hassas) alan da aynı şekilde boş kalır (ADR-0084).
    private async Task<List<ApprovalRequestDetail>> MaskAsync(
        TenantContext tenant, Me me, bool seeAll, List<ApprovalRequestDetail> details, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. details.Where(d => d.TargetEntityKey is not null).Select(d => d.Id)];
        if (seeAll || ids.Count == 0)
        {
            return details;
        }

        HashSet<Guid> participating = [.. await Participating(tenant, me, seeAll).Where(r => ids.Contains(r.Id)).Select(r => r.Id)
            .ToListAsync(cancellationToken)];
        for (int i = 0; i < details.Count; i++)
        {
            ApprovalRequestDetail detail = details[i];
            if (detail.TargetEntityKey is not { } entityKey || participating.Contains(detail.Id))
            {
                continue;
            }

            ApprovalTargetDefinition? target = modules.FindApprovalTarget(entityKey)?.Target;
            JsonObject? values = null;
            if (target is not null && detail.TargetRecordId is { } recordId)
            {
                RecordResult<RecordData> read = await pipeline.GetAsync(new RecordRef(entityKey, recordId), cancellationToken);
                values = read.IsSuccess ? read.Value?.Values : null;
            }

            bool labelReadable = values is not null && values[target!.LabelField] is not null;
            bool amountReadable = values is not null && target!.AmountField is { } amountField && values[amountField] is not null;
            if (!labelReadable)
            {
                detail = detail with
                {
                    Title = IsDerivedFromRecord(detail) ? detail.DefinitionName : detail.Title,
                    TargetLabel = null,
                    TargetRecordId = null,
                    TargetLink = null,
                };
            }

            if (!amountReadable)
            {
                detail = detail with { Amount = null, Currency = null };
            }

            details[i] = detail;
        }

        return details;
    }

    // Başlık boş bırakıldığında kayıt adı yazılır (ikisi de aynı uzunluk sınırıyla saklanır).
    private static bool IsDerivedFromRecord(ApprovalRequestDetail detail) =>
        string.Equals(detail.Title, detail.TargetLabel?.Trim(), StringComparison.Ordinal);

    private IQueryable<ApprovalRequest> WaitingForMe(TenantContext tenant, Me me)
    {
        List<Guid> users = me.Users;
        List<Guid> roles = me.Roles;
        return db.ApprovalRequests.AsNoTracking().Where(r => r.Status == ApprovalRequestStatus.Pending && r.RequesterId != tenant.UserId
            && db.ApprovalRequestSteps.Any(s => s.RequestId == r.Id && s.Status == ApprovalStepStatus.Active
                && ((s.ApproverUserId != null && s.ApproverUserId != r.RequesterId && users.Contains(s.ApproverUserId.Value))
                    || (s.ApproverRoleId != null && roles.Contains(s.ApproverRoleId.Value))
                    || (s.EscalatedAt != null && s.EscalationUserId != null && s.EscalationUserId != r.RequesterId && users.Contains(s.EscalationUserId.Value))
                    || (s.EscalatedAt != null && s.EscalationRoleId != null && roles.Contains(s.EscalationRoleId.Value)))));
    }

    private Task<List<ApprovalRequestStep>> StepsAsync(Guid requestId, CancellationToken cancellationToken) =>
        db.ApprovalRequestSteps.AsTracking().Where(s => s.RequestId == requestId).OrderBy(s => s.StepOrder).ThenBy(s => s.Id).ToListAsync(cancellationToken);

    private async Task<List<ApprovalRequestDetail>> DetailsAsync(
        TenantContext tenant, Me me, IReadOnlyList<ApprovalRequest> requests, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. requests.Select(r => r.Id)];
        List<ApprovalRequestStep> steps = await db.ApprovalRequestSteps.AsNoTracking().Where(s => ids.Contains(s.RequestId))
            .OrderBy(s => s.StepOrder).ThenBy(s => s.Id).ToListAsync(cancellationToken);
        HashSet<Guid> covered = await CoveredAsync(tenant, [.. steps.Where(s => s.Status == ApprovalStepStatus.Active)], cancellationToken);
        List<Guid> userIds = [.. steps.SelectMany(s => new[] { s.ApproverUserId, s.DecidedBy, s.OnBehalfOf, s.EscalationUserId }).OfType<Guid>().Concat(requests.Select(r => r.RequesterId)).Distinct()];
        List<Guid> roleIds = [.. steps.SelectMany(s => new[] { s.ApproverRoleId, s.EscalationRoleId }).OfType<Guid>().Distinct()];
        Dictionary<Guid, string> users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        Dictionary<Guid, string> roles = await db.Roles.AsNoTracking().Where(r => roleIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        bool manages = await currentAccess.HasPermissionAsync(CoreModule.Permissions.ManageApprovals, cancellationToken);
        IReadOnlySet<Guid>? reassignOwners = manages ? await ReassignOwnersAsync(cancellationToken) : null;

        return [.. requests.Select(request =>
        {
            List<ApprovalRequestStep> own = [.. steps.Where(s => s.RequestId == request.Id)];
            List<ApprovalStepDetail> details = [.. own.Select(s => new ApprovalStepDetail(
                s.Id, s.StepOrder, s.Name, s.ApproverUserId, s.ApproverRoleId,
                s.ApproverUserId is { } user ? users.GetValueOrDefault(user, "—") : s.ApproverRoleId is { } role ? roles.GetValueOrDefault(role, "—") : "—",
                s.Status, s.ActivatedAt, s.DueAt,
                s.Status == ApprovalStepStatus.Active && s.DueAt < now,
                s.Status == ApprovalStepStatus.Active && !IsCovered(s, covered),
                s.DecidedBy, s.DecidedBy is { } decider ? users.GetValueOrDefault(decider, "—") : null, s.DecidedAt, s.Comment,
                s.OnBehalfOf is { } principal ? users.GetValueOrDefault(principal, "—") : null,
                s.EscalationUserId is { } target ? users.GetValueOrDefault(target, "—") : s.EscalationRoleId is { } targetRole ? roles.GetValueOrDefault(targetRole, "—") : null,
                s.EscalatedAt is not null))];
            bool pending = request.Status == ApprovalRequestStatus.Pending;
            return new ApprovalRequestDetail(
                request.Id, request.DefinitionId, request.DefinitionName, request.DefinitionRevision, request.Title, request.Description,
                request.Amount, request.Currency, request.RequesterId, users.GetValueOrDefault(request.RequesterId, "—"), request.Status,
                request.SubmittedAt, request.CompletedAt, request.Version, details,
                pending && request.RequesterId != tenant.UserId && own.Any(s => s.Status == ApprovalStepStatus.Active && IsMine(s, Without(me, request.RequesterId))),
                pending && request.RequesterId == tenant.UserId,
                pending && manages && InReassignScope(reassignOwners, request.RequesterId),
                request.TargetEntityKey, request.TargetRecordId, request.TargetLabel, TargetLink(request));
        })];
    }

    // Adımı üstlenebilecek biri olan kişi ve rol kimlikleri: etkin üyeler (destek üyeliği sayılmaz, ADR-0028) ve etkin sahibi olan
    // roller (doğrudan, departman ya da ekip üzerinden).
    private async Task<HashSet<Guid>> CoveredAsync(TenantContext tenant, IReadOnlyList<ApprovalRequestStep> steps, CancellationToken cancellationToken)
    {
        List<Guid> users = [.. steps.SelectMany(s => new[] { s.ApproverUserId, s.EscalationUserId }).OfType<Guid>().Distinct()];
        List<Guid> roles = [.. steps.SelectMany(s => new[] { s.ApproverRoleId, s.EscalationRoleId }).OfType<Guid>().Distinct()];
        List<Guid> activeUsers = await ActiveUsersAsync(tenant, users, cancellationToken);
        ILookup<Guid, Guid> holders = await permissions.GetActiveRoleHolderUserIdsAsync(tenant.TenantId, roles, cancellationToken);
        return [.. activeUsers, .. holders.Select(h => h.Key)];
    }

    // Adım başına onaycı kullanıcılar (anahtar adım kimliği); bütün adımların kişi, rol ve vekâletleri tek turda okunur.
    private async Task<Dictionary<Guid, List<Guid>>> ApproversAsync(
        TenantContext tenant, IReadOnlyList<ApprovalRequestStep> steps, bool withDelegates, CancellationToken cancellationToken)
    {
        List<Guid> users = [.. steps.SelectMany(s => new[] { s.ApproverUserId, s.EscalatedAt is null ? null : s.EscalationUserId }).OfType<Guid>().Distinct()];
        List<Guid> roles = [.. steps.SelectMany(s => new[] { s.ApproverRoleId, s.EscalatedAt is null ? null : s.EscalationRoleId }).OfType<Guid>().Distinct()];
        HashSet<Guid> activeUsers = [.. await ActiveUsersAsync(tenant, users, cancellationToken)];
        ILookup<Guid, Guid> holders = await permissions.GetActiveRoleHolderUserIdsAsync(tenant.TenantId, roles, cancellationToken);

        List<Guid> principals = withDelegates ? [.. steps.Select(s => s.ApproverUserId).OfType<Guid>().Distinct()] : [];
        DateTimeOffset now = time.GetUtcNow();
        ILookup<Guid, Guid> delegates = (await db.ApprovalDelegations.AsNoTracking()
                .Where(d => principals.Contains(d.PrincipalUserId) && d.RevokedAt == null && d.StartsAt <= now && d.EndsAt > now)
                .Select(d => new { d.PrincipalUserId, d.DelegateUserId })
                .ToListAsync(cancellationToken))
            .ToLookup(d => d.PrincipalUserId, d => d.DelegateUserId);

        IEnumerable<Guid> Resolve(Guid? userId, Guid? roleId) =>
            userId is { } id ? (activeUsers.Contains(id) ? [id] : [])
            : roleId is { } role ? holders[role]
            : [];

        return steps.ToDictionary(s => s.Id, s =>
        {
            IEnumerable<Guid> approvers = Resolve(s.ApproverUserId, s.ApproverRoleId);
            if (s.EscalatedAt is not null)
            {
                approvers = approvers.Concat(Resolve(s.EscalationUserId, s.EscalationRoleId));
            }

            if (s.ApproverUserId is { } principal)
            {
                approvers = approvers.Concat(delegates[principal]);
            }

            return approvers.Distinct().ToList();
        });
    }

    private Task<List<Guid>> ActiveUsersAsync(TenantContext tenant, IReadOnlyList<Guid> userIds, CancellationToken cancellationToken) =>
        db.Memberships.AsNoTracking()
            .Where(m => m.TenantId == tenant.TenantId && m.Status == MembershipStatus.Active && userIds.Contains(m.UserId))
            .Select(m => m.UserId).ToListAsync(cancellationToken);

    private async Task<string> UserNameAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).SingleOrDefaultAsync(cancellationToken) ?? "—";

    private async Task<string> ApproverNameAsync(ApprovalRequestStep step, CancellationToken cancellationToken) =>
        step.ApproverUserId is { } userId
            ? await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).SingleOrDefaultAsync(cancellationToken) ?? "—"
            : await db.Roles.AsNoTracking().Where(r => r.Id == step.ApproverRoleId).Select(r => r.Name).SingleOrDefaultAsync(cancellationToken) ?? "—";

    // Tanımdaki kişi ve rol bu firmaya ait olmalı; başka tenant'ın kimliği yazılamaz.
    private async Task RequireApproversAsync(IReadOnlyList<ApprovalStepDefinition> steps, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        List<Guid> users = [.. (steps ?? []).SelectMany(s => new[] { s.ApproverUserId, s.EscalateToUserId }).OfType<Guid>().Distinct()];
        List<Guid> roles = [.. (steps ?? []).SelectMany(s => new[] { s.ApproverRoleId, s.EscalateToRoleId }).OfType<Guid>().Distinct()];
        int knownUsers = await db.Memberships.AsNoTracking()
            .CountAsync(m => m.TenantId == tenant.TenantId && m.Status == MembershipStatus.Active && users.Contains(m.UserId), cancellationToken);
        int knownRoles = await db.Roles.AsNoTracking().CountAsync(r => roles.Contains(r.Id), cancellationToken);
        if (knownUsers != users.Count || knownRoles != roles.Count)
        {
            throw new ApprovalException("Seçilen onaycı bu firmanın etkin üyesi ya da rolü değil.");
        }
    }

    private async Task NotifyActiveAsync(TenantContext tenant, ApprovalRequest request, IEnumerable<ApprovalRequestStep> steps, CancellationToken cancellationToken)
    {
        string? link = recipients.Link(CenterPath(request));
        HashSet<Guid> sent = [request.RequesterId];
        List<ApprovalRequestStep> active = [.. steps.Where(s => s.Status == ApprovalStepStatus.Active)];
        Dictionary<Guid, List<Guid>> approvers = await ApproversAsync(tenant, active, withDelegates: true, cancellationToken);
        foreach (ApprovalRequestStep step in active)
        {
            foreach (Guid userId in approvers[step.Id])
            {
                if (!sent.Add(userId))
                {
                    continue;
                }

                await inbox.PostAsync(new InboxMessage(
                    userId, "approval.waiting", $"{request.DefinitionName} sürecinde kararınız bekleniyor", CenterPath(request), $"approval:{step.Id}:waiting"), cancellationToken);
                if (await recipients.FindAsync(userId, cancellationToken) is { } person)
                {
                    await SendAsync(person, t => (t.Get("email.approval.waiting.subject", request.Title),
                        t.Get("email.approval.waiting.body-html", Encode(request.DefinitionName), Encode(request.Title), Encode(step.Name))), link, request, cancellationToken);
                }
            }
        }
    }

    private static string CenterPath(ApprovalRequest request) => $"onaylar?talep={request.Id}";

    private async Task NotifyRequesterAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        string outcome = request.Status == ApprovalRequestStatus.Approved ? "onaylandı" : "reddedildi";
        await inbox.PostAsync(new InboxMessage(
            request.RequesterId, "approval.result", $"{request.DefinitionName} talebiniz {outcome}", CenterPath(request), $"approval:{request.Id}:result"), cancellationToken);
        if (await recipients.FindAsync(request.RequesterId, cancellationToken) is { } person)
        {
            string result = request.Status == ApprovalRequestStatus.Approved ? "approved" : "rejected";
            await SendAsync(person, t => (t.Get($"email.approval.{result}.subject", request.Title), t.Get($"email.approval.{result}.body-html", Encode(request.Title))),
                recipients.Link($"onaylar?talep={request.Id}"), request, cancellationToken);
        }
    }

    // E-posta alıcının dilinde yazılır (ADR-0034 §6, dilim 18b); HTML'e giren kullanıcı girdisi çağıranda kodlanır.
    private async Task SendAsync(
        NotificationRecipient person, Func<LocalizedTexts, (string Subject, string Html)> content, string? link, ApprovalRequest request, CancellationToken cancellationToken)
    {
        LocalizedTexts t = await languages.ForUserAsync(person.UserId, cancellationToken);
        (string subject, string html) = content(t);
        string body = link is null ? $"<p>{html}</p>" : $"<p>{html}</p><p><a href=\"{Encode(link)}\">{Encode(t.Get("email.approval.open"))}</a></p>";
        emails.Enqueue(new EmailMessage(person.Email, subject, body) { ToName = person.DisplayName, Reference = $"core.approval:{request.Id}", Language = t.Language });
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private void Audit(
        TenantContext tenant, string entityKey, Guid recordId, AuditAction action, JsonObject? before, JsonObject? after, bool background = false,
        string? source = null)
    {
        JsonObject changes = RecordDiff.Compute(before, after);
        if (action == AuditAction.Updated && changes.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(
            tenant.TenantId, tenant.UserId, entityKey, recordId, action, changes,
            background ? ExecutionSource.BackgroundJob : ExecutionSource.Api, Activity.Current?.TraceId.ToString())
        {
            Subscription = background ? source ?? EscalationSource : null,
        });
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ApprovalConflictException("Kayıt başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_ApprovalDefinitions_TenantId_Name", StringComparison.Ordinal) == true)
        {
            throw new ApprovalException("Bu adla bir onay süreci zaten var.");
        }
    }
}
