using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Firma/kişi birleştirmede CRM'in kalan iç başvurularını taşır (ADR-0013): teklif, müşteri adayı, fiyat listesi, fırsat kişisi,
/// BCC bağı, hızlı kampanya hedefi ve birleştirme izi. Yalnızca kimlik değişir (durum ve kilit denetlenmez, kopyalanmış adlar ve
/// anlık görüntüler aynı kalır); sorgular doğrudan veri erişiminden kurulur, kaydetmez.
/// </summary>
internal static class ReferenceMergeSupport
{
    public static async Task MoveCompanyAsync(
        IModuleData data, string entityKey, Guid sourceId, Guid targetId, List<MergeImpact> impacts, CancellationToken cancellationToken)
    {
        foreach (var quote in await data.Set<Quote>().Where(q => q.CompanyId == sourceId).ToListAsync(cancellationToken))
        {
            quote.CompanyId = targetId;
            quote.Touch();
            MergeSupport.AddImpact(impacts, "Teklif taşınır", 1);
        }

        foreach (var lead in await data.Set<Lead>()
            .Where(l => l.CompanyId == sourceId || l.ConvertedCompanyId == sourceId).ToListAsync(cancellationToken))
        {
            lead.CompanyId = lead.CompanyId == sourceId ? targetId : lead.CompanyId;
            lead.ConvertedCompanyId = lead.ConvertedCompanyId == sourceId ? targetId : lead.ConvertedCompanyId;
            lead.Touch();
            MergeSupport.AddImpact(impacts, "Müşteri adayı başvurusu taşınır", 1);
        }

        foreach (var priceList in await data.Set<PriceList>().Where(p => p.CompanyId == sourceId).ToListAsync(cancellationToken))
        {
            priceList.CompanyId = targetId;
            priceList.Touch();
            MergeSupport.AddImpact(impacts, "Müşteriye özel fiyat listesi taşınır", 1);
        }

        var links = data.Set<EmailBccLink>();
        var sourceLinks = await links.Where(l => l.CompanyId == sourceId).ToListAsync(cancellationToken);
        var messageIds = sourceLinks.Select(l => l.MessageId).ToList();
        var taken = (await links.AsNoTracking().Where(l => l.CompanyId == targetId && messageIds.Contains(l.MessageId))
            .Select(l => new { l.MessageId, l.ContactId }).ToListAsync(cancellationToken)).Select(l => (l.MessageId, l.ContactId)).ToHashSet();
        foreach (var link in sourceLinks)
        {
            if (taken.Contains((link.MessageId, link.ContactId)))
            {
                links.Remove(link);
                MergeSupport.AddImpact(impacts, "Aynı e-posta bağı tek kalır", 1);
                continue;
            }

            link.CompanyId = targetId;
            link.Touch();
            MergeSupport.AddImpact(impacts, "E-posta bağı taşınır", 1);
        }

        await MoveCampaignTargetsAsync(data, QuickCampaignTargetType.Company, sourceId, targetId, impacts, cancellationToken);
        await MoveTracesAsync(data, entityKey, sourceId, targetId, cancellationToken);
    }

    public static async Task MoveContactAsync(
        IModuleData data, string entityKey, Guid sourceId, Guid targetId, List<MergeImpact> impacts, CancellationToken cancellationToken)
    {
        await MoveOpportunityContactsAsync(data, sourceId, targetId, impacts, cancellationToken);

        foreach (var quote in await data.Set<Quote>().Where(q => q.ContactId == sourceId).ToListAsync(cancellationToken))
        {
            quote.ContactId = targetId;
            quote.Touch();
            MergeSupport.AddImpact(impacts, "Teklif taşınır", 1);
        }

        foreach (var lead in await data.Set<Lead>()
            .Where(l => l.ContactId == sourceId || l.ConvertedContactId == sourceId).ToListAsync(cancellationToken))
        {
            lead.ContactId = lead.ContactId == sourceId ? targetId : lead.ContactId;
            lead.ConvertedContactId = lead.ConvertedContactId == sourceId ? targetId : lead.ConvertedContactId;
            lead.Touch();
            MergeSupport.AddImpact(impacts, "Müşteri adayı başvurusu taşınır", 1);
        }

        var links = data.Set<EmailBccLink>();
        var sourceLinks = await links.Where(l => l.ContactId == sourceId).ToListAsync(cancellationToken);
        var messageIds = sourceLinks.Select(l => l.MessageId).ToList();
        var taken = (await links.AsNoTracking().Where(l => l.ContactId == targetId && messageIds.Contains(l.MessageId))
            .Select(l => new { l.MessageId, l.CompanyId }).ToListAsync(cancellationToken)).Select(l => (l.MessageId, l.CompanyId)).ToHashSet();
        foreach (var link in sourceLinks)
        {
            if (taken.Contains((link.MessageId, link.CompanyId)))
            {
                links.Remove(link);
                MergeSupport.AddImpact(impacts, "Aynı e-posta bağı tek kalır", 1);
                continue;
            }

            link.ContactId = targetId;
            link.Touch();
            MergeSupport.AddImpact(impacts, "E-posta bağı taşınır", 1);
        }

        await MoveCampaignTargetsAsync(data, QuickCampaignTargetType.Contact, sourceId, targetId, impacts, cancellationToken);
        await MoveTracesAsync(data, entityKey, sourceId, targetId, cancellationToken);
    }

