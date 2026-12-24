using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Records;
using Modulix.Modules.Crm.Reporting;
using Modulix.Modules.Crm.Sequences;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Satış sırası uç noktaları (/api/crm/sequences, /sequence-steps, /sequence-enrollments). Tanım ve adım CRUD'u kayıt boru hattındandır
/// (okuma <c>crm.sequences.read</c>, yazma <c>crm.sequences.manage</c>). Bağlantılar salt okunurdur: bağlama (POST) ve çıkarma
/// (POST /{id}/remove) kayıt boru hattından geçer; kesin izin (müşteri adayı ya da fırsat yazma) ve veri kapsamı kayıt deposunda denetlenir.
/// </summary>
internal static class SalesSequenceEndpoints
{
    private static readonly string[] ReadPermissions = [CrmModule.Permissions.LeadsRead, CrmModule.Permissions.OpportunitiesRead];

    private static readonly string[] WritePermissions = [CrmModule.Permissions.LeadsUpdate, CrmModule.Permissions.OpportunitiesWrite];

    public static void Map(RouteGroupBuilder crm)
    {
        ResourceEndpoints.MapResource<SalesSequenceDto, SaveSalesSequenceRequest>(crm, "/api/crm", "sequences", CrmModule.Entities.SalesSequence,
            CrmModule.Permissions.SequencesRead, CrmModule.Permissions.SequencesManage);
        ResourceEndpoints.MapResource<SalesSequenceStepDto, SaveSalesSequenceStepRequest>(crm, "/api/crm", "sequence-steps", CrmModule.Entities.SalesSequenceStep,
            CrmModule.Permissions.SequencesRead, CrmModule.Permissions.SequencesManage);

        var enrollments = crm.MapGroup("/sequence-enrollments");
        enrollments.MapGet("", ListAsync).RequireAnyPermission(ReadPermissions);
        enrollments.MapGet("/{id:guid}", GetAsync).RequireAnyPermission(ReadPermissions).AuditsRecordView(CrmModule.Entities.SalesSequenceEnrollment);
        enrollments.MapPost("", EnrollAsync).RequireAnyPermission(WritePermissions).PermissionCheckedInService();
        enrollments.MapPost("/{id:guid}/remove", RemoveAsync).RequireAnyPermission(WritePermissions).PermissionCheckedInService();
        enrollments.MapGet("/{id:guid}/step", StepAsync).RequireAnyPermission(ReadPermissions);
        enrollments.MapPost("/{id:guid}/complete", CompleteAsync).RequireAnyPermission(WritePermissions).PermissionCheckedInService();
        enrollments.MapGet("/{id:guid}/email-draft", EmailDraftAsync).RequireAnyPermission(ReadPermissions);
        enrollments.MapPost("/{id:guid}/send-email", SendEmailAsync).RequireAnyPermission(WritePermissions).PermissionCheckedInService();
        enrollments.MapPost("/{id:guid}/skip", SkipAsync).RequireAnyPermission(WritePermissions).PermissionCheckedInService();
        enrollments.MapPost("/{id:guid}/snooze", SnoozeAsync).RequireAnyPermission(WritePermissions).PermissionCheckedInService();

        // İş listem: oturum kullanıcısının kendi kayıtlarının adımları; bölümler kendi okuma iznine bağlıdır (serviste).
        crm.MapGet("/my-work", MyWorkAsync).RequireAnyPermission(ReadPermissions);
    }

