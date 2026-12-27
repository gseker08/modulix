using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Reporting;

public sealed record SalesTargetTreeQuery(PeriodKind Kind, DateOnly? Anchor, string? Currency);

/// <summary>Hedef ağacı yanıtı. Alan adları Shared'daki <c>SalesTargetTreeDto</c> ile birebir aynıdır (uç nokta JSON üzerinden eşler).</summary>
public sealed record SalesTargetTreeResult(
    string PeriodKind,
    string PeriodLabel,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    string Currency,
    bool AmountsVisible,
    bool PartialScope,
    bool Truncated,
    TreeNode Root,
    IReadOnlyList<string> UnavailableMetrics,
    IReadOnlyList<string> Warnings);

public interface ISalesTargetTree
{
    Task<RecordResult<SalesTargetTreeResult>> BuildAsync(SalesTargetTreeQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Hedef hiyerarşisi (ADR-0035, hedef-hiyerarşisi A2). Hedefler hedef tablosundan, gerçekleşenler <b>kayıt boru hattından</b> (izin, veri kapsamı, hassas alan) okunur;
/// yalnızca dönemde hedefi olan ölçütlerin gerçekleşeni hesaplanır. Okuyamadığı ölçüt (izin yok, tutar izni yok) boş kalır ve bildirilir; kapsam atlanmaz.
/// Gerçekleşen kaynağı: WonAmount/WonCount = dönemde kazanılan fırsat (gerçek kapanış günü), OpenPipelineAmount = bugün açık fırsat tutarı,
/// CreatedLeadCount = alınma anı dönemde olan müşteri adayı, ConvertedLeadCount = dönüşüm anı dönemde olan müşteri adayı, ActivityCount = dönemde tamamlanan aktivite.
/// </summary>
internal sealed class SalesTargetTreeService(
    SalesOpportunityReader reader, SalesPlanningData planning, Modulix.Core.Contracts.Currency.IExchangeRateReader rateReader, ICurrentAccess access, IRecordAccess recordAccess,
    ITeamDirectory teams, ITenantMembers members, TimeProvider time, ISalesReportingPolicyProvider? policyProvider = null) : ISalesTargetTree
{
    public async Task<RecordResult<SalesTargetTreeResult>> BuildAsync(SalesTargetTreeQuery query, CancellationToken cancellationToken)
    {
        var policy = policyProvider is null ? SalesReportingPolicy.Default : await policyProvider.GetAsync(cancellationToken);
        var now = time.GetUtcNow();
        var today = ReportPeriods.Today(now, policy.TimeZone);
        var period = ReportPeriods.Containing(query.Kind, query.Anchor ?? today, policy.FiscalStartMonth);
        var (from, toExclusive) = ReportPeriods.ToUtcRange(period, policy.TimeZone);
        var currency = (query.Currency ?? policy.DefaultCurrency).Trim().ToUpperInvariant();
        var amountsVisible = await access.HasPermissionAsync(CrmModule.Permissions.OpportunityAmountsRead, cancellationToken);

        var stored = await planning.TargetsOverlappingAsync(period.Start, period.LastDay, cancellationToken);
        var targets = stored.Select(t => new TreeTarget(t.Metric, t.ScopeType, t.ScopeUserId, t.ScopeTeamId, t.Currency, t.PeriodStart, t.PeriodEnd, t.Value)).ToList();
        var wanted = targets.Select(t => t.Metric).Distinct().ToHashSet();

        var actuals = new Dictionary<string, MetricActuals>();
        var unavailable = new List<string>();
        var warnings = new List<string>();
        var truncated = false;
        var partial = false;

        // Tutar izni yoksa tutar ölçütlerinin gerçekleşeni hesaplanmaz (hassas alan); adetler yine gösterilir.
        foreach (var metric in wanted.Where(m => TargetMetric.IsAmount(m) && !amountsVisible))
        {
            unavailable.Add(metric);
        }

        // Hedef kapsamı kısıtlıysa görünmeyen hedefler ağaca ve üst toplamlara girmez (ADR-0081).
        partial |= await ScopedAsync(CrmModule.Entities.SalesTarget, cancellationToken);

        var rates = await RateBook.LoadAsync(rateReader, cancellationToken);
        var oppScoped = await recordAccess.GetOwnersAsync(CrmModule.Entities.Opportunity, RecordScopeOperation.Read, cancellationToken) is not null;

        // Fırsat tabanlı ölçütler.
        var needWon = (wanted.Contains(TargetMetric.WonAmount) && amountsVisible) || wanted.Contains(TargetMetric.WonCount);
        var needOpen = wanted.Contains(TargetMetric.OpenPipelineAmount) && amountsVisible;
        var expected = new Dictionary<string, MetricActuals>();
        var needExpected = (wanted.Contains(TargetMetric.WonAmount) && amountsVisible) || wanted.Contains(TargetMetric.WonCount);
        if (needWon)
        {
            var closed = await reader.ReadAsync(SalesOpportunityReader.Filters(
                null, "actualCloseFrom", SalesOpportunityReader.Iso(period.Start), "actualCloseTo", SalesOpportunityReader.Iso(period.LastDay)), cancellationToken);
            if (closed.Error is null)
            {
                truncated |= closed.Truncated;
                partial |= oppScoped;
                var won = closed.Rows.Where(r => SalesMetrics.Select([r.ToFact()], SalesCard.Realized, period).Count > 0).ToList();
                if (wanted.Contains(TargetMetric.WonCount))
                {
                    actuals[TargetMetric.WonCount] = Count(won.Select(r => r.OwnerId));
                }

                if (wanted.Contains(TargetMetric.WonAmount) && amountsVisible)
                {
                    actuals[TargetMetric.WonAmount] = Sum(won, SalesCard.Realized, currency, rates, today, warnings);
                }
            }
        }

        if (needOpen || needExpected)
        {
            var open = await reader.ReadAsync(SalesOpportunityReader.Filters(null, "status", OpportunityStatus.Open), cancellationToken);
            if (open.Error is null)
            {
                truncated |= open.Truncated;
                partial |= oppScoped;
                if (needOpen)
                {
                    actuals[TargetMetric.OpenPipelineAmount] = Sum(open.Rows, SalesCard.OpenPipeline, currency, rates, today, warnings);
                }

                // Devam eden: açık fırsatlardan dönemde beklenen (SalesMetrics ExpectedOpen seçimi ve tutarı).
                var due = open.Rows.Where(r => SalesMetrics.Select([r.ToFact()], SalesCard.ExpectedOpen, period).Count > 0).ToList();
                if (wanted.Contains(TargetMetric.WonCount))
                {
                    expected[TargetMetric.WonCount] = Count(due.Select(r => r.OwnerId));
                }

                if (wanted.Contains(TargetMetric.WonAmount) && amountsVisible)
                {
                    expected[TargetMetric.WonAmount] = Sum(due, SalesCard.ExpectedOpen, currency, rates, today, warnings);
                }
            }
        }

        // Müşteri adayı ve aktivite ölçütleri kendi kayıt türlerinin izni ve veri kapsamıyla okunur.
        if (wanted.Contains(TargetMetric.CreatedLeadCount))
        {
            var page = await reader.ReadRawAsync(CrmModule.Entities.Lead, SalesOpportunityReader.Filters(
                null, "receivedFrom", from.ToString("O", CultureInfo.InvariantCulture), "receivedBefore", toExclusive.ToString("O", CultureInfo.InvariantCulture)), cancellationToken);
            if (page.Error is null)
            {
                truncated |= page.Truncated;
                partial |= await ScopedAsync(CrmModule.Entities.Lead, cancellationToken);
                actuals[TargetMetric.CreatedLeadCount] = Count(page.Rows
                    .Where(r => Time(r, "firstReceivedAt") is { } at && at >= from && at < toExclusive).Select(Owner));
            }
        }

        if (wanted.Contains(TargetMetric.ConvertedLeadCount))
        {
            var page = await reader.ReadRawAsync(CrmModule.Entities.Lead, SalesOpportunityReader.Filters(
                null, "status", LeadStatus.Converted, "convertedFrom", from.ToString("O", CultureInfo.InvariantCulture)), cancellationToken);
            if (page.Error is null)
            {
                truncated |= page.Truncated;
                partial |= await ScopedAsync(CrmModule.Entities.Lead, cancellationToken);
                actuals[TargetMetric.ConvertedLeadCount] = Count(page.Rows
                    .Where(r => Text(r, "status") == LeadStatus.Converted && Time(r, "convertedAt") is { } at && at >= from && at < toExclusive).Select(Owner));
            }
        }

        if (wanted.Contains(TargetMetric.ActivityCount))
        {
            // Tamamlanan aktivite oluşturulmadan önce tamamlanamaz: oluşturulma anı dönem bitişinden önce olanlar okunur, tamamlanma anı bellekte süzülür.
            var page = await reader.ReadRawAsync(CrmModule.Entities.Activity, SalesOpportunityReader.Filters(
                null, "status", ActivityStatus.Completed, "createdBefore", toExclusive.ToString("O", CultureInfo.InvariantCulture)), cancellationToken);
            if (page.Error is null)
            {
                truncated |= page.Truncated;
                partial |= await ScopedAsync(CrmModule.Entities.Activity, cancellationToken);
                actuals[TargetMetric.ActivityCount] = Count(page.Rows
                    .Where(r => Time(r, "completedAt") is { } at && at >= from && at < toExclusive).Select(Owner));
            }
        }

        unavailable.AddRange(wanted.Where(m => !actuals.ContainsKey(m) && !unavailable.Contains(m)));

        if (partial)
        {
            warnings.Add("PartialScope");
        }

        if (truncated)
        {
            warnings.Add("Truncated");
        }

        var existing = (await teams.ListAsync(cancellationToken)).ToDictionary(t => t.Id, t => t.Name);
        var userIds = actuals.Values.SelectMany(a => a.ByUser.Keys).Concat(targets.Where(t => t.UserId is not null).Select(t => t.UserId!.Value)).Distinct().ToList();
        var userTeams = userIds.Count == 0 ? new Dictionary<Guid, Guid>() : new Dictionary<Guid, Guid>(await teams.PrimaryTeamsOfUsersAsync(userIds, cancellationToken));
        var names = (await members.ListActiveAsync(cancellationToken)).ToDictionary(m => m.UserId, m => m.DisplayName);

        var root = SalesTargetTree.Build(new TreeInput(period, currency, targets, existing, userTeams, names, actuals) { Expected = expected });
        return RecordResult<SalesTargetTreeResult>.Ok(new SalesTargetTreeResult(
            period.Kind.ToString(), period.Label, period.Start, period.LastDay, currency, amountsVisible, partial, truncated, root, [.. unavailable.Distinct().Order()], warnings));
    }

    private async Task<bool> ScopedAsync(string entity, CancellationToken cancellationToken) =>
        await recordAccess.GetOwnersAsync(entity, RecordScopeOperation.Read, cancellationToken) is not null;

    private static MetricActuals Count(IEnumerable<Guid?> owners)
    {
        var byUser = new Dictionary<Guid, decimal>();
        var total = 0m;
        foreach (var owner in owners)
        {
            total++;
            if (owner is { } user)
            {
                byUser[user] = byUser.GetValueOrDefault(user) + 1;
            }
        }

        return new MetricActuals(byUser, total);
    }

    private static MetricActuals Sum(IEnumerable<OpportunityRow> rows, SalesCard card, string currency, RateBook rates, DateOnly today, List<string> warnings)
    {
        var byUser = new Dictionary<Guid, decimal>();
        var total = 0m;
        var missing = 0;
        foreach (var row in rows)
        {
            var converted = SalesMetrics.Amount(row.ToFact(), card, currency, rates, today);
            if (converted.Value is not { } value)
            {
                missing++;
                continue;
            }

            total += value;
            if (row.OwnerId is { } owner)
            {
                byUser[owner] = byUser.GetValueOrDefault(owner) + value;
            }
        }

        if (missing > 0 && !warnings.Contains("IncompleteAmounts"))
        {
            warnings.Add("IncompleteAmounts");
        }

        return new MetricActuals(byUser, total);
    }

    private static string? Text(RecordData record, string name) => record.Values[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static DateTimeOffset? Time(RecordData record, string name) =>
        DateTimeOffset.TryParse(Text(record, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static Guid? Owner(RecordData record) => Guid.TryParse(Text(record, "ownerId"), out var owner) ? owner : null;
}
