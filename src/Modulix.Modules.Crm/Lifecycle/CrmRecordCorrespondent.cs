using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Lifecycle;

/// <summary>Teklif ve fırsatın muhatabı (ADR-0066 dilim d4): ilgili kişi ve firma. Sorgular tenant süzgecinden geçer.</summary>
internal sealed class CrmRecordCorrespondent(CrmStoreContext context) : IRecordCorrespondent
{
    public IReadOnlyCollection<string> EntityKeys { get; } = [CrmModule.Entities.Quote, CrmModule.Entities.Opportunity];

    public async Task<RecordCorrespondent?> FindAsync(RecordRef record, CancellationToken cancellationToken)
    {
        var ids = record.EntityKey switch
        {
            CrmModule.Entities.Quote => await context.Data.Set<Quote>().AsNoTracking().Where(q => q.Id == record.Id)
                .Select(q => new { CompanyId = (Guid?)q.CompanyId, q.ContactId }).FirstOrDefaultAsync(cancellationToken),
            CrmModule.Entities.Opportunity => await context.Data.Set<Opportunity>().AsNoTracking().Where(o => o.Id == record.Id)
                .Select(o => new { CompanyId = (Guid?)o.CompanyId, o.ContactId }).FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };
        if (ids is null)
        {
            return null;
        }

        Guid? partyId = await context.Data.Set<Company>().AsNoTracking().Where(c => c.Id == ids.CompanyId)
            .Select(c => (Guid?)c.PartyId).FirstOrDefaultAsync(cancellationToken);
        Guid? personId = ids.ContactId is { } contactId
            ? await context.Data.Set<Contact>().AsNoTracking().Where(c => c.Id == contactId)
                .Select(c => (Guid?)c.PersonId).FirstOrDefaultAsync(cancellationToken)
            : null;
        return new RecordCorrespondent(personId, partyId);
    }
}
