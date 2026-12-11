using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Email;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Shared.Email;
using Modulix.Shared.Records;

namespace Modulix.Api.Email;

/// <summary>
/// Firma e-posta yönetimi uç noktaları (ADR-0067 d1): /api/email. Okuma <c>core.email.read</c>, yazma <c>core.email.manage</c> ister.
/// Tenant oturumdan gelir; liste ve özet yalnızca o firmanın gönderimlerini kapsar, gövde hiçbir yanıtta yoktur.
/// </summary>
public static class EmailAdminEndpoints
{
    public static IEndpointRouteBuilder MapEmailAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/email")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("Email");

        group.MapGet("/settings", async (ITenantEmailAdministration admin, CancellationToken ct) =>
            Results.Ok(ToDto(await admin.GetSettingsAsync(ct))))
            .RequirePermission(CoreModule.Permissions.ReadEmail);

        group.MapPut("/settings", (SaveEmailSettingsRequest request, ITenantEmailAdministration admin, CancellationToken ct) => RunAsync(async () =>
            Results.Ok(ToDto(await admin.SaveSettingsAsync(request.FromName, request.ReplyTo, request.Version, ct)))))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapGet("/messages", async (
            string? view, string? search, string? sort, int? page, int? pageSize, ITenantEmailAdministration admin, CancellationToken ct) =>
        {
            EmailMessagePage result = await admin.ListAsync(view, search, sort, page ?? 1, pageSize ?? EmailAdminRules.DefaultPageSize, ct);
            return Results.Ok(new PagedResult<EmailMessageDto>([.. result.Items.Select(ToDto)], result.Page, result.PageSize, result.TotalCount));
        })
            .RequirePermission(CoreModule.Permissions.ReadEmail);

        group.MapGet("/summary", async (ITenantEmailAdministration admin, CancellationToken ct) =>
        {
            EmailSummaryView summary = await admin.SummaryAsync(ct);
            return Results.Ok(new EmailSummaryDto(summary.SentLast24Hours, summary.Pending, summary.Failed));
        })
            .RequirePermission(CoreModule.Permissions.ReadEmail);

        group.MapPost("/messages/{id:guid}/retry", (Guid id, ITenantEmailAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.RetryAsync(id, ct) is { } view
                ? Results.Ok(ToDto(view))
                : LocalizedProblems.Problem(StatusCodes.Status404NotFound, EmailAdminMessages.NotFound)))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapGet("/smtp", async (ITenantEmailAdministration admin, CancellationToken ct) =>
            Results.Ok(ToDto(await admin.GetSmtpAsync(ct))))
            .RequirePermission(CoreModule.Permissions.ReadEmail);

        group.MapPut("/smtp", (SaveSmtpRequest request, ITenantEmailAdministration admin, CancellationToken ct) => RunAsync(async () =>
            Results.Ok(ToDto(await admin.SaveSmtpAsync(
                new SmtpSettingsInput(request.Host, request.Port, request.Security, request.FromAddress, request.UserName, request.Password, request.ClearPassword),
                request.Version, ct)))))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapPost("/smtp/test", (TestSmtpRequest request, ITenantEmailAdministration admin, CancellationToken ct) => RunAsync(async () =>
        {
            SmtpTestResult result = await admin.TestSmtpAsync(
                new SmtpSettingsInput(request.Host, request.Port, request.Security, request.FromAddress, request.UserName, request.Password, request.ClearPassword), ct);
            return Results.Ok(new SmtpTestResultDto(result.Ok, result.SentTo, result.Error, result.SavedMatches));
        }))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapPost("/smtp/enable", (VersionRequest request, ITenantEmailAdministration admin, CancellationToken ct) => RunAsync(async () =>
            Results.Ok(ToDto(await admin.EnableSmtpAsync(request.Version, ct)))))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapPost("/smtp/disable", (VersionRequest request, ITenantEmailAdministration admin, CancellationToken ct) => RunAsync(async () =>
            Results.Ok(ToDto(await admin.DisableSmtpAsync(request.Version, ct)))))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        return app;
    }

    private static SmtpSettingsDto ToDto(SmtpSettingsView v) => new(
        v.Host, v.Port, v.Security, v.FromAddress, v.UserName, v.HasPassword, v.Enabled, v.State, v.TestedAt, v.TestOk, v.NeedsTest, v.ConsecutiveFailures, v.Version);

    private static EmailSettingsDto ToDto(EmailSettingsView v) => new(v.FromName, v.ReplyTo, v.Version, v.UpdatedAt);

    private static EmailMessageDto ToDto(EmailMessageView v) => new(
        v.Id, v.ToAddress, v.ToName, v.Subject, v.Status, v.AttemptCount, v.ManualRetryCount, v.LastError, v.CreatedAt, v.SentAt, v.Reference, v.CanRetry);

    private static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (EmailAdminConflictException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status409Conflict, ex.Localized);
        }
        catch (EmailRateLimitException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status429TooManyRequests, ex.Localized);
        }
        catch (EmailAdminForbiddenException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status403Forbidden, ex.Localized);
        }
        catch (EmailAdminValidationException ex)
        {
            return new RuleProblem(ex.Localized, ex.Field);
        }
    }

    /// <summary>400 yanıtı: başlık, <c>message</c> ve alan hatası isteğin dilinde aynı metindir.</summary>
    private sealed class RuleProblem(ServerMessage message, string? field) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ILocalizer localizer = httpContext.RequestServices.GetRequiredService<ILocalizer>();
            string text = await localizer.TextAsync(message, httpContext.RequestAborted);
            await Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest, title: text,
                    extensions: new Dictionary<string, object?>
                    {
                        ["message"] = text,
                        ["field"] = field,
                        ["errors"] = field is null ? null : new Dictionary<string, string[]> { [field] = [text] },
                    })
                .ExecuteAsync(httpContext);
        }
    }
}
