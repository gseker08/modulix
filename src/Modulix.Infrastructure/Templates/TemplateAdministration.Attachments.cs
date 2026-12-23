using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Files;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Core.Templates;

namespace Modulix.Infrastructure.Templates;

/// <summary>
/// Şablon ek dosyaları (ADR-0066). Ek her zaman görünürlük kuralıyla yüklenen şablon üzerinden bulunur (yabancı anahtar tek sütunlu olduğu için
/// ek kimliği tek başına güvenilmez). Ekleme ve silme şablon yazma kuralıdır, sürümü artırır ve denetime yalnızca ad ve boyut yazar.
/// </summary>
internal sealed partial class TemplateAdministration
{
    public async Task<TemplateView?> AddAttachmentAsync(Guid id, string? fileName, byte[] content, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await (await VisibleAsync(tenant, cancellationToken, tracking: true)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureCanWriteScopeAsync(template.Scope, cancellationToken);
        EnsureVersion(template, expectedVersion);

        (string? name, string? contentType, ServerMessage? error) = FileRules.Validate(
            fileName, content.AsSpan(0, Math.Min(content.Length, FileRules.SignatureProbeBytes)), content.Length, EmailTemplateAttachment.MaxTotalBytes);
        if (error is not null)
        {
            throw new TemplateValidationException(error, "file");
        }

        IReadOnlyList<TemplateAttachmentView> existing = await LoadAttachmentsAsync(id, cancellationToken);
        if (existing.Count >= EmailTemplateAttachment.MaxPerTemplate)
        {
            throw new TemplateValidationException(TemplateMessages.TooManyAttachments(EmailTemplateAttachment.MaxPerTemplate), "file");
        }

        if (existing.Sum(a => a.SizeBytes) + content.Length > EmailTemplateAttachment.MaxTotalBytes)
        {
            throw new TemplateValidationException(
                TemplateMessages.AttachmentsTooLarge((int)(EmailTemplateAttachment.MaxTotalBytes / (1024 * 1024))), "file");
        }

        // Zararlı içerik taraması bütün denetimlerden sonra, depoya yazmadan önce (ADR-0040 K3).
        FileScanOutcome scan = await scanGate.ScanAsync(
            new RecordRef(CoreModule.AuditedEntityKeys.EmailTemplate, id), name!, content, cancellationToken);
        if (scan.Content is not { } scanned)
        {
            throw new TemplateValidationException(scan.Error!, "file");
        }

        content = scanned.Content.ToArray();

        // İçerik satırdan önce yazılır; kayıt başarısız olursa yetim içerik temizliği siler.
        string key = StoredFile.NewStorageKey();
        using (MemoryStream stream = new(content, writable: false))
        {
            await blobs.PutAsync(tenant.TenantId, key, stream, cancellationToken);
        }

        db.EmailTemplateAttachments.Add(new EmailTemplateAttachment(
            id, name!, contentType!, content.Length, Convert.ToHexString(SHA256.HashData(content)), key, tenant.UserId, time.GetUtcNow()));
        template.Touch(tenant.UserId, time.GetUtcNow());
        AddAttachmentAudit(tenant, template, null, $"{name} ({content.Length} bayt)");
        await SaveAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<TemplateAttachmentContent?> OpenAttachmentAsync(Guid id, Guid attachmentId, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (!await (await VisibleAsync(tenant, cancellationToken)).AnyAsync(t => t.Id == id, cancellationToken))
        {
            return null;
        }

        if (await db.EmailTemplateAttachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId && a.TemplateId == id, cancellationToken)
            is not { } attachment)
        {
            return null;
        }

        return await blobs.OpenReadAsync(tenant.TenantId, attachment.StorageKey, cancellationToken) is { } stream
            ? new TemplateAttachmentContent(stream, attachment.FileName, attachment.ContentType)
            : null;
    }

    public async Task<TemplateView?> DeleteAttachmentAsync(Guid id, Guid attachmentId, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await (await VisibleAsync(tenant, cancellationToken, tracking: true)).SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is not { } template)
        {
            return null;
        }

        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureCanWriteScopeAsync(template.Scope, cancellationToken);
        if (await db.EmailTemplateAttachments.SingleOrDefaultAsync(a => a.Id == attachmentId && a.TemplateId == id, cancellationToken) is not { } attachment)
        {
            return null;
        }

        EnsureVersion(template, expectedVersion);
        db.EmailTemplateAttachments.Remove(attachment);
        template.Touch(tenant.UserId, time.GetUtcNow());
        AddAttachmentAudit(tenant, template, $"{attachment.FileName} ({attachment.SizeBytes} bayt)", null);
        await SaveAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    private async Task<IReadOnlyList<TemplateAttachmentView>> LoadAttachmentsAsync(Guid templateId, CancellationToken cancellationToken) =>
        await db.EmailTemplateAttachments.AsNoTracking()
            .Where(a => a.TemplateId == templateId)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new TemplateAttachmentView(a.Id, a.FileName, a.ContentType, a.SizeBytes, a.CreatedAt))
            .ToListAsync(cancellationToken);

    private void AddAttachmentAudit(TenantContext tenant, EmailTemplate template, string? before, string? after) =>
        AddAudit(tenant, template.Id, AuditAction.Updated,
            new JsonObject { ["name"] = template.Name, ["attachment"] = before },
            new JsonObject { ["name"] = template.Name, ["attachment"] = after });
}
