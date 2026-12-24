using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Core.Settings;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;
using Modulix.Infrastructure.Files;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Templates;

/// <summary>
/// Belge şablonlarının firma yönetimi (ADR-0066 dilim d4). Görünürlük ve yazma kuralları e-posta şablonuyla ortaktır (<see cref="TemplateGuard"/>).
/// Metin satırlarının yabancı anahtarı tenant taşımadığı için metinler yalnızca görünürlük kuralıyla yüklenen şablon üzerinden okunur ve yazılır;
/// şablon kimliği istemci gövdesinden alınmaz. Denetim kaydı içerik taşımaz (yalnızca diller ve uzunluk özeti).
/// </summary>
internal sealed partial class DocumentTemplateAdministration(
    ModulixDbContext db, ModuleCatalog modules, ITenantContextAccessor tenantAccessor, IAuditWriter audit, TimeProvider time,
    TemplateGuard guard, IDocumentRenderer renderer, ITenantLogo logos, ITenantSettings settings, INotificationRecipients recipients,
    ITextCatalog catalog, ICurrentAccess access, IModuleLicense license, IRecipientLanguage languages, ILookupLabels lookups, IGeneratedFileStore files,
    IEnumerable<IRecordCorrespondent> correspondents, IEnumerable<IRecordLineItems> lineItems, IRecordAccess recordAccess, IRequestLanguage requestLanguage) : IDocumentTemplateAdministration
{
    public async Task<IReadOnlyList<DocumentTemplateView>> ListAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        List<DocumentTemplate> rows = await (await VisibleAsync(tenant, cancellationToken))
            .OrderBy(t => t.Name).ThenBy(t => t.Id).ToListAsync(cancellationToken);
        List<Guid> ids = [.. rows.Select(t => t.Id)];
        ILookup<Guid, DocumentTemplateText> texts = (await db.DocumentTemplateTexts.AsNoTracking()
            .Where(t => ids.Contains(t.TemplateId)).ToListAsync(cancellationToken)).ToLookup(t => t.TemplateId);
        return [.. rows.Select(t => ToView(t, texts[t.Id]))];
    }

    public async Task<DocumentTemplateCatalog> CatalogAsync(CancellationToken cancellationToken)
    {
        // Kayıt türü ve alan adları çağıranın arayüz dilindedir.
        Func<string, string, string> text = TemplateLabels.For(catalog, await requestLanguage.GetAsync(cancellationToken));
        List<TemplateEntityOption> entities = [];
        Dictionary<string, IReadOnlyList<TemplateFieldOption>> lineFields = new(StringComparer.Ordinal);
        foreach ((string moduleKey, var entity) in modules.AutomationEntities)
        {
            if (!await guard.CanUseEntityAsync(moduleKey, entity.ReadPermission, cancellationToken))
            {
                continue;
            }

            List<TemplateFieldOption> fields = [.. modules.AutomationFieldsOf(entity.EntityKey).Select(f => new TemplateFieldOption(
                f.Name, text(MetadataTexts.FieldKey(entity.EntityKey, f.Name), f.Label), f.Type.ToString()))];
            entities.Add(new TemplateEntityOption(
                entity.EntityKey, text(MetadataTexts.EntityKey(entity.EntityKey), entity.DisplayName), moduleKey, fields));
            if (FindLineItems(entity.EntityKey) is { } provider)
            {
                lineFields[entity.EntityKey] = [.. provider.Fields.Select(f => new TemplateFieldOption(
                    f.Name, text(f.TextKey, f.Label), nameof(AutomationFieldType.Text)))];
            }
        }

        return new DocumentTemplateCatalog(entities, DocumentTemplateRules.CommonFields, lineFields);
    }

    public async Task<DocumentTemplateView?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await (await VisibleAsync(tenant, cancellationToken)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        return ToView(template, await db.DocumentTemplateTexts.AsNoTracking().Where(t => t.TemplateId == template.Id).ToListAsync(cancellationToken));
    }

    public async Task<DocumentFile?> RenderSampleAsync(Guid id, string? language, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await (await VisibleAsync(tenant, cancellationToken)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        string? requested = string.IsNullOrWhiteSpace(language) ? null : language.Trim();
        if (requested is not null && !TemplateRules.IsKnownLanguage(requested))
        {
            throw new TemplateValidationException(TemplateMessages.LanguageInvalid(requested), "language");
        }

        List<DocumentTemplateText> texts = await db.DocumentTemplateTexts.AsNoTracking().Where(t => t.TemplateId == template.Id).ToListAsync(cancellationToken);
        string tenantDefault = await settings.GetValueAsync(CoreModule.SettingKeys.Language, cancellationToken);
        string? chosen = TemplateRules.ChooseLanguage(requested, tenantDefault, [.. texts.Select(t => t.Language)]);
        if (chosen is null || texts.SingleOrDefault(t => t.Language == chosen) is not { } text)
        {
            throw new TemplateValidationException(TemplateMessages.DocumentTextsRequired);
        }

        // Ortak alanlar kayda bağlı değildir: firma saatine göre bugün, hazırlayan çağıran, şirket varsayılan şirket (tenant süzgeçli).
        TimeZoneInfo zone = RegionalTime.Find(await settings.GetValueAsync(CoreModule.SettingKeys.TimeZone, cancellationToken));
        string today = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        string preparedBy = (await recipients.FindAsync(tenant.UserId, cancellationToken))?.DisplayName ?? string.Empty;
        string company = await DefaultCompanyNameAsync(cancellationToken);
        // Yer tutucu etiketleri arayüz dilinde değil belgenin dilindedir.
        Func<string, string, string> label = TemplateLabels.For(catalog, chosen);
        Dictionary<string, string> labels = modules.AutomationFieldsOf(template.EntityKey).ToDictionary(
            f => TemplateRules.FieldPrefix + f.Name,
            f => $"[{label(MetadataTexts.FieldKey(template.EntityKey, f.Name), f.Label)}]",
            StringComparer.Ordinal);

        string? Resolve(string key) => key switch
        {
            DocumentTemplateRules.DocumentDate => today,
            DocumentTemplateRules.DocumentPreparedBy => preparedBy,
            DocumentTemplateRules.CompanyName => company,
            _ => labels.GetValueOrDefault(key, $"[{key}]"),
        };

        // Kalem satırı kayıt okunmadan iki sahte kalemle yinelenir; sıra dışındaki değerler alan adıdır.
        string bodyHtml = DocumentLineRows.HasRows(text.BodyHtml)
            ? DocumentLineRows.Expand(text.BodyHtml, SampleLines(template.EntityKey, label), Resolve, note: null)
            : DocumentRenderModel.Fill(text.BodyHtml, Resolve, html: true);

        byte[]? logo = template.ShowLogo ? (await logos.GetAsync(cancellationToken))?.Data : null;
        byte[] content = await renderer.RenderAsync(
            new DocumentRenderModel(
                template.Name,
                bodyHtml,
                DocumentRenderModel.Fill(text.HeaderText, Resolve, html: false),
                DocumentRenderModel.Fill(text.FooterText, Resolve, html: false),
                template.MarginMm,
                logo,
                template.ShowPageNumber ? catalog.Get(chosen, "templates.document.page-number", "{0}", "{1}") : null,
                catalog.Get(chosen, "templates.document.sample")),
            cancellationToken);

        string fileName = string.Concat(template.Name.Select(c => c is '/' or '\\' || char.IsControl(c) ? '-' : c));
        return new DocumentFile(content, fileName + ".pdf");
    }

    public async Task<DocumentTemplateView> CreateAsync(DocumentTemplateInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await guard.EnsureActiveMemberAsync(tenant, cancellationToken);
        await guard.EnsureCanWriteScopeAsync(input.Scope, cancellationToken);
        Validated valid = await ValidateAsync(input, cancellationToken);
        await EnsureBelowLimitAsync(cancellationToken);

        DocumentTemplate template = DocumentTemplate.Create(
            valid.Name, valid.EntityKey, valid.DocumentKind, input.Scope, valid.TeamId, input.Status,
            input.MarginMm, input.ShowLogo, input.ShowPageNumber, tenant.UserId, time.GetUtcNow());
        await EnsureNameFreeAsync(template, cancellationToken);
        List<DocumentTemplateText> texts = [.. valid.Texts.Select(t => new DocumentTemplateText(template.Id, t.Language, t.BodyHtml, t.HeaderText, t.FooterText))];
        return await AddAsync(tenant, template, texts, cancellationToken);
    }

    public async Task<DocumentTemplateView?> UpdateAsync(Guid id, DocumentTemplateInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindForWriteAsync(tenant, id, cancellationToken) is not { } template)
        {
            return null;
        }

        await guard.EnsureCanWriteScopeAsync(input.Scope, cancellationToken);
        EnsureVersion(template, expectedVersion);
        Validated valid = await ValidateAsync(input, cancellationToken);

        List<DocumentTemplateText> existing = await db.DocumentTemplateTexts.Where(t => t.TemplateId == template.Id).ToListAsync(cancellationToken);
        JsonObject before = Snapshot(template, existing);
        template.Update(
            valid.Name, valid.EntityKey, valid.DocumentKind, input.Scope, valid.TeamId, input.Status,
            input.MarginMm, input.ShowLogo, input.ShowPageNumber, tenant.UserId, time.GetUtcNow());
        await EnsureNameFreeAsync(template, cancellationToken);

        List<DocumentTemplateText> result = [];
        foreach (ValidText text in valid.Texts)
        {
            if (existing.SingleOrDefault(t => t.Language == text.Language) is { } row)
            {
                row.Set(text.BodyHtml, text.HeaderText, text.FooterText);
                result.Add(row);
            }
            else
            {
                DocumentTemplateText added = new(template.Id, text.Language, text.BodyHtml, text.HeaderText, text.FooterText);
                db.DocumentTemplateTexts.Add(added);
                result.Add(added);
            }
        }

        db.DocumentTemplateTexts.RemoveRange(existing.Where(t => !valid.Texts.Any(v => v.Language == t.Language)));
        AddAudit(tenant, template.Id, AuditAction.Updated, before, Snapshot(template, result));
        await SaveAsync(cancellationToken);
        return ToView(template, result);
    }

    public async Task<bool> DeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindForWriteAsync(tenant, id, cancellationToken) is not { } template)
        {
            return false;
        }

        EnsureVersion(template, expectedVersion);
        List<DocumentTemplateText> texts = await db.DocumentTemplateTexts.Where(t => t.TemplateId == template.Id).ToListAsync(cancellationToken);
        db.DocumentTemplateTexts.RemoveRange(texts);
        db.DocumentTemplates.Remove(template);
        AddAudit(tenant, template.Id, AuditAction.Deleted, Snapshot(template, texts), null);
        await SaveAsync(cancellationToken);
        return true;
    }

    public async Task<DocumentTemplateView?> CopyAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindForWriteAsync(tenant, id, cancellationToken) is not { } source)
        {
            return null;
        }

        await EnsureEntityAsync(source.EntityKey, cancellationToken);
        await EnsureBelowLimitAsync(cancellationToken);

        DocumentTemplate copy;
        int attempt = 1;
        do
        {
            copy = DocumentTemplate.Create(
                DocumentTemplateRules.CopyName(source.Name, attempt++), source.EntityKey, source.DocumentKind, source.Scope, source.TeamId,
                TemplateStatus.Draft, source.MarginMm, source.ShowLogo, source.ShowPageNumber, tenant.UserId, time.GetUtcNow());
        }
        while (await IsNameTakenAsync(copy, cancellationToken));

        List<DocumentTemplateText> texts = [.. (await db.DocumentTemplateTexts.AsNoTracking().Where(t => t.TemplateId == source.Id).ToListAsync(cancellationToken))
            .Select(t => new DocumentTemplateText(copy.Id, t.Language, t.BodyHtml, t.HeaderText, t.FooterText))];
        return await AddAsync(tenant, copy, texts, cancellationToken);
    }

    public async Task<DocumentTemplateView?> SetStatusAsync(Guid id, TemplateStatus status, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindForWriteAsync(tenant, id, cancellationToken) is not { } template)
        {
            return null;
        }

        List<DocumentTemplateText> texts = await db.DocumentTemplateTexts.AsNoTracking().Where(t => t.TemplateId == template.Id).ToListAsync(cancellationToken);
        if (template.Status == status)
        {
            return ToView(template, texts);
        }

        EnsureVersion(template, expectedVersion);
        JsonObject before = Snapshot(template, texts);
        template.SetStatus(status, tenant.UserId, time.GetUtcNow());
        AddAudit(tenant, template.Id, AuditAction.Updated, before, Snapshot(template, texts));
        await SaveAsync(cancellationToken);
        return ToView(template, texts);
    }

    private IRecordLineItems? FindLineItems(string entityKey) => lineItems.FirstOrDefault(p => p.EntityKey == entityKey);

    private List<IReadOnlyDictionary<string, string>> SampleLines(string entityKey, Func<string, string, string> label) =>
    [
        .. Enumerable.Range(1, 2).Select(index => (IReadOnlyDictionary<string, string>)(FindLineItems(entityKey)?.Fields ?? []).ToDictionary(
            f => f.Name,
            f => f.Name == "sira" ? index.ToString(CultureInfo.InvariantCulture) : $"[{label(f.TextKey, f.Label)}]",
            StringComparer.Ordinal)),
    ];

    private Task<IQueryable<DocumentTemplate>> VisibleAsync(TenantContext tenant, CancellationToken cancellationToken, bool tracking = false) =>
        guard.VisibleAsync(tracking ? db.DocumentTemplates : db.DocumentTemplates.AsNoTracking(), tenant, cancellationToken);

    /// <summary>Yazma ön koşulu: görünmeyen şablon null (404); ardından etkin üyelik ve kapsam izni.</summary>
    private async Task<DocumentTemplate?> FindForWriteAsync(TenantContext tenant, Guid id, CancellationToken cancellationToken)
    {
        if (await (await VisibleAsync(tenant, cancellationToken, tracking: true)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        await guard.EnsureActiveMemberAsync(tenant, cancellationToken);
        await guard.EnsureCanWriteScopeAsync(template.Scope, cancellationToken);
        return template;
    }

    private async Task<DocumentTemplateView> AddAsync(
        TenantContext tenant, DocumentTemplate template, List<DocumentTemplateText> texts, CancellationToken cancellationToken)
    {
        db.DocumentTemplates.Add(template);
        db.DocumentTemplateTexts.AddRange(texts);
        AddAudit(tenant, template.Id, AuditAction.Created, null, Snapshot(template, texts));
        await SaveAsync(cancellationToken);
        return ToView(template, texts);
    }

    private async Task EnsureEntityAsync(string entityKey, CancellationToken cancellationToken)
    {
        if (modules.FindAutomationEntity(entityKey) is not { } entity
            || !await guard.CanUseEntityAsync(entity.ModuleKey, entity.Entity.ReadPermission, cancellationToken))
        {
            throw new TemplateValidationException(TemplateMessages.EntityUnknown(entityKey), "entityKey");
        }
    }

    // Sınır firma geneli sayılır (e-posta şablonlarından ayrı). Eşzamanlı oluşturmada birkaç şablon aşabilir; kabul edilir.
    private async Task EnsureBelowLimitAsync(CancellationToken cancellationToken)
    {
        if (await db.DocumentTemplates.AsNoTracking().CountAsync(cancellationToken) >= DocumentTemplateRules.MaxTemplatesPerTenant)
        {
            throw new TemplateValidationException(TemplateMessages.TooManyTemplates(DocumentTemplateRules.MaxTemplatesPerTenant));
        }
    }

    private async Task<Validated> ValidateAsync(DocumentTemplateInput input, CancellationToken cancellationToken)
    {
        string name = input.Name?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > DocumentTemplate.NameMaxLength)
        {
            throw new TemplateValidationException(TemplateMessages.NameInvalid(DocumentTemplate.NameMaxLength), "name");
        }

        string? documentKind = string.IsNullOrWhiteSpace(input.DocumentKind) ? null : input.DocumentKind.Trim();
        if (documentKind is { Length: > DocumentTemplate.DocumentKindMaxLength })
        {
            throw new TemplateValidationException(TemplateMessages.DocumentKindTooLong(DocumentTemplate.DocumentKindMaxLength), "documentKind");
        }

        if (!Enum.IsDefined(input.Scope))
        {
            throw new TemplateValidationException(TemplateMessages.ScopeInvalid, "scope");
        }

        if (!Enum.IsDefined(input.Status))
        {
            throw new TemplateValidationException(TemplateMessages.StatusInvalid, "status");
        }

        if (!DocumentTemplateRules.IsValidMargin(input.MarginMm))
        {
            throw new TemplateValidationException(TemplateMessages.MarginInvalid(DocumentTemplate.MinMarginMm, DocumentTemplate.MaxMarginMm), "marginMm");
        }

        Guid? teamId = null;
        if (input.Scope == TemplateScope.Team)
        {
            if (input.TeamId is not { } team || team == Guid.Empty)
            {
                throw new TemplateValidationException(TemplateMessages.TeamRequired, "teamId");
            }

            if (!await db.Teams.AnyAsync(t => t.Id == team, cancellationToken))
            {
                throw new TemplateValidationException(TemplateMessages.TeamUnknown, "teamId");
            }

            teamId = team;
        }

        string entityKey = input.EntityKey?.Trim() ?? string.Empty;
        if (entityKey.Length == 0)
        {
            throw new TemplateValidationException(TemplateMessages.DocumentEntityRequired, "entityKey");
        }

        await EnsureEntityAsync(entityKey, cancellationToken);
        if (input.Texts is not { Count: > 0 })
        {
            throw new TemplateValidationException(TemplateMessages.DocumentTextsRequired, "texts");
        }

        HashSet<string> fieldNames = [.. modules.AutomationFieldsOf(entityKey).Select(f => f.Name)];
        IRecordLineItems? provider = FindLineItems(entityKey);
        HashSet<string> lineFieldNames = [.. provider?.Fields.Select(f => f.Name) ?? []];
        List<ValidText> texts = [];
        foreach (DocumentTemplateTextInput text in input.Texts)
        {
            string language = text.Language?.Trim() ?? string.Empty;
            if (!TemplateRules.IsKnownLanguage(language))
            {
                throw new TemplateValidationException(TemplateMessages.LanguageInvalid(language), "texts");
            }

            if (texts.Any(t => t.Language == language))
            {
                throw new TemplateValidationException(TemplateMessages.LanguageDuplicate(language), "texts");
            }

            string body = text.BodyHtml ?? string.Empty;
            // Üst/alt bilgi düz metindir: HTML temizliğinden geçmez, kodlamayı çizen taraf yapar.
            string header = DocumentTemplateRules.PlainLine(text.HeaderText);
            string footer = DocumentTemplateRules.PlainLine(text.FooterText);
            if (string.IsNullOrWhiteSpace(body) || body.Length > TemplateRules.BodyMaxLength)
            {
                throw new TemplateValidationException(TemplateMessages.BodyInvalid(language, TemplateRules.BodyMaxLength), "texts");
            }

            // Üst/alt bilgide satır yinelenemez.
            if (HasLineFields(header, footer))
            {
                throw new TemplateValidationException(TemplateMessages.DocumentLinePlacement, "texts");
            }

            if (provider is null && HasLineFields(body))
            {
                throw new TemplateValidationException(TemplateMessages.DocumentLineUnsupported, "texts");
            }

            if (DocumentTemplateRules.FirstUnknownField(fieldNames, lineFieldNames, body, header, footer) is { } unknown)
            {
                throw new TemplateValidationException(TemplateMessages.FieldUnknown("{{" + unknown + "}}"), "texts");
            }

            string cleanedBody = DocumentTemplateRules.Clean(body);
            if (string.IsNullOrWhiteSpace(cleanedBody))
            {
                throw new TemplateValidationException(TemplateMessages.BodyInvalid(language, TemplateRules.BodyMaxLength), "texts");
            }

            // Temizlik parçaları birleştirip yeni bir işaret oluşturabilir; temizlenmiş gövde de denetlenir.
            if (DocumentTemplateRules.FirstUnknownField(fieldNames, lineFieldNames, cleanedBody) is { } joined)
            {
                throw new TemplateValidationException(TemplateMessages.FieldUnknown("{{" + joined + "}}"), "texts");
            }

            ServerMessage? lineError = DocumentLineRows.Check(cleanedBody) switch
            {
                DocumentLineIssue.Placement => TemplateMessages.DocumentLinePlacement,
                DocumentLineIssue.RowSpan => TemplateMessages.DocumentLineRowSpan,
                DocumentLineIssue.NestedTable => TemplateMessages.DocumentLineNestedTable,
                _ => null,
            };
            if (lineError is not null)
            {
                throw new TemplateValidationException(lineError, "texts");
            }

            if (header.Length > DocumentTemplateText.HeaderTextMaxLength || footer.Length > DocumentTemplateText.FooterTextMaxLength)
            {
                throw new TemplateValidationException(TemplateMessages.HeaderFooterTooLong(language, DocumentTemplateText.HeaderTextMaxLength), "texts");
            }

            texts.Add(new ValidText(language, cleanedBody, header, footer));
        }

        return new Validated(name, entityKey, documentKind, teamId, texts);
    }

    private static bool HasLineFields(params string[] texts) =>
        texts.SelectMany(TemplateRules.Placeholders).Any(p => p.StartsWith(DocumentTemplateRules.LinePrefix, StringComparison.Ordinal));

    private Task<bool> IsNameTakenAsync(DocumentTemplate template, CancellationToken cancellationToken) =>
        db.DocumentTemplates.AnyAsync(t => t.Id != template.Id && t.ScopeKey == template.ScopeKey && t.NameKey == template.NameKey, cancellationToken);

    private async Task EnsureNameFreeAsync(DocumentTemplate template, CancellationToken cancellationToken)
    {
        if (await IsNameTakenAsync(template, cancellationToken))
        {
            throw new TemplateConflictException(TemplateMessages.NameDuplicate);
        }
    }

    private static void EnsureVersion(DocumentTemplate template, long expectedVersion)
    {
        if (template.Version != expectedVersion)
        {
            throw new TemplateConflictException(TemplateMessages.Conflict);
        }
    }

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Şablon tenant bağlamı olmadan yönetilemez.");

    private static DocumentTemplateView ToView(DocumentTemplate t, IEnumerable<DocumentTemplateText> texts) => new(
        t.Id, t.Name, t.EntityKey, t.DocumentKind, t.Scope, t.TeamId, t.OwnerUserId, t.Status, t.MarginMm, t.ShowLogo, t.ShowPageNumber,
        t.CreatedAt, t.UpdatedAt, t.Version,
        [.. texts.OrderBy(x => x.Language, StringComparer.Ordinal).Select(x => new DocumentTemplateTextView(x.Language, x.BodyHtml, x.HeaderText, x.FooterText))]);

    /// <summary>Denetim özeti: metin içeriği yazılmaz; yalnızca diller ve uzunluk özeti.</summary>
    private static JsonObject Snapshot(DocumentTemplate t, IEnumerable<DocumentTemplateText> texts)
    {
        List<DocumentTemplateText> ordered = [.. texts.OrderBy(x => x.Language, StringComparer.Ordinal)];
        return new JsonObject
        {
            ["name"] = t.Name,
            ["entityKey"] = t.EntityKey,
            ["documentKind"] = t.DocumentKind,
            ["scope"] = t.Scope.ToString(),
            ["teamId"] = t.TeamId?.ToString(),
            ["status"] = t.Status.ToString(),
            ["marginMm"] = t.MarginMm,
            ["showLogo"] = t.ShowLogo,
            ["showPageNumber"] = t.ShowPageNumber,
            ["languages"] = string.Join(", ", ordered.Select(x => x.Language)),
            ["content"] = string.Join("; ", ordered.Select(x =>
                $"{x.Language}: gövde {x.BodyHtml.Length} karakter, {Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{x.BodyHtml}\n{x.HeaderText}\n{x.FooterText}")))[..8]}")),
        };
    }

    private void AddAudit(TenantContext tenant, Guid id, AuditAction action, JsonObject? before, JsonObject? after)
    {
        JsonObject changes = RecordDiff.Compute(before, after);
        if (changes.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(
            tenant.TenantId, tenant.UserId, CoreModule.AuditedEntityKeys.DocumentTemplate, id, action, changes, ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new TemplateConflictException(TemplateMessages.Conflict);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_DocumentTemplates", StringComparison.Ordinal) == true)
        {
            // Eşzamanlı iki istek aynı adı yazdı: benzersiz dizin ikincisini reddeder.
            throw new TemplateConflictException(TemplateMessages.NameDuplicate);
        }
    }

    private sealed record ValidText(string Language, string BodyHtml, string HeaderText, string FooterText);

    private sealed record Validated(string Name, string EntityKey, string? DocumentKind, Guid? TeamId, IReadOnlyList<ValidText> Texts);
}
