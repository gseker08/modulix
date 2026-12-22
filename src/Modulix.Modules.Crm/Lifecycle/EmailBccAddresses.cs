using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Lifecycle;

/// <summary>
/// Kullanıcının BCC adresi yönetimi (oturumlu). Her kullanıcı yalnız kendi adresini yönetir; kullanıcı başına tek etkin adres vardır. Üretme,
/// yenileme ve iptal kayıt boru hattından geçer (denetim kaydı <c>crm.email-bcc.issued</c> / <c>.rotated</c> / <c>.revoked</c>). Jetonun kendisi
/// saklanmaz; ham adres yalnız üretme ve yenileme yanıtında bir kez döner, durum yanıtında yalnız son karakterler vardır.
/// </summary>
public interface IEmailBccAddresses
{
    Task<RecordResult<EmailBccAddressStatusDto>> StatusAsync(CancellationToken cancellationToken);

    /// <summary>Etkin adres yoksa üretir; varsa 409.</summary>
    Task<RecordResult<EmailBccAddressIssuedDto>> IssueAsync(CancellationToken cancellationToken);

    /// <summary>Etkin adresi iptal edip yenisini üretir (eski adres çalışmaz).</summary>
    Task<RecordResult<EmailBccAddressIssuedDto>> RotateAsync(CancellationToken cancellationToken);

    /// <summary>Etkin adresi iptal eder; yoksa 404.</summary>
    Task<RecordResult<bool>> RevokeAsync(CancellationToken cancellationToken);

    /// <summary>Yönetim görünümü: ayar, kutu ve etkin adres sayısı.</summary>
    Task<RecordResult<EmailBccAdminStatusDto>> AdminStatusAsync(CancellationToken cancellationToken);
}