    // Aynı fırsatta iki kişi de varsa tek satır kalır: roller birleşir, notlar korunur, ana irtibat işareti kaybolmaz.
    private static async Task MoveOpportunityContactsAsync(
        IModuleData data, Guid sourceId, Guid targetId, List<MergeImpact> impacts, CancellationToken cancellationToken)
    {
        var links = data.Set<OpportunityContact>();
        var sourceLinks = await links.Where(l => l.ContactId == sourceId).ToListAsync(cancellationToken);
        var opportunityIds = sourceLinks.Select(l => l.OpportunityId).ToList();
        var targetLinks = await links.Where(l => l.ContactId == targetId && opportunityIds.Contains(l.OpportunityId))
            .ToDictionaryAsync(l => l.OpportunityId, cancellationToken);
        foreach (var link in sourceLinks)
        {
            if (!targetLinks.TryGetValue(link.OpportunityId, out var twin))
            {
                link.ContactId = targetId;
                link.Touch();
                MergeSupport.AddImpact(impacts, "Fırsat kişisi taşınır", 1);
                continue;
            }

            var roles = twin.RoleList.Union(link.RoleList, StringComparer.Ordinal).ToList();
            twin.Roles = roles.Count > 0 ? string.Join(',', roles) : null;
            twin.IsPrimary |= link.IsPrimary;
            twin.Note = JoinNotes(twin.Note, link.Note);
            twin.Touch();
            links.Remove(link);
            MergeSupport.AddImpact(impacts, "Fırsat kişisi hedefteki kayıtla birleşir", 1);
        }
    }

    private static string? JoinNotes(string? target, string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || source == target)
        {
            return target;
        }

        var joined = string.IsNullOrWhiteSpace(target) ? source : $"{target}\n{source}";
        return joined.Length > OpportunityContact.NoteMaxLength ? joined[..OpportunityContact.NoteMaxLength] : joined;
    }

    // Hedef kampanyada zaten varsa kaynak satırı olduğu gibi kalır: çalıştırma sonucu ve sayaçlar geçmiş kayıttır.
    private static async Task MoveCampaignTargetsAsync(
        IModuleData data, string targetType, Guid sourceId, Guid targetId, List<MergeImpact> impacts, CancellationToken cancellationToken)
    {
        var targets = data.Set<QuickCampaignTarget>();
        var taken = (await targets.AsNoTracking().Where(t => t.TargetType == targetType && t.TargetId == targetId)
            .Select(t => t.QuickCampaignId).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var target in await targets.Where(t => t.TargetType == targetType && t.TargetId == sourceId).ToListAsync(cancellationToken))
        {
            if (taken.Contains(target.QuickCampaignId))
            {
                continue;
            }

            target.TargetId = targetId;
            target.Touch();
            MergeSupport.AddImpact(impacts, "Hızlı kampanya hedefi taşınır", 1);
        }
    }

    // Daha önce kaynağa birleştirilmiş kayıtların izi de hedefe döner (A→B→C zinciri tek adımda çözülür).
    private static async Task MoveTracesAsync(
        IModuleData data, string entityKey, Guid sourceId, Guid targetId, CancellationToken cancellationToken)
    {
        foreach (var trace in await data.Set<MergedRecord>()
            .Where(m => m.EntityKey == entityKey && m.TargetId == sourceId).ToListAsync(cancellationToken))
        {
            trace.TargetId = targetId;
            trace.Touch();
        }
    }
}
