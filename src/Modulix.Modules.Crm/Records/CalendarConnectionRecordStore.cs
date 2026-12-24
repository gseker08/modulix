using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Yeni takvim bağlantısının boru hattına alan olarak çıkmayan değerleri.</summary>
internal sealed record CalendarConnectionDraft(
    Guid MembershipId, string Provider, string AccountEmail, string ProtectedRefreshToken, string Scopes, Guid ConnectNonce);

/// <summary>
/// Takvim bağlantısı yazma yuvası: <see cref="Activities.ICalendarConnections"/> belirteci (ve kesmede bayrağı) kayıt boru hattına bu yuva
/// üzerinden verir; genel uçtan bağlantı üretilemez ya da kesilemez. Kapsamlıdır, istek bitince yok olur.
/// </summary>
internal sealed class CalendarConnectionWriteSlot
{
    public CalendarConnectionDraft? Draft { get; set; }

    public bool Revoke { get; set; }

    /// <summary>Doluysa güncelleme, izin geçersiz olduğu için bağlantıyı "yeniden bağlan" durumuna alır (değer: hata kodu).</summary>
    public string? ReconnectReason { get; set; }

    /// <summary>Zamanlanmış işin yazdığı bağlantı: sahibi olmayan sistem kimliği yalnız bu kaydı görür. Yalnız iş kodu verir.</summary>
    public Guid? SystemTargetId { get; set; }

    public void Clear()
    {
        Draft = null;
        Revoke = false;
        ReconnectReason = null;
        SystemTargetId = null;
    }
}

/// <summary>
/// Takvim bağlantısı deposu. Yazma yalnızca <see cref="Activities.ICalendarConnections"/> ile olur; belirteç ve nonce kayda alan olarak çıkmaz,
/// denetim kaydına girmez. Kullanıcı yalnız kendi bağlantısını görür. Silinmez; kesilen bağlantı <c>revokedAt</c> ile kalır.
/// </summary>
internal sealed class CalendarConnectionRecordStore(CrmStoreContext context, CalendarConnectionWriteSlot slot)
    : CrmRecordStore<CalendarConnection>(context)
{
    public override string EntityKey => CrmModule.Entities.CalendarConnection;

    protected override string ReadPermission => CrmModule.Permissions.ActivitiesRead;

    // Kişisel bağlantıyı her aktivite okuyan kendi adına kurar; genel yazma uçları yuva olmadan 409 verir.
    protected override string WritePermission => CrmModule.Permissions.ActivitiesRead;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<CalendarConnection>> Fields { get; } =
    [
        Field.ReadOnly<CalendarConnection>("userId", c => c.UserId.ToString()),
        Field.ReadOnly<CalendarConnection>("provider", c => c.Provider),
        Field.ReadOnly<CalendarConnection>("accountEmail", c => c.AccountEmail),
        Field.ReadOnly<CalendarConnection>("status", c => c.Status.ToString()),
        Field.ReadOnly<CalendarConnection>("connectedAt", c => c.ConnectedAt.ToString("O", CultureInfo.InvariantCulture)),
        Field.ReadOnly<CalendarConnection>("revokedAt", c => c.RevokedAt?.ToString("O", CultureInfo.InvariantCulture)),
    ];

    protected override IOrderedQueryable<CalendarConnection> Order(IQueryable<CalendarConnection> source) =>
        source.OrderByDescending(c => c.CreatedAt);

    protected override IQueryable<CalendarConnection> Search(IQueryable<CalendarConnection> source, string term) => source.Where(c => false);

    // Başkasının bağlantısı (hesap adresi ve zamanları) görünmez.
    protected override Task<IQueryable<CalendarConnection>> RestrictAsync(IQueryable<CalendarConnection> source, CancellationToken cancellationToken)
    {
        Guid? me = Context.CurrentUserId;
        Guid? target = slot.SystemTargetId;
        return Task.FromResult(source.Where(c => c.UserId == me || c.Id == target));
    }

    protected override Task BeforeDeleteAsync(CalendarConnection entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(CrmMessages.CalendarSync.ViaService);

    protected override Task CreatedAsync(CalendarConnection entity, CancellationToken cancellationToken)
    {
        if (slot.Draft is not { } draft || Context.CurrentUserId is not { } userId)
        {
            throw new RecordConflictException(CrmMessages.CalendarSync.ViaService);
        }

        entity.UserId = userId;
        entity.MembershipId = draft.MembershipId;
        entity.Provider = draft.Provider;
        entity.AccountEmail = draft.AccountEmail;
        entity.ProtectedRefreshToken = draft.ProtectedRefreshToken;
        entity.Scopes = draft.Scopes;
        entity.ConnectNonce = draft.ConnectNonce;
        entity.Status = CalendarConnectionStatus.Active;
        entity.ConnectedAt = DateTimeOffset.UtcNow;
        return Task.CompletedTask;
    }

    protected override Task AppliedAsync(CalendarConnection entity, JsonObject values, CancellationToken cancellationToken)
    {
        // Yeni kayıtta sağlayıcı henüz boştur (CreatedAsync doldurur); yalnızca mevcut kayıtta kesme yuvası geçerlidir.
        if (entity.Provider.Length == 0)
        {
            return Task.CompletedTask;
        }

        if (slot.ReconnectReason is { } reason)
        {
            entity.RequireReconnect(reason);
            return Task.CompletedTask;
        }

        if (!slot.Revoke)
        {
            throw new RecordConflictException(CrmMessages.CalendarSync.ViaService);
        }

        entity.Revoke(DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
