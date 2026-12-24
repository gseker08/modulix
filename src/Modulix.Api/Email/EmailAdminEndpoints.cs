using System.Globalization;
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

        // Gelen posta kutuları (IMAP). Sabit "targets" yolu {id:guid} ile çakışmaz.
        group.MapGet("/mailboxes", async (IInboundMailboxAdministration admin, CancellationToken ct) =>
            Results.Ok((await admin.ListAsync(ct)).Select(ToDto).ToList()))
            .RequirePermission(CoreModule.Permissions.ReadEmail);

        group.MapGet("/mailboxes/targets", async (IInboundMailboxAdministration admin, ILocalizer localizer, CancellationToken ct) =>
            Results.Ok(await TargetsAsync(admin, localizer, ct)))
            .RequirePermission(CoreModule.Permissions.ReadEmail);

        group.MapGet("/mailboxes/{id:guid}", async (Guid id, IInboundMailboxAdministration admin, CancellationToken ct) =>
            await admin.GetAsync(id, ct) is { } view ? Results.Ok(ToDto(view)) : MailboxNotFound())
            .RequirePermission(CoreModule.Permissions.ReadEmail);

        group.MapPost("/mailboxes", (SaveInboundMailboxRequest request, IInboundMailboxAdministration admin, CancellationToken ct) => RunAsync(async () =>
        {
            InboundMailboxView view = await admin.CreateAsync(ToInput(request), ct);
            return Results.Created($"/api/email/mailboxes/{view.Id}", ToDto(view));
        }))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapPut("/mailboxes/{id:guid}", (Guid id, SaveInboundMailboxRequest request, IInboundMailboxAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.UpdateAsync(id, ToInput(request), request.Version, ct) is { } view ? Results.Ok(ToDto(view)) : MailboxNotFound()))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapDelete("/mailboxes/{id:guid}", (Guid id, IInboundMailboxAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.DeleteAsync(id, ct) ? Results.NoContent() : MailboxNotFound()))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapPost("/mailboxes/{id:guid}/test", (Guid id, IInboundMailboxAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.TestAsync(id, ct) is { } result ? Results.Ok(new InboundMailboxTestResultDto(result.Ok, result.Error)) : MailboxNotFound()))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapPost("/mailboxes/{id:guid}/enable", (Guid id, VersionRequest request, IInboundMailboxAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.EnableAsync(id, request.Version, ct) is { } view ? Results.Ok(ToDto(view)) : MailboxNotFound()))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        group.MapPost("/mailboxes/{id:guid}/disable", (Guid id, VersionRequest request, IInboundMailboxAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.DisableAsync(id, request.Version, ct) is { } view ? Results.Ok(ToDto(view)) : MailboxNotFound()))
            .RequirePermission(CoreModule.Permissions.ManageEmail);

        return app;
    }

    /// <summary>Hedef seçicisi: adlar isteğin dilinde ve o dile göre sıralı.</summary>
    private static async Task<List<InboundMailboxTargetDto>> TargetsAsync(
        IInboundMailboxAdministration admin, ILocalizer localizer, CancellationToken ct)
    {
        var targets = new List<InboundMailboxTargetDto>();
        foreach (InboundMailboxTargetView target in await admin.TargetsAsync(ct))
        {
            string label = HostMessages.MailTargets.ByTargetKey.TryGetValue(target.Key, out ServerMessage? name)
                ? await localizer.TextAsync(name, ct)
                : target.Label;
            targets.Add(new InboundMailboxTargetDto(target.Key, label));
        }

        var comparer = StringComparer.Create(CultureInfo.GetCultureInfo(await localizer.GetLanguageAsync(ct)), ignoreCase: false);
        return [.. targets.OrderBy(t => t.Label, comparer)];
    }

    private static IResult MailboxNotFound() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, EmailAdminMessages.MailboxNotFound);

    private static InboundMailboxInput ToInput(SaveInboundMailboxRequest r) => new(
        r.Name, r.Address, r.ImapHost, r.ImapPort, r.Security, r.UserName, r.Password, r.TargetKey, r.TargetOptions, r.ResponsibleMembershipId);

    private static InboundMailboxDto ToDto(InboundMailboxView v) => new(
        v.Id, v.Name, v.Address, v.ImapHost, v.ImapPort, v.Security, v.UserName, v.HasPassword, v.TargetKey, v.TargetOptions, v.ResponsibleMembershipId,
        v.State, v.TestedAt, v.TestOk, v.NeedsTest, v.ConsecutiveFailures, v.LastSyncAt, v.LastErrorKind, v.ProcessedCount, v.SkippedCount, v.Version,
        v.CreatedAt, v.UpdatedAt);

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
