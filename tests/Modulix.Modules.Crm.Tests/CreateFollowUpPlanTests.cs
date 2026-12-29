using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Automation;
using Modulix.Modules.Crm.Contracts.Activities;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Yapay zekâ önerisinin kullandığı plan (ADR-0047 dilim 4): izin listesi, alan alan dry-run, atama izni ve bağ uyarısı.</summary>
public class CreateFollowUpPlanTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Caller = Guid.NewGuid();
    private static readonly AutomationCallContext Agent = new(AutomationCallerKind.Agent, Caller);

    private sealed class FixedClock : ITenantClock
    {
        public Task<TenantDay> GetAsync(CancellationToken cancellationToken) => Task.FromResult(new TenantDay(Now, TimeZoneInfo.Utc));
    }

    private sealed class Access(params string[] permissions) : ICurrentAccess
    {
        public Task<bool> IsModuleEnabledAsync(string moduleKey, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken) =>
            Task.FromResult(permissions.Contains(permission));

        public Task<IReadOnlySet<string>> GetPermissionsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<string>>(permissions.ToHashSet());

        public Task<RecordScope> GetScopeAsync(CancellationToken cancellationToken) => Task.FromResult(RecordScope.All);
    }

    /// <summary>Sahibi verilen hedef kaydı döner; aktivite oluşturur, bağı isteğe göre reddeder. Başka hiçbir çağrı beklenmez.</summary>
    private sealed class Pipeline(Guid? owner, bool failLink = false) : IRecordPipeline
    {
        public List<string> Created { get; } = [];

        public Task<RecordResult<RecordData>> GetAsync(RecordRef record, CancellationToken cancellationToken) =>
            Task.FromResult(RecordResult<RecordData>.Ok(new RecordData(record.EntityKey, record.Id, 1, new JsonObject { ["ownerId"] = owner?.ToString() })));

        public Task<RecordResult<RecordData>> CreateAsync(RecordCommand command, CancellationToken cancellationToken)
        {
            Created.Add(command.EntityKey);
            return Task.FromResult(failLink && command.EntityKey == CrmModule.Entities.ActivityLink
                ? RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, "Bağ kurulamadı.")
                : RecordResult<RecordData>.Ok(new RecordData(command.EntityKey, Guid.NewGuid(), 1, [])));
        }

        public Task<RecordResult<RecordData>> UpdateAsync(RecordCommand command, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RecordResult<bool>> DeleteAsync(RecordRef record, long? expectedVersion, CancellationToken cancellationToken, ExecutionSource source) =>
            throw new NotSupportedException();

        public Task<RecordResult<RecordPage>> QueryAsync(RecordQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RecordResult<MergePreview>> PreviewMergeAsync(string entityKey, MergeRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<RecordResult<MergeResult>> MergeAsync(string entityKey, MergeRequest request, CancellationToken cancellationToken, ExecutionSource source) =>
            throw new NotSupportedException();

        public Task<RecordResult<MergeLink>> ResolveMergedAsync(RecordRef record, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RecordResult<T>> RunAtomicAsync<T>(Func<CancellationToken, Task<RecordResult<T>>> action, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static CreateFollowUpAction Action(Pipeline pipeline, params string[] permissions) =>
        new(new CrmFollowUpActivities(pipeline, null!, null!, null!), pipeline, new FixedClock(), new Access(permissions));

    private static AutomationActionRequest Request(bool dryRun) => new(
        CrmAutomation.FollowUpAction, new JsonObject { ["subject"] = "Ara", ["description"] = "Fiyat sor", ["dueInDays"] = 2 },
        new RecordRef(CrmModule.Entities.Lead, Guid.NewGuid()), string.Empty, dryRun);

    [Fact]
    public void Only_the_follow_up_action_allows_an_ai_proposal()
    {
        var allowed = CrmAutomation.Capabilities.Actions.Where(a => a.Definition.AllowsAiProposal).Select(a => a.Definition).ToList();

        var definition = Assert.Single(allowed);
        Assert.Equal(CrmAutomation.FollowUpAction, definition.Key);
        Assert.Equal(["subject", "description", "dueInDays"], definition.AiProposalParameters);
        Assert.Equal([CrmModule.Entities.Lead, CrmModule.Entities.Opportunity], definition.AiProposalTargets);
    }

    [Fact]
    public async Task Dry_run_returns_every_field_and_assigns_an_unowned_record_to_the_caller_without_writing()
    {
        var pipeline = new Pipeline(owner: null);

        var result = await Action(pipeline).ExecuteAsync(Request(dryRun: true), Agent, CancellationToken.None);

        Assert.Equal(AutomationActionStatus.Planned, result.Status);
        var changes = result.Changes.ToDictionary(c => c.Field, c => c.After);
        Assert.Equal("Ara", changes["subject"]);
        Assert.Equal("Fiyat sor", changes["description"]);
        Assert.Equal("2026-11-07", changes["dueDate"]);
        Assert.Equal(Caller.ToString(), changes["assigneeId"]);
        Assert.StartsWith(CrmModule.Entities.Lead + ":", changes["link"]);
        Assert.Empty(pipeline.Created);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Assigning_another_user_needs_the_assign_permission_in_dry_run_and_write(bool dryRun)
    {
        var pipeline = new Pipeline(owner: Guid.NewGuid());

        var result = await Action(pipeline).ExecuteAsync(Request(dryRun), Agent, CancellationToken.None);

        Assert.Equal(AutomationActionStatus.Failed, result.Status);
        Assert.Contains("atama", result.Summary);
        Assert.Empty(pipeline.Created);
    }

    [Fact]
    public async Task An_unlinked_activity_is_reported_with_a_warning()
    {
        var pipeline = new Pipeline(owner: Guid.NewGuid(), failLink: true);

        var result = await Action(pipeline, CrmModule.Permissions.ActivitiesAssign).ExecuteAsync(
            Request(dryRun: false) with { IdempotencyKey = string.Empty }, Agent, CancellationToken.None);

        Assert.Equal(AutomationActionStatus.Succeeded, result.Status);
        Assert.NotNull(result.Warning);
        Assert.Equal([CrmModule.Entities.Activity, CrmModule.Entities.ActivityLink], pipeline.Created);
    }
}
