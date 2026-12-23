using Modulix.Core.Contracts.Localization;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;
using Modulix.Shared.Templates;

namespace Modulix.Api.Templates;

/// <summary>
/// Belge şablonu uç noktaları (ADR-0066 dilim d4): /api/templates/documents. Okuma <c>core.templates.read</c> ister; kuruluş ve ekip şablonunu
/// yazmak <c>core.templates.manage</c> ister (serviste denetlenir). Görünmeyen şablon 404 verir.
/// </summary>
internal static class DocumentTemplateEndpoints
{
    public static void Map(RouteGroupBuilder templates)
    {
        RouteGroupBuilder group = templates.MapGroup("/documents");

        group.MapGet("/", async (IDocumentTemplateAdministration admin, CancellationToken ct) =>
            Results.Ok((await admin.ListAsync(ct)).Select(ToDto).ToList()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapGet("/catalog", async (IDocumentTemplateAdministration admin, CancellationToken ct) =>
            Results.Ok(ToDto(await admin.CatalogAsync(ct))))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapGet("/{id:guid}", async (Guid id, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            await admin.GetAsync(id, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound())
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapGet("/{id:guid}/sample-pdf", (Guid id, string? language, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            TemplateEndpoints.RunAsync(async () =>
                await admin.RenderSampleAsync(id, language, ct) is { } file
                    ? Results.File(file.Content, "application/pdf", file.FileName)
                    : NotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates);

        group.MapGet("/available", (string? entityKey, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            TemplateEndpoints.RunAsync(async () => Results.Ok((await admin.AvailableAsync(entityKey, ct))
                .Select(t => new DocumentTemplateChoiceDto(t.Id, t.Name, t.DocumentKind, t.Languages)).ToList())))
            .RequirePermission(CoreModule.Permissions.GenerateDocuments);

        group.MapPost("/{id:guid}/generate/preview", (Guid id, GenerateDocumentRequest request, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            TemplateEndpoints.RunAsync(async () =>
                await admin.PreviewGenerationAsync(id, ToInput(request), ct) is { } preview
                    ? Results.Ok(new DocumentPreviewDto(preview.Language, preview.FileName, preview.BodyHtml, preview.HeaderText, preview.FooterText))
                    : NotFound()))
            .RequirePermission(CoreModule.Permissions.GenerateDocuments);

        group.MapPost("/{id:guid}/generate", (
            Guid id, GenerateDocumentRequest request, IDocumentTemplateAdministration admin, HttpContext http, CancellationToken ct) =>
            TemplateEndpoints.RunAsync(async () =>
            {
                if (await admin.GenerateAsync(id, ToInput(request), ct) is not { } result)
                {
                    return NotFound();
                }

                if (result.Error is { } error)
                {
                    return RecordProblems.ToProblem(error);
                }

                http.Response.Headers.ContentLanguage = result.Language;
                return Results.File(result.File!.Content, "application/pdf", result.File.FileName);
            }))
            .RequirePermission(CoreModule.Permissions.GenerateDocuments);

        group.MapPost("/", (SaveDocumentTemplateRequest request, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            TemplateEndpoints.RunAsync(async () =>
            {
                DocumentTemplateView view = await admin.CreateAsync(ToInput(request), ct);
                return Created(view);
            }))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        group.MapPut("/{id:guid}", (Guid id, SaveDocumentTemplateRequest request, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            TemplateEndpoints.RunAsync(async () =>
                await admin.UpdateAsync(id, ToInput(request), request.Version, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        // Sürüm sorgu parametresidir; boşsa kuralda reddedilir.
        group.MapDelete("/{id:guid}", (Guid id, long? version, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            TemplateEndpoints.RunAsync(async () =>
                version is null
                    ? throw new TemplateValidationException(TemplateMessages.DeleteVersionRequired)
                    : await admin.DeleteAsync(id, version.Value, ct) ? Results.NoContent() : NotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        group.MapPost("/{id:guid}/copy", (Guid id, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            TemplateEndpoints.RunAsync(async () => await admin.CopyAsync(id, ct) is { } view ? Created(view) : NotFound()))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        group.MapPost("/{id:guid}/activate", (Guid id, SetTemplateStatusRequest? request, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            SetStatusAsync(id, TemplateStatus.Active, request, admin, ct))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();

        group.MapPost("/{id:guid}/deactivate", (Guid id, SetTemplateStatusRequest? request, IDocumentTemplateAdministration admin, CancellationToken ct) =>
            SetStatusAsync(id, TemplateStatus.Draft, request, admin, ct))
            .RequirePermission(CoreModule.Permissions.ReadTemplates)
            .PermissionCheckedInService();
    }

    private static Task<IResult> SetStatusAsync(
        Guid id, TemplateStatus status, SetTemplateStatusRequest? request, IDocumentTemplateAdministration admin, CancellationToken ct) =>
        TemplateEndpoints.RunAsync(async () =>
            await admin.SetStatusAsync(id, status, request?.Version ?? 0, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound());

    private static IResult NotFound() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, TemplateMessages.NotFound);

    private static IResult Created(DocumentTemplateView view) => Results.Created($"/api/templates/documents/{view.Id}", ToDto(view));

    private static DocumentGenerateInput ToInput(GenerateDocumentRequest request) =>
        new(request.RecordId, request.EntityKey, request.Language, request.FileName, request.Attach);

    private static DocumentTemplateInput ToInput(SaveDocumentTemplateRequest request)
    {
        // Bilinmeyen kapsam ve durum, geçersiz sayı olarak servise gider ve doğrulamada reddedilir.
        TemplateScope scope = Enum.TryParse(request.Scope, ignoreCase: true, out TemplateScope parsedScope) && !int.TryParse(request.Scope, out _)
            ? parsedScope : (TemplateScope)0;
        TemplateStatus status = Enum.TryParse(request.Status, ignoreCase: true, out TemplateStatus parsedStatus) && !int.TryParse(request.Status, out _)
            ? parsedStatus : (TemplateStatus)0;
        return new DocumentTemplateInput(
            request.Name, request.EntityKey, request.DocumentKind, scope, request.TeamId, status, request.MarginMm, request.ShowLogo, request.ShowPageNumber,
            request.Texts?.Select(t => new DocumentTemplateTextInput(t?.Language, t?.BodyHtml, t?.HeaderText, t?.FooterText)).ToList());
    }

    private static DocumentTemplateDto ToDto(DocumentTemplateView v) => new(
        v.Id, v.Name, v.EntityKey, v.DocumentKind, v.Scope.ToString(), v.TeamId, v.OwnerUserId, v.Status.ToString(), v.MarginMm, v.ShowLogo,
        v.ShowPageNumber, v.CreatedAt, v.UpdatedAt, v.Version,
        [.. v.Texts.Select(t => new DocumentTemplateTextDto(t.Language, t.BodyHtml, t.HeaderText, t.FooterText))]);

    private static DocumentTemplateCatalogDto ToDto(DocumentTemplateCatalog c) => new(
        [.. c.Entities.Select(e => new TemplateEntityDto(
            e.EntityKey, e.DisplayName, e.ModuleKey, [.. e.Fields.Select(f => new TemplateFieldDto(f.Name, f.Label, f.Type))]))],
        c.CommonFields,
        c.LineFields?.ToDictionary(
            p => p.Key,
            p => (IReadOnlyList<TemplateFieldDto>)[.. p.Value.Select(f => new TemplateFieldDto(f.Name, f.Label, f.Type))],
            StringComparer.Ordinal));
}