    private static async Task<IResult> ListAsync(int? page, int? pageSize, string? search, HttpRequest http, IRecordPipeline pipeline, CancellationToken ct)
    {
        var result = await pipeline.QueryAsync(
            new RecordQuery(CrmModule.Entities.SalesSequenceEnrollment, page ?? 1, pageSize ?? 50, search, RecordRequests.FiltersFrom(http)), ct);
        return result.IsSuccess
            ? Results.Ok(new PagedResult<SalesSequenceEnrollmentDto>(
                result.Value!.Items.Select(ResourceEndpoints.ToDto<SalesSequenceEnrollmentDto>).ToList(), result.Value.Page, result.Value.PageSize, result.Value.TotalCount))
            : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> GetAsync(Guid id, IRecordPipeline pipeline, CancellationToken ct)
    {
        var result = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.SalesSequenceEnrollment, id), ct);
        return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<SalesSequenceEnrollmentDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> EnrollAsync(EnrollSequenceRequest request, IRecordPipeline pipeline, CancellationToken ct)
    {
        var values = new JsonObject { ["sequenceId"] = request.SequenceId.ToString() };
        if (request.LeadId is { } leadId)
        {
            values["leadId"] = leadId.ToString();
        }

        if (request.OpportunityId is { } opportunityId)
        {
            values["opportunityId"] = opportunityId.ToString();
        }

        var result = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.SalesSequenceEnrollment, null, values), ct);
        return result.IsSuccess
            ? Results.Created($"/api/crm/sequence-enrollments/{result.Value!.Id}", ResourceEndpoints.ToDto<SalesSequenceEnrollmentDto>(result.Value))
            : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> RemoveAsync(
        Guid id, RemoveSequenceEnrollmentRequest? request, IRecordPipeline pipeline, SequenceWorkflowGate gate, CancellationToken ct)
    {
        // Kapı yalnızca bu çağrıda açılır: bağlantı durumu genel uçlardan yazılamaz; çıkarma yine kayıt boru hattından (izin, kapsam, denetim) geçer.
        using var open = gate.Open();
        var values = new JsonObject { ["status"] = "Removed" };
        var result = await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.SalesSequenceEnrollment, id, values, request?.Version), ct);
        return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<SalesSequenceEnrollmentDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> StepAsync(Guid id, IMyWork myWork, CancellationToken ct)
    {
        var result = await myWork.SummaryAsync(id, ct);
        return result.IsSuccess ? Results.Ok(ToDto(result.Value!)) : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> MyWorkAsync(IMyWork myWork, CancellationToken ct)
    {
        var result = await myWork.BuildAsync(ct);
        if (!result.IsSuccess)
        {
            return RecordProblems.ToProblem(result.Error!);
        }

        MyWorkResult work = result.Value!;
        return Results.Ok(new MyWorkDto(
            work.Today, work.LeadsAvailable, work.OpportunitiesAvailable,
            [.. work.Overdue.Select(ToDto)], [.. work.DueToday.Select(ToDto)], [.. work.Tomorrow.Select(ToDto)], [.. work.Later.Select(ToDto)]));
    }

    private static async Task<IResult> CompleteAsync(Guid id, CompleteSequenceStepRequest request, ISequenceWorkflow workflow, CancellationToken ct) =>
        ToResult(await workflow.CompleteAsync(id, request.Outcome, request.Notes, request.Version, ct));

    private static async Task<IResult> EmailDraftAsync(Guid id, ISequenceWorkflow workflow, CancellationToken ct)
    {
        var result = await workflow.EmailDraftAsync(id, ct);
        return result.IsSuccess
            ? Results.Ok(new SequenceEmailDraftDto(
                result.Value!.TemplateId, result.Value.RecordId, result.Value.RecipientEmail, result.Value.RecipientName,
                result.Value.ConsentCode, result.Value.ConsentBlocked, result.Value.LinkAvailable))
            : RecordProblems.ToProblem(result.Error!);
    }

    private static async Task<IResult> SendEmailAsync(Guid id, SendSequenceEmailRequest request, ISequenceWorkflow workflow, CancellationToken ct) =>
        ToResult(await workflow.SendEmailAsync(
            id, new SequenceEmailContent(request.Subject, request.BodyHtml, request.Language, request.AttachmentIds), request.Version, ct));

    private static async Task<IResult> SkipAsync(Guid id, SkipSequenceStepRequest request, ISequenceWorkflow workflow, CancellationToken ct) =>
        ToResult(await workflow.SkipAsync(id, request.Reason, request.Version, ct));

    private static async Task<IResult> SnoozeAsync(Guid id, SnoozeSequenceRequest request, ISequenceWorkflow workflow, CancellationToken ct)
    {
        var result = await workflow.SnoozeAsync(id, request.Days, request.Version, ct);
        return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<SalesSequenceEnrollmentDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
    }

    private static IResult ToResult(RecordResult<SequenceAdvance> result) => result.IsSuccess
        ? Results.Ok(new SequenceAdvanceDto(ResourceEndpoints.ToDto<SalesSequenceEnrollmentDto>(result.Value!.Enrollment), result.Value.Activity?.Id, result.Value.EmailQueued))
        : RecordProblems.ToProblem(result.Error!);

    private static SequenceStepSummaryDto ToDto(MyWorkStep step) =>
        new(step.Position, step.Total, step.Kind, step.Title, step.Instructions, step.RequireOutcome, step.EmailTemplateId);

    private static MyWorkItemDto ToDto(MyWorkItem item) =>
        new(item.EnrollmentId, item.Version, item.SequenceName, item.TargetType, item.TargetId, item.TargetName, ToDto(item.Step), item.DueOn);

    private static SequenceEnrollmentSummaryDto ToDto(EnrollmentStepSummary summary) =>
        new(summary.EnrollmentId, summary.Version, summary.Status, summary.SequenceName, summary.DueOn, summary.Step is { } step ? ToDto(step) : null);
}
