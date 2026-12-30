using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Sanctions;
using Modulix.Core.Hosting;
using Modulix.Core.Modules;
using Modulix.Core.Sanctions;
using Modulix.Infrastructure.Sanctions;
using Modulix.Shared.Sanctions;

namespace Modulix.Api.Sanctions;

/// <summary>
/// Yaptırım taraması uç noktaları: /api/sanctions (ADR-0085). Tenant yalnızca oturumdan gelir. Sonuç uyarıdır, hiçbir işlemi engellemez.
/// Hata gövdesinde <c>code</c> istemcinin ayırt edeceği kısa koddur.
/// </summary>
public static class SanctionsEndpoints
{
    public static IEndpointRouteBuilder MapSanctionsEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/sanctions")
            .RequireAuthorization()
            .AddEndpointFilter<RequireTenantFilter>()
            .WithTags("Sanctions");

        group.MapGet("/lists", (SanctionsReviewService service, CancellationToken ct) =>
            RunAsync(async () => Results.Ok((await service.ListStatusAsync(ct)).Select(s => new SanctionsListStatusDto(
                s.Source, s.Enabled, s.VersionId, s.PublishedAt, s.FetchedAt, s.EntryCount, s.LastAttemptAt, s.LastSuccessAt, s.LastErrorCode)))))
            .RequirePermission(CoreModule.Permissions.ReadSanctions);

        group.MapGet("/matches", (
            string? status, string? source, Guid? partyId, string? search, int? page, int? pageSize, SanctionsReviewService service,
            CancellationToken ct) =>
            RunAsync(async () =>
            {
                IReadOnlyList<SanctionsMatchState>? states = null;
                if (status == SanctionsMatchStatuses.Decided)
                {
                    states = DecidedStates;
                }
                else if (!string.IsNullOrEmpty(status))
                {
                    states = [ParseStatus(status)
                        ?? throw new SanctionsProblemException(400, ServerMessages.Sanctions.InvalidStatus, "invalid-status")];
                }

                if (!string.IsNullOrEmpty(source) && !SanctionsSources.All.Contains(source))
                {
                    throw new SanctionsProblemException(400, ServerMessages.Sanctions.InvalidSource, "invalid-source");
                }

                var result = await service.ListMatchesAsync(states, source, partyId, search, page, pageSize, ct);
                return Results.Ok(new SanctionsMatchPageDto([.. result.Items.Select(ToDto)], result.Page, result.PageSize, result.TotalCount));
            }))
            .RequirePermission(CoreModule.Permissions.ReadSanctions);

        group.MapGet("/matches/{id:guid}", (Guid id, SanctionsReviewService service, CancellationToken ct) =>
            RunAsync(async () => Results.Ok(ToDto(await service.GetMatchAsync(id, ct)))))
            .RequirePermission(CoreModule.Permissions.ReadSanctions);

        group.MapPost("/parties/{partyId:guid}/screen", (Guid partyId, SanctionsReviewService service, CancellationToken ct) =>
            RunAsync(async () => Results.Ok(ToDto(await service.ScreenPartyAsync(partyId, ct)))))
            .RequirePermission(CoreModule.Permissions.ScreenSanctions);

        group.MapPost("/screen", (SanctionsScreenRequest request, ISanctionsScreening screening, CancellationToken ct) =>
            RunAsync(async () =>
            {
                SanctionsEntryKind? kind = request.Kind?.ToLowerInvariant() switch
                {
                    null or "" => null,
                    "person" => SanctionsEntryKind.Person,
                    "organization" => SanctionsEntryKind.Organization,
                    "vessel" => SanctionsEntryKind.Vessel,
                    _ => throw new RecordValidationException([new RecordFieldError("kind", ServerMessages.Sanctions.InvalidKind)]),
                };
                return Results.Ok(ToDto(await screening.ScreenAsync(
                    new SanctionsScreeningQuery(request.Name ?? string.Empty, kind, request.TaxNumber, request.Imo), ct)));
            }))
            .RequirePermission(CoreModule.Permissions.ScreenSanctions);