internal sealed class EmailBccAddresses(
    IRecordPipeline pipeline, CrmStoreContext context, EmailBccAddressWriteSlot slot, ITenantSettingReader settings, ITenantContextAccessor tenant,
    INotificationRecipients recipients, TimeProvider time) : IEmailBccAddresses
{
    public const string IssuedReason = "crm.email-bcc.issued";
    public const string RotatedReason = "crm.email-bcc.rotated";
    public const string RevokedReason = "crm.email-bcc.revoked";

    public async Task<RecordResult<EmailBccAddressStatusDto>> StatusAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<EmailBccAddressStatusDto>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.EmailBcc.Disabled);
        }

        DateTimeOffset now = time.GetUtcNow();
        var active = await context.Data.Set<EmailBccAddress>().AsNoTracking()
            .Where(a => a.UserId == current.UserId && a.RevokedAt == null && (a.ExpiresAt == null || a.ExpiresAt > now))
            .Select(a => new { a.TokenHint, a.CreatedAt }).FirstOrDefaultAsync(cancellationToken);
        return RecordResult<EmailBccAddressStatusDto>.Ok(new EmailBccAddressStatusDto(
            await IsEnabledAsync(cancellationToken), await MailboxAsync(cancellationToken) is not null, active is not null, active?.TokenHint, active?.CreatedAt));
    }

    public Task<RecordResult<EmailBccAddressIssuedDto>> IssueAsync(CancellationToken cancellationToken) => CreateAsync(rotate: false, cancellationToken);

    public Task<RecordResult<EmailBccAddressIssuedDto>> RotateAsync(CancellationToken cancellationToken) => CreateAsync(rotate: true, cancellationToken);

    public async Task<RecordResult<bool>> RevokeAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.EmailBcc.Disabled);
        }

        try
        {
            return await pipeline.RunAtomicAsync(async ct =>
            {
                var revoked = await RevokeCoreAsync(current.UserId, RevokedReason, ct);
                if (!revoked.IsSuccess)
                {
                    return revoked;
                }

                return revoked.Value
                    ? RecordResult<bool>.Ok(true)
                    : RecordResult<bool>.Fail(RecordErrorCode.NotFound, CrmMessages.EmailBcc.AddressNotFound);
            }, cancellationToken);
        }
        finally
        {
            slot.Clear();
        }
    }

    public async Task<RecordResult<EmailBccAdminStatusDto>> AdminStatusAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is null)
        {
            return RecordResult<EmailBccAdminStatusDto>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.EmailBcc.Disabled);
        }

        DateTimeOffset now = time.GetUtcNow();
        int count = await context.Data.Set<EmailBccAddress>().AsNoTracking()
            .CountAsync(a => a.RevokedAt == null && (a.ExpiresAt == null || a.ExpiresAt > now), cancellationToken);
        return RecordResult<EmailBccAdminStatusDto>.Ok(new EmailBccAdminStatusDto(
            await IsEnabledAsync(cancellationToken), await MailboxAsync(cancellationToken) is not null, count));
    }

    private async Task<RecordResult<EmailBccAddressIssuedDto>> CreateAsync(bool rotate, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<EmailBccAddressIssuedDto>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.EmailBcc.Disabled);
        }

        if (!await IsEnabledAsync(cancellationToken))
        {
            return RecordResult<EmailBccAddressIssuedDto>.Fail(RecordErrorCode.Conflict, CrmMessages.EmailBcc.Disabled);
        }

        if (await MailboxAsync(cancellationToken) is not { } mailbox)
        {
            return RecordResult<EmailBccAddressIssuedDto>.Fail(RecordErrorCode.Conflict, CrmMessages.EmailBcc.NoMailbox);
        }

        // Destek erişimi ve pasif üyelik adres üretemez.
        if (await recipients.FindAsync(current.UserId, cancellationToken) is null)
        {
            return RecordResult<EmailBccAddressIssuedDto>.Fail(RecordErrorCode.PermissionDenied, CrmMessages.EmailBcc.NotMember);
        }

        DateTimeOffset now = time.GetUtcNow();
        if (!rotate && await context.Data.Set<EmailBccAddress>().AsNoTracking()
                .AnyAsync(a => a.UserId == current.UserId && a.RevokedAt == null && (a.ExpiresAt == null || a.ExpiresAt > now), cancellationToken))
        {
            return RecordResult<EmailBccAddressIssuedDto>.Fail(RecordErrorCode.Conflict, CrmMessages.EmailBcc.AddressExists);
        }

        string token = EmailBccRules.NewToken();
        try
        {
            return await pipeline.RunAtomicAsync(async ct =>
            {
                var revoked = await RevokeCoreAsync(current.UserId, RotatedReason, ct);
                if (!revoked.IsSuccess)
                {
                    return RecordResult<EmailBccAddressIssuedDto>.Fail(revoked.Error!);
                }

                slot.TokenHash = EmailBccRules.Hash(token);
                slot.TokenHint = EmailBccRules.Hint(token);
                slot.MembershipId = current.MembershipId;
                var created = await pipeline.CreateAsync(
                    new RecordCommand(CrmModule.Entities.EmailBccAddress, null, new JsonObject()) { Reason = rotate ? RotatedReason : IssuedReason }, ct);
                slot.Clear();
                if (!created.IsSuccess)
                {
                    return RecordResult<EmailBccAddressIssuedDto>.Fail(created.Error!);
                }

                return RecordResult<EmailBccAddressIssuedDto>.Ok(new EmailBccAddressIssuedDto(
                    $"{mailbox.Local}+{token}@{mailbox.Domain}", EmailBccRules.Hint(token), now));
            }, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("UX_EmailBccAddresses", StringComparison.Ordinal) == true)
        {
            // Aynı kullanıcı için eşzamanlı ikinci üretme: kullanıcı başına tek etkin adres dizini.
            return RecordResult<EmailBccAddressIssuedDto>.Fail(RecordErrorCode.Conflict, CrmMessages.EmailBcc.AddressConflict);
        }
        finally
        {
            slot.Clear();
        }
    }

    /// <summary>Kullanıcının etkin adreslerini boru hattıyla iptal eder; iptal edilen varsa true.</summary>
    private async Task<RecordResult<bool>> RevokeCoreAsync(Guid userId, string reason, CancellationToken cancellationToken)
    {
        List<Guid> activeIds = await context.Data.Set<EmailBccAddress>().AsNoTracking()
            .Where(a => a.UserId == userId && a.RevokedAt == null).Select(a => a.Id).ToListAsync(cancellationToken);
        foreach (Guid id in activeIds)
        {
            slot.Revoke = true;
            var updated = await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.EmailBccAddress, id, new JsonObject(), null) { Reason = reason }, cancellationToken);
            slot.Clear();
            if (!updated.IsSuccess)
            {
                return RecordResult<bool>.Fail(updated.Error!);
            }
        }

        return RecordResult<bool>.Ok(activeIds.Count > 0);
    }

    private async Task<bool> IsEnabledAsync(CancellationToken cancellationToken) =>
        string.Equals(await settings.GetValueAsync(CrmModule.SettingKeys.EmailBccEnabled, cancellationToken), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ayardaki kutu adresini (ek ve boşluk atılmış) yerel kısım ve alan adı olarak ayırır; tanımsız ya da bozuksa null.</summary>
    private async Task<(string Local, string Domain)?> MailboxAsync(CancellationToken cancellationToken) =>
        ParseMailbox(await settings.GetValueAsync(CrmModule.SettingKeys.EmailBccMailbox, cancellationToken));

    private static bool IsMailboxChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '@' or '.' or '-' or '_' or '+';

    internal static (string Local, string Domain)? ParseMailbox(string? value)
    {
        string text = (value ?? string.Empty).Trim().ToLowerInvariant();
        int at = text.IndexOf('@');
        if (at <= 0 || at != text.LastIndexOf('@') || at == text.Length - 1)
        {
            return null;
        }

        string local = EmailBccRules.StripPlus(text);
        local = local[..local.IndexOf('@')];
        string domain = text[(at + 1)..];
        return local.Length == 0 || !domain.Contains('.') || !text.All(IsMailboxChar) ? null : (local, domain);
    }
}
