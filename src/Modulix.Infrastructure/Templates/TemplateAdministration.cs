using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Files;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Core.Templates;
using Modulix.Infrastructure.Authorization;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Templates;

/// <summary>
/// E-posta şablonlarının firma yönetimi (ADR-0066). Görünürlük sorgudadır: kuruluş şablonunu herkes, ekip şablonunu ekip üyeleri (ve şablon yöneticileri),
/// kişisel şablonu yalnızca sahibi görür; görünmeyen şablon "yok" sayılır. Yazma yalnızca etkin üyelikle yapılır (destek erişimi şablon tanımlamaz).
/// Gövde HTML'i yazarken temizlenir; denetim kaydı gövde içeriği taşımaz (yalnızca diller ve uzunluk özeti).
/// </summary>
internal sealed partial class TemplateAdministration(
    ModulixDbContext db, ModuleCatalog modules, ITenantContextAccessor tenantAccessor, ICurrentAccess access, IAuditWriter audit, TimeProvider time,
    INotificationRecipients recipients, ITenantSettingReader settings, IModuleLicense license, IEmailQueue emailQueue, TemplateFiller filler,
    MembershipPermissions membershipPermissions, IModuleEntitlements entitlements, ITemplateSignatureProvider signatureProvider,
    IRecipientLanguage languages, ICurrentTenantInfo tenantInfo, IBlobStorage blobs) : ITemplateAdministration
{
    public async Task<IReadOnlyList<TemplateView>> ListAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        List<EmailTemplate> rows = await (await VisibleAsync(tenant, cancellationToken))
            .OrderBy(t => t.Name).ThenBy(t => t.Id).ToListAsync(cancellationToken);
        Dictionary<Guid, List<EmailTemplateText>> texts = await LoadTextsAsync([.. rows.Select(t => t.Id)], cancellationToken);
        return [.. rows.Select(t => ToView(t, texts.GetValueOrDefault(t.Id) ?? []))];
    }

    public async Task<TemplateCatalogView> CatalogAsync(CancellationToken cancellationToken)
    {
        List<TemplateEntityOption> entities = [];
        foreach ((string moduleKey, var entity) in modules.AutomationEntities)
        {
            if (!await CanUseEntityAsync(moduleKey, entity.ReadPermission, cancellationToken))
            {
                continue;
            }

            List<TemplateFieldOption> fields = [.. modules.AutomationFieldsOf(entity.EntityKey).Select(f => new TemplateFieldOption(f.Name, f.Label, f.Type.ToString()))];
            entities.Add(new TemplateEntityOption(entity.EntityKey, entity.DisplayName, moduleKey, fields));
        }

        return new TemplateCatalogView(entities, TemplateRules.SenderFields);
    }

    public async Task<TemplateView?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await (await VisibleAsync(tenant, cancellationToken)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        return ToView(template, await db.EmailTemplateTexts.AsNoTracking().Where(t => t.TemplateId == id).ToListAsync(cancellationToken)) with
        {
            Attachments = await LoadAttachmentsAsync(id, cancellationToken),
        };
    }

    public async Task<TemplateView> CreateAsync(TemplateInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureCanWriteScopeAsync(input.Scope, cancellationToken);
        ValidatedTemplate valid = await ValidateAsync(input, cancellationToken);
        // Sınır firma geneli sayılır (kişisel şablonlar dahil; RLS yalnızca bu firmanın satırlarını gösterir). Eşzamanlı oluşturmada birkaç şablon aşabilir; kabul edilir.
        if (await db.EmailTemplates.AsNoTracking().CountAsync(cancellationToken) >= TemplateRules.MaxTemplatesPerTenant)
        {
            throw new TemplateValidationException(TemplateMessages.TooManyTemplates(TemplateRules.MaxTemplatesPerTenant));
        }

        EmailTemplate template = EmailTemplate.Create(
            valid.Name, valid.EntityKey, valid.UsageLabel, input.Scope, valid.TeamId, input.Status, tenant.UserId, time.GetUtcNow());
        await EnsureNameFreeAsync(template, cancellationToken);
        db.EmailTemplates.Add(template);
        List<EmailTemplateText> texts = [.. valid.Texts.Select(t => new EmailTemplateText(template.Id, t.Language, t.Subject, t.BodyHtml))];
        db.EmailTemplateTexts.AddRange(texts);
        AddAudit(tenant, template.Id, AuditAction.Created, null, Snapshot(template, texts));
        await SaveAsync(cancellationToken);
        return ToView(template, texts);
    }

    public async Task<TemplateView?> UpdateAsync(Guid id, TemplateInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await (await VisibleAsync(tenant, cancellationToken, tracking: true)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureCanWriteScopeAsync(template.Scope, cancellationToken);
        await EnsureCanWriteScopeAsync(input.Scope, cancellationToken);
        EnsureVersion(template, expectedVersion);
        ValidatedTemplate valid = await ValidateAsync(input, cancellationToken);

        List<EmailTemplateText> existing = await db.EmailTemplateTexts.Where(t => t.TemplateId == id).ToListAsync(cancellationToken);
        JsonObject before = Snapshot(template, existing);

        template.Update(valid.Name, valid.EntityKey, valid.UsageLabel, input.Scope, valid.TeamId, input.Status, tenant.UserId, time.GetUtcNow());
        await EnsureNameFreeAsync(template, cancellationToken);

        List<EmailTemplateText> result = [];
        foreach (ValidText text in valid.Texts)
        {
            if (existing.SingleOrDefault(t => t.Language == text.Language) is { } row)
            {
                row.Set(text.Subject, text.BodyHtml);
                result.Add(row);
            }
            else
            {
                EmailTemplateText added = new(id, text.Language, text.Subject, text.BodyHtml);
                db.EmailTemplateTexts.Add(added);
                result.Add(added);
            }
        }

        db.EmailTemplateTexts.RemoveRange(existing.Where(t => !valid.Texts.Any(v => v.Language == t.Language)));
        AddAudit(tenant, id, AuditAction.Updated, before, Snapshot(template, result));
        await SaveAsync(cancellationToken);
        return ToView(template, result);
    }

    public async Task<bool> DeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await (await VisibleAsync(tenant, cancellationToken, tracking: true)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return false;
        }

        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureCanWriteScopeAsync(template.Scope, cancellationToken);
        EnsureVersion(template, expectedVersion);
        List<EmailTemplateText> texts = await db.EmailTemplateTexts.Where(t => t.TemplateId == id).ToListAsync(cancellationToken);
        db.EmailTemplateTexts.RemoveRange(texts);
        db.EmailTemplates.Remove(template);
        AddAudit(tenant, id, AuditAction.Deleted, Snapshot(template, texts), null);
        await SaveAsync(cancellationToken);
        return true;
    }

    public async Task<TemplateView?> SetStatusAsync(Guid id, TemplateStatus status, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await (await VisibleAsync(tenant, cancellationToken, tracking: true)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureCanWriteScopeAsync(template.Scope, cancellationToken);
        List<EmailTemplateText> texts = await db.EmailTemplateTexts.AsNoTracking().Where(t => t.TemplateId == id).ToListAsync(cancellationToken);
        if (template.Status == status)
        {
            return ToView(template, texts);
        }

        EnsureVersion(template, expectedVersion);
        JsonObject before = Snapshot(template, texts);
        template.SetStatus(status, tenant.UserId, time.GetUtcNow());
        AddAudit(tenant, id, AuditAction.Updated, before, Snapshot(template, texts));
        await SaveAsync(cancellationToken);
        return ToView(template, texts);
    }

    public async Task<TemplateOwnerResult?> ChangeOwnerAsync(Guid id, Guid? ownerUserId, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await (await VisibleAsync(tenant, cancellationToken, tracking: true)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureCanWriteScopeAsync(template.Scope, cancellationToken);
        List<EmailTemplateText> texts = await db.EmailTemplateTexts.AsNoTracking().Where(t => t.TemplateId == id).ToListAsync(cancellationToken);
        if (ownerUserId == template.OwnerUserId)
        {
            return new TemplateOwnerResult(ToView(template, texts));
        }

        EnsureVersion(template, expectedVersion);
        Guid owner = await ValidateOwnerAsync(tenant, ownerUserId, template.Scope, cancellationToken);
        JsonObject before = Snapshot(template, texts);
        template.ChangeOwner(owner, tenant.UserId, time.GetUtcNow());
        await EnsureNameFreeAsync(template, cancellationToken);
        AddAudit(tenant, id, AuditAction.Updated, before, Snapshot(template, texts));
        await SaveAsync(cancellationToken);

        // Kişisel şablonu devreden kişi artık göremez.
        return new TemplateOwnerResult(template.Scope == TemplateScope.Personal ? null : ToView(template, texts));
    }

    private async Task<Guid> ValidateOwnerAsync(TenantContext tenant, Guid? ownerUserId, TemplateScope scope, CancellationToken cancellationToken)
    {
        // Memberships platform tablosudur (RLS dışı): tenant süzgeci açık yazılır. Destek üyeliği etkin üye sayılmaz (ADR-0028).
        Guid membershipId = ownerUserId is { } userId
            ? await db.Memberships.AsNoTracking()
                .Where(m => m.TenantId == tenant.TenantId && m.UserId == userId && m.Status == MembershipStatus.Active)
                .Select(m => m.Id)
                .SingleOrDefaultAsync(cancellationToken)
            : Guid.Empty;
        if (membershipId == Guid.Empty)
        {
            throw new TemplateValidationException(TemplateMessages.OwnerInvalid, "ownerUserId");
        }

        if (scope == TemplateScope.Personal)
        {
            IReadOnlySet<string> enabled = await entitlements.GetEnabledAsync(tenant.TenantId, cancellationToken);
            MembershipAccess target = await membershipPermissions.GetAsync(membershipId, enabled, cancellationToken);
            if (!target.Permissions.Contains(CoreModule.Permissions.ReadTemplates))
            {
                throw new TemplateValidationException(TemplateMessages.OwnerPermissionRequired, "ownerUserId");
            }
        }

        return ownerUserId!.Value;
    }

    public async Task<TemplateFillResult?> PreviewAsync(Guid id, TemplateFillRequest request, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        return await FillAsync(tenant, id, request, write: false, cancellationToken);
    }

    public async Task<TemplateFillResult?> SendTestAsync(Guid id, TemplateFillRequest request, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        // Hız sınırı sayımı ile kuyruğa yazma ayrı adımlardır: aynı kullanıcının eşzamanlı istekleri sınırı birkaç ileti aşabilir.
        // Kabul edilen sınırlama (alıcı her zaman kendi adresidir, zarar yalnızca kendi kutusunadır); kilit çok örnekli çalışmada da güvence vermezdi.
        string referencePrefix = $"core.template-test:{tenant.UserId:N}:";
        DateTimeOffset since = time.GetUtcNow().AddHours(-1);
        int sent = await db.EmailMessages.CountAsync(e => e.Reference != null && e.Reference.StartsWith(referencePrefix) && e.CreatedAt > since, cancellationToken);
        if (sent >= TemplateRules.TestEmailPerHour)
        {
            throw new TemplateRateLimitException(TemplateMessages.TestRateLimited(TemplateRules.TestEmailPerHour));
        }

        if (await FillAsync(tenant, id, request, write: true, cancellationToken) is not { } filled)
        {
            return null;
        }

        // Alıcı her zaman çağıranın kendi adresidir; istekten adres alınmaz.
        NotificationRecipient self = await recipients.FindAsync(tenant.UserId, cancellationToken)
            ?? throw new TemplateForbiddenException(TemplateMessages.ActiveMemberRequired);
        if (string.IsNullOrWhiteSpace(self.Email))
        {
            throw new TemplateValidationException(TemplateMessages.TestNoAddress);
        }

        emailQueue.Enqueue(new EmailMessage(self.Email, TemplateRules.TestSubjectPrefix + filled.Subject, filled.BodyHtml)
        {
            AttachmentIds = [.. (await LoadAttachmentsAsync(id, cancellationToken)).Select(a => a.Id)],
            ToName = self.DisplayName,
            Reference = referencePrefix + id.ToString("N"),
            Language = filled.Language,
            AutoGenerated = true,
        });

        // Deneme gönderimi denetim kaydına yazılır (gövde ve alıcı adresi olmadan: yalnızca dil ve zaman).
        if (await db.EmailTemplates.AsNoTracking().Where(t => t.Id == id).Select(t => t.Name).SingleOrDefaultAsync(cancellationToken) is { } templateName)
        {
            audit.Add(new AuditEntry(
                tenant.TenantId, tenant.UserId, CoreModule.AuditedEntityKeys.EmailTemplate, id, AuditAction.Updated,
                RecordDiff.Compute(new JsonObject { ["name"] = templateName }, new JsonObject { ["name"] = templateName, ["testEmail"] = $"{filled.Language}, {time.GetUtcNow():u}" }),
                ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
        }

        await db.SaveChangesAsync(cancellationToken);
        return filled;
    }

    private async Task<TemplateFillResult?> FillAsync(TenantContext tenant, Guid id, TemplateFillRequest request, bool write, CancellationToken cancellationToken)
    {
        if (await (await VisibleAsync(tenant, cancellationToken)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        if (template.Status != TemplateStatus.Active)
        {
            throw new TemplateValidationException(TemplateMessages.NotActive);
        }

        if (request.Language is not null && !TemplateRules.IsKnownLanguage(request.Language))
        {
            throw new TemplateValidationException(TemplateMessages.LanguageInvalid(request.Language), "language");
        }

        if (await recipients.FindAsync(tenant.UserId, cancellationToken) is not { } sender)
        {
            return null;
        }

        // Kayıt türünün modülü kapalıysa (ya da deneme e-postasında salt okunursa) şablon doldurulmaz.
        RecordData? record = null;
        if (template.EntityKey is { } entityKey)
        {
            if (modules.FindAutomationEntity(entityKey) is not { } entity
                || !await license.AllowsAsync(tenant.TenantId, entity.ModuleKey, write, cancellationToken))
            {
                throw new TemplateValidationException(TemplateMessages.EntityUnknown(entityKey));
            }

            if (request.RecordId is { } recordId)
            {
                record = await recipients.ReadRecordAsync(sender, new RecordRef(entityKey, recordId), cancellationToken);
                if (record is null)
                {
                    return null;
                }
            }
        }

        List<EmailTemplateText> texts = await db.EmailTemplateTexts.AsNoTracking()
            .Where(t => t.TemplateId == id && t.Subject != string.Empty && t.BodyHtml != string.Empty).ToListAsync(cancellationToken);
        string tenantDefault = await settings.GetValueAsync(CoreModule.SettingKeys.Language, cancellationToken);
        string? language = TemplateRules.ChooseLanguage(request.Language, tenantDefault, [.. texts.Select(t => t.Language)]);
        if (language is null || texts.SingleOrDefault(t => t.Language == language) is not { } text)
        {
            throw new TemplateValidationException(TemplateMessages.TextsRequired);
        }

        SignatureOverride? selection = null;
        if (request.WithoutSignature)
        {
            selection = new SignatureOverride(null);
        }
        else if (request.SignatureId is { } signatureId)
        {
            selection = new SignatureOverride(
                await signatureProvider.GetSelectedSignatureHtmlAsync(tenant.UserId, signatureId, cancellationToken)
                ?? throw new TemplateNotFoundException(SignatureMessages.NotFound));
        }

        return await filler.FillAsync(
            language, text.Subject, text.BodyHtml, FieldValues(template.EntityKey, record, language), new TemplateSender(sender.UserId, sender.DisplayName, sender.Email), cancellationToken,
            selection);
    }

    /// <summary>
    /// Kayıt alanı değerleri. Kayıt çağıranın (otomasyonda alıcının) yetkisiyle okunmuştur; göremediği alan kayıtta yoktur ve boş kalır. Tarih alanı
    /// kayıtta ISO biçimindedir; e-postada gün.ay.yıl, tarih-saat alanında saatiyle yazılır.
    /// </summary>
    private Func<string, string?> FieldValues(string? entityKey, RecordData? record, string language)
    {
        Dictionary<string, bool> dateFields = entityKey is null
            ? []
            : modules.AutomationFieldsOf(entityKey)
                .Where(f => f.Type is AutomationFieldType.Date or AutomationFieldType.DateTime)
                .ToDictionary(f => f.Name, f => f.Type is AutomationFieldType.DateTime);
        return name =>
        {
            if (record is null)
            {
                return null;
            }

            string? value = TemplateFiller.Format(Navigate(record.Values, name), language);
            return value is not null && dateFields.TryGetValue(name, out bool withTime) ? TemplateFiller.FormatDate(value, withTime) : value;
        };
    }

    private static JsonNode? Navigate(JsonObject values, string path)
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

    /// <summary>Çağıranın gördüğü şablonlar: kuruluş, üyesi olduğu ekipler, kendi kişiselleri (şablon yöneticisi tüm ekip şablonlarını da görür).</summary>
    private async Task<IQueryable<EmailTemplate>> VisibleAsync(TenantContext tenant, CancellationToken cancellationToken, bool tracking = false)
    {
        IQueryable<EmailTemplate> source = tracking ? db.EmailTemplates : db.EmailTemplates.AsNoTracking();
        Guid userId = tenant.UserId;
        Guid membershipId = tenant.MembershipId;
        bool manager = await access.HasPermissionAsync(CoreModule.Permissions.ManageTemplates, cancellationToken);
        IQueryable<Guid> myTeams = db.TeamMembers.Where(m => m.MembershipId == membershipId).Select(m => m.TeamId);
        return source.Where(t =>
            t.Scope == TemplateScope.Organization
            || (t.Scope == TemplateScope.Team && (manager || (t.TeamId != null && myTeams.Contains(t.TeamId.Value))))
            || (t.Scope == TemplateScope.Personal && t.OwnerUserId == userId));
    }

    private async Task<Dictionary<Guid, List<EmailTemplateText>>> LoadTextsAsync(List<Guid> ids, CancellationToken cancellationToken)
    {
        List<EmailTemplateText> rows = await db.EmailTemplateTexts.AsNoTracking().Where(t => ids.Contains(t.TemplateId)).ToListAsync(cancellationToken);
        return rows.GroupBy(t => t.TemplateId).ToDictionary(g => g.Key, g => g.ToList());
    }

    private async Task<bool> CanUseEntityAsync(string moduleKey, string? readPermission, CancellationToken cancellationToken) =>
        await access.IsModuleEnabledAsync(moduleKey, cancellationToken)
        && (readPermission is null || await access.HasPermissionAsync(readPermission, cancellationToken));

    private async Task EnsureActiveMemberAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        // Destek erişimi (ve salt okunur anahtar) şablon tanımlamaz (ADR-0028).
        bool active = !tenant.ReadOnly
            && await db.Memberships.AsNoTracking().AnyAsync(m => m.Id == tenant.MembershipId && m.Status == MembershipStatus.Active, cancellationToken);
        if (!active)
        {
            throw new TemplateForbiddenException(TemplateMessages.ActiveMemberRequired);
        }
    }

    private async Task EnsureCanWriteScopeAsync(TemplateScope scope, CancellationToken cancellationToken)
    {
        // Kişisel şablonu sahibi okuma izniyle yönetir (uç nokta denetler); kuruluş ve ekip şablonu yönetim izni ister.
        if (scope != TemplateScope.Personal && !await access.HasPermissionAsync(CoreModule.Permissions.ManageTemplates, cancellationToken))
        {
            throw new TemplateForbiddenException(TemplateMessages.ManageRequired);
        }
    }

    private async Task<ValidatedTemplate> ValidateAsync(TemplateInput input, CancellationToken cancellationToken)
    {
        string name = input.Name?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > EmailTemplate.NameMaxLength)
        {
            throw new TemplateValidationException(TemplateMessages.NameInvalid(EmailTemplate.NameMaxLength), "name");
        }

        string? usageLabel = string.IsNullOrWhiteSpace(input.UsageLabel) ? null : input.UsageLabel.Trim();
        if (usageLabel is { Length: > EmailTemplate.UsageLabelMaxLength })
        {
            throw new TemplateValidationException(TemplateMessages.UsageLabelTooLong(EmailTemplate.UsageLabelMaxLength), "usageLabel");
        }

        if (!Enum.IsDefined(input.Scope))
        {
            throw new TemplateValidationException(TemplateMessages.ScopeInvalid, "scope");
        }

        if (!Enum.IsDefined(input.Status))
        {
            throw new TemplateValidationException(TemplateMessages.StatusInvalid, "status");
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

        string? entityKey = string.IsNullOrWhiteSpace(input.EntityKey) ? null : input.EntityKey.Trim();
        if (entityKey is not null
            && (modules.FindAutomationEntity(entityKey) is not { } entity || !await CanUseEntityAsync(entity.ModuleKey, entity.Entity.ReadPermission, cancellationToken)))
        {
            throw new TemplateValidationException(TemplateMessages.EntityUnknown(entityKey), "entityKey");
        }

        if (input.Texts is not { Count: > 0 })
        {
            throw new TemplateValidationException(TemplateMessages.TextsRequired, "texts");
        }

        HashSet<string> fieldNames = entityKey is null
            ? []
            : [.. modules.AutomationFieldsOf(entityKey).Select(f => f.Name)];
        List<ValidText> texts = [];
        foreach (TemplateTextInput text in input.Texts)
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

            string subject = text.Subject?.Trim() ?? string.Empty;
            if (subject.Length == 0 || subject.Length > EmailTemplateText.SubjectMaxLength || subject.Any(char.IsControl))
            {
                throw new TemplateValidationException(TemplateMessages.SubjectInvalid(language, EmailTemplateText.SubjectMaxLength), "texts");
            }

            string body = text.BodyHtml ?? string.Empty;
            if (string.IsNullOrWhiteSpace(body) || body.Length > TemplateRules.BodyMaxLength)
            {
                throw new TemplateValidationException(TemplateMessages.BodyInvalid(language, TemplateRules.BodyMaxLength), "texts");
            }

            foreach (string placeholder in TemplateRules.Placeholders(subject).Concat(TemplateRules.Placeholders(body)))
            {
                bool known = TemplateRules.SenderFields.Contains(placeholder, StringComparer.Ordinal)
                    || (placeholder.StartsWith(TemplateRules.FieldPrefix, StringComparison.Ordinal)
                        && fieldNames.Contains(placeholder[TemplateRules.FieldPrefix.Length..]));
                if (!known)
                {
                    throw new TemplateValidationException(TemplateMessages.FieldUnknown("{{" + placeholder + "}}"), "texts");
                }
            }

            string cleaned = HtmlSanitizer.Sanitize(body);
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                throw new TemplateValidationException(TemplateMessages.BodyInvalid(language, TemplateRules.BodyMaxLength), "texts");
            }

            texts.Add(new ValidText(language, subject, cleaned));
        }

        return new ValidatedTemplate(name, entityKey, usageLabel, teamId, texts);
    }

    private async Task EnsureNameFreeAsync(EmailTemplate template, CancellationToken cancellationToken)
    {
        if (await db.EmailTemplates.AnyAsync(t => t.Id != template.Id && t.ScopeKey == template.ScopeKey && t.NameKey == template.NameKey, cancellationToken))
        {
            throw new TemplateConflictException(TemplateMessages.NameDuplicate);
        }
    }

    private static void EnsureVersion(EmailTemplate template, long expectedVersion)
    {
        if (template.Version != expectedVersion)
        {
            throw new TemplateConflictException(TemplateMessages.Conflict);
        }
    }

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Şablon tenant bağlamı olmadan yönetilemez.");

    private static TemplateView ToView(EmailTemplate t, IEnumerable<EmailTemplateText> texts) => new(
        t.Id, t.Name, t.EntityKey, t.UsageLabel, t.Scope, t.TeamId, t.OwnerUserId, t.Status, t.CreatedAt, t.UpdatedAt, t.Version,
        [.. texts.OrderBy(x => x.Language, StringComparer.Ordinal).Select(x => new TemplateTextView(x.Language, x.Subject, x.BodyHtml))]);

    /// <summary>Denetim özeti: gövde içeriği yazılmaz; yalnızca diller ve uzunluk özeti.</summary>
    private static JsonObject Snapshot(EmailTemplate t, IEnumerable<EmailTemplateText> texts)
    {
        List<EmailTemplateText> ordered = [.. texts.OrderBy(x => x.Language, StringComparer.Ordinal)];
        return new JsonObject
        {
            ["name"] = t.Name,
            ["entityKey"] = t.EntityKey,
            ["usageLabel"] = t.UsageLabel,
            ["scope"] = t.Scope.ToString(),
            ["teamId"] = t.TeamId?.ToString(),
            ["status"] = t.Status.ToString(),
            ["ownerUserId"] = t.OwnerUserId.ToString(),
            ["languages"] = string.Join(", ", ordered.Select(x => x.Language)),
            ["content"] = string.Join("; ", ordered.Select(x => $"{x.Language}: konu {x.Subject.Length}, gövde {x.BodyHtml.Length} karakter, {System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(x.Subject + "\n" + x.BodyHtml)).Take(4).Aggregate(string.Empty, (s, b) => s + b.ToString("x2"))}")),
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
            tenant.TenantId, tenant.UserId, CoreModule.AuditedEntityKeys.EmailTemplate, id, action, changes, ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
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
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_EmailTemplates", StringComparison.Ordinal) == true)
        {
            // Eşzamanlı iki istek aynı adı yazdı: benzersiz dizin ikincisini reddeder.
            throw new TemplateConflictException(TemplateMessages.NameDuplicate);
        }
    }

    private sealed record ValidText(string Language, string Subject, string BodyHtml);

    private sealed record ValidatedTemplate(string Name, string? EntityKey, string? UsageLabel, Guid? TeamId, IReadOnlyList<ValidText> Texts);
}
