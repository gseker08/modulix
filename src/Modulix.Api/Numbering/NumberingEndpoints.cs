using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Numbering;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Core.Numbering;
using Modulix.Shared.Numbering;

namespace Modulix.Api.Numbering;

/// <summary>
/// Belge numarası serileri (ADR-0049 dilim 2a): /api/numbering/series. Firma önek, basamak ve sıfırlamayı değiştirir, sayacı ileri alır.
/// Hepsi <c>core.numbering.manage</c> ister; değişiklikler denetim kaydına yazılır. Kurallar <see cref="INumberSeriesAdmin"/>'dedir.
/// </summary>
public static class NumberingEndpoints
{
    public static IEndpointRouteBuilder MapNumberingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/numbering/series")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .RequirePermission(CoreModule.Permissions.ManageNumbering)
            .WithTags("Numbering");

        group.MapGet("/", async (INumberSeriesAdmin admin, CancellationToken ct) =>
            Results.Ok((await admin.ListAsync(ct)).Select(ToDto).ToList()));

        group.MapPut("/{key}", (string key, ConfigureNumberSeriesRequest request, INumberSeriesAdmin admin, CancellationToken ct) => RunAsync(async () =>
        {
            if (!Enum.TryParse(request.Reset, ignoreCase: false, out NumberSeriesReset reset) || !Enum.IsDefined(reset))
            {
                return Invalid(HostMessages.Numbering.ResetInvalid);
            }

            return await admin.ConfigureAsync(key, request.Prefix, request.Digits, reset, request.Version, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound();
        }));

        group.MapPost("/{key}/advance", (string key, AdvanceNumberSeriesRequest request, INumberSeriesAdmin admin, CancellationToken ct) => RunAsync(async () =>
            await admin.AdvanceAsync(key, request.NextValue, request.Version, request.CompanyId, ct) is { } view ? Results.Ok(ToDto(view)) : NotFound()));

        return app;
    }

    private static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (NumberSeriesConflictException)
        {
            return LocalizedProblems.Problem(StatusCodes.Status409Conflict, HostMessages.Numbering.Conflict);
        }
        catch (NumberSeriesException ex)
        {
            return Invalid(RuleMessage(ex));
        }
    }

    /// <summary>Seri kuralı ihlalinin çevrilebilir iletisi; yer tutucu değerleri istisnadan gelir, eksikse Türkçe kaynak metin döner.</summary>
    private static ServerMessage RuleMessage(NumberSeriesException ex) => ex.Error switch
    {
        NumberSeriesError.InvalidConfiguration when ex.Args is [int prefix, int min, int max] => HostMessages.Numbering.InvalidConfiguration(prefix, min, max),
        NumberSeriesError.CompanyRequired => HostMessages.Numbering.CompanyRequired,
        NumberSeriesError.CompanyNotFound => HostMessages.Numbering.CompanyUnknown,
        NumberSeriesError.CompanyNotAllowed => HostMessages.Numbering.CompanyNotAllowed,
        NumberSeriesError.NoNumberYet => HostMessages.Numbering.NoNumberYet,
        NumberSeriesError.OnlyForward when ex.Args is [long next] => HostMessages.Numbering.OnlyForward(next),
        _ => new ServerMessage(ex.Message),
    };

    // İstemci 422'de başlığı değil "message" alanını gösterir (ApiClient); kural iletisi ekrana bu alanla ulaşır.
    private static IResult Invalid(ServerMessage message) => new RuleProblem(message);

    /// <summary>422 yanıtı: başlık ve <c>message</c> alanı isteğin dilinde aynı metindir.</summary>
    private sealed class RuleProblem(ServerMessage message) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ILocalizer localizer = httpContext.RequestServices.GetRequiredService<ILocalizer>();
            string text = await localizer.TextAsync(message, httpContext.RequestAborted);
            await Results.Problem(
                    statusCode: StatusCodes.Status422UnprocessableEntity, title: text, extensions: new Dictionary<string, object?> { ["message"] = text })
                .ExecuteAsync(httpContext);
        }
    }

    private static IResult NotFound() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, HostMessages.Numbering.SeriesNotFound);

    private static NumberSeriesDto ToDto(NumberSeriesView view) => new(
        view.Declared.Key, view.ModuleKey, view.Declared.DisplayName,
        view.Effective.Prefix, view.Effective.Digits, view.Effective.Reset.ToString(),
        view.Declared.Prefix, view.Declared.Digits, view.Declared.Reset.ToString(),
        view.IsCustomized, view.Year, view.LastValue, view.NextNumber, view.Version,
        view.Companies?.Select(c => new NumberSeriesCompanyDto(c.CompanyId, c.CompanyName, c.LastValue, c.NextNumber)).ToList());
}
