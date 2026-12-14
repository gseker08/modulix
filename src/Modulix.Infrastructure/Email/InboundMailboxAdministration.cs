using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Email;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Email;

/// <summary>
/// <see cref="IInboundMailboxAdministration"/> uygulaması. Tenant yalnızca <see cref="ITenantContextAccessor"/>'dan gelir; her sorgu
/// tenant kimliğiyle açıkça süzülür (RLS ve query filter'a ek olarak). Parola yanıtta, denetimde ve günlükte yoktur.
/// </summary>
internal sealed class InboundMailboxAdministration(
    ModulixDbContext db, ITenantContextAccessor tenantAccessor, IAuditWriter audit, TimeProvider time, ILocalizer localizer,
    SmtpPasswordProtector passwordProtector, IImapProbe probe, IOptions<EmailOptions> emailOptions,
    IEnumerable<IInboundMailTarget> targets, IModuleLicense license,
    ILogger<InboundMailboxAdministration> logger) : IInboundMailboxAdministration
{
    // Denetim anahtarları: kutu değişiklikleri ve (hız sınırı için sayılan) sınama olayları. Parola değeri hiçbirinde yoktur.
    private const string AuditKey = "core.inbound-mailbox";
    private const string TestAuditKey = "core.inbound-mailbox-test";

    public async Task<IReadOnlyList<InboundMailboxView>> ListAsync(CancellationToken cancellationToken)
    {
        Guid tenantId = RequireTenant().TenantId;
        List<InboundMailbox> rows = await db.InboundMailboxes.AsNoTracking().Where(m => m.TenantId == tenantId)
            .OrderBy(m => m.Name).ThenBy(m => m.Id).ToListAsync(cancellationToken);
        return [.. rows.Select(ToView)];
    }

    public async Task<InboundMailboxView?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        Guid tenantId = RequireTenant().TenantId;
        InboundMailbox? row = await db.InboundMailboxes.AsNoTracking().SingleOrDefaultAsync(m => m.TenantId == tenantId && m.Id == id, cancellationToken);
        return row is null ? null : ToView(row);
    }

    public async Task<InboundMailboxView> CreateAsync(InboundMailboxInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        Validated valid = Validate(input, tenant.MembershipId);
        await EnsureTargetAsync(tenant.TenantId, valid.TargetKey, cancellationToken);
        if (string.IsNullOrEmpty(input.Password))
        {
            throw new EmailAdminValidationException(EmailAdminMessages.MailboxPasswordRequired, "password");
        }

        await EnsureResponsibleAsync(tenant.TenantId, valid.ResponsibleMembershipId, cancellationToken);
        int count = await db.InboundMailboxes.CountAsync(m => m.TenantId == tenant.TenantId, cancellationToken);
        if (count >= InboundMailboxRules.MaxPerTenant)
        {
            throw new EmailAdminValidationException(EmailAdminMessages.MailboxLimit(InboundMailboxRules.MaxPerTenant));
        }

        await EnsureUniqueAsync(tenant.TenantId, null, valid, cancellationToken);
        DateTimeOffset now = time.GetUtcNow();
        InboundMailbox row = new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.TenantId,
            State = InboundMailboxState.Draft,
            CreatedAt = now,
            UpdatedAt = now,
            Version = 1,
            PasswordProtected = passwordProtector.ProtectImap(input.Password),
        };
        Apply(row, valid);
        db.InboundMailboxes.Add(row);
        AddAudit(tenant, row.Id, AuditAction.Created, new JsonObject(), Snapshot(row, passwordChanged: true));
        await SaveAsync(cancellationToken);
        return ToView(row);
    }

    public async Task<InboundMailboxView?> UpdateAsync(Guid id, InboundMailboxInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        Validated valid = Validate(input, tenant.MembershipId);
        await EnsureTargetAsync(tenant.TenantId, valid.TargetKey, cancellationToken);
        InboundMailbox? row = await db.InboundMailboxes.SingleOrDefaultAsync(m => m.TenantId == tenant.TenantId && m.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        if (row.Version != expectedVersion)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.MailboxConflict);
        }

        // Sorumlu değişmediyse yeniden doğrulanmaz: üye sonradan pasifleşse bile kutu düzenlenebilir kalır (alıcı işi her turda ayrıca denetler).
        if (valid.ResponsibleMembershipId != row.ResponsibleMembershipId)
        {
            await EnsureResponsibleAsync(tenant.TenantId, valid.ResponsibleMembershipId, cancellationToken);
        }

        await EnsureUniqueAsync(tenant.TenantId, id, valid, cancellationToken);

        string oldFingerprint = FingerprintOf(row);
        bool passwordChanged = false;
        string? newProtected = null;
        if (!string.IsNullOrEmpty(input.Password))
        {
            string? current = passwordProtector.TryUnprotectImap(row.PasswordProtected);
            passwordChanged = input.Password != current;
            newProtected = passwordChanged ? passwordProtector.ProtectImap(input.Password) : null;
        }

        JsonObject before = Snapshot(row, passwordChanged: false);
        Apply(row, valid);
        if (newProtected is not null)
        {
            row.PasswordProtected = newProtected;
        }

        if (passwordChanged || FingerprintOf(row) != oldFingerprint)
        {
            // Bağlantı bilgisi değişti: sınama sonucu geçersiz, etkin kutu devre dışı; başka bir posta kutusunun kontrol noktası geçerli olmaz.
            row.TestOk = false;
            row.TestedAt = null;
            row.TestedFingerprint = null;
            row.ConsecutiveFailures = 0;
            row.AlertedAt = null;
            row.LastErrorKind = null;
            row.UidValidity = null;
            row.LastUid = null;
            if (row.State is InboundMailboxState.Active or InboundMailboxState.Error)
            {
                row.State = InboundMailboxState.Disabled;
            }
        }

        Touch(row);
        AddAudit(tenant, row.Id, AuditAction.Updated, before, Snapshot(row, passwordChanged));
        await SaveAsync(cancellationToken);
        return ToView(row);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        InboundMailbox? row = await db.InboundMailboxes.SingleOrDefaultAsync(m => m.TenantId == tenant.TenantId && m.Id == id, cancellationToken);
        if (row is null)
        {
            return false;
        }

        AddAudit(tenant, row.Id, AuditAction.Deleted, Snapshot(row, passwordChanged: false), new JsonObject());
        db.InboundMailboxes.Remove(row);
        await SaveAsync(cancellationToken);
        return true;
    }

    public async Task<InboundMailboxTestResult?> TestAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        Guid tenantId = tenant.TenantId;
        InboundMailbox? row = await db.InboundMailboxes.AsNoTracking().SingleOrDefaultAsync(m => m.TenantId == tenantId && m.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        // Hız sınırı bellek içi değildir: bu firmanın denetim kaydındaki sınama olayları sayılır; satır ağ çağrısından ÖNCE yazılır.
        DateTimeOffset now = time.GetUtcNow();
        int lastMinute = await db.AuditLog.AsNoTracking().CountAsync(
            a => a.TenantId == tenantId && a.EntityKey == TestAuditKey && a.OccurredAt > now.AddMinutes(-1), cancellationToken);
        int lastHour = await db.AuditLog.AsNoTracking().CountAsync(
            a => a.TenantId == tenantId && a.EntityKey == TestAuditKey && a.OccurredAt > now.AddHours(-1), cancellationToken);
        if (lastMinute >= InboundMailboxRules.TestPerMinute || lastHour >= InboundMailboxRules.TestPerHour)
        {
            throw new EmailRateLimitException(EmailAdminMessages.SmtpTestRateLimited(InboundMailboxRules.TestPerMinute, InboundMailboxRules.TestPerHour));
        }

        audit.Add(new AuditEntry(
            tenantId, tenant.UserId, TestAuditKey, row.Id, AuditAction.Updated,
            RecordDiff.Compute(new JsonObject(), new JsonObject { ["test"] = $"{row.ImapHost}:{row.ImapPort}, {now:u}" }),
            ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
        await db.SaveChangesAsync(cancellationToken);

        string? password = passwordProtector.TryUnprotectImap(row.PasswordProtected);
        bool ok;
        string? error = null;
        if (password is null)
        {
            // Anahtar kaybı: parola çözülemez; yeniden girilmesi gerekir.
            ok = false;
            error = await localizer.TextAsync(EmailAdminMessages.SmtpTestErrorAuthentication, cancellationToken);
        }
        else
        {
            try
            {
                await probe.ProbeAsync(new ImapConnection(row.ImapHost, row.ImapPort, row.Security, row.UserName, password), cancellationToken);
                ok = true;
            }
            catch (ImapProbeException exception)
            {
                // Firmaya yalnız sınıflandırılmış ileti döner; ham ileti ağ ayrıntısı taşıyabildiği için yalnız günlüğe yazılır.
                ok = false;
                ServerMessage text = exception.Kind switch
                {
                    ImapFailureKind.Resolve => EmailAdminMessages.SmtpTestErrorResolve,
                    ImapFailureKind.Connect => EmailAdminMessages.SmtpTestErrorConnect,
                    ImapFailureKind.Tls => EmailAdminMessages.SmtpTestErrorTls,
                    ImapFailureKind.Authentication => EmailAdminMessages.SmtpTestErrorAuthentication,
                    _ => EmailAdminMessages.SmtpTestErrorOther,
                };
                error = await localizer.TextAsync(text, cancellationToken);
                logger.LogWarning(exception, "Posta kutusu IMAP sınaması başarısız ({Host}:{Port}).", row.ImapHost, row.ImapPort);
            }
        }

        // Sonuç kayıtlı bilgiler için yazılır; sınama sırasında bilgi değiştiyse parmak izi uyuşmaz ve etkinleştirmeye yetmez.
        string fingerprint = FingerprintOf(row);
        await db.InboundMailboxes.Where(m => m.TenantId == tenantId && m.Id == id).ExecuteUpdateAsync(
            set => set
                .SetProperty(m => m.TestedAt, now)
                .SetProperty(m => m.TestedFingerprint, fingerprint)
                .SetProperty(m => m.TestOk, ok),
            cancellationToken);
        return new InboundMailboxTestResult(ok, error);
    }

    public Task<InboundMailboxView?> EnableAsync(Guid id, long expectedVersion, CancellationToken cancellationToken) =>
        ChangeStateAsync(id, expectedVersion, enable: true, cancellationToken);

    public Task<InboundMailboxView?> DisableAsync(Guid id, long expectedVersion, CancellationToken cancellationToken) =>
        ChangeStateAsync(id, expectedVersion, enable: false, cancellationToken);

    public async Task<IReadOnlyList<InboundMailboxTargetView>> TargetsAsync(CancellationToken cancellationToken)
    {
        Guid tenantId = RequireTenant().TenantId;
        List<InboundMailboxTargetView> views = [];
        foreach (IInboundMailTarget target in targets.OrderBy(t => t.Label, StringComparer.CurrentCulture))
        {
            if (await license.AllowsAsync(tenantId, target.ModuleKey, write: true, cancellationToken))
            {
                views.Add(new InboundMailboxTargetView(target.Key, target.Label));
            }
        }

        return views;
    }

    /// <summary>Hedef kayıtlı ve modülü bu firmada yazılabilir olmalı (bilinmeyen anahtar 400).</summary>
    private async Task EnsureTargetAsync(Guid tenantId, string targetKey, CancellationToken cancellationToken)
    {
        IInboundMailTarget? target = targets.FirstOrDefault(t => t.Key == targetKey);
        if (target is null || !await license.AllowsAsync(tenantId, target.ModuleKey, write: true, cancellationToken))
        {
            throw new EmailAdminValidationException(EmailAdminMessages.MailboxTargetInvalid(InboundMailboxRules.TargetKeyMaxLength), "targetKey");
        }
    }

    private async Task<InboundMailboxView?> ChangeStateAsync(Guid id, long expectedVersion, bool enable, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        InboundMailbox? row = await db.InboundMailboxes.SingleOrDefaultAsync(m => m.TenantId == tenant.TenantId && m.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        if (row.Version != expectedVersion)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.MailboxConflict);
        }

        JsonObject before = Snapshot(row, passwordChanged: false);
        if (enable)
        {
            if (!row.TestOk || row.TestedFingerprint != FingerprintOf(row))
            {
                throw new EmailAdminConflictException(EmailAdminMessages.MailboxTestRequired);
            }

            // Kontrol noktası burada kurulmaz; alıcı iş ilk çalışmada kurar.
            row.State = InboundMailboxState.Active;
            row.ConsecutiveFailures = 0;
            row.AlertedAt = null;
            row.LastErrorKind = null;
        }
        else
        {
            row.State = InboundMailboxState.Disabled;
            row.ConsecutiveFailures = 0;
        }

        Touch(row);
        AddAudit(tenant, row.Id, AuditAction.Updated, before, Snapshot(row, passwordChanged: false));
        await SaveAsync(cancellationToken);
        return ToView(row);
    }

    private sealed record Validated(
        string Name, string Address, string Host, int Port, InboundMailboxSecurity Security, string UserName, string TargetKey,
        string? TargetOptions, Guid ResponsibleMembershipId);

    // Sorumlu verilmezse işlemi yapan üye (çağıran) sorumlu olur; etkin üyelik EnsureResponsibleAsync ile yine doğrulanır.
    private Validated Validate(InboundMailboxInput input, Guid defaultResponsible)
    {
        if (InboundMailboxRules.ValidateName(input.Name) is { } nameError)
        {
            throw new EmailAdminValidationException(nameError, "name");
        }

        if (InboundMailboxRules.ValidateAddress(input.Address) is { } addressError)
        {
            throw new EmailAdminValidationException(addressError, "address");
        }

        string host = input.ImapHost?.Trim() ?? string.Empty;
        if (InboundMailboxRules.ValidateHost(host, emailOptions.Value.TenantSmtp.AllowPrivateNetworks) is { } hostError)
        {
            throw new EmailAdminValidationException(hostError, "imapHost");
        }

        if (InboundMailboxRules.ValidatePort(input.ImapPort) is { } portError)
        {
            throw new EmailAdminValidationException(portError, "imapPort");
        }

        InboundMailboxSecurity security;
        string? securityText = input.Security?.Trim();
        if (string.Equals(securityText, "StartTls", StringComparison.OrdinalIgnoreCase))
        {
            security = InboundMailboxSecurity.StartTls;
        }
        else if (string.Equals(securityText, "Ssl", StringComparison.OrdinalIgnoreCase))
        {
            security = InboundMailboxSecurity.Ssl;
        }
        else
        {
            throw new EmailAdminValidationException(EmailAdminMessages.SmtpSecurityInvalid, "security");
        }

        if (InboundMailboxRules.ValidateUserName(input.UserName) is { } userError)
        {
            throw new EmailAdminValidationException(userError, "userName");
        }

        if (InboundMailboxRules.ValidatePassword(input.Password) is { } passwordError)
        {
            throw new EmailAdminValidationException(passwordError, "password");
        }

        if (InboundMailboxRules.ValidateTargetKey(input.TargetKey) is { } targetError)
        {
            throw new EmailAdminValidationException(targetError, "targetKey");
        }

        if (InboundMailboxRules.ValidateTargetOptions(input.TargetOptions) is { } optionsError)
        {
            throw new EmailAdminValidationException(optionsError, "targetOptions");
        }

        Guid responsible = input.ResponsibleMembershipId ?? defaultResponsible;
        if (responsible == Guid.Empty)
        {
            throw new EmailAdminValidationException(EmailAdminMessages.MailboxResponsibleInvalid, "responsibleMembershipId");
        }

        string? options = string.IsNullOrWhiteSpace(input.TargetOptions) ? null : input.TargetOptions.Trim();
        return new Validated(
            input.Name!.Trim(), input.Address!.Trim(), host, input.ImapPort!.Value, security, input.UserName!.Trim(), input.TargetKey!.Trim(), options, responsible);
    }

    private static void Apply(InboundMailbox row, Validated v)
    {
        row.Name = v.Name;
        row.Address = v.Address;
        row.ImapHost = v.Host;
        row.ImapPort = v.Port;
        row.Security = v.Security;
        row.UserName = v.UserName;
        row.TargetKey = v.TargetKey;
        row.TargetOptions = v.TargetOptions;
        row.ResponsibleMembershipId = v.ResponsibleMembershipId;
    }

    private void Touch(InboundMailbox row)
    {
        row.UpdatedAt = time.GetUtcNow();
        row.Version++;
    }

    // Sorumlu aynı tenant'ın etkin üyesi olmalıdır; destek üyeliği (Support) ve bekleyen/pasif üyelik sorumlu olamaz.
    private async Task EnsureResponsibleAsync(Guid tenantId, Guid membershipId, CancellationToken cancellationToken)
    {
        bool valid = await db.Memberships.AsNoTracking().AnyAsync(
            m => m.Id == membershipId && m.TenantId == tenantId && m.Status == MembershipStatus.Active, cancellationToken);
        if (!valid)
        {
            throw new EmailAdminValidationException(EmailAdminMessages.MailboxResponsibleInvalid, "responsibleMembershipId");
        }
    }

    private async Task EnsureUniqueAsync(Guid tenantId, Guid? ownId, Validated v, CancellationToken cancellationToken)
    {
        bool exists = await db.InboundMailboxes.AsNoTracking().AnyAsync(
            m => m.TenantId == tenantId && m.Address == v.Address && m.ImapHost == v.Host && m.Id != ownId, cancellationToken);
        if (exists)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.MailboxDuplicate);
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.MailboxConflict);
        }
        catch (DbUpdateException exception) when (exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        {
            // Eşzamanlı aynı adres ve sunucu kaydı: benzersiz dizin ikincisini reddeder.
            throw new EmailAdminConflictException(EmailAdminMessages.MailboxDuplicate);
        }
    }

    private static string FingerprintOf(InboundMailbox row) =>
        InboundMailboxRules.Fingerprint(row.ImapHost, row.ImapPort, row.Security.ToString(), row.UserName, row.Address);

    private static InboundMailboxView ToView(InboundMailbox r)
    {
        bool needsTest = !r.TestOk || r.TestedFingerprint != FingerprintOf(r);
        return new InboundMailboxView(
            r.Id, r.Name, r.Address, r.ImapHost, r.ImapPort, r.Security.ToString(), r.UserName, r.PasswordProtected.Length > 0,
            r.TargetKey, r.TargetOptions, r.ResponsibleMembershipId, r.State.ToString(), r.TestedAt, r.TestOk, needsTest,
            r.ConsecutiveFailures, r.LastSyncAt, r.LastErrorKind, r.ProcessedCount, r.SkippedCount, r.Version, r.CreatedAt, r.UpdatedAt);
    }

    // Denetim görüntüsü: alan değerleri ve parolanın varlığı/değiştiği; parola değeri (şifreli hali dahil) asla yazılmaz.
    private static JsonObject Snapshot(InboundMailbox row, bool passwordChanged)
    {
        JsonObject snapshot = new()
        {
            ["name"] = row.Name,
            ["address"] = row.Address,
            ["imapHost"] = row.ImapHost,
            ["imapPort"] = row.ImapPort,
            ["security"] = row.Security.ToString(),
            ["userName"] = row.UserName,
            ["hasPassword"] = row.PasswordProtected.Length > 0,
            ["targetKey"] = row.TargetKey,
            ["targetOptions"] = row.TargetOptions,
            ["responsibleMembershipId"] = row.ResponsibleMembershipId,
            ["state"] = row.State.ToString(),
        };
        if (passwordChanged)
        {
            snapshot["passwordChanged"] = true;
        }

        return snapshot;
    }

    private void AddAudit(TenantContext tenant, Guid id, AuditAction action, JsonObject before, JsonObject after)
    {
        JsonObject changes = RecordDiff.Compute(before, after);
        if (changes.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(tenant.TenantId, tenant.UserId, AuditKey, id, action, changes, ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
    }

    private async Task EnsureActiveMemberAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        // Destek erişimi (ve salt okunur anahtar) posta kutusu tanımını değiştirmez (ADR-0028).
        bool active = !tenant.ReadOnly
            && await db.Memberships.AsNoTracking().AnyAsync(m => m.Id == tenant.MembershipId && m.Status == MembershipStatus.Active, cancellationToken);
        if (!active)
        {
            throw new EmailAdminForbiddenException(EmailAdminMessages.ActiveMemberRequired);
        }
    }

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Posta kutusu yönetimi tenant bağlamı olmadan yapılamaz.");
}
