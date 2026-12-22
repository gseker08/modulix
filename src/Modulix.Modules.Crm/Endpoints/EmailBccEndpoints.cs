using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Lifecycle;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// E-posta eşitleme (BCC) oturumlu uçları: <c>/api/crm/email-bcc</c>. Kullanıcı yalnız kendi adresini ve kendi eşleşmeyen iletilerini yönetir; ham
/// adres yalnız üretme ve yenileme yanıtında döner. Oturumsuz uç yoktur (iletiyi posta kutusu alıcısı işler).
/// </summary>
internal static class EmailBccEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        crm.MapGet("/email-bcc/address", async (IEmailBccAddresses addresses, CancellationToken ct) =>
            ToResult(await addresses.StatusAsync(ct))).WithTags("CRM").RequirePermission(CrmModule.Permissions.EmailBccUse);

        crm.MapPost("/email-bcc/address", async (HttpContext http, IEmailBccAddresses addresses, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return ToResult(await addresses.IssueAsync(ct));
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.EmailBccUse);

        crm.MapPost("/email-bcc/address/rotate", async (HttpContext http, IEmailBccAddresses addresses, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return ToResult(await addresses.RotateAsync(ct));
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.EmailBccUse);

        crm.MapDelete("/email-bcc/address", async (IEmailBccAddresses addresses, CancellationToken ct) =>
        {
            var result = await addresses.RevokeAsync(ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.EmailBccUse);

        crm.MapGet("/email-bcc/unmatched", async (IEmailBccInbox inbox, CancellationToken ct) =>
            ToResult(await inbox.UnmatchedAsync(ct))).WithTags("CRM").RequirePermission(CrmModule.Permissions.EmailBccUse);

        crm.MapPost("/email-bcc/unmatched/{id:guid}/assign", async (Guid id, EmailBccAssignRequest request, IEmailBccInbox inbox, CancellationToken ct) =>
        {
            var result = await inbox.AssignAsync(id, request, ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.EmailBccUse);

        crm.MapDelete("/email-bcc/unmatched/{id:guid}", async (Guid id, IEmailBccInbox inbox, CancellationToken ct) =>
        {
            var result = await inbox.DeleteAsync(id, ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.EmailBccUse);

        crm.MapGet("/email-bcc/status", async (IEmailBccAddresses addresses, CancellationToken ct) =>
            ToResult(await addresses.AdminStatusAsync(ct))).WithTags("CRM").RequirePermission(CrmModule.Permissions.EmailBccManage);
    }

    private static IResult ToResult<T>(RecordResult<T> result) =>
        result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
}
