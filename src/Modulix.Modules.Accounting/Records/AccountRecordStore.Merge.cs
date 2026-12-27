using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

internal sealed partial class AccountRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        var source = await Referencing(field, fromId).AsNoTracking().Select(a => new { a.CompanyId, a.Currency }).ToListAsync(cancellationToken);
        var target = (await Referencing(field, toId).AsNoTracking().Select(a => new { a.CompanyId, a.Currency }).ToListAsync(cancellationToken))
            .Select(a => (a.CompanyId, a.Currency)).ToHashSet();

        // Bir şirkette firmanın para birimi başına tek carisi olur (pasifler de sayılır).
        var clashes = source.Count(a => target.Contains((a.CompanyId, a.Currency)));
        return new(source.Count, clashes == 0
            ? []
            : [$"Cari hesap: {clashes} cari, iki kayıtta da aynı şirket ve para biriminde açık. Birleştirmeden önce hareketsiz olan mükerrer cariyi silin."]);
    }

    public async Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        var accounts = await Referencing(field, fromId).ToListAsync(cancellationToken);
        foreach (var account in accounts)
        {
            account.PartyId = toId;
            account.Touch();
        }

        return accounts.Count;
    }

    private IQueryable<Account> Referencing(string field, Guid id) => field switch
    {
        "partyId" => Context.Data.Set<Account>().Where(x => x.PartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
