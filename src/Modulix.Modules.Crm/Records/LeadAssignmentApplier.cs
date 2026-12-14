using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Leads;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Atama kurallarını mevcut sahipsiz adaylara elle uygular (<c>POST /api/crm/leads/apply-assignment-rules</c>). Adaylar kayıt boru hattından
/// okunur (çağıranın kapsamı geçerlidir); her atama, iş akışı kapısı <c>crm.leads.assign</c> iziyle açılarak boru hattından güncelleme olur
/// (denetim kaydı, olay ve atama e-postası dahil). <c>assignedByRuleId</c> sunucu yazar. Yalnızca sahipsiz ve açık adaylar atanır.
/// </summary>
internal sealed class LeadAssignmentApplier(CrmStoreContext context, IRecordPipeline pipeline, LeadWorkflowGate gate)
{
    /// <summary>Kimlik verilmezse işlenen sahipsiz aday sayısı üst sınırı.</summary>
    public const int DefaultBatch = 200;

    public async Task<(int Assigned, int Skipped)> ApplyAsync(IReadOnlyList<Guid>? ids, CancellationToken cancellationToken)
    {
        List<RecordData> candidates = [];
        int skipped = 0;
        if (ids is { Count: > 0 })
        {
            List<Guid> distinct = [.. ids.Distinct()];
            // Sınırı aşan kimlikler işlenmez; sessizce düşmesin diye atlanan sayısına eklenir.
            skipped += Math.Max(0, distinct.Count - DefaultBatch);
            foreach (Guid id in distinct.Take(DefaultBatch))
            {
                RecordResult<RecordData> found = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Lead, id), cancellationToken);
                if (found.IsSuccess)
                {
                    candidates.Add(found.Value!);
                }
                else
                {
                    skipped++;
                }
            }
        }
        else
        {
            RecordResult<RecordPage> page = await pipeline.QueryAsync(new RecordQuery(CrmModule.Entities.Lead, 1, DefaultBatch, null,
                new Dictionary<string, string> { ["unassigned"] = "true" }), cancellationToken);
            if (page.IsSuccess)
            {
                candidates.AddRange(page.Value!.Items);
            }
        }

        int assigned = 0;
        foreach (RecordData lead in candidates)
        {
            if (await AssignOneAsync(lead, cancellationToken))
            {
                assigned++;
            }
            else
            {
                skipped++;
            }
        }

        return (assigned, skipped);
    }

    private async Task<bool> AssignOneAsync(RecordData lead, CancellationToken cancellationToken)
    {
        string? Text(string name) => lead.Values[name]?.GetValue<string>();

        if (Text("ownerId") is not null || !LeadStatus.IsOpen(Text("status") ?? LeadStatus.New))
        {
            return false;
        }

        // Sahiplik yanıttaki değere bırakılmaz: alan çağırana gizliyse boş görünür ve sahibi dolu aday ezilirdi.
        if (!await context.Data.Set<Lead>().AsNoTracking().AnyAsync(l => l.Id == lead.Id && l.OwnerId == null, cancellationToken))
        {
            return false;
        }

        Guid? campaignId = Guid.TryParse(Text("campaignId"), out Guid parsed) ? parsed : null;
        AssignmentFacts facts = new(Text("source"), Text("industry"), Text("city"), Text("country"), campaignId, Text("priority"));
        if (await LeadAssignmentEngine.ChooseAsync(context, facts, cancellationToken) is not { } choice)
        {
            return false;
        }

        JsonObject values = new()
        {
            ["ownerId"] = choice.UserId.ToString(),
            ["assignedAt"] = context.Now.ToString("O", CultureInfo.InvariantCulture),
            ["assignedByRuleId"] = choice.RuleId.ToString(),
        };
        using IDisposable open = gate.Open(CrmModule.Permissions.LeadsAssign);
        RecordResult<RecordData> result = await pipeline.UpdateAsync(
            new RecordCommand(CrmModule.Entities.Lead, lead.Id, values, lead.Version) { Reason = LeadEventReasons.Assigned }, cancellationToken);
        return result.IsSuccess;
    }
}
