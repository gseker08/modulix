using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Records;

namespace Modulix.Modules.Crm.Sequences;

/// <summary>Alıcı: adres kayıtta yoksa ya da kullanıcıya gizliyse boştur.</summary>
internal sealed record SequenceEmailRecipient(string? Email, string? Name);

/// <summary>
/// Sıra e-postasının alıcısını sunucuda çözer: müşteri adayında adayın, fırsatta ilgili kişinin e-postası. Kayıtlar boru hattından okunur
/// (izin, veri kapsamı ve gizli alan uygulanır); istemciden adres alınmaz.
/// </summary>
internal sealed class SequenceEmailRecipients(IRecordPipeline pipeline)
{
    public async Task<RecordResult<SequenceEmailRecipient>> ResolveAsync(Guid? leadId, Guid? opportunityId, CancellationToken cancellationToken)
    {
        if (leadId is { } lead)
        {
            return await ReadAsync(CrmModule.Entities.Lead, lead, cancellationToken);
        }

        var opportunity = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Opportunity, opportunityId!.Value), cancellationToken);
        if (!opportunity.IsSuccess)
        {
            return RecordResult<SequenceEmailRecipient>.Fail(opportunity.Error!);
        }

        return Guid.TryParse(Text(opportunity.Value!.Values, "contactId"), out var contactId)
            ? await ReadAsync(CrmModule.Entities.Contact, contactId, cancellationToken)
            : RecordResult<SequenceEmailRecipient>.Ok(new SequenceEmailRecipient(null, null));
    }

    private async Task<RecordResult<SequenceEmailRecipient>> ReadAsync(string entityKey, Guid id, CancellationToken cancellationToken)
    {
        var read = await pipeline.GetAsync(new RecordRef(entityKey, id), cancellationToken);
        if (!read.IsSuccess)
        {
            return RecordResult<SequenceEmailRecipient>.Fail(read.Error!);
        }

        var values = read.Value!.Values;
        string name = string.Join(' ', new[] { Text(values, "firstName"), Text(values, "lastName") }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return RecordResult<SequenceEmailRecipient>.Ok(new SequenceEmailRecipient(Text(values, "email"), name.Length == 0 ? null : name));
    }

    private static string? Text(JsonObject values, string key) =>
        values[key]?.GetValue<string>() is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
