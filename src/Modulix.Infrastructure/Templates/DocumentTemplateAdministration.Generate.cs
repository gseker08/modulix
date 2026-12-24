using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Files;
using Modulix.Core.Records;
using Modulix.Core.Modules;
using Modulix.Core.Settings;
using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;

namespace Modulix.Infrastructure.Templates;

/// <summary>
/// Kayıttan belge üretimi (ADR-0066 dilim d4). Kayıt, çağıranın yetkisiyle kayıt boru hattından okunur (e-posta şablonuyla aynı kaynak);
/// istemci alan değeri ya da hazır HTML göndermez. Göremediği alan boş basılır. Destek erişimi ve salt okunur oturum belge üretemez.
/// </summary>
internal sealed partial class DocumentTemplateAdministration
{
    public async Task<IReadOnlyList<DocumentTemplateChoice>> AvailableAsync(string? entityKey, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureCanReadTemplatesAsync(cancellationToken);
        string key = entityKey?.Trim() ?? string.Empty;
        if (modules.FindAutomationEntity(key) is not { } entity
            || !await guard.CanUseEntityAsync(entity.ModuleKey, entity.Entity.ReadPermission, cancellationToken)
            || !await license.AllowsAsync(tenant.TenantId, entity.ModuleKey, write: false, cancellationToken))
        {
            return [];
        }

        List<DocumentTemplate> rows = await (await VisibleAsync(tenant, cancellationToken))
            .Where(t => t.EntityKey == key && t.Status == TemplateStatus.Active)
            .OrderBy(t => t.Name).ThenBy(t => t.Id).ToListAsync(cancellationToken);
        List<Guid> ids = [.. rows.Select(t => t.Id)];
        ILookup<Guid, string> available = (await db.DocumentTemplateTexts.AsNoTracking().Where(t => ids.Contains(t.TemplateId))
            .Select(t => new { t.TemplateId, t.Language }).ToListAsync(cancellationToken)).ToLookup(t => t.TemplateId, t => t.Language);
        return [.. rows.Select(t => new DocumentTemplateChoice(t.Id, t.Name, t.DocumentKind, [.. available[t.Id].Order(StringComparer.Ordinal)]))];
    }

    public async Task<DocumentFillPreview?> PreviewGenerationAsync(Guid id, DocumentGenerateInput input, CancellationToken cancellationToken) =>
        await FillAsync(RequireTenant(), id, input, cancellationToken) is { } filled
            ? new DocumentFillPreview(filled.Language, filled.FileName, filled.BodyHtml, filled.HeaderText, filled.FooterText)
            : null;

    public async Task<DocumentGenerationResult?> GenerateAsync(Guid id, DocumentGenerateInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FillAsync(tenant, id, input, cancellationToken) is not { } filled)
        {
            return null;
        }

        DocumentTemplate template = filled.Template;
        if (input.Attach)
        {
            // Ekleyemeyecek olan için belge hiç çizilmez; kalan denetimler (sınır, yinelenen içerik) dosya servisindedir.
            await EnsureCanAttachAsync(tenant, template.EntityKey, cancellationToken);
        }

        byte[]? logo = template.ShowLogo ? (await logos.GetAsync(cancellationToken))?.Data : null;
        byte[] content = await renderer.RenderAsync(
            new DocumentRenderModel(
                template.Name, filled.BodyHtml, filled.HeaderText, filled.FooterText, template.MarginMm, logo,
                template.ShowPageNumber ? catalog.Get(filled.Language, "templates.document.page-number", "{0}", "{1}") : null,
                Watermark: null),
            cancellationToken);

        // Denetim girdisi eklemeden önce kuyruğa girer: dosya kaydıyla aynı SaveChanges'te yazılır, ekleme reddedilirse hiçbir şey kaydedilmez.
        audit.Add(new AuditEntry(
            tenant.TenantId, tenant.UserId, CoreModule.AuditedEntityKeys.DocumentGeneration, template.Id, AuditAction.Created,
            RecordDiff.Compute(null, new JsonObject
            {
                ["template"] = template.Name,
                ["entityKey"] = template.EntityKey,
                ["recordId"] = input.RecordId.ToString(),
                ["language"] = filled.Language,
                ["fileName"] = filled.FileName,
                ["attached"] = input.Attach,
            }),
            ExecutionSource.Api, Activity.Current?.TraceId.ToString()));

