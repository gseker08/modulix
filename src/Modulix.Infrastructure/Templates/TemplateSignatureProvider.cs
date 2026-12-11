using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Modules;
using Modulix.Core.Templates;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Templates;

/// <summary>
/// Gönderenin imzası (ADR-0066 d1b): ayar açıksa kullanıcının varsayılan imzası, yoksa (ya da ayar kapalıysa) kuruluş imzası. Kullanıcı imzaları ayar
/// kapalıyken saklanır ama kullanılmaz. <c>{{gonderen.ad}}</c> ve <c>{{gonderen.eposta}}</c> doldurulur; sonuç temizlenmiş HTML'dir.
/// </summary>
internal sealed class TemplateSignatureProvider(ModulixDbContext db, ITenantSettingReader settings, INotificationRecipients recipients) : ITemplateSignatureProvider
{
    public async Task<string?> GetSignatureHtmlAsync(Guid userId, CancellationToken cancellationToken)
    {
        string? body = null;
        if (await settings.GetValueAsync(CoreModule.SettingKeys.UserSignaturesEnabled, cancellationToken) != CoreModule.SettingValues.No)
        {
            body = await db.EmailSignatures.AsNoTracking()
                .Where(s => s.Kind == SignatureKind.User && s.OwnerUserId == userId && s.IsDefault)
                .Select(s => s.BodyHtml).FirstOrDefaultAsync(cancellationToken);
        }

        body ??= await db.EmailSignatures.AsNoTracking()
            .Where(s => s.Kind == SignatureKind.Organization).Select(s => s.BodyHtml).FirstOrDefaultAsync(cancellationToken);
        if (body is null)
        {
            return null;
        }

        NotificationRecipient? sender = await recipients.FindAsync(userId, cancellationToken);
        return SignatureRules.Fill(body, sender?.DisplayName ?? string.Empty, sender?.Email ?? string.Empty);
    }
}
