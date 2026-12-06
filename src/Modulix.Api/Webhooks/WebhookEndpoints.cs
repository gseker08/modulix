using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Core.Webhooks;
using Modulix.Shared.Webhooks;

namespace Modulix.Api.Webhooks;

/// <summary>
/// Giden webhook uç noktaları (ADR-0064): /api/webhooks. Hepsi <c>core.webhooks.manage</c> ister; tenant oturumdan gelir. Oluşturma, değiştirme ve
/// silme denetim kaydına yazılır. İmza sırrı yalnızca oluşturma yanıtında bir kez döner. Kurallar <see cref="IWebhookAdministration"/>'dadır.
/// </summary>
public static class WebhookEndpoints
{
    public static IEndpointRouteBuilder MapWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/webhooks")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .RequirePermission(CoreModule.Permissions.ManageWebhooks)
            .WithTags("Webhooks");

        group.MapGet("/events", async (IWebhookAdministration admin, CancellationToken ct) =>
            Results.Ok((await admin.EventOptionsAsync(ct)).Select(o => new WebhookEventOptionDto(o.EventType, o.ModuleKey, o.DisplayName, o.SchemaVersion, o.Fields)).ToList()));

        group.MapGet("/", async (IWebhookAdministration admin, CancellationToken ct) =>
            Results.Ok((await admin.ListAsync(ct)).Select(ToDto).ToList()));

        group.MapPost("/", (SaveWebhookEndpointRequest request, IWebhookAdministration admin, CancellationToken ct) => RunAsync(async () =>
        {
            (WebhookEndpointView endpoint, string secret) = await admin.CreateAsync(ToInput(request), ct);
            return Results.Created($"/api/webhooks/{endpoint.Id}", new WebhookEndpointCreatedDto(ToDto(endpoint), secret));
        }));

        group.MapPut("/{id:guid}", (Guid id, SaveWebhookEndpointRequest request, IWebhookAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.UpdateAsync(id, ToInput(request), request.Version, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound()));

        // Sürüm sorgu parametresidir; bağlama hatası izin denetiminden önce 400 vermesin diye boş olabilir ve kuralda reddedilir.
        group.MapDelete("/{id:guid}", (Guid id, long? version, IWebhookAdministration admin, CancellationToken ct) => RunAsync(async () =>
            version is null
                ? throw new WebhookValidationException(WebhookMessages.DeleteVersionRequired)
                : await admin.DeleteAsync(id, version.Value, ct) ? Results.NoContent() : NotFound()));

        group.MapPost("/{id:guid}/test", async (Guid id, IWebhookAdministration admin, CancellationToken ct) =>
            await admin.SendTestAsync(id, ct) is { } delivery ? Results.Ok(ToDto(delivery)) : NotFound());

        // Sürüm gövdede değil sorguda: silmeyle aynı kalıp. Yeni sır yalnızca bu yanıtta döner.
        group.MapPost("/{id:guid}/rotate-secret", (Guid id, long? version, IWebhookAdministration admin, CancellationToken ct) => RunAsync(async () =>
            version is null
                ? throw new WebhookValidationException(WebhookMessages.RotateVersionRequired)
                : await admin.RotateSecretAsync(id, version.Value, ct) is { } rotated
                    ? Results.Ok(new WebhookEndpointCreatedDto(ToDto(rotated.Endpoint), rotated.Secret))
                    : NotFound()));

        group.MapPost("/{id:guid}/deliveries/{deliveryId:guid}/resend", (Guid id, Guid deliveryId, IWebhookAdministration admin, CancellationToken ct) => RunAsync(async () =>
            await admin.ResendAsync(id, deliveryId, ct) is { } delivery ? Results.Ok(ToDto(delivery)) : NotFound()));

        group.MapGet("/{id:guid}/deliveries", async (Guid id, IWebhookAdministration admin, CancellationToken ct) =>
            await admin.DeliveriesAsync(id, ct) is { } rows ? Results.Ok(rows.Select(ToDto).ToList()) : NotFound());

        return app;
    }

    private static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (WebhookConflictException ex)
        {
            return LocalizedProblems.Problem(StatusCodes.Status409Conflict, ex.Localized);
        }
        catch (WebhookValidationException ex)
        {
            return new RuleProblem(ex.Localized, ex.Field);
        }
    }

    /// <summary>422 yanıtı: başlık, <c>message</c> ve alan hatası isteğin dilinde aynı metindir; alan adı ve yanıt biçimi değişmez.</summary>
    private sealed class RuleProblem(ServerMessage message, string? field) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ILocalizer localizer = httpContext.RequestServices.GetRequiredService<ILocalizer>();
            string text = await localizer.TextAsync(message, httpContext.RequestAborted);

            // İstemci 422'de "message" alanını gösterir; "errors" iletiyi hatalı alanın altına koyar.
            await Results.Problem(
                    statusCode: StatusCodes.Status422UnprocessableEntity, title: text,
                    extensions: new Dictionary<string, object?>
                    {
                        ["message"] = text,
                        ["field"] = field,
                        ["errors"] = field is null ? null : new Dictionary<string, string[]> { [field] = [text] },
                    })
                .ExecuteAsync(httpContext);
        }
    }

    private static IResult NotFound() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.Webhooks.NotFound);

    private static WebhookEndpointInput ToInput(SaveWebhookEndpointRequest request) =>
        new(request.Name, request.Url, request.EventTypes, request.IsEnabled) { FieldSelection = request.FieldSelection };

    private static WebhookEndpointDto ToDto(WebhookEndpointView v) => new(v.Id, v.Name, v.Url, v.EventTypes, v.IsEnabled, v.CreatedAt, v.UpdatedAt, v.Version, v.AutoDisabledAt, v.PreviousSecretExpiresAt, v.FieldSelection);

    private static WebhookDeliveryDto ToDto(WebhookDeliveryView d) => new(
        d.Id, d.EventId, d.EventType, d.Status.ToString(), d.Attempts, d.CreatedAt, d.LastAttemptAt, d.NextAttemptAt, d.LastStatusCode, d.LastError, d.IsTest);
}
