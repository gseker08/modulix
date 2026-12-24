using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Activities;

/// <summary>
/// Kullanıcının harici takvim bağlantısı (Google ya da Microsoft 365 / Outlook; kullanıcı başına tek etkin bağlantı). Her kullanıcı yalnız kendi bağlantısını yönetir; bağlanma ve kesme kayıt boru
/// hattından geçer (denetim kaydı yazılır; olay nedeni <c>crm.calendar-sync.connected</c> / <c>.disconnected</c>). Ayar kapalı ya da sağlayıcı yapılandırılmamışsa
/// bağlanılamaz; durum ve kesme çalışmaya devam eder.
/// Sağlayıcıda izin hiç geri alınmaz: geri alma aynı hesap ve istemcinin bütün iznini düşürür, başka firma ya da kullanıcının bağlantısını da
/// bozar (firmalar arası bakılamaz). Kesmede belirteç Modulix'ten silinir.
/// </summary>
public interface ICalendarConnections
{
    Task<RecordResult<CalendarSyncStatusDto>> StatusAsync(CancellationToken cancellationToken);

    /// <summary>Sağlayıcının yetkilendirme adresini üretir; dönüş, arayüzdeki sayfaya olur.</summary>
    Task<RecordResult<CalendarSyncConnectDto>> BeginAsync(string provider, string publicUrl, CancellationToken cancellationToken);

    /// <summary>
    /// Bağlanmayı tamamlar; sağlayıcı korunan durumdan okunur. <paramref name="requiredProvider"/> doluysa yalnız o sağlayıcının durumu kabul edilir.
    /// </summary>
    Task<RecordResult<CalendarSyncStatusDto>> CompleteAsync(
        string? requiredProvider, string publicUrl, string? code, string? state, CancellationToken cancellationToken);

    /// <summary>Etkin bağlantıyı keser; etkin bağlantı yoksa bir şey yapmaz.</summary>
    Task<RecordResult<bool>> DisconnectAsync(CancellationToken cancellationToken);
}

/// <summary>OAuth durum parametresinin korunan içeriği.</summary>
internal sealed record CalendarConnectState(
    Guid TenantId, Guid UserId, Guid MembershipId, string Provider, Guid Nonce, DateTimeOffset ExpiresAt, string CodeVerifier);

