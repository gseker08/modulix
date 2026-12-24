namespace Modulix.Modules.Crm.Domain;

/// <summary>Takvim eşitleme bağlantısının durumu.</summary>
public enum CalendarConnectionStatus
{
    Active = 0,

    /// <summary>Sağlayıcı izni artık geçerli değil; kullanıcı yeniden bağlanmalıdır.</summary>
    NeedsReconnect = 1,
}

/// <summary>
/// Kullanıcının harici takvim hesabı bağlantısı (kişisel; tenant + kullanıcı). Yenileme belirteci yalnız Data Protection ile şifreli tutulur ve
/// bağlantı kesilince silinir; erişim belirteci saklanmaz. Kullanıcı başına tek etkin bağlantı olur; kesilen bağlantı tekrar açılmaz.
/// <see cref="MembershipId"/> için <c>platform.Memberships</c> bileşik yabancı anahtarı migration'dadır (modül Core iç türünü göremez).
/// </summary>
public sealed class CalendarConnection : CrmEntity
{
    public const int ProviderMaxLength = 20;
    public const int AccountEmailMaxLength = 320;
    public const int ScopesMaxLength = 1000;
    public const int StatusMaxLength = 20;
    public const int LastErrorMaxLength = 100;
    public const int CalendarIdMaxLength = 512;

    public Guid UserId { get; internal set; }

    public Guid MembershipId { get; internal set; }

    public string Provider { get; internal set; } = string.Empty;

    public string AccountEmail { get; internal set; } = string.Empty;

    public string? ProtectedRefreshToken { get; internal set; }

    public string Scopes { get; internal set; } = string.Empty;

    public CalendarConnectionStatus Status { get; internal set; }

    public DateTimeOffset ConnectedAt { get; internal set; }

    /// <summary>Son hatanın kodu (ileti değil).</summary>
    public string? LastError { get; internal set; }

    public DateTimeOffset? RevokedAt { get; internal set; }

    /// <summary>Bağlanma isteğinin tek kullanımlık değeri: aynı OAuth durumu ikinci kez bağlantı üretemez.</summary>
    public Guid ConnectNonce { get; internal set; }

    /// <summary>Son başarılı eşitleme turu.</summary>
    public DateTimeOffset? LastSyncedAt { get; internal set; }

    /// <summary>Son eşitleme denemesi; tur sırası buna göredir.</summary>
    public DateTimeOffset? LastSyncAttemptAt { get; internal set; }

    /// <summary>Son eşitleme hatasının sabit kodu (sağlayıcı yanıtı ya da ileti değil); hata yoksa null.</summary>
    public string? LastSyncError { get; internal set; }

    /// <summary>Yenileme belirtecinin son yenilendiği an (belirteci boşta kalınca geçersizleşen sağlayıcıda); null ise bağlanmadan beri yenilenmedi.</summary>
    public DateTimeOffset? TokenRefreshedAt { get; internal set; }

    /// <summary>Takvimden okuma imleci (bu andan sonra değişen olaylar okunur); gelen yön kapalıyken null.</summary>
    public DateTimeOffset? InboundCursorAt { get; internal set; }

    /// <summary>Bu hesapta Modulix için açılan ayrı takvimin sağlayıcıdaki kimliği.</summary>
    public string? ModulixCalendarId { get; internal set; }

    /// <summary>Modulix takviminin okuma imleci; okunacak Modulix takvimi yokken null.</summary>
    public DateTimeOffset? ModulixCursorAt { get; internal set; }

    /// <summary>Modulix takvimi sağlayıcıda bulunamadığında dolu: yeniden oluşturulmaz (kesip yeniden bağlanmak gerekir).</summary>
    public DateTimeOffset? ModulixCalendarMissingAt { get; internal set; }

    /// <summary>Sağlayıcıdan anlık bildirim geldiyse ve henüz işlenmediyse dolu (takvim okunmadan önce temizlenir).</summary>
    public DateTimeOffset? NotifiedAt { get; internal set; }

    /// <summary>Sağlayıcı izni geçersiz: belirteç silinir, kullanıcı yeniden bağlanmalıdır.</summary>
    public void RequireReconnect(string errorCode)
    {
        Status = CalendarConnectionStatus.NeedsReconnect;
        ProtectedRefreshToken = null;
        LastSyncError = errorCode;
    }

    /// <summary>Bağlantıyı keser ve belirteci siler; zaten kesikse ilk kesme zamanı korunur.</summary>
    public void Revoke(DateTimeOffset now)
    {
        if (RevokedAt is not null)
        {
            return;
        }

        RevokedAt = now;
        ProtectedRefreshToken = null;
        Touch();
    }
}
