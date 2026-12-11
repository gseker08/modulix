using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Core.Templates;
using Modulix.Shared.Templates;

namespace Modulix.Api.Templates;

/// <summary>
/// E-posta şablonu uç noktaları (ADR-0066): /api/templates. Okuma <c>core.templates.read</c> ister; kuruluş ve ekip şablonunu yazmak
/// <c>core.templates.manage</c> ister (kişisel şablonu sahibi okuma izniyle yönetir; bu ayrım <see cref="ITemplateAdministration"/>'da denetlenir).
/// Tenant oturumdan gelir; görünürlük sorgudadır, görünmeyen şablon 404 verir. Yazan uçlar denetim kaydına yazılır (gövde içeriksiz).
/// </summary>
public static class TemplateEndpoints
{
    public static IEndpointRouteBuilder MapTemplateEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/templates")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("Templates");

        group.MapGet("/", async (ITemplateAdministration admin, CancellationToken ct) =>
            Results.Ok((await admin.ListAsync(ct)).Select(ToDto).ToList()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapGet("/catalog", async (ITemplateAdministration admin, CancellationToken ct) =>
            Results.Ok(ToDto(await admin.CatalogAsync(ct))))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapGet("/{id:guid}", async (Guid id, ITemplateAdministration admin, CancellationToken ct) =>
            await admin.GetAsync(id, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound())
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        // Kapsama göre izin (kişisel: okuma, kuruluş/ekip: yönetim) serviste denetlenir.
        group.MapPost("/", (SaveTemplateRequest request, ITemplateAdministration admin, CancellationToken ct) => RunAsync(async () =>
        {
            TemplateView view = await admin.CreateAsync(ToInput(request), ct);
            return Results.Created($"/api/templates/{view.Id}", ToDto(view));
        }))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        group.MapPut("/{id:guid}", (Guid id, SaveTemplateRequest request, ITemplateAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.UpdateAsync(id, ToInput(request), request.Version, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        // Sürüm sorgu parametresidir; boşsa kuralda reddedilir (bağlama hatası izin denetiminden önce 400 vermesin).
        group.MapDelete("/{id:guid}", (Guid id, long? version, ITemplateAdministration admin, CancellationToken ct) => RunAsync(async () =>
            version is null
                ? throw new TemplateValidationException(TemplateMessages.DeleteVersionRequired)
                : await admin.DeleteAsync(id, version.Value, ct) ? Results.NoContent() : NotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        // Yazmayan POST: yolu /preview ile biter (salt okunur lisansta da çalışır).
        group.MapPost("/{id:guid}/preview", (Guid id, FillTemplateRequest? request, ITemplateAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.PreviewAsync(id, ToFill(request), ct) is { } filled ? Results.Ok(ToDto(filled)) : NotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        // E-posta kuyruğuna yazar (yazma sayılır); alıcı her zaman çağıranın kendi adresidir.
        group.MapPost("/{id:guid}/test-email", (Guid id, FillTemplateRequest? request, ITemplateAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.SendTestAsync(id, ToFill(request), ct) is { } filled ? Results.Ok(ToDto(filled)) : NotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        return app;
    }

    private static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (TemplateConflictException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status409Conflict, ex.Localized);
        }
        catch (TemplateForbiddenException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status403Forbidden, ex.Localized);
        }
        catch (TemplateRateLimitException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status429TooManyRequests, ex.Localized);
        }
        catch (TemplateValidationException ex)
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

    private static IResult NotFound() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, TemplateMessages.NotFound);

    private static TemplateFillRequest ToFill(FillTemplateRequest? request) => new(request?.Language, request?.RecordId);

    private static TemplateInput ToInput(SaveTemplateRequest request)
    {
        // Bilinmeyen kapsam ve durum, geçersiz sayı olarak servise gider ve doğrulamada reddedilir.
        TemplateScope scope = Enum.TryParse(request.Scope, ignoreCase: true, out TemplateScope parsedScope) && !int.TryParse(request.Scope, out _)
            ? parsedScope : (TemplateScope)0;
        TemplateStatus status = Enum.TryParse(request.Status, ignoreCase: true, out TemplateStatus parsedStatus) && !int.TryParse(request.Status, out _)
            ? parsedStatus : (TemplateStatus)0;
        return new TemplateInput(
            request.Name, request.EntityKey, request.UsageLabel, scope, request.TeamId, status,
            request.Texts?.Select(t => new TemplateTextInput(t.Language, t.Subject, t.BodyHtml)).ToList());
    }

    private static TemplateDto ToDto(TemplateView v) => new(
        v.Id, v.Name, v.EntityKey, v.UsageLabel, v.Scope.ToString(), v.TeamId, v.OwnerUserId, v.Status.ToString(), v.CreatedAt, v.UpdatedAt, v.Version,
        [.. v.Texts.Select(t => new TemplateTextDto(t.Language, t.Subject, t.BodyHtml))]);

    private static FilledTemplateDto ToDto(TemplateFillResult r) => new(r.Language, r.Subject, r.BodyHtml);

    private static TemplateCatalogDto ToDto(TemplateCatalogView c) => new(
        [.. c.Entities.Select(e => new TemplateEntityDto(e.EntityKey, e.DisplayName, e.ModuleKey, [.. e.Fields.Select(f => new TemplateFieldDto(f.Name, f.Label, f.Type))]))],
        c.SenderFields);
}