internal sealed class CalendarConnections(
    IRecordPipeline pipeline, CrmStoreContext context, CalendarConnectionWriteSlot slot, ITenantSettingReader settings,
    ITenantContextAccessor tenant, ITenantMembers members, IDataProtectionProvider protection, IEnumerable<ICalendarProvider> providers,
    TimeProvider time) : ICalendarConnections
{
    public const string ConnectedReason = "crm.calendar-sync.connected";
    public const string DisconnectedReason = "crm.calendar-sync.disconnected";
    public const string ReturnPath = "/crm/takvim-esitleme/donus";
    public const string StatePurpose = "Modulix.Crm.CalendarSync.State.v1";
    public const string RefreshTokenPurpose = "Modulix.Crm.CalendarSync.RefreshToken.v1";

    private static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);

    public async Task<RecordResult<CalendarSyncStatusDto>> StatusAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<CalendarSyncStatusDto>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.CalendarSync.Disabled);
        }

        var active = await context.Data.Set<CalendarConnection>().AsNoTracking()
            .Where(c => c.UserId == current.UserId && c.RevokedAt == null)
            .Select(c => new
            {
                c.Provider, c.AccountEmail, c.ConnectedAt, c.Status, c.LastSyncedAt, c.LastSyncError, c.Scopes, c.ModulixCalendarMissingAt,
            })
            .FirstOrDefaultAsync(cancellationToken);
        List<CalendarProviderStatusDto> available = providers.Select(p => new CalendarProviderStatusDto(p.Key, p.IsConfigured)).ToList();
        bool enabled = await IsEnabledAsync(cancellationToken);
        bool inbound = enabled && string.Equals(
            await settings.GetValueAsync(CrmModule.SettingKeys.CalendarSyncInboundEnabled, cancellationToken), "true",
            StringComparison.OrdinalIgnoreCase);
        bool creates = inbound && await IsCreateEnabledAsync(cancellationToken);
        bool needsPermission = creates && active is not null && Find(active.Provider)?.ExtraCalendarScope is { } extra
            && !active.Scopes.Split(' ').Contains(extra, StringComparer.Ordinal);
        return RecordResult<CalendarSyncStatusDto>.Ok(new CalendarSyncStatusDto(
            enabled, available.Any(p => p.Configured), active is not null, active?.Provider, active?.AccountEmail,
            active?.ConnectedAt, active?.Status == CalendarConnectionStatus.NeedsReconnect,
            active?.LastSyncedAt, active?.LastSyncError, available, inbound, creates, needsPermission,
            creates && active?.ModulixCalendarMissingAt is not null));
    }

    public async Task<RecordResult<CalendarSyncConnectDto>> BeginAsync(string provider, string publicUrl, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<CalendarSyncConnectDto>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.CalendarSync.Disabled);
        }

        ICalendarProvider client = Find(provider) ?? throw new InvalidOperationException($"Takvim sağlayıcısı tanımlı değil: '{provider}'.");
        if (await DenyAsync(current, client, cancellationToken) is { } denied)
        {
            return RecordResult<CalendarSyncConnectDto>.Fail(denied);
        }

        if (await HasActiveAsync(current.UserId, cancellationToken))
        {
            return RecordResult<CalendarSyncConnectDto>.Fail(RecordErrorCode.Conflict, CrmMessages.CalendarSync.AlreadyConnected);
        }

        string verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var state = new CalendarConnectState(
            current.TenantId, current.UserId, current.MembershipId, client.Key, Guid.NewGuid(), time.GetUtcNow().Add(StateLifetime), verifier);
        string protectedState = protection.CreateProtector(StatePurpose).Protect(JsonSerializer.Serialize(state));
        string challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        bool creates = await IsCreateEnabledAsync(cancellationToken)
            && string.Equals(
                await settings.GetValueAsync(CrmModule.SettingKeys.CalendarSyncInboundEnabled, cancellationToken), "true",
                StringComparison.OrdinalIgnoreCase);
        return RecordResult<CalendarSyncConnectDto>.Ok(new CalendarSyncConnectDto(
            client.AuthorizationUrl(RedirectUri(publicUrl), protectedState, challenge, creates)));
    }

    public async Task<RecordResult<CalendarSyncStatusDto>> CompleteAsync(
        string? requiredProvider, string publicUrl, string? code, string? state, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<CalendarSyncStatusDto>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.CalendarSync.Disabled);
        }

        CalendarConnectState? parsed = ReadState(state);
        ICalendarProvider? client = Find(requiredProvider ?? parsed?.Provider);
        if (await DenyAsync(current, client, cancellationToken) is { } denied)
        {
            return RecordResult<CalendarSyncStatusDto>.Fail(denied);
        }

        // Durum oturumdaki firma, kullanıcı ve üyelikle birebir eşleşmeli: başkasının başlattığı bağlanma tamamlanamaz.
        if (string.IsNullOrWhiteSpace(code) || parsed is null || parsed.ExpiresAt <= time.GetUtcNow() || client is null || parsed.Provider != client.Key
            || parsed.TenantId != current.TenantId || parsed.UserId != current.UserId || parsed.MembershipId != current.MembershipId)
        {
            return RecordResult<CalendarSyncStatusDto>.Fail(RecordErrorCode.ValidationFailed, CrmMessages.CalendarSync.StateInvalid);
        }

        if (await context.Data.Set<CalendarConnection>().AsNoTracking().AnyAsync(c => c.ConnectNonce == parsed.Nonce, cancellationToken))
        {
            return RecordResult<CalendarSyncStatusDto>.Fail(RecordErrorCode.Conflict, CrmMessages.CalendarSync.StateUsed);
        }

        if (await HasActiveAsync(current.UserId, cancellationToken))
        {
            return RecordResult<CalendarSyncStatusDto>.Fail(RecordErrorCode.Conflict, CrmMessages.CalendarSync.AlreadyConnected);
        }

        CalendarAuthorization? tokens = await client.ExchangeAsync(code, parsed.CodeVerifier, RedirectUri(publicUrl), cancellationToken);
        if (tokens is null)
        {
            return RecordResult<CalendarSyncStatusDto>.Fail(RecordErrorCode.ValidationFailed, CrmMessages.CalendarSync.ProviderRejected);
        }

        string? email = tokens.Email;
        if (!tokens.CalendarScopeGranted || string.IsNullOrEmpty(tokens.RefreshToken)
            || string.IsNullOrWhiteSpace(email) || email.Length > CalendarConnection.AccountEmailMaxLength
            || tokens.Scope!.Length > CalendarConnection.ScopesMaxLength)
        {
            // Eksik izinle kayıt açılmaz; belirteç saklanmadan bırakılır.
            return RecordResult<CalendarSyncStatusDto>.Fail(RecordErrorCode.ValidationFailed, CrmMessages.CalendarSync.ConsentIncomplete);
        }

        var draft = new CalendarConnectionDraft(
            current.MembershipId, client.Key, email, Protector(current.TenantId, current.UserId).Protect(tokens.RefreshToken),
            tokens.Scope, parsed.Nonce);
        try
        {
            var created = await pipeline.RunAtomicAsync(async ct =>
            {
                slot.Draft = draft;
                var result = await pipeline.CreateAsync(
                    new RecordCommand(CrmModule.Entities.CalendarConnection, null, new JsonObject()) { Reason = ConnectedReason }, ct);
                slot.Clear();
                return result.IsSuccess ? RecordResult<bool>.Ok(true) : RecordResult<bool>.Fail(result.Error!);
            }, cancellationToken);
            if (!created.IsSuccess)
            {
                // Eşzamanlı ikinci bağlanma (etkin bağlantı ya da nonce dizini): boru hattı yalnız benzersiz dizin ihlalini (2601/2627)
                // bu iletiyle çakışmaya çevirir; diğer veritabanı hataları yukarı fırlar.
                return RecordResult<CalendarSyncStatusDto>.Fail(created.Error!.MessageKey == ServerMessages.Record.DuplicateKey.Key
                    ? new RecordError(RecordErrorCode.Conflict, CrmMessages.CalendarSync.AlreadyConnected)
                    : created.Error);
            }
        }
        finally
        {
            slot.Clear();
        }

        return await StatusAsync(cancellationToken);
    }

    public async Task<RecordResult<bool>> DisconnectAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.CalendarSync.Disabled);
        }

        var active = await context.Data.Set<CalendarConnection>().AsNoTracking()
            .Where(c => c.UserId == current.UserId && c.RevokedAt == null)
            .Select(c => new { c.Id }).FirstOrDefaultAsync(cancellationToken);
        if (active is null)
        {
            return RecordResult<bool>.Ok(false);
        }

        // Yerel kesme: bağlantı kapatılır, belirteç silinir.
        try
        {
            var revoked = await pipeline.RunAtomicAsync(async ct =>
            {
                slot.Revoke = true;
                var result = await pipeline.UpdateAsync(
                    new RecordCommand(CrmModule.Entities.CalendarConnection, active.Id, new JsonObject(), null) { Reason = DisconnectedReason }, ct);
                slot.Clear();
                if (!result.IsSuccess)
                {
                    return RecordResult<bool>.Fail(result.Error!);
                }

                // Anlık bildirim satırları da silinir; sağlayıcı çağrılmaz (abonelik süresi dolunca biter).
                await context.Data.Set<CalendarChannel>().Where(c => c.ConnectionId == active.Id).ExecuteDeleteAsync(ct);

                // Bağlar kesmeyle aynı işlemde silinir; sağlayıcıdaki olaylar kalır. Modulix takvimi bağları kalır (yeniden bağlanınca devralınır).
                await context.Data.Set<CalendarEventLink>()
                    .Where(l => l.ConnectionId == active.Id && l.ExternalCalendarId == null).ExecuteDeleteAsync(ct);
                return RecordResult<bool>.Ok(true);
            }, cancellationToken);
            if (!revoked.IsSuccess)
            {
                return revoked;
            }
        }
        finally
        {
            slot.Clear();
        }

        return RecordResult<bool>.Ok(true);
    }

    private static string RedirectUri(string publicUrl) => publicUrl.TrimEnd('/') + ReturnPath;

    /// <summary>Yenileme belirtecinin koruyucusu; amaç tenant ve kullanıcıya bağlıdır.</summary>
    internal static IDataProtector TokenProtector(IDataProtectionProvider protection, Guid tenantId, Guid userId) =>
        protection.CreateProtector(RefreshTokenPurpose, tenantId.ToString("N"), userId.ToString("N"));

    private IDataProtector Protector(Guid tenantId, Guid userId) => TokenProtector(protection, tenantId, userId);

    private ICalendarProvider? Find(string? key) => providers.FirstOrDefault(p => p.Key == key);

    private CalendarConnectState? ReadState(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CalendarConnectState>(protection.CreateProtector(StatePurpose).Unprotect(state));
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    private async Task<bool> IsEnabledAsync(CancellationToken cancellationToken) =>
        string.Equals(
            await settings.GetValueAsync(CrmModule.SettingKeys.CalendarSyncEnabled, cancellationToken), "true", StringComparison.OrdinalIgnoreCase);

    private async Task<bool> IsCreateEnabledAsync(CancellationToken cancellationToken) =>
        string.Equals(
            await settings.GetValueAsync(CrmModule.SettingKeys.CalendarSyncInboundCreateEnabled, cancellationToken), "true",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Bağlanma koşulları: firma ayarı, işletici yapılandırması ve etkin üyelik (destek erişimi sayılmaz).</summary>
    private async Task<RecordError?> DenyAsync(TenantContext current, ICalendarProvider? provider, CancellationToken cancellationToken)
    {
        if (!await IsEnabledAsync(cancellationToken))
        {
            return new RecordError(RecordErrorCode.Conflict, CrmMessages.CalendarSync.Disabled);
        }

        if (provider is { IsConfigured: false })
        {
            return new RecordError(RecordErrorCode.Conflict, CrmMessages.CalendarSync.NotConfigured);
        }

        return await members.IsActiveMemberAsync(current.UserId, cancellationToken)
            ? null
            : new RecordError(RecordErrorCode.PermissionDenied, CrmMessages.CalendarSync.NotMember);
    }

    private Task<bool> HasActiveAsync(Guid userId, CancellationToken cancellationToken) =>
        context.Data.Set<CalendarConnection>().AsNoTracking().AnyAsync(c => c.UserId == userId && c.RevokedAt == null, cancellationToken);
}
