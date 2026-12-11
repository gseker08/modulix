using Microsoft.EntityFrameworkCore.Storage;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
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
/// <see cref="ITenantEmailAdministration"/> uygulaması. platform.EmailMessages ve platform.TenantEmailSettings RLS dışıdır: her sorgu
/// oturumdaki tenant'ın kimliğiyle (yalnızca <see cref="ITenantContextAccessor"/>'dan) süzülür; TenantId'si olmayan platform e-postaları
/// hiçbir koşulda dönmez. Gövde alanları hiçbir sorguda okunmaz.
/// </summary>
internal sealed class TenantEmailAdministration(
    ModulixDbContext db, ITenantContextAccessor tenantAccessor, IAuditWriter audit, TimeProvider time, ILocalizer localizer) : ITenantEmailAdministration
{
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
}
