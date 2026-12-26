using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Hr.Domain;

namespace Modulix.Modules.Hr.Records;

internal sealed partial class EmployeeRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        var count = await Referencing(field, fromId).CountAsync(cancellationToken);
        var clash = count > 0 && await Referencing(field, toId).AnyAsync(cancellationToken);
        return new(count, clash
            ? [$"Çalışan kartı: iki kişinin de çalışan kartı var ({count} kayıt çakışıyor). Birleştirmeden önce kartlardan birini kaldırın."]
            : []);
    }

    public async Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        var employees = await Referencing(field, fromId).ToListAsync(cancellationToken);
        foreach (var employee in employees)
        {
            employee.PersonId = toId;
            employee.Touch();
        }

        return employees.Count;
    }

    private IQueryable<Employee> Referencing(string field, Guid id) => field switch
    {
        "personId" => Context.Data.Set<Employee>().Where(x => x.PersonId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
