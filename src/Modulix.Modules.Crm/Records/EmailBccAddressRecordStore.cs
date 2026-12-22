using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// BCC adresi yazma yuvası: <see cref="Lifecycle.IEmailBccAddresses"/> jetonun özetini (ve iptalde bayrağı) kayıt boru hattına bu yuva üzerinden
/// verir; özet genel kayıt alanı değildir, genel uçtan adres üretilemez ya da iptal edilemez. Kapsamlıdır, istek bitince yok olur.
/// </summary>
internal sealed class EmailBccAddressWriteSlot
{
    public string? TokenHash { get; set; }

    public string? TokenHint { get; set; }

    public Guid MembershipId { get; set; }

    public bool Revoke { get; set; }

    public void Clear()
    {
        TokenHash = null;
        TokenHint = null;
        MembershipId = Guid.Empty;
        Revoke = false;
    }
}

/// <summary>
/// BCC adresi deposu ("crm.email-bcc-address"). Yazma yalnızca <see cref="Lifecycle.IEmailBccAddresses"/> ile olur: boru hattı izin, denetim
/// kaydı ve işlem bütünlüğünü sağlar; jetonun özeti kayda alan olarak çıkmaz. Kullanıcı yalnız kendi adres kaydını görür; silinmez, iptal edilen
/// adres <c>revokedAt</c> ile kalır (temizlik işi 90 gün sonra siler).
/// </summary>
internal sealed class EmailBccAddressRecordStore(CrmStoreContext context, EmailBccAddressWriteSlot slot) : CrmRecordStore<EmailBccAddress>(context)
{
    public override string EntityKey => CrmModule.Entities.EmailBccAddress;

    protected override string ReadPermission => CrmModule.Permissions.EmailBccUse;

    protected override string WritePermission => CrmModule.Permissions.EmailBccUse;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<EmailBccAddress>> Fields { get; } =
    [
        Field.ReadOnly<EmailBccAddress>("userId", a => a.UserId.ToString()),
        Field.ReadOnly<EmailBccAddress>("tokenHint", a => a.TokenHint),
        Field.ReadOnly<EmailBccAddress>("expiresAt", a => a.ExpiresAt?.ToString("O", CultureInfo.InvariantCulture)),
        Field.ReadOnly<EmailBccAddress>("revokedAt", a => a.RevokedAt?.ToString("O", CultureInfo.InvariantCulture)),
    ];

    protected override IOrderedQueryable<EmailBccAddress> Order(IQueryable<EmailBccAddress> source) => source.OrderByDescending(a => a.CreatedAt);

    protected override IQueryable<EmailBccAddress> Search(IQueryable<EmailBccAddress> source, string term) => source.Where(a => false);

    // Başkasının adres kaydı görünmez.
    protected override Task<IQueryable<EmailBccAddress>> RestrictAsync(IQueryable<EmailBccAddress> source, CancellationToken cancellationToken)
    {
        Guid? me = Context.CurrentUserId;
        return Task.FromResult(source.Where(a => a.UserId == me));
    }

    protected override Task BeforeDeleteAsync(EmailBccAddress entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(CrmMessages.EmailBcc.ViaService);

    protected override Task CreatedAsync(EmailBccAddress entity, CancellationToken cancellationToken)
    {
        if (slot.TokenHash is not { } hash || slot.TokenHint is not { } hint || Context.CurrentUserId is not { } userId)
        {
            throw new RecordConflictException(CrmMessages.EmailBcc.ViaService);
        }

        entity.UserId = userId;
        entity.MembershipId = slot.MembershipId;
        entity.TokenHash = hash;
        entity.TokenHint = hint;
        return Task.CompletedTask;
    }

    protected override Task AppliedAsync(EmailBccAddress entity, JsonObject values, CancellationToken cancellationToken)
    {
        // Yeni kayıtta özet henüz boştur (CreatedAsync doldurur); yalnızca mevcut kayıtta iptal yuvası geçerlidir.
        if (entity.TokenHash.Length == 0)
        {
            return Task.CompletedTask;
        }

        if (!slot.Revoke)
        {
            throw new RecordConflictException(CrmMessages.EmailBcc.ViaService);
        }

        entity.Revoke(DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
