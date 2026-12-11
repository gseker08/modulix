using Microsoft.EntityFrameworkCore.Storage;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Email;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Email;

/// <summary>
/// <see cref="ITenantEmailAdministration"/> uygulaması. platform.EmailMessages ve platform.TenantEmailSettings RLS dışıdır: her sorgu
/// oturumdaki tenant'ın kimliğiyle (yalnızca <see cref="ITenantContextAccessor"/>'dan) süzülür; TenantId'si olmayan platform e-postaları
/// hiçbir koşulda dönmez. Gövde alanları hiçbir sorguda okunmaz.
/// </summary>
internal sealed class TenantEmailAdministration(
    ModulixDbContext db, ITenantContextAccessor tenantAccessor, IAuditWriter audit, TimeProvider time, ILocalizer localizer,
    INotificationRecipients recipients, SmtpPasswordProtector passwordProtector, ITenantSmtpSender smtpSender, IOptions<EmailOptions> emailOptions,
    ILogger<TenantEmailAdministration> logger) : ITenantEmailAdministration
{
    // Firma SMTP denetim anahtarları: ayar değişiklikleri ve (hız sınırı için sayılan) sınama olayları. Parola değeri hiçbirinde yoktur.
    private const string SmtpAuditKey = "core.email-smtp";
    private const string SmtpTestAuditKey = "core.email-smtp-test";

    public async Task<EmailSettingsView> GetSettingsAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        TenantEmailSettings? row = await db.TenantEmailSettings.AsNoTracking().SingleOrDefaultAsync(s => s.TenantId == tenant.TenantId, cancellationToken);
        return ToView(row);
    }

    public async Task<EmailSettingsView> SaveSettingsAsync(string? fromName, string? replyTo, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        string? name = NormalizeFromName(fromName);
        string? reply = NormalizeReplyTo(replyTo);

        TenantEmailSettings? row = await db.TenantEmailSettings.SingleOrDefaultAsync(s => s.TenantId == tenant.TenantId, cancellationToken);
        if (VersionOf(row) != expectedVersion)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.Conflict);
        }

        JsonObject before = Snapshot(row?.FromName, row?.ReplyTo);
        AuditAction action;
        if (row is null)
        {
            row = new TenantEmailSettings { TenantId = tenant.TenantId };
            db.TenantEmailSettings.Add(row);
            action = AuditAction.Created;
        }
        else
        {
            action = AuditAction.Updated;
        }

        row.FromName = name;
        row.ReplyTo = reply;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedByMembershipId = tenant.MembershipId;
        AddAudit(tenant, CoreModule.AuditedEntityKeys.EmailSettings, tenant.TenantId, action, before, Snapshot(name, reply));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.Conflict);
        }
        catch (DbUpdateException) when (action == AuditAction.Created)
        {
            // Eşzamanlı ilk kayıt: birincil anahtar ikincisini reddeder.
            throw new EmailAdminConflictException(EmailAdminMessages.Conflict);
        }

        return ToView(row);
    }

    public async Task<EmailMessagePage> ListAsync(string? view, string? search, string? sort, int page, int pageSize, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Guid tenantId = tenant.TenantId;
        page = Math.Max(1, page);
        pageSize = pageSize <= 0 ? EmailAdminRules.DefaultPageSize : Math.Min(pageSize, EmailAdminRules.MaxPageSize);

        IQueryable<QueuedEmail> query = db.EmailMessages.AsNoTracking().Where(e => e.TenantId == tenantId);
        query = view?.Trim().ToLowerInvariant() switch
        {
            "pending" => query.Where(e => e.Status == EmailStatus.Pending),
            "failed" => query.Where(e => e.Status == EmailStatus.Failed),
            _ => query,
        };

        string? term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            term = term.Length > EmailAdminRules.SearchMaxLength ? term[..EmailAdminRules.SearchMaxLength] : term;
            query = query.Where(e => e.ToAddress.Contains(term) || e.Subject.Contains(term) || (e.ToName != null && e.ToName.Contains(term)));
        }

        int total = await query.CountAsync(cancellationToken);
        IOrderedQueryable<QueuedEmail> ordered = sort?.Trim().ToLowerInvariant() switch
        {
            "created" => query.OrderBy(e => e.CreatedAt),
            "status" => query.OrderBy(e => e.Status),
            "-status" => query.OrderByDescending(e => e.Status),
            "attempts" => query.OrderBy(e => e.AttemptCount),
            "-attempts" => query.OrderByDescending(e => e.AttemptCount),
            _ => query.OrderByDescending(e => e.CreatedAt),
        };

        // Gövde sütunları seçilmez; yalnızca liste alanları okunur.
        var rows = await ordered.ThenBy(e => e.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(e => new Row(e.Id, e.ToAddress, e.ToName, e.Subject, e.Status, e.AttemptCount, e.ManualRetryCount, e.LastError, e.CreatedAt, e.SentAt, e.Reference))
            .ToListAsync(cancellationToken);
        List<EmailMessageView> items = [];
        foreach (Row r in rows)
        {
            items.Add(ToView(r, await PublicErrorAsync(r.LastError, cancellationToken)));
        }

        return new EmailMessagePage(items, page, pageSize, total);
    }

    public async Task<EmailSummaryView> SummaryAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Guid tenantId = tenant.TenantId;
        DateTimeOffset since = time.GetUtcNow().AddHours(-24);
        IQueryable<QueuedEmail> own = db.EmailMessages.AsNoTracking().Where(e => e.TenantId == tenantId);
        int sent = await own.CountAsync(e => e.Status == EmailStatus.Sent && e.SentAt >= since, cancellationToken);
        int pending = await own.CountAsync(e => e.Status == EmailStatus.Pending, cancellationToken);
        int failed = await own.CountAsync(e => e.Status == EmailStatus.Failed, cancellationToken);
        return new EmailSummaryView(sent, pending, failed);
    }

    public async Task<EmailMessageView?> RetryAsync(Guid id, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        Guid tenantId = tenant.TenantId;
        await EnsureActiveMemberAsync(tenant, cancellationToken);

        DateTimeOffset now = time.GetUtcNow();
        int max = EmailAdminRules.MaxManualRetries;
        // Koşullu güncelleme ve denetim kaydı tek transaction'dadır (veri değişikliği ve denetim birlikte).
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Koşullu tek UPDATE: dispatcher'ın talebi yalnızca Pending satırlara uygulanır, bu güncelleme yalnızca Failed satırlara; ikisi çakışmaz.
        int affected = await db.EmailMessages
            .Where(e => e.Id == id && e.TenantId == tenantId && e.Status == EmailStatus.Failed && e.ManualRetryCount < max)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(e => e.Status, EmailStatus.Pending)
                    .SetProperty(e => e.NextAttemptAt, now)
                    .SetProperty(e => e.AttemptCount, 0)
                    .SetProperty(e => e.ManualRetryCount, e => e.ManualRetryCount + 1),
                cancellationToken);

        Row? row = await db.EmailMessages.AsNoTracking().Where(e => e.Id == id && e.TenantId == tenantId)
            .Select(e => new Row(e.Id, e.ToAddress, e.ToName, e.Subject, e.Status, e.AttemptCount, e.ManualRetryCount, e.LastError, e.CreatedAt, e.SentAt, e.Reference))
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        if (affected == 0)
        {
            throw new EmailAdminConflictException(row.Status == EmailStatus.Failed
                ? EmailAdminMessages.RetryLimit(max) : EmailAdminMessages.RetryNotFailed);
        }

        AddAudit(tenant, CoreModule.AuditedEntityKeys.EmailMessage, id, AuditAction.Updated,
            new JsonObject { ["status"] = nameof(EmailStatus.Failed), ["manualRetryCount"] = row.ManualRetryCount - 1 },
            new JsonObject { ["status"] = nameof(EmailStatus.Pending), ["manualRetryCount"] = row.ManualRetryCount });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToView(row, await PublicErrorAsync(row.LastError, cancellationToken));
    }

    private sealed record Row(
        Guid Id, string ToAddress, string? ToName, string Subject, EmailStatus Status, int AttemptCount, int ManualRetryCount, string? LastError,
        DateTimeOffset CreatedAt, DateTimeOffset? SentAt, string? Reference);

    private static EmailMessageView ToView(Row r, string? publicError) => new(
        r.Id, r.ToAddress, r.ToName, r.Subject, r.Status.ToString(), r.AttemptCount, r.ManualRetryCount, publicError, r.CreatedAt, r.SentAt, r.Reference,
        r.Status == EmailStatus.Failed && r.ManualRetryCount < EmailAdminRules.MaxManualRetries);

    // Ham hata metni (sunucu adı, iç adres) firmaya verilmez; çağıranın dilinde genel kategori döner.
    private async Task<string?> PublicErrorAsync(string? raw, CancellationToken cancellationToken)
    {
        EmailPublicError? error = EmailAdminRules.PublicError(raw);
        if (error is null)
        {
            return null;
        }

        string text = await localizer.TextAsync(error.Message, cancellationToken);
        return error.Code is null ? text : $"{text} ({error.Code})";
    }

    private static EmailSettingsView ToView(TenantEmailSettings? row) =>
        new(row?.FromName, row?.ReplyTo, VersionOf(row), row?.UpdatedAt);

    private static long VersionOf(TenantEmailSettings? row) =>
        row is { RowVersion.Length: 8 } ? BinaryPrimitives.ReadInt64BigEndian(row.RowVersion) : 0;

    private static string? NormalizeFromName(string? value)
    {
        string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is not null && (trimmed.Length > TenantEmailSettings.FromNameMaxLength || trimmed.Any(char.IsControl)))
        {
            throw new EmailAdminValidationException(EmailAdminMessages.FromNameInvalid(TenantEmailSettings.FromNameMaxLength), "fromName");
        }

        return trimmed;
    }

    private static string? NormalizeReplyTo(string? value)
    {
        string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is null)
        {
            return null;
        }

        try
        {
            // Kuyruk satırının adres kuralı: çıplak, tek adres; "Ad <adres>" ve ikinci adres reddedilir.
            if (trimmed.Length > TenantEmailSettings.ReplyToMaxLength || trimmed.Any(char.IsControl))
            {
                throw new ArgumentException("Geçersiz adres.");
            }

            return QueuedEmail.ValidateAddress(trimmed);
        }
        catch (ArgumentException)
        {
            throw new EmailAdminValidationException(EmailAdminMessages.ReplyToInvalid(TenantEmailSettings.ReplyToMaxLength), "replyTo");
        }
    }

    private static JsonObject Snapshot(string? fromName, string? replyTo) => new() { ["fromName"] = fromName, ["replyTo"] = replyTo };

    private async Task EnsureActiveMemberAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        // Destek erişimi (ve salt okunur anahtar) e-posta kimliğini değiştirmez, yeniden göndermez (ADR-0028).
        bool active = !tenant.ReadOnly
            && await db.Memberships.AsNoTracking().AnyAsync(m => m.Id == tenant.MembershipId && m.Status == MembershipStatus.Active, cancellationToken);
        if (!active)
        {
            throw new EmailAdminForbiddenException(EmailAdminMessages.ActiveMemberRequired);
        }
    }

    private void AddAudit(TenantContext tenant, string entityKey, Guid id, AuditAction action, JsonObject before, JsonObject after)
    {
        JsonObject changes = RecordDiff.Compute(before, after);
        if (changes.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(tenant.TenantId, tenant.UserId, entityKey, id, action, changes, ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
    }

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("E-posta yönetimi tenant bağlamı olmadan yapılamaz.");

    // ---------- firmaya özel SMTP ----------

    public async Task<SmtpSettingsView> GetSmtpAsync(CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        TenantEmailSettings? row = await db.TenantEmailSettings.AsNoTracking().SingleOrDefaultAsync(s => s.TenantId == tenant.TenantId, cancellationToken);
        return ToSmtpView(row);
    }

    public async Task<SmtpSettingsView> SaveSmtpAsync(SmtpSettingsInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        ValidatedSmtp valid = ValidateSmtp(input);

        TenantEmailSettings? row = await db.TenantEmailSettings.SingleOrDefaultAsync(s => s.TenantId == tenant.TenantId, cancellationToken);
        if (VersionOf(row) != expectedVersion)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.Conflict);
        }

        AuditAction action;
        if (row is null)
        {
            row = new TenantEmailSettings { TenantId = tenant.TenantId };
            db.TenantEmailSettings.Add(row);
            action = AuditAction.Created;
        }
        else
        {
            action = AuditAction.Updated;
        }

        string oldFingerprint = SmtpFingerprintOf(row);
        string? currentPassword = row.SmtpPasswordProtected is null ? null : passwordProtector.TryUnprotect(row.SmtpPasswordProtected);
        bool hadPassword = row.SmtpPasswordProtected is not null;
        bool passwordChanged = false;
        string? newProtected = row.SmtpPasswordProtected;
        if (!string.IsNullOrEmpty(input.Password))
        {
            passwordChanged = input.Password != currentPassword;
            if (passwordChanged)
            {
                newProtected = passwordProtector.Protect(input.Password);
            }
        }
        else if (input.ClearPassword && hadPassword)
        {
            passwordChanged = true;
            newProtected = null;
        }

        JsonObject before = SmtpSnapshot(row, passwordChanged: false);
        row.SmtpHost = valid.Host;
        row.SmtpPort = valid.Port;
        row.SmtpSecurity = valid.Security;
        row.SmtpFromAddress = valid.FromAddress;
        row.SmtpUserName = valid.UserName;
        if (passwordChanged)
        {
            row.SmtpPasswordProtected = newProtected;
        }

        if (passwordChanged || SmtpFingerprintOf(row) != oldFingerprint)
        {
            row.SmtpEnabled = false;
            row.SmtpTestOk = false;
            row.SmtpState = TenantSmtpState.None;
            row.SmtpConsecutiveFailures = 0;
        }

        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedByMembershipId = tenant.MembershipId;
        AddSmtpAudit(tenant, action, before, SmtpSnapshot(row, passwordChanged));
        await SaveSmtpChangesAsync(action == AuditAction.Created, cancellationToken);
        return ToSmtpView(row);
    }

    public async Task<SmtpTestResult> TestSmtpAsync(SmtpSettingsInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        ValidatedSmtp valid = ValidateSmtp(input);

        // Alıcı her zaman çağıranın kendi hesap adresidir; istekten adres alınmaz.
        NotificationRecipient self = await recipients.FindAsync(tenant.UserId, cancellationToken)
            ?? throw new EmailAdminForbiddenException(EmailAdminMessages.ActiveMemberRequired);
        if (string.IsNullOrWhiteSpace(self.Email))
        {
            throw new EmailAdminValidationException(EmailAdminMessages.SmtpTestNoAddress);
        }

        TenantEmailSettings? saved = await db.TenantEmailSettings.AsNoTracking().SingleOrDefaultAsync(s => s.TenantId == tenant.TenantId, cancellationToken);
        string? savedPassword = saved?.SmtpPasswordProtected is null ? null : passwordProtector.TryUnprotect(saved.SmtpPasswordProtected);
        string? password = !string.IsNullOrEmpty(input.Password) ? input.Password : input.ClearPassword ? null : savedPassword;

        // Hız sınırı bellek içi değildir: bu firmanın denetim kaydındaki sınama olayları sayılır; satır ağ çağrısından ÖNCE yazılır.
        // Eşzamanlı istekler sınırı birkaç sınama aşabilir (kabul edilen sınırlama: alıcı her zaman kendi adresidir).
        DateTimeOffset now = time.GetUtcNow();
        Guid tenantId = tenant.TenantId;
        int lastMinute = await db.AuditLog.AsNoTracking().CountAsync(
            a => a.TenantId == tenantId && a.EntityKey == SmtpTestAuditKey && a.OccurredAt > now.AddMinutes(-1), cancellationToken);
        int lastHour = await db.AuditLog.AsNoTracking().CountAsync(
            a => a.TenantId == tenantId && a.EntityKey == SmtpTestAuditKey && a.OccurredAt > now.AddHours(-1), cancellationToken);
        if (lastMinute >= TenantSmtpRules.TestPerMinute || lastHour >= TenantSmtpRules.TestPerHour)
        {
            throw new EmailRateLimitException(EmailAdminMessages.SmtpTestRateLimited(TenantSmtpRules.TestPerMinute, TenantSmtpRules.TestPerHour));
        }

        audit.Add(new AuditEntry(
            tenant.TenantId, tenant.UserId, SmtpTestAuditKey, tenant.TenantId, AuditAction.Updated,
            RecordDiff.Compute(new JsonObject(), new JsonObject { ["test"] = $"{valid.Host}:{valid.Port}, {now:u}" }),
            ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
        await db.SaveChangesAsync(cancellationToken);

        bool ok;
        string? error = null;
        try
        {
            TenantSmtpConnection connection = new(valid.Host, valid.Port, valid.Security, valid.FromAddress, valid.UserName, password);
            OutgoingEmail mail = new(
                Guid.NewGuid(), self.Email, self.DisplayName, await localizer.TextAsync(EmailAdminMessages.SmtpTestSubject, cancellationToken),
                $"<p>{System.Net.WebUtility.HtmlEncode(await localizer.TextAsync(EmailAdminMessages.SmtpTestBody, cancellationToken))}</p>",
                await localizer.TextAsync(EmailAdminMessages.SmtpTestBody, cancellationToken), AutoGenerated: true);
            await smtpSender.SendAsync(mail, connection, cancellationToken);
            ok = true;
        }
        catch (Exception exception) when (exception is TenantSmtpFailureException or PermanentEmailFailureException)
        {
            // Firmaya yalnız sınıflandırılmış ileti (ve varsa SMTP kodu) döner; ham ileti ağ ayrıntısı taşıyabildiği için yalnız günlüğe yazılır.
            ok = false;
            (ServerMessage text, int? code) = exception is TenantSmtpFailureException failure
                ? (failure.Kind switch
                {
                    TenantSmtpFailureKind.Resolve => EmailAdminMessages.SmtpTestErrorResolve,
                    TenantSmtpFailureKind.Connect => EmailAdminMessages.SmtpTestErrorConnect,
                    TenantSmtpFailureKind.Tls => EmailAdminMessages.SmtpTestErrorTls,
                    TenantSmtpFailureKind.Authentication => EmailAdminMessages.SmtpTestErrorAuthentication,
                    TenantSmtpFailureKind.Rejected => EmailAdminMessages.SmtpTestErrorRejected,
                    _ => EmailAdminMessages.SmtpTestErrorOther,
                }, failure.StatusCode)
                : (EmailAdminMessages.SmtpTestErrorRejected, (int?)null);
            error = await localizer.TextAsync(text, cancellationToken) + (code is { } smtpCode ? $" ({smtpCode})" : string.Empty);
            logger.LogWarning(exception, "Firma SMTP sınaması başarısız ({Host}:{Port}).", valid.Host, valid.Port);
        }

        // Sonuç yalnızca kayıtlı bilgilerle birebir aynı bilgiler sınandıysa (parola dahil) satıra yazılır.
        string fingerprint = TenantSmtpRules.Fingerprint(valid.Host, valid.Port, valid.Security.ToString(), valid.FromAddress, valid.UserName);
        bool matches = saved is not null && SmtpFingerprintOf(saved) == fingerprint && password == savedPassword;
        if (matches)
        {
            try
            {
                await db.TenantEmailSettings.Where(s => s.TenantId == tenantId).ExecuteUpdateAsync(
                    set => set
                        .SetProperty(s => s.SmtpTestedAt, now)
                        .SetProperty(s => s.SmtpTestedFingerprint, fingerprint)
                        .SetProperty(s => s.SmtpTestOk, ok),
                    cancellationToken);
            }
            catch (DbUpdateException)
            {
                matches = false;
            }
        }

        return new SmtpTestResult(ok, ok ? self.Email : null, error, matches);
    }

    public async Task<SmtpSettingsView> EnableSmtpAsync(long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        TenantEmailSettings row = await db.TenantEmailSettings.SingleOrDefaultAsync(s => s.TenantId == tenant.TenantId, cancellationToken)
            ?? throw new EmailAdminConflictException(EmailAdminMessages.SmtpNotConfigured);
        if (VersionOf(row) != expectedVersion)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.Conflict);
        }

        if (row.SmtpHost is null || !row.SmtpTestOk || row.SmtpTestedFingerprint != SmtpFingerprintOf(row))
        {
            throw new EmailAdminConflictException(EmailAdminMessages.SmtpTestRequired);
        }

        JsonObject before = SmtpSnapshot(row, passwordChanged: false);
        row.SmtpEnabled = true;
        row.SmtpState = TenantSmtpState.Ok;
        row.SmtpConsecutiveFailures = 0;
        row.SmtpAlertedAt = null;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedByMembershipId = tenant.MembershipId;
        AddSmtpAudit(tenant, AuditAction.Updated, before, SmtpSnapshot(row, passwordChanged: false));
        await SaveSmtpChangesAsync(created: false, cancellationToken);
        return ToSmtpView(row);
    }

    public async Task<SmtpSettingsView> DisableSmtpAsync(long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        await EnsureActiveMemberAsync(tenant, cancellationToken);
        TenantEmailSettings row = await db.TenantEmailSettings.SingleOrDefaultAsync(s => s.TenantId == tenant.TenantId, cancellationToken)
            ?? throw new EmailAdminConflictException(EmailAdminMessages.SmtpNotConfigured);
        if (VersionOf(row) != expectedVersion)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.Conflict);
        }

        JsonObject before = SmtpSnapshot(row, passwordChanged: false);
        row.SmtpEnabled = false;
        row.SmtpState = TenantSmtpState.None;
        row.SmtpConsecutiveFailures = 0;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedByMembershipId = tenant.MembershipId;
        AddSmtpAudit(tenant, AuditAction.Updated, before, SmtpSnapshot(row, passwordChanged: false));
        await SaveSmtpChangesAsync(created: false, cancellationToken);
        return ToSmtpView(row);
    }

    private sealed record ValidatedSmtp(string Host, int Port, TenantSmtpSecurity Security, string FromAddress, string? UserName);

    private ValidatedSmtp ValidateSmtp(SmtpSettingsInput input)
    {
        EmailOptions options = emailOptions.Value;
        string host = input.Host?.Trim() ?? string.Empty;
        if (TenantSmtpRules.ValidateHost(host, options.TenantSmtp.AllowPrivateNetworks) is { } hostError)
        {
            throw new EmailAdminValidationException(hostError, "host");
        }

        if (TenantSmtpRules.ValidatePort(input.Port) is { } portError)
        {
            throw new EmailAdminValidationException(portError, "port");
        }

        TenantSmtpSecurity security;
        string? securityText = input.Security?.Trim();
        if (string.Equals(securityText, "StartTls", StringComparison.OrdinalIgnoreCase))
        {
            security = TenantSmtpSecurity.StartTls;
        }
        else if (string.Equals(securityText, "Ssl", StringComparison.OrdinalIgnoreCase))
        {
            security = TenantSmtpSecurity.Ssl;
        }
        else
        {
            throw new EmailAdminValidationException(EmailAdminMessages.SmtpSecurityInvalid, "security");
        }

        if (TenantSmtpRules.ValidateFromAddress(input.FromAddress, options.FromAddress) is { } fromError)
        {
            throw new EmailAdminValidationException(fromError, "fromAddress");
        }

        string? userName = string.IsNullOrWhiteSpace(input.UserName) ? null : input.UserName.Trim();
        if (TenantSmtpRules.ValidateUserName(userName) is { } userError)
        {
            throw new EmailAdminValidationException(userError, "userName");
        }

        if (TenantSmtpRules.ValidatePassword(input.Password) is { } passwordError)
        {
            throw new EmailAdminValidationException(passwordError, "password");
        }

        return new ValidatedSmtp(host, input.Port!.Value, security, input.FromAddress!.Trim(), userName);
    }

    private static string SmtpFingerprintOf(TenantEmailSettings row) =>
        TenantSmtpRules.Fingerprint(row.SmtpHost, row.SmtpPort, row.SmtpSecurity?.ToString(), row.SmtpFromAddress, row.SmtpUserName);

    private static SmtpSettingsView ToSmtpView(TenantEmailSettings? row)
    {
        if (row is null)
        {
            return new SmtpSettingsView(null, null, null, null, null, false, false, nameof(TenantSmtpState.None), null, false, false, 0, 0);
        }

        bool configured = row.SmtpHost is not null;
        bool needsTest = configured && (!row.SmtpTestOk || row.SmtpTestedFingerprint != SmtpFingerprintOf(row));
        return new SmtpSettingsView(
            row.SmtpHost, row.SmtpPort, row.SmtpSecurity?.ToString(), row.SmtpFromAddress, row.SmtpUserName, row.SmtpPasswordProtected is not null,
            row.SmtpEnabled, row.SmtpState.ToString(), row.SmtpTestedAt, row.SmtpTestOk, needsTest, row.SmtpConsecutiveFailures, VersionOf(row));
    }

    // Denetim görüntüsü: alan değerleri ve parolanın varlığı/değiştiği; parola değeri (şifreli hali dahil) asla yazılmaz.
    private static JsonObject SmtpSnapshot(TenantEmailSettings row, bool passwordChanged)
    {
        JsonObject snapshot = new()
        {
            ["smtpHost"] = row.SmtpHost,
            ["smtpPort"] = row.SmtpPort,
            ["smtpSecurity"] = row.SmtpSecurity?.ToString(),
            ["smtpFromAddress"] = row.SmtpFromAddress,
            ["smtpUserName"] = row.SmtpUserName,
            ["smtpHasPassword"] = row.SmtpPasswordProtected is not null,
            ["smtpEnabled"] = row.SmtpEnabled,
            ["smtpState"] = row.SmtpState.ToString(),
        };
        if (passwordChanged)
        {
            snapshot["smtpPasswordChanged"] = true;
        }

        return snapshot;
    }

    private void AddSmtpAudit(TenantContext tenant, AuditAction action, JsonObject before, JsonObject after)
    {
        JsonObject changes = RecordDiff.Compute(before, after);
        if (changes.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(tenant.TenantId, tenant.UserId, SmtpAuditKey, tenant.TenantId, action, changes, ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
    }

    private async Task SaveSmtpChangesAsync(bool created, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.Conflict);
        }
        catch (DbUpdateException) when (created)
        {
            throw new EmailAdminConflictException(EmailAdminMessages.Conflict);
        }
    }
}
