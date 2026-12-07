using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Takvim aboneliği yazma yuvası: <see cref="Activities.ICalendarFeeds"/> belirtecin özetini (ve iptalde bayrağı) kayıt boru hattına bu yuva
/// üzerinden verir; özet genel kayıt alanı değildir, genel uçtan bağlantı üretilemez ya da iptal edilemez. Kapsamlıdır, istek bitince yok olur.
/// </summary>
internal sealed class CalendarFeedWriteSlot
{
    public string? TokenHash { get; set; }

    public bool Revoke { get; set; }

    public bool IsOpen => TokenHash is not null || Revoke;

    public void Clear()
    {
        TokenHash = null;
        Revoke = false;
    }
}

/// <summary>
/// Takvim aboneliği deposu. Yazma yalnızca <see cref="Activities.ICalendarFeeds"/> ile olur: boru hattı izin, denetim kaydı ve işlem bütünlüğünü
/// sağlar; belirtecin özeti kayda alan olarak çıkmaz, denetim kaydına girmez. Kullanıcı yalnız kendi bağlantısını görür. Silinmez; iptal edilen
/// bağlantı <c>revokedAt</c> ile kalır.
/// </summary>
internal sealed class CalendarFeedRecordStore(CrmStoreContext context, CalendarFeedWriteSlot slot) : CrmRecordStore<CalendarFeed>(context)
{
    public override string EntityKey => CrmModule.Entities.CalendarFeed;

    protected override string ReadPermission => CrmModule.Permissions.ActivitiesRead;

    // Bağlantıyı her aktivite okuyan kendi adına üretir; genel yazma uçları yuva olmadan zaten 409 verir.
    protected override string WritePermission => CrmModule.Permissions.ActivitiesRead;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<CalendarFeed>> Fields { get; } =
    [
        Field.ReadOnly<CalendarFeed>("userId", f => f.UserId.ToString()),
        Field.ReadOnly<CalendarFeed>("expiresAt", f => f.ExpiresAt.ToString("O", CultureInfo.InvariantCulture)),
        Field.ReadOnly<CalendarFeed>("revokedAt", f => f.RevokedAt?.ToString("O", CultureInfo.InvariantCulture)),
    ];

    protected override IOrderedQueryable<CalendarFeed> Order(IQueryable<CalendarFeed> source) => source.OrderByDescending(f => f.CreatedAt);

    protected override IQueryable<CalendarFeed> Search(IQueryable<CalendarFeed> source, string term) => source.Where(f => false);

    // Başkasının bağlantı kaydı (kullanıcı kimliği ve zamanları) görünmez.
    protected override Task<IQueryable<CalendarFeed>> RestrictAsync(IQueryable<CalendarFeed> source, CancellationToken cancellationToken)
    {
        Guid? me = Context.CurrentUserId;
        return Task.FromResult(source.Where(f => f.UserId == me));
    }

    protected override Task BeforeDeleteAsync(CalendarFeed entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(CrmMessages.CalendarFeed.ViaService);

    protected override Task CreatedAsync(CalendarFeed entity, CancellationToken cancellationToken)
    {
        if (slot.TokenHash is not { } hash || Context.CurrentUserId is not { } userId)
        {
            throw new RecordConflictException(CrmMessages.CalendarFeed.ViaService);
        }

        entity.Issue(userId, hash, DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    protected override Task AppliedAsync(CalendarFeed entity, JsonObject values, CancellationToken cancellationToken)
    {
        // Yeni kayıtta özet henüz boştur (CreatedAsync doldurur); yalnızca mevcut kayıtta iptal yuvası geçerlidir.
        if (entity.TokenHash.Length == 0)
        {
            return Task.CompletedTask;
        }

        if (!slot.Revoke)
        {
            throw new RecordConflictException(CrmMessages.CalendarFeed.ViaService);
        }

        entity.Revoke(DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