        if (input.Attach)
        {
            using MemoryStream stream = new(content, writable: false);
            RecordResult<StoredFileInfo> added = await files.AddGeneratedAsync(
                new RecordRef(template.EntityKey, input.RecordId), filled.FileName, stream, cancellationToken);
            if (added.Error is { } error)
            {
                return new DocumentGenerationResult(null, filled.Language, error);
            }
        }
        else
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return new DocumentGenerationResult(new DocumentFile(content, filled.FileName), filled.Language, null);
    }

    private async Task<Filled?> FillAsync(TenantContext tenant, Guid id, DocumentGenerateInput input, CancellationToken cancellationToken)
    {
        await guard.EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureCanReadTemplatesAsync(cancellationToken);
        if (await (await VisibleAsync(tenant, cancellationToken)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        if (template.Status != TemplateStatus.Active)
        {
            throw new TemplateValidationException(TemplateMessages.NotActive);
        }

        if (!string.IsNullOrWhiteSpace(input.EntityKey) && input.EntityKey.Trim() != template.EntityKey)
        {
            throw new TemplateValidationException(TemplateMessages.DocumentEntityMismatch, "entityKey");
        }

        string? requested = string.IsNullOrWhiteSpace(input.Language) ? null : input.Language.Trim();
        if (requested is not null && !TemplateRules.IsKnownLanguage(requested))
        {
            throw new TemplateValidationException(TemplateMessages.LanguageInvalid(requested), "language");
        }

        if (modules.FindAutomationEntity(template.EntityKey) is not { } entity
            || !await license.AllowsAsync(tenant.TenantId, entity.ModuleKey, write: false, cancellationToken))
        {
            throw new TemplateValidationException(TemplateMessages.EntityUnknown(template.EntityKey));
        }

        RecordRef reference = new(template.EntityKey, input.RecordId);
        if (await recipients.FindAsync(tenant.UserId, cancellationToken) is not { } user
            || await recipients.ReadRecordAsync(user, reference, cancellationToken) is not { } record)
        {
            return null;
        }

        if (requested is null
            && correspondents.FirstOrDefault(c => c.EntityKeys.Contains(template.EntityKey)) is { } correspondent
            && await correspondent.FindAsync(reference, cancellationToken) is { } contact)
        {
            requested = (await languages.ForContactAsync(contact.PersonId, contact.PartyId, cancellationToken)).Language;
        }

        List<DocumentTemplateText> texts = await db.DocumentTemplateTexts.AsNoTracking().Where(t => t.TemplateId == template.Id).ToListAsync(cancellationToken);
        string tenantDefault = await settings.GetValueAsync(CoreModule.SettingKeys.Language, cancellationToken);
        string? chosen = TemplateRules.ChooseLanguage(requested, tenantDefault, [.. texts.Select(t => t.Language)]);
        if (chosen is null || texts.SingleOrDefault(t => t.Language == chosen) is not { } text)
        {
            throw new TemplateValidationException(TemplateMessages.DocumentTextsRequired);
        }

        TimeZoneInfo zone = RegionalTime.Find(await settings.GetValueAsync(CoreModule.SettingKeys.TimeZone, cancellationToken));
        Dictionary<string, string> values = new(StringComparer.Ordinal)
        {
            [DocumentTemplateRules.DocumentDate] = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            [DocumentTemplateRules.DocumentPreparedBy] = user.DisplayName,
            [DocumentTemplateRules.CompanyName] = await DefaultCompanyNameAsync(cancellationToken),
        };

        HashSet<string> used = [.. TemplateRules.Placeholders(text.BodyHtml), .. TemplateRules.Placeholders(text.HeaderText), .. TemplateRules.Placeholders(text.FooterText)];
        foreach (AutomationFieldDefinition field in modules.AutomationFieldsOf(template.EntityKey))
        {
            string key = TemplateRules.FieldPrefix + field.Name;
            if (used.Contains(key) && (field.ReadPermission is null || await access.HasPermissionAsync(field.ReadPermission, cancellationToken)))
            {
                values[key] = await FormatAsync(field, record, chosen, zone, cancellationToken);
            }
        }

        string? Resolve(string key) => values.GetValueOrDefault(key);

        // Kalemler yalnız kayıt çağıranın yetkisiyle okunabildikten sonra istenir (sözleşme yetki denetlemez).
        RecordLineSet? lines = null;
        if (DocumentLineRows.HasRows(text.BodyHtml) && FindLineItems(template.EntityKey) is { } provider)
        {
            lines = await provider.ReadAsync(reference, new LocalizedTexts(chosen, catalog), cancellationToken);
            if (lines is null)
            {
                return null;
            }
        }

        string body = DocumentTemplateRules.Clean(DocumentLineRows.Expand(text.BodyHtml, lines?.Lines ?? [], Resolve, lines?.Note));
        if (body.Length > DocumentHtml.MaxBodyLength)
        {
            throw new TemplateValidationException(TemplateMessages.DocumentTooManyPages(IDocumentRenderer.MaxPages));
        }

        return new Filled(
            template, chosen, FileName(input.FileName, entity.Entity.LabelField, record, template.Name), body,
            MarginLine(text.HeaderText, Resolve, DocumentTemplateText.HeaderTextMaxLength),
            MarginLine(text.FooterText, Resolve, DocumentTemplateText.FooterTextMaxLength));
    }

    /// <summary>Üst/alt bilgi: kayıt değeriyle dolan metin de tek satıra indirilir ve alan sınırına kırpılır.</summary>
    private static string MarginLine(string text, Func<string, string?> resolve, int maxLength)
    {
        string line = DocumentTemplateRules.PlainLine(DocumentRenderModel.Fill(text, resolve, html: false));
        if (line.Length <= maxLength)
        {
            return line;
        }

        // Vekil çift ortadan bölünmez.
        return line[..(char.IsHighSurrogate(line[maxLength - 1]) ? maxLength - 1 : maxLength)];
    }

    private async Task EnsureCanAttachAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken)
    {
        if (!await recordAccess.CanAsync(entityKey, RecordOperation.Update, cancellationToken))
        {
            throw new TemplateForbiddenException(ServerMessages.File.UpdateRequired);
        }

        if (!await license.IsWritableAsync(tenant.TenantId, entityKey[..entityKey.IndexOf('.', StringComparison.Ordinal)], cancellationToken))
        {
            throw new TemplateForbiddenException(ServerMessages.File.LicenseReadOnly);
        }
    }

    private async Task<string> FormatAsync(
        AutomationFieldDefinition field, RecordData record, string language, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        JsonNode? node = Read(record.Values, field.Name);
        switch (field.Type)
        {
            case AutomationFieldType.Money:
                return DocumentValueFormatter.Money(node, field.CurrencyField is { } currency ? Read(record.Values, currency) : null);
            case AutomationFieldType.Number:
                return DocumentValueFormatter.Number(node);
            case AutomationFieldType.Date:
                return DocumentValueFormatter.Date(node);
            case AutomationFieldType.DateTime:
                return DocumentValueFormatter.DateTime(node, zone);
            case AutomationFieldType.Lookup:
                if (field.LookupKey is not { } lookup || !Guid.TryParse(DocumentValueFormatter.Text(node), out Guid id))
                {
                    return string.Empty;
                }

                RecordResult<IReadOnlyList<LookupLabel>> labels = await lookups.ResolveAsync(lookup, [id], cancellationToken);
                return labels.Value?.FirstOrDefault(l => l.Id == id && !l.Unavailable)?.Label ?? string.Empty;
            default:
                if (field.Options.Count == 0)
                {
                    return TemplateFiller.Format(node, language) ?? string.Empty;
                }

                // Seçim alanı: saklanan anahtar değil etiketi basılır (çoklu seçimde virgülle).
                // Dizi dışındaki değer yeni bir JsonArray'e eklenemez (düğümün zaten üst düğümü var).
                IEnumerable<JsonNode?> selected = node is JsonArray array ? array : new[] { node };
                return string.Join(", ", selected
                    .Select(item => field.Options.FirstOrDefault(o => o.Key == DocumentValueFormatter.Text(item)))
                    .OfType<AutomationOption>()
                    .Select(o => catalog.Bundle(language).GetValueOrDefault(MetadataTexts.OptionKey(field.EntityKey, field.Name, o.Key), o.Label)));
        }
    }

    private static JsonNode? Read(JsonObject values, string path)
    {
        JsonNode? node = values;
        foreach (string part in path.Split('.'))
        {
            if (node is not JsonObject obj || !obj.TryGetPropertyValue(part, out node))
            {
                return null;
            }
        }

        return node;
    }

    /// <summary>
    /// Verilen dosya adı dosya kurallarıyla denetlenir; boşsa "kayıt etiketi + şablon adı" (noktalar boşluk olur: varsayılan ad
    /// yürütülebilir uzantı kuralına takılmaz). Uzantı her zaman .pdf'tir.
    /// </summary>
    private static string FileName(string? requested, string? labelField, RecordData record, string templateName)
    {
        string name = requested?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            string? label = labelField is null ? null : DocumentValueFormatter.Text(Read(record.Values, labelField));
            string stem = $"{label} {templateName}".Trim();
            name = string.Concat(stem.Select(c => c is '.' or '/' or '\\' || char.IsControl(c) ? ' ' : c)).Trim();
            name = name.Length > 120 ? name[..120].TrimEnd() : name;
        }

        if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            name += ".pdf";
        }

        (string? safe, _, ServerMessage? error) = FileRules.Validate(name, "%PDF-1.7"u8, 1, long.MaxValue);
        return error is null ? safe! : throw new TemplateValidationException(error, "fileName");
    }

    private async Task EnsureCanReadTemplatesAsync(CancellationToken cancellationToken)
    {
        if (!await access.HasPermissionAsync(CoreModule.Permissions.ReadTemplates, cancellationToken))
        {
            throw new TemplateForbiddenException(TemplateMessages.DocumentReadRequired);
        }
    }

    private async Task<string> DefaultCompanyNameAsync(CancellationToken cancellationToken) =>
        await db.Companies.AsNoTracking().OrderByDescending(c => c.IsDefault).ThenBy(c => c.Name)
            .Select(c => c.Name).FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

    private sealed record Filled(
        DocumentTemplate Template, string Language, string FileName, string BodyHtml, string HeaderText, string FooterText);
}
