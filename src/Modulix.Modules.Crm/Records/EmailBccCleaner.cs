using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Lifecycle;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// BCC temizliği (<see cref="EmailBccCleanupJob"/>): süresi dolan eşleşmeyen iletileri bağlarıyla siler, <see cref="RevokedKeepDays"/> günü geçen
/// iptal adresleri siler ve etkin olmayan (üyeliği biten ya da destek erişimine dönen) kullanıcıların etkin adreslerini kapatır. Kayıt boru
/// hattına girmeyen toplu işlemlerdir; işlem kaydı zamanlayıcıya aittir.
/// </summary>
internal sealed class EmailBccCleaner(IModuleData data, INotificationRecipients recipients, TimeProvider time)
{
    /// <summary>İptal edilen adresin silinmeden önce saklandığı süre (gün).</summary>
    public const int RevokedKeepDays = 90;

    public async Task<EmailBccCleanupRun> RunAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();

        // Bağlar iletiden önce silinir (yumuşak başvuru: yabancı anahtar yok, yetim bağ kalmasın).
        var expiredIds = data.Set<EmailBccMessage>().Where(m => m.Status == EmailBccStatus.Unmatched && m.ExpiresAt != null && m.ExpiresAt <= now).Select(m => m.Id);
        await data.Set<EmailBccLink>().Where(l => expiredIds.Contains(l.MessageId)).ExecuteDeleteAsync(cancellationToken);
        int messages = await data.Set<EmailBccMessage>().Where(m => m.Status == EmailBccStatus.Unmatched && m.ExpiresAt != null && m.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);

        DateTimeOffset oldRevoked = now.AddDays(-RevokedKeepDays);
        int deleted = await data.Set<EmailBccAddress>().Where(a => a.RevokedAt != null && a.RevokedAt <= oldRevoked).ExecuteDeleteAsync(cancellationToken);

        // Etkin olmayan üyenin adresi kapanır; ileti kabulü zaten sahibin etkin üyeliğini ister, bu yalnız kayıt tutarlılığıdır.
        List<Guid> owners = await data.Set<EmailBccAddress>().AsNoTracking().Where(a => a.RevokedAt == null).Select(a => a.UserId).Distinct().ToListAsync(cancellationToken);
        int revoked = 0;
        foreach (Guid userId in owners)
        {
            if (await recipients.FindAsync(userId, cancellationToken) is null)
            {
                revoked += await data.Set<EmailBccAddress>().Where(a => a.UserId == userId && a.RevokedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.RevokedAt, now), cancellationToken);
            }
        }

        return new EmailBccCleanupRun(messages, deleted, revoked);
    }
}
