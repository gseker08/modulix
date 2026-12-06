using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Logistics.Domain;
using Modulix.Modules.Logistics.Records;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Lanes;

/// <summary>Müşteri güzergâhının marj önizlemesi (ADR-0038, dilim 3). Hiçbir yere yazmaz.</summary>
public interface ILaneMargin
{
    /// <summary>
    /// Müşteri güzergâhının <paramref name="onDate"/> (boşsa firmanın bugünü) gündeki satış tarifesini ve eşleşen taşıyıcı güzergâhlarının maliyet ve marjını verir.
    /// Tarife okuma, navlun ve güzergâh okuma izinlerinden biri eksikse 403; güzergâh yoksa 404; müşteri güzergâhı değilse 422.
    /// </summary>
    Task<RecordResult<LaneMarginDto>> GetAsync(Guid laneId, DateOnly? onDate, CancellationToken cancellationToken);
}

internal sealed class LaneMarginService(LogisticsStoreContext context, ICurrentAccess access, ITenantClock clock) : ILaneMargin
{
    /// <summary>Yanıtta dönen en çok satır sayısı.</summary>
    public const int RowLimit = 20;

    public async Task<RecordResult<LaneMarginDto>> GetAsync(Guid laneId, DateOnly? onDate, CancellationToken cancellationToken)
    {
        var granted = await access.GetPermissionsAsync(cancellationToken);
        if (!granted.Contains(LogisticsModule.Permissions.RatesRead)
            || !granted.Contains(LogisticsModule.Permissions.FreightRead)
            || !granted.Contains(LogisticsModule.Permissions.LanesRead))
        {
            return RecordResult<LaneMarginDto>.Fail(RecordErrorCode.PermissionDenied, LogisticsMessages.LaneRate.Forbidden);
        }

        var lanes = context.Data.Set<Lane>().AsNoTracking();
        var source = await lanes.Where(l => l.Id == laneId).Select(l => new { l.Role, l.IsActive }).SingleOrDefaultAsync(cancellationToken);
        if (source is null)
        {
            return RecordResult<LaneMarginDto>.Fail(RecordErrorCode.NotFound, LogisticsMessages.Lane.NotFound);
        }

        if (source.Role != Lane.CustomerRole)
        {
            return RecordResult<LaneMarginDto>.Fail(
                RecordErrorCode.ValidationFailed,
                LogisticsMessages.Lane.MatchNotCustomerLane,
                [new RecordFieldError("laneId", LogisticsMessages.Lane.MatchNotCustomerLane)]);
        }

        DateOnly day = onDate ?? (await clock.GetAsync(cancellationToken)).Today;

        // Pasif güzergâhın tarifeleri hesaba girmez.
        RateValue? sale = source.IsActive ? LaneRateResolver.Current(await RatesAsync(laneId, cancellationToken), day) : null;

        var candidates = await (
            from c in LaneMatch.Candidates(lanes, laneId)
            join p in context.Data.Set<Party>().AsNoTracking() on c.PartyId equals p.Id into parties
            from p in parties.DefaultIfEmpty()
            select new { c.Id, c.PartyId, Name = p == null ? string.Empty : p.Name })
            .ToListAsync(cancellationToken);

        var candidateIds = candidates.Select(c => c.Id).ToList();
        var costRates = candidateIds.Count == 0
            ? []
            : (await context.Data.Set<LaneRate>().AsNoTracking()
                .Where(r => candidateIds.Contains(r.LaneId) && r.IsActive && r.ValidFrom <= day && (r.ValidTo == null || r.ValidTo >= day))
                .Select(r => new { r.LaneId, Value = new RateValue(r.Id, r.ValidFrom, r.ValidTo, r.Amount, r.Currency, r.Unit, r.IsActive) })
                .ToListAsync(cancellationToken))
                .GroupBy(r => r.LaneId)
                .ToDictionary(g => g.Key, g => LaneRateResolver.Current(g.Select(x => x.Value), day));

        var rows = candidates
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Id)
            .Select(c =>
            {
                RateValue? cost = costRates.GetValueOrDefault(c.Id);
                var (margin, percent, reason) = LaneMargin.Compute(sale, cost);
                return new LaneMarginRowDto(c.Id, c.PartyId, c.Name, cost is { } v ? ToDto(v) : null, margin, percent, reason);
            })
            .ToList();

        var ordered = LaneMargin.Order(rows, r => r.Margin);
        return RecordResult<LaneMarginDto>.Ok(new LaneMarginDto(laneId, day, sale is { } s ? ToDto(s) : null, [.. ordered.Take(RowLimit)], rows.Count));
    }

    private async Task<List<RateValue>> RatesAsync(Guid laneId, CancellationToken cancellationToken) =>
        await context.Data.Set<LaneRate>().AsNoTracking()
            .Where(r => r.LaneId == laneId && r.IsActive)
            .Select(r => new RateValue(r.Id, r.ValidFrom, r.ValidTo, r.Amount, r.Currency, r.Unit, r.IsActive))
            .ToListAsync(cancellationToken);

    private static LaneRateDto ToDto(RateValue rate) => new(rate.Id, rate.ValidFrom, rate.ValidTo, rate.Amount, rate.Currency, rate.Unit);
}
