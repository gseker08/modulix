using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Customization;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Customization;

/// <summary>
/// Form düzenleri (ADR-0021). Etkin düzen = modülün tanımı + firmanın satırı (varsa) + özel alanlar. Boru hattına firmanın
/// eklediği zorunlu alanları verir (<see cref="IFormLayoutProvider"/>); kayıt türü başına istekte bir kez okunur.
/// Satır silinmez: "varsayılana dön" JSON'u boşaltır ve sürümü ilerletir.
/// </summary>
internal sealed class FormLayoutService(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    ModuleCatalog catalog,
    IModuleEntitlements entitlements,
    ICustomFieldProvider customFields,
    IAuditWriter audit,
    IRequestLanguage language,
    ITextCatalog texts,
    Modulix.Core.Contracts.Modules.IFeatureAccess features) : IFormLayoutService, IFormLayoutProvider
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<(Guid TenantId, string EntityKey), IReadOnlySet<string>> requiredCache = [];

    public async Task<IReadOnlySet<string>> GetRequiredFieldsAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken)
    {
        if (requiredCache.TryGetValue((tenant.TenantId, entityKey), out var cached))
        {
            return cached;
        }

        IReadOnlySet<string> required = new HashSet<string>();
        if (catalog.FindForm(entityKey) is { } found)
        {
            var row = await db.FormLayouts.AsNoTracking().SingleOrDefaultAsync(l => l.EntityKey == entityKey, cancellationToken);
            if (row?.LayoutJson is not null)
            {
                var custom = await customFields.GetFieldsAsync(tenant, entityKey, cancellationToken);
                var resolved = await ResolveOpenAsync(found.Form, custom, row, cancellationToken);
                required = FormLayoutRules.ExtraRequired(resolved);
            }
        }

        requiredCache[(tenant.TenantId, entityKey)] = required;
        return required;
    }

    public async Task<IReadOnlyList<FormLayoutInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        var enabled = await entitlements.GetEnabledAsync(tenant.TenantId, cancellationToken);
        var rows = await db.FormLayouts.AsNoTracking().ToListAsync(cancellationToken);
        var bundle = await TextsAsync(cancellationToken);
        var result = new List<FormLayoutInfo>();
        foreach (var (moduleKey, form) in catalog.Forms.Where(f => catalog.IsEnabled(f.ModuleKey, enabled)))
        {
            // Kapalı bölümün (ADR-0062) formu tasarım ekranında görünmez.
            if (!await features.IsEntityOpenAsync(form.EntityKey, cancellationToken))
            {
                continue;
            }

            var custom = await customFields.GetFieldsAsync(tenant, form.EntityKey, cancellationToken);
            var resolved = await ResolveOpenAsync(form, custom, rows.FirstOrDefault(r => r.EntityKey == form.EntityKey), cancellationToken);
            result.Add(FormLayoutRules.Localize(resolved, form, bundle));
        }

        return result;
    }

    public async Task<FormLayoutInfo?> FindAsync(string entityKey, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        if (await FindEnabledAsync(entityKey, tenant, cancellationToken) is not { } form)
        {
            return null;
        }

        var row = await db.FormLayouts.AsNoTracking().SingleOrDefaultAsync(l => l.EntityKey == entityKey, cancellationToken);
        var resolved = await ResolveOpenAsync(form, await customFields.GetFieldsAsync(tenant, entityKey, cancellationToken), row, cancellationToken);
        return FormLayoutRules.Localize(resolved, form, await TextsAsync(cancellationToken));
    }

    public Task<RecordResult<FormLayoutInfo>> SaveAsync(string entityKey, FormLayoutInput input, long version, CancellationToken cancellationToken) =>
        WriteAsync(entityKey, input, version, cancellationToken);

    public Task<RecordResult<FormLayoutInfo>> ResetAsync(string entityKey, long version, CancellationToken cancellationToken) =>
        WriteAsync(entityKey, null, version, cancellationToken);

    private async Task<RecordResult<FormLayoutInfo>> WriteAsync(string entityKey, FormLayoutInput? input, long version, CancellationToken cancellationToken)
    {
        var tenant = RequireTenant();
        if (await FindEnabledAsync(entityKey, tenant, cancellationToken) is not { } form)
        {
            return RecordResult<FormLayoutInfo>.Fail(RecordErrorCode.NotFound, ServerMessages.Form.NotFound);
        }

        var custom = await customFields.GetFieldsAsync(tenant, entityKey, cancellationToken);
        var bundle = await TextsAsync(cancellationToken);
        var existing = await db.FormLayouts.AsNoTracking().SingleOrDefaultAsync(l => l.EntityKey == entityKey, cancellationToken);
        if (input is not null)
        {
            // Okurun dilinde gösterilen varsayılan sekme/bölüm adları Türkçe kaynağa döner (değiştirilmiş ad firmanın verisidir).
            input = FormLayoutRules.Delocalize(input, form, bundle);
            input = await WithClosedFieldsAsync(form, custom, input, existing, cancellationToken);
            var errors = FormLayoutRules.Validate(form, custom, input);
            if (errors.Count > 0)
            {
                return RecordResult<FormLayoutInfo>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Form.LayoutInvalid, errors);
            }
        }

        var row = await db.FormLayouts.SingleOrDefaultAsync(l => l.EntityKey == entityKey, cancellationToken);
        if ((row?.Version ?? 0) != version)
        {
            return Conflict(row?.Version ?? 0, version);
        }

        var before = await ResolveOpenAsync(form, custom, row, cancellationToken);
        var created = row is null;
        if (created && input is null)
        {
            return RecordResult<FormLayoutInfo>.Ok(FormLayoutRules.Localize(before, form, bundle));
        }

        if (row is null)
        {
            row = new TenantFormLayout(entityKey);
            db.FormLayouts.Add(row);
        }

        row.Set(input is null ? null : JsonSerializer.Serialize(input, Json), tenant.UserId);
        var after = await ResolveOpenAsync(form, custom, row, cancellationToken);
        audit.Add(new AuditEntry(
            tenant.TenantId,
            tenant.UserId,
            CoreModule.AuditedEntityKeys.FormLayout,
            row.Id,
            created ? AuditAction.Created : AuditAction.Updated,
            RecordDiff.Compute(created ? null : Snapshot(before), Snapshot(after)),
            ExecutionSource.Api,
            Activity.Current?.TraceId.ToString()));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Eşzamanlı yazım: aynı sürümden başlayan ikinci kayıt (eşzamanlılık belirteci ya da tekil anahtar) çakışmadır.
            return Conflict(version + 1, version);
        }

        requiredCache.Remove((tenant.TenantId, entityKey));
        return RecordResult<FormLayoutInfo>.Ok(FormLayoutRules.Localize(after, form, bundle));
    }

    private IReadOnlyDictionary<string, string>? bundle;

    private async ValueTask<IReadOnlyDictionary<string, string>> TextsAsync(CancellationToken cancellationToken) =>
        bundle ??= texts.Bundle(await language.GetAsync(cancellationToken));

    // Etkin düzen, kapalı bölümün türüne referans veren alanlar çıkarılmış halde (ADR-0062): yerleşim satırda durur, görünümden süzülür.
    private async Task<FormLayoutInfo> ResolveOpenAsync(
        FormDefinition form, IReadOnlyList<CustomFieldInfo> custom, TenantFormLayout? row, CancellationToken cancellationToken)
    {
        var layout = Resolve(form, custom, row);
        var closedKeys = catalog.ClosedFieldKeys(form.EntityKey, await features.ClosedFeaturesAsync(cancellationToken));
        return FormLayoutRules.WithoutFields(layout, closedKeys);
    }

    // Arayüz süzülmüş düzeni geri gönderir; kapalı bölüme referans veren alanların yerleşimi (kayıtlı ya da varsayılan) korunur,
    // bölüm açılınca alan kaybolmadan döner.
    private async Task<FormLayoutInput> WithClosedFieldsAsync(
        FormDefinition form, IReadOnlyList<CustomFieldInfo> custom, FormLayoutInput input, TenantFormLayout? row, CancellationToken cancellationToken)
    {
        // Lookup tanımındaki alan yazımı formdakinden harf düzeyinde farklı olabilir; karşılaştırma büyük/küçük harfe duyarsızdır.
        var closedKeys = catalog.ClosedFieldKeys(form.EntityKey, await features.ClosedFeaturesAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (closedKeys.Count == 0)
        {
            return input;
        }

        var stored = row?.LayoutJson is null ? null : Parse(row.LayoutJson);
        var defaults = FormLayoutRules.Resolve(form, custom, null, 0).Fields;
        var present = input.Fields.Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var firstSection = input.Sections.Count > 0 ? input.Sections[0].Key : string.Empty;
        var kept = new List<FormFieldInput>(input.Fields);
        foreach (FormFieldLayout field in defaults.Where(f => closedKeys.Contains(f.Key) && !present.Contains(f.Key)))
        {
            FormFieldInput? old = stored?.Fields.FirstOrDefault(f => string.Equals(f.Key, field.Key, StringComparison.OrdinalIgnoreCase));
            FormFieldInput candidate = old ?? new FormFieldInput(field.Key, field.Section, field.Span, field.Required, Visible: true);
            string section = input.Sections.Any(s => s.Key == candidate.Section) ? candidate.Section : firstSection;
            kept.Add(candidate with { Section = section });
        }

        return input with { Fields = kept };
    }

    private static FormLayoutInfo Resolve(FormDefinition form, IReadOnlyList<CustomFieldInfo> custom, TenantFormLayout? row) =>
        FormLayoutRules.Resolve(form, custom, row?.LayoutJson is null ? null : Parse(row.LayoutJson), row?.Version ?? 0);

    private static FormLayoutInput? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<FormLayoutInput>(json, Json);
        }
        catch (JsonException)
        {
            // Bozuk satır düzeni kilitlemez: tanım geçerli olur; bir sonraki kayıt satırı düzeltir.
            return null;
        }
    }

    private async Task<FormDefinition?> FindEnabledAsync(string entityKey, TenantContext tenant, CancellationToken cancellationToken)
    {
        if (catalog.FindForm(entityKey) is not { } found)
        {
            return null;
        }

        var enabled = await entitlements.GetEnabledAsync(tenant.TenantId, cancellationToken);
        return catalog.IsEnabled(found.ModuleKey, enabled) && await features.IsEntityOpenAsync(entityKey, cancellationToken) ? found.Form : null;
    }

    private static JsonObject Snapshot(FormLayoutInfo info) => new()
    {
        ["form"] = info.DisplayName,
        ["tabs"] = string.Join(", ", info.Tabs.Select(t => t.Label)),
        ["sections"] = string.Join(", ", info.Sections.Select(s => s.Label)),
        ["required"] = string.Join(", ", info.Fields.Where(f => f.Required && !f.DefaultRequired).Select(f => f.Label)),
        ["hidden"] = string.Join(", ", info.Fields.Where(f => !f.Visible).Select(f => f.Label)),
        ["source"] = info.Customized ? "Firma düzeni" : "Varsayılan",
    };

    private static RecordResult<FormLayoutInfo> Conflict(long current, long expected) => RecordResult<FormLayoutInfo>.Fail(
        RecordErrorCode.Conflict,
        $"Düzen siz düzenlerken değişti (beklenen sürüm {expected}, güncel sürüm {current}). Güncel halini alıp tekrar deneyin.");

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan form düzeni okunamaz.");
}