        group.MapPost("/matches/{id:guid}/decision", (Guid id, SanctionsDecisionRequest request, SanctionsReviewService service, CancellationToken ct) =>
            RunAsync(async () =>
            {
                SanctionsMatchState decision = ParseStatus(request.Decision)
                    ?? throw new RecordValidationException([new RecordFieldError("decision", ServerMessages.Sanctions.InvalidDecision)]);
                return Results.Ok(ToDto(await service.DecideAsync(id, decision, request.Reason, request.Version, ct)));
            }))
            .RequirePermission(CoreModule.Permissions.ReviewSanctions);

        return app;
    }

    private static readonly SanctionsMatchState[] DecidedStates =
        [SanctionsMatchState.Confirmed, SanctionsMatchState.FalsePositive, SanctionsMatchState.Delisted, SanctionsMatchState.Obsolete];

    private static async Task<IResult> RunAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (SanctionsProblemException ex)
        {
            return LocalizedProblems.Problem(ex.Status, ex.Localized, extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
        }
        catch (RecordValidationException ex)
        {
            return RecordProblems.ToProblem(new RecordError(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, ex.Errors));
        }
    }

    private static SanctionsMatchState? ParseStatus(string? value) => value switch
    {
        SanctionsMatchStatuses.Pending => SanctionsMatchState.Pending,
        SanctionsMatchStatuses.Confirmed => SanctionsMatchState.Confirmed,
        SanctionsMatchStatuses.FalsePositive => SanctionsMatchState.FalsePositive,
        SanctionsMatchStatuses.Delisted => SanctionsMatchState.Delisted,
        SanctionsMatchStatuses.Obsolete => SanctionsMatchState.Obsolete,
        _ => null,
    };

    private static string Camel(string value) => char.ToLowerInvariant(value[0]) + value[1..];

    private static SanctionsMatchDto ToDto(SanctionsMatchView view)
    {
        SanctionsMatch m = view.Match;
        return new SanctionsMatchDto(
            m.Id, m.PartyId, view.PartyName, m.Source, m.EntryKey, m.EntryName, Camel(m.MatchKind.ToString()), m.Score,
            Camel(m.Status.ToString()), m.DetectedAt, m.UpdatedAt, m.Version,
            view.PartyKind is { } kind ? Camel(kind.ToString()) : null);
    }

    private static SanctionsMatchDetailDto ToDto(SanctionsMatchDetailView view) => new(
        ToDto(view.Match),
        view.Match.Match.SubjectName,
        view.SubjectTaxNumber,
        new SanctionsEntryDto(
            view.Entry.Kind, view.Entry.PrimaryName, view.Entry.Aliases,
            [.. view.Entry.Identifiers.Select(i => new SanctionsIdentifierDto(i.Type, i.Value))], view.Entry.Program),
        view.Match.Match.ListVersionId,
        view.ListFetchedAt,
        [
            .. view.Decisions.Select(d => new SanctionsDecisionDto(
                Camel(d.Decision.Decision.ToString()), d.Decision.Reason, d.Decision.DecidedByUserId, d.DecidedByName, d.Decision.DecidedAt,
                d.Decision.ListVersionId)),
        ]);

    private static SanctionsScreenResponse ToDto(SanctionsScreeningResult result) => new(
        Camel(result.Status.ToString()),
        [
            .. result.Hits.Select(h => new SanctionsHitDto(
                SanctionsSources.Key(h.Source), h.EntryKey, Camel(h.Kind.ToString()), h.PrimaryName, h.MatchedName, Camel(h.MatchKind.ToString()),
                h.Score, h.Program)),
        ],
        [.. result.ListVersions.Select(v => new SanctionsListVersionDto(SanctionsSources.Key(v.Source), v.VersionId, v.FetchedAt))]);
}
