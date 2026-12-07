using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Quotes;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Activities;

/// <summary>
/// Kullanıcının takvim aboneliği (ICS) bağlantısı yönetimi (oturumlu). Her kullanıcı yalnız kendi bağlantısını yönetir. Üretme ve iptal kayıt
/// boru hattından geçer (aktivite okuma izni, denetim kaydı <c>crm.calendar-feed.issued</c> / <c>.revoked</c>); ham belirteç ve tam adres yalnız
/// üretme yanıtındadır, hiçbir kayda yazılmaz. Ayar kapalıysa üretme 409'dur.
/// </summary>
public interface ICalendarFeeds
{
    Task<RecordResult<CalendarFeedStatusDto>> StatusAsync(CancellationToken cancellationToken);

    /// <summary>Yeni bağlantı üretir; varsa kullanıcının etkin bağlantısını aynı işlemde iptal eder (eski adres çalışmaz).</summary>
    Task<RecordResult<CalendarFeedIssuedDto>> IssueAsync(string publicUrl, CancellationToken cancellationToken);

    /// <summary>Etkin bağlantıyı iptal eder; etkin bağlantı yoksa bir şey yapmaz.</summary>
    Task<RecordResult<bool>> RevokeAsync(CancellationToken cancellationToken);
}

internal sealed class CalendarFeeds(
    IRecordPipeline pipeline, CrmStoreContext context, CalendarFeedWriteSlot slot, ITenantSettingReader settings, ITenantContextAccessor tenant,
    TimeProvider time) : ICalendarFeeds
{
    public const string IssuedReason = "crm.calendar-feed.issued";
    public const string RevokedReason = "crm.calendar-feed.revoked";

    public async Task<RecordResult<CalendarFeedStatusDto>> StatusAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<CalendarFeedStatusDto>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.CalendarFeed.Disabled);
        }

        DateTimeOffset now = time.GetUtcNow();
        var active = await context.Data.Set<CalendarFeed>().AsNoTracking()
            .Where(f => f.UserId == current.UserId && f.RevokedAt == null && f.ExpiresAt > now)
            .Select(f => new { f.CreatedAt, f.ExpiresAt }).FirstOrDefaultAsync(cancellationToken);
        return RecordResult<CalendarFeedStatusDto>.Ok(new CalendarFeedStatusDto(
            await CalendarFeedSetting.IsEnabledAsync(settings, cancellationToken), active is not null, active?.CreatedAt, active?.ExpiresAt));
    }

    public async Task<RecordResult<CalendarFeedIssuedDto>> IssueAsync(string publicUrl, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<CalendarFeedIssuedDto>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.CalendarFeed.Disabled);
        }

        if (!await CalendarFeedSetting.IsEnabledAsync(settings, cancellationToken))
        {
            return RecordResult<CalendarFeedIssuedDto>.Fail(RecordErrorCode.Conflict, CrmMessages.CalendarFeed.Disabled);
        }

        string token = QuoteTokens.New();
        try
        {
            return await pipeline.RunAtomicAsync(async ct =>
            {
                var revoked = await RevokeCoreAsync(current.UserId, ct);
                if (!revoked.IsSuccess)
                {
                    return RecordResult<CalendarFeedIssuedDto>.Fail(revoked.Error!);
                }

                slot.TokenHash = QuoteTokens.Hash(token);
                var created = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.CalendarFeed, null, new JsonObject()) { Reason = IssuedReason }, ct);
                slot.Clear();
                if (!created.IsSuccess)
                {
                    return RecordResult<CalendarFeedIssuedDto>.Fail(created.Error!);
                }

                DateTimeOffset expiresAt = time.GetUtcNow().AddDays(CalendarFeed.ValidDays);
                string url = $"{publicUrl.TrimEnd('/')}/api/public/crm-calendar/{current.TenantId:N}/{token}.ics";
                return RecordResult<CalendarFeedIssuedDto>.Ok(new CalendarFeedIssuedDto(url, expiresAt));
            }, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Aynı kullanıcı için eşzamanlı ikinci üretme: benzersiz etkin bağlantı dizini.
            return RecordResult<CalendarFeedIssuedDto>.Fail(RecordErrorCode.Conflict, CrmMessages.CalendarFeed.Conflict);
        }
        finally
        {
            slot.Clear();
        }
    }

    public async Task<RecordResult<bool>> RevokeAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.CalendarFeed.Disabled);
        }

        try
        {
            return await pipeline.RunAtomicAsync(ct => RevokeCoreAsync(current.UserId, ct), cancellationToken);
        }
        finally
        {
            slot.Clear();
        }
    }

    /// <summary>Kullanıcının etkin bağlantılarını boru hattıyla iptal eder.</summary>
    private async Task<RecordResult<bool>> RevokeCoreAsync(Guid userId, CancellationToken cancellationToken)
    {
        List<Guid> activeIds = await context.Data.Set<CalendarFeed>().AsNoTracking()
            .Where(f => f.UserId == userId && f.RevokedAt == null).Select(f => f.Id).ToListAsync(cancellationToken);
        if (activeIds.Count == 0)
        {
            return RecordResult<bool>.Ok(false);
        }

        foreach (Guid id in activeIds)
        {
            slot.Revoke = true;
            var updated = await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.CalendarFeed, id, new JsonObject(), null) { Reason = RevokedReason }, cancellationToken);
            slot.Clear();
            if (!updated.IsSuccess)
            {
                return RecordResult<bool>.Fail(updated.Error!);
            }
        }

        return RecordResult<bool>.Ok(true);
    }
}

/// <summary>Takvim aboneliği firma ayarı (<see cref="CrmModule.SettingKeys.CalendarFeedEnabled"/>): varsayılan açık.</summary>
internal static class CalendarFeedSetting
{
    public static async Task<bool> IsEnabledAsync(ITenantSettingReader settings, CancellationToken cancellationToken) =>
        !string.Equals(await settings.GetValueAsync(CrmModule.SettingKeys.CalendarFeedEnabled, cancellationToken), "false", StringComparison.OrdinalIgnoreCase);
}
