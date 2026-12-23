using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Modules.Crm.Contracts.Duplicates;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Mükerrer denetimi sözleşmesinin CRM uygulaması: <c>crm.duplicate-detection.on-import</c> açıksa ve türde yayınlı kural varsa satırı kural motoruyla arar.
/// Motor kayıt boru hattıyla çalıştığından kapsam ve alan yetkisi çağıranınkidir; göremediği kaydın adı döndürülmez.
/// </summary>
internal sealed class CrmDuplicateCheck(DuplicateRuleEngine engine, ITenantSettingReader settings, ICurrentAccess access) : ICrmDuplicateCheck
{
    public async Task<bool> IsApplicableAsync(string entityKey, CancellationToken cancellationToken) =>
        TypeOf(entityKey) is { } type
        && await access.IsModuleEnabledAsync(CrmModule.ModuleKey, cancellationToken)
        && await DuplicateDetectionSettings.EnabledAsync(settings, CrmModule.SettingKeys.DuplicateDetectionOnImport, cancellationToken)
        && await engine.HasPublishedAsync(type, cancellationToken);

    public async Task<CrmDuplicateCheckResult> CheckImportRowAsync(CrmDuplicateQuery query, CancellationToken cancellationToken)
    {
        if (TypeOf(query.EntityKey) is not { } type)
        {
            return CrmDuplicateCheckResult.NotApplicable;
        }

        if (!await access.IsModuleEnabledAsync(CrmModule.ModuleKey, cancellationToken))
        {
            return new CrmDuplicateCheckResult(false, [], Unavailable: true);
        }

        if (!await DuplicateDetectionSettings.EnabledAsync(settings, CrmModule.SettingKeys.DuplicateDetectionOnImport, cancellationToken)
            || !await engine.HasPublishedAsync(type, cancellationToken))
        {
            return CrmDuplicateCheckResult.NotApplicable;
        }

        DuplicateRuleOutcome outcome = await engine.FindAsync(type, query.Values, null, cancellationToken);
        if (outcome.Error is not null)
        {
            return new CrmDuplicateCheckResult(true, [], "Mükerrer denetimi yapılamadı.");
        }

        // Bir kayıt birden çok kurala uyarsa her kural ayrı isabettir; ad yalnızca kayıt sonucunda görünüyorsa (kapsam, alan yetkisi) verilir.
        List<CrmDuplicateMatch> matches = [];
        foreach (DuplicateRuleHit hit in outcome.Hits)
        {
            string? name = VisibleName(type, hit.Item);
            matches.AddRange(hit.RuleNames.Select(rule => new CrmDuplicateMatch(rule, name)));
        }

        return new CrmDuplicateCheckResult(true, matches);
    }

    private static string? TypeOf(string entityKey) => entityKey switch
    {
        CrmModule.Entities.Company => DuplicateRuleTypes.Company,
        CrmModule.Entities.Contact => DuplicateRuleTypes.Contact,
        CrmModule.Entities.Lead => DuplicateRuleTypes.Lead,
        _ => null,
    };

    private static string? VisibleName(string type, RecordData item)
    {
        static string? Text(RecordData data, string key) =>
            data.Values[key] is System.Text.Json.Nodes.JsonValue node && node.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

        string? name = type == DuplicateRuleTypes.Company
            ? Text(item, "name")
            : string.Join(' ', new[] { Text(item, "firstName"), Text(item, "lastName") }.Where(p => p is not null));
        return string.IsNullOrWhiteSpace(name) ? (type == DuplicateRuleTypes.Lead ? Text(item, "subject") : null) : name;
    }
}
