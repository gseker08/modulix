using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

internal sealed partial class CarrierTermsRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        var source = await Referencing(field, fromId).AsNoTracking().ToListAsync(cancellationToken);
        var target = await Referencing(field, toId).AsNoTracking().ToListAsync(cancellationToken);

        // Taşıyıcının anlaşma numarası tekildir; etkin anlaşmalarının dönemleri kesişemez (boş bitiş = süresiz).
        var clashes = source.Count(s => target.Any(t =>
            (s.AgreementNo is not null && string.Equals(s.AgreementNo, t.AgreementNo, StringComparison.OrdinalIgnoreCase))
            || (s.IsActive && t.IsActive && (s.ValidTo is null || t.ValidFrom <= s.ValidTo) && (t.ValidTo is null || t.ValidTo >= s.ValidFrom))));
        return new(source.Count, clashes == 0
            ? []
            : [$"Taşıyıcı anlaşması: {clashes} anlaşma diğer kayıttakiyle aynı numarayı ya da dönemi taşıyor. Birleştirmeden önce numarayı değiştirin ya da anlaşmalardan birini pasife alın."]);
    }

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), x => x.CarrierPartyId = toId, cancellationToken);

    private IQueryable<CarrierTerms> Referencing(string field, Guid id) => field switch
    {
        "carrierPartyId" => Context.Data.Set<CarrierTerms>().Where(x => x.CarrierPartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
