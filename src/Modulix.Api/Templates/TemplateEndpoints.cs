using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;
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

        MapSignatures(group);
        DocumentTemplateEndpoints.Map(group);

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

        // Listeden tek adımlı durum ve sahip değişikliği; kapsama göre izin serviste denetlenir.
        group.MapPost("/{id:guid}/activate", (Guid id, SetTemplateStatusRequest? request, ITemplateAdministration admin, CancellationToken ct) =>
            SetStatusAsync(id, TemplateStatus.Active, request, admin, ct))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        group.MapPost("/{id:guid}/deactivate", (Guid id, SetTemplateStatusRequest? request, ITemplateAdministration admin, CancellationToken ct) =>
            SetStatusAsync(id, TemplateStatus.Draft, request, admin, ct))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        // Kişisel şablonu devreden artık göremediği için yanıt 204'tür.
        group.MapPut("/{id:guid}/owner", (Guid id, ChangeTemplateOwnerRequest request, ITemplateAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.ChangeOwnerAsync(id, request.OwnerUserId, request.Version, ct) is { } result
                ? result.View is { } view ? Results.Ok(ToDto(view)) : Results.NoContent()
                : NotFound()))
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

        MapAttachments(group);
        return app;
    }

    // Ek dosyalar: yazma kuralı (kapsama göre) ve görünürlük serviste denetlenir.
    private static void MapAttachments(RouteGroupBuilder group)
    {
        group.MapPost("/{id:guid}/attachments", (Guid id, HttpRequest request, ITemplateAdministration admin, CancellationToken ct) => RunAsync(async () =>
        {
            if (request.ContentLength > EmailTemplateAttachment.MaxTotalBytes + 64 * 1024)
            {
                throw new TemplateValidationException(
                    TemplateMessages.AttachmentsTooLarge((int)(EmailTemplateAttachment.MaxTotalBytes / (1024 * 1024))), "file");
            }

            if (!request.HasFormContentType)
            {
                return LocalizedProblems.Problem(StatusCodes.Status415UnsupportedMediaType, HostMessages.Files.MultipartRequired);
            }

            var form = await request.ReadFormAsync(ct);
            if (form.Files.GetFile("file") is not { } file)
            {
                throw new TemplateValidationException(ServerMessages.File.Empty, "file");
            }

            if (!long.TryParse(form["version"], out long version))
            {
                throw new TemplateValidationException(TemplateMessages.AttachmentVersionRequired, "version");
            }

            if (file.Length > EmailTemplateAttachment.MaxTotalBytes)
            {
                throw new TemplateValidationException(
                    TemplateMessages.AttachmentsTooLarge((int)(EmailTemplateAttachment.MaxTotalBytes / (1024 * 1024))), "file");
            }

            using MemoryStream buffer = new();
            await file.CopyToAsync(buffer, ct);
            return await admin.AddAttachmentAsync(id, file.FileName, buffer.ToArray(), version, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound();
        }))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService()
            .DisableAntiforgery();

        group.MapGet("/{id:guid}/attachments/{attachmentId:guid}", async (
            Guid id, Guid attachmentId, HttpContext http, ITemplateAdministration admin, CancellationToken ct) =>
        {
            if (await admin.OpenAttachmentAsync(id, attachmentId, ct) is not { } attachment)
            {
                return LocalizedProblems.Problem(StatusCodes.Status404NotFound, TemplateMessages.AttachmentNotFound);
            }

            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";

            // Dosya adı verildiği için Content-Disposition her zaman attachment olur.
            return Results.File(attachment.Content, attachment.ContentType, attachment.FileName);
        })
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapDelete("/{id:guid}/attachments/{attachmentId:guid}", (
            Guid id, Guid attachmentId, long? version, ITemplateAdministration admin, CancellationToken ct) => RunAsync(async () =>
                version is null
                    ? throw new TemplateValidationException(TemplateMessages.AttachmentVersionRequired, "version")
                    : await admin.DeleteAttachmentAsync(id, attachmentId, version.Value, ct) is { } view
                        ? Results.Ok(ToDto(view))
                        : LocalizedProblems.Problem(StatusCodes.Status404NotFound, TemplateMessages.AttachmentNotFound)))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();
    }

    /// <summary>
    /// İmzalar (ADR-0066 d1b): /api/templates/signatures. Kuruluş imzasını okumak <c>core.templates.read</c>, yazmak <c>core.signatures.manage</c> ister.
    /// Kendi imzalarım (/signatures/mine) <c>core.templates.read</c> ile birlikte etkin üyelik ve firma ayarı ister (ikisi serviste denetlenir); başkasının imzası 404 verir.
    /// </summary>
    private static void MapSignatures(RouteGroupBuilder group)
    {
        // Kuruluş imzasının henüz tanımlanmamış olması olağan durumdur: hata (404) değil, gövdesiz 204 döner.
        group.MapGet("/signatures/organization", async (ISignatureAdministration admin, CancellationToken ct) =>
            await admin.GetOrganizationAsync(ct) is { } view ? Results.Ok(ToDto(view)) : Results.NoContent())
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapPut("/signatures/organization", (SaveSignatureRequest request, ISignatureAdministration admin, CancellationToken ct) => RunAsync(async () =>
            Results.Ok(ToDto(await admin.SaveOrganizationAsync(new SignatureInput(request.Name, request.BodyHtml), request.Version, ct)))))
            .RequirePermission(CoreModule.Permissions.ManageSignatures);

        group.MapDelete("/signatures/organization", (long? version, ISignatureAdministration admin, CancellationToken ct) => RunAsync(async () =>
            version is null
                ? throw new TemplateValidationException(SignatureMessages.DeleteVersionRequired)
                : await admin.DeleteOrganizationAsync(version.Value, ct) ? Results.NoContent() : SignatureNotFound()))
            .RequirePermission(CoreModule.Permissions.ManageSignatures);

        group.MapGet("/signatures/mine", async (ISignatureAdministration admin, CancellationToken ct) =>
            Results.Ok((await admin.ListMineAsync(ct)).Select(ToDto).ToList()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapPost("/signatures/mine", (SaveSignatureRequest request, ISignatureAdministration admin, CancellationToken ct) => RunAsync(async () =>
        {
            SignatureView view = await admin.CreateMineAsync(new SignatureInput(request.Name, request.BodyHtml, request.IsDefault), ct);
            return Results.Created($"/api/templates/signatures/mine/{view.Id}", ToDto(view));
        }))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapPut("/signatures/mine/{id:guid}", (Guid id, SaveSignatureRequest request, ISignatureAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.UpdateMineAsync(id, new SignatureInput(request.Name, request.BodyHtml, request.IsDefault), request.Version, ct) is { } view
                ? Results.Ok(ToDto(view)) : SignatureNotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapDelete("/signatures/mine/{id:guid}", (Guid id, long? version, ISignatureAdministration admin, CancellationToken ct) => RunAsync(async () =>
            version is null
                ? throw new TemplateValidationException(SignatureMessages.DeleteVersionRequired)
                : await admin.DeleteMineAsync(id, version.Value, ct) ? Results.NoContent() : SignatureNotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapPut("/signatures/mine/{id:guid}/default", (Guid id, ISignatureAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.SetDefaultAsync(id, ct) is { } view ? Results.Ok(ToDto(view)) : SignatureNotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);
    }

    private static Task<IResult> SetStatusAsync(
        Guid id, TemplateStatus status, SetTemplateStatusRequest? request, ITemplateAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.SetStatusAsync(id, status, request?.Version ?? 0, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound());

    private static IResult SignatureNotFound() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, SignatureMessages.NotFound);

    private static SignatureDto ToDto(SignatureView v) =>
        new(v.Id, v.Kind.ToString(), v.OwnerUserId, v.Name, v.BodyHtml, v.IsDefault, v.CreatedAt, v.UpdatedAt, v.Version);

    internal static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (TemplateConflictException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status409Conflict, ex.Localized);
        }
        catch (TemplateNotFoundException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status404NotFound, ex.Localized);
        }
        catch (TemplateForbiddenException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status403Forbidden, ex.Localized);
        }
        catch (TemplateRateLimitException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status429TooManyRequests, ex.Localized);
        }
        catch (DocumentRendererBusyException)
        {
            return LocalizedProblems.Problem(StatusCodes.Status503ServiceUnavailable, TemplateMessages.DocumentRendererBusy);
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

    private static TemplateFillRequest ToFill(FillTemplateRequest? request) => new(
        request?.Language, request?.RecordId, request?.SignatureId, request?.WithoutSignature ?? false);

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
        [.. v.Texts.Select(t => new TemplateTextDto(t.Language, t.Subject, t.BodyHtml))],
        [.. v.Attachments.Select(a => new TemplateAttachmentDto(a.Id, a.FileName, a.ContentType, a.SizeBytes, a.CreatedAt))]);

    private static FilledTemplateDto ToDto(TemplateFillResult r) => new(r.Language, r.Subject, r.BodyHtml, HtmlText.FromHtml(r.BodyHtml));

    private static TemplateCatalogDto ToDto(TemplateCatalogView c) => new(
        [.. c.Entities.Select(e => new TemplateEntityDto(e.EntityKey, e.DisplayName, e.ModuleKey, [.. e.Fields.Select(f => new TemplateFieldDto(f.Name, f.Label, f.Type))]))],
        c.SenderFields);
}
