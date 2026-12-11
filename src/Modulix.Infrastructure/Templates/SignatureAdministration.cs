using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Core.Templates;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Templates;

/// <summary>
/// E-posta imzalarının yönetimi (ADR-0066 d1b). Kuruluş imzası firmada tektir (izni uç nokta denetler); kullanıcı imzaları yalnızca sahibine görünür ve
/// yazılır (başkasının imzası "yok" sayılır). Yazma yalnızca etkin üyelikle ve kullanıcı imzasında ayar açıkken yapılır. Gövde yazarken temizlenir;
/// denetim kaydı gövde içeriği taşımaz.
/// </summary>
internal sealed class SignatureAdministration(
    ModulixDbContext db, ITenantContextAccessor tenantAccessor, IAuditWriter audit, TimeProvider time, ITenantSettingReader settings) : ISignatureAdministration
{
    public async Task<SignatureView?> GetOrganizationAsync(CancellationToken cancellationToken)
    {
        RequireTenant();
        EmailSignature? row = await db.EmailSignatures.AsNoTracking().SingleOrDefaultAsync(s => s.Kind == SignatureKind.Organization, cancellationToken);
        return row is null ? null : ToView(row);
    }

    public async Task<SignatureView> SaveOrganizationAsync(SignatureInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        (string name, string body) = Validate(input, nameRequired: false);
        EmailSignature? row = await db.EmailSignatures.SingleOrDefaultAsync(s => s.Kind == SignatureKind.Organization, cancellationToken);
        if (row is null)
        {
            row = EmailSignature.CreateOrganization(name.Length == 0 ? EmailSignature.OrganizationDefaultName : name, body, tenant.UserId, time.GetUtcNow());
            db.EmailSignatures.Add(row);
            AddAudit(tenant, row.Id, AuditAction.Created, null, Snapshot(row));
        }
        else
        {
            EnsureVersion(row, expectedVersion);
            JsonObject before = Snapshot(row);
            row.Update(name.Length == 0 ? row.Name : name, body, tenant.UserId, time.GetUtcNow());
            AddAudit(tenant, row.Id, AuditAction.Updated, before, Snapshot(row));
        }

        await SaveAsync(cancellationToken);
        return ToView(row);
    }

    public async Task<bool> DeleteOrganizationAsync(long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        if (await db.EmailSignatures.SingleOrDefaultAsync(s => s.Kind == SignatureKind.Organization, cancellationToken) is not { } row)
        {
            return false;
        }

        EnsureVersion(row, expectedVersion);
        db.EmailSignatures.Remove(row);
        AddAudit(tenant, row.Id, AuditAction.Deleted, Snapshot(row), null);
        await SaveAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<SignatureView>> ListMineAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        List<EmailSignature> rows = await db.EmailSignatures.AsNoTracking()
            .Where(s => s.Kind == SignatureKind.User && s.OwnerUserId == tenant.UserId)
            .OrderByDescending(s => s.IsDefault).ThenBy(s => s.Name).ThenBy(s => s.Id).ToListAsync(cancellationToken);
        return [.. rows.Select(ToView)];
    }

    public async Task<SignatureView> CreateMineAsync(SignatureInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureUserSignaturesEnabledAsync(cancellationToken);
        (string name, string body) = Validate(input, nameRequired: true);
        List<EmailSignature> mine = await db.EmailSignatures
            .Where(s => s.Kind == SignatureKind.User && s.OwnerUserId == tenant.UserId).ToListAsync(cancellationToken);
        if (mine.Count >= EmailSignature.MaxPerUser)
        {
            throw new TemplateValidationException(SignatureMessages.TooMany(EmailSignature.MaxPerUser));
        }

        // İlk imza kendiliğinden varsayılan olur.
        bool isDefault = input.IsDefault || mine.Count == 0;
        EmailSignature row = EmailSignature.CreateForUser(name, body, isDefault, tenant.UserId, time.GetUtcNow());
        db.EmailSignatures.Add(row);
        AddAudit(tenant, row.Id, AuditAction.Created, null, Snapshot(row));
        await SaveWithDefaultAsync(row, isDefault, tenant, cancellationToken);
        return ToView(row);
    }

    public async Task<SignatureView?> UpdateMineAsync(Guid id, SignatureInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindMineAsync(tenant, id, cancellationToken) is not { } row)
        {
            return null;
        }

        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureUserSignaturesEnabledAsync(cancellationToken);
        EnsureVersion(row, expectedVersion);
        (string name, string body) = Validate(input, nameRequired: true);
        JsonObject before = Snapshot(row);
        row.Update(name, body, tenant.UserId, time.GetUtcNow());
        bool becomesDefault = input.IsDefault && !row.IsDefault;
        if (becomesDefault)
        {
            row.SetDefault(true, tenant.UserId, time.GetUtcNow());
        }

        AddAudit(tenant, id, AuditAction.Updated, before, Snapshot(row));
        await SaveWithDefaultAsync(row, becomesDefault, tenant, cancellationToken);
        return ToView(row);
    }

    public async Task<bool> DeleteMineAsync(Guid id, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindMineAsync(tenant, id, cancellationToken) is not { } row)
        {
            return false;
        }

        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureUserSignaturesEnabledAsync(cancellationToken);
        EnsureVersion(row, expectedVersion);
        db.EmailSignatures.Remove(row);
        AddAudit(tenant, id, AuditAction.Deleted, Snapshot(row), null);
        await SaveAsync(cancellationToken);
        return true;
    }

    public async Task<SignatureView?> SetDefaultAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await FindMineAsync(tenant, id, cancellationToken) is not { } row)
        {
            return null;
        }

        await EnsureActiveMemberAsync(tenant, cancellationToken);
        await EnsureUserSignaturesEnabledAsync(cancellationToken);
        if (row.IsDefault)
        {
            return ToView(row);
        }

        JsonObject before = Snapshot(row);
        row.SetDefault(true, tenant.UserId, time.GetUtcNow());
        AddAudit(tenant, id, AuditAction.Updated, before, Snapshot(row));
        await SaveWithDefaultAsync(row, clearOthers: true, tenant, cancellationToken);
        return ToView(row);
    }

    private Task<EmailSignature?> FindMineAsync(TenantContext tenant, Guid id, CancellationToken cancellationToken) =>
        db.EmailSignatures.SingleOrDefaultAsync(s => s.Id == id && s.Kind == SignatureKind.User && s.OwnerUserId == tenant.UserId, cancellationToken);

    /// <summary>
    /// Yeni varsayılan aynı işlemde yazılır: önce eski varsayılan kaldırılır (filtreli benzersiz dizin iki varsayılana izin vermez), sonra yenisi
    /// kaydedilir. Eşzamanlı iki "varsayılan yap" ikincisinde dizin ihlaliyle 409 verir.
    /// </summary>
    private async Task SaveWithDefaultAsync(EmailSignature row, bool clearOthers, TenantContext tenant, CancellationToken cancellationToken)
    {
        if (!clearOthers)
        {
            await SaveAsync(cancellationToken);
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        Guid userId = tenant.UserId;
        Guid rowId = row.Id;
        await db.EmailSignatures
            .Where(s => s.Kind == SignatureKind.User && s.OwnerUserId == userId && s.IsDefault && s.Id != rowId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.IsDefault, false).SetProperty(s => s.UpdatedAt, now).SetProperty(s => s.UpdatedBy, userId)
                .SetProperty(s => s.Version, s => s.Version + 1), cancellationToken);
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static (string Name, string Body) Validate(SignatureInput input, bool nameRequired)
    {
        string name = input.Name?.Trim() ?? string.Empty;
        if ((nameRequired && name.Length == 0) || name.Length > EmailSignature.NameMaxLength || name.Any(char.IsControl))
        {
            throw new TemplateValidationException(SignatureMessages.NameInvalid(EmailSignature.NameMaxLength), "name");
        }

        string body = input.BodyHtml ?? string.Empty;
        if (string.IsNullOrWhiteSpace(body) || body.Length > EmailSignature.BodyMaxLength)
        {
            throw new TemplateValidationException(SignatureMessages.BodyInvalid(EmailSignature.BodyMaxLength), "bodyHtml");
        }

        foreach (string placeholder in TemplateRules.Placeholders(body))
        {
            if (!SignatureRules.AllowedFields.Contains(placeholder, StringComparer.Ordinal))
            {
                throw new TemplateValidationException(SignatureMessages.FieldUnknown("{{" + placeholder + "}}"), "bodyHtml");
            }
        }

        string cleaned = HtmlSanitizer.Sanitize(body);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            throw new TemplateValidationException(SignatureMessages.BodyInvalid(EmailSignature.BodyMaxLength), "bodyHtml");
        }

        return (name, cleaned);
    }

    private async Task EnsureActiveMemberAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        // Destek erişimi (ve salt okunur anahtar) imza tanımlamaz (ADR-0028).
        bool active = !tenant.ReadOnly
            && await db.Memberships.AsNoTracking().AnyAsync(m => m.Id == tenant.MembershipId && m.Status == MembershipStatus.Active, cancellationToken);
        if (!active)
        {
            throw new TemplateForbiddenException(TemplateMessages.ActiveMemberRequired);
        }
    }

    private async Task EnsureUserSignaturesEnabledAsync(CancellationToken cancellationToken)
    {
        if (await settings.GetValueAsync(CoreModule.SettingKeys.UserSignaturesEnabled, cancellationToken) == CoreModule.SettingValues.No)
        {
            throw new TemplateForbiddenException(SignatureMessages.UserSignaturesDisabled);
        }
    }

    private static void EnsureVersion(EmailSignature row, long expectedVersion)
    {
        if (row.Version != expectedVersion)
        {
            throw new TemplateConflictException(SignatureMessages.Conflict);
        }
    }

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("İmza tenant bağlamı olmadan yönetilemez.");

    private static SignatureView ToView(EmailSignature s) =>
        new(s.Id, s.Kind, s.OwnerUserId, s.Name, s.BodyHtml, s.IsDefault, s.CreatedAt, s.UpdatedAt, s.Version);

    /// <summary>Denetim özeti: gövde içeriği yazılmaz; yalnızca uzunluk ve kısa özet.</summary>
    private static JsonObject Snapshot(EmailSignature s) => new()
    {
        ["name"] = s.Name,
        ["kind"] = s.Kind.ToString(),
        ["isDefault"] = s.IsDefault,
        ["content"] = $"{s.BodyHtml.Length} karakter, {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.BodyHtml)).AsSpan(0, 4)).ToLowerInvariant()}",
    };

    private void AddAudit(TenantContext tenant, Guid id, AuditAction action, JsonObject? before, JsonObject? after)
    {
        JsonObject changes = RecordDiff.Compute(before, after);
        if (changes.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(
            tenant.TenantId, tenant.UserId, CoreModule.AuditedEntityKeys.EmailSignature, id, action, changes, ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new TemplateConflictException(SignatureMessages.Conflict);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_EmailSignatures_", StringComparison.Ordinal) == true)
        {
            // Eşzamanlı iki istek tek kuruluş imzasını ya da tek varsayılanı ihlal etti: benzersiz dizin ikincisini reddeder.
            throw new TemplateConflictException(SignatureMessages.Conflict);
        }
    }
}
