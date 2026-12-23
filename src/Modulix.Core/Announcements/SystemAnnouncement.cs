namespace Modulix.Core.Announcements;

/// <summary>Duyurunun türü (ADR-0073). Sayı büyüdükçe banttaki önceliği artar (kesinti &gt; bakım &gt; sürüm &gt; bilgi).</summary>
public enum SystemAnnouncementKind
{
    Info = 1,
    Release = 2,
    Maintenance = 3,
    Outage = 4,
}

/// <summary>Duyurunun hedef firmaları.</summary>
public enum SystemAnnouncementTargetKind
{
    All = 1,
    Selected = 2,
    Module = 3,
}

/// <summary>Üst bandı kimin göreceği; liste ekranı her durumda yönetim izni ister.</summary>
public enum SystemAnnouncementAudience
{
    AllUsers = 1,
    Administrators = 2,
}

public enum SystemAnnouncementStatus
{
    Draft = 1,
    Published = 2,
    Withdrawn = 3,
}

/// <summary>Alan doğrulama hatası kodları; metinleri uç noktada çevrilir.</summary>
public enum SystemAnnouncementError
{
    TitleRequired,
    TitleTooLong,
    TitleInvalid,
    BodyRequired,
    BodyTooLong,
    KindInvalid,
    TargetKindInvalid,
    AudienceInvalid,
    ModuleRequired,
    ModuleUnknown,
    TargetsRequired,
    TargetsUnknown,
    EndsBeforeStart,
    EndsInPast,
    Locked,
    VersionRequired,
}

/// <summary>Bir duyurunun platform ekibince yazılan içeriği.</summary>
public sealed record SystemAnnouncementContent(
    string Title,
    string Body,
    SystemAnnouncementKind Kind,
    SystemAnnouncementTargetKind TargetKind,
    string? ModuleKey,
    IReadOnlyList<Guid> TargetTenantIds,
    SystemAnnouncementAudience Audience,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    bool ShowBanner,
    bool IsDismissible,
    bool SendEmail)
{
    /// <summary>Boşlukları kırpar, satır sonlarını birleştirir, hedef türüne ait olmayan alanları boşaltır ve zamanları UTC yapar.</summary>
    public SystemAnnouncementContent Normalize() => this with
    {
        Title = (Title ?? string.Empty).Trim(),
        Body = (Body ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim(),
        ModuleKey = TargetKind == SystemAnnouncementTargetKind.Module && !string.IsNullOrWhiteSpace(ModuleKey) ? ModuleKey.Trim() : null,
        TargetTenantIds = TargetKind == SystemAnnouncementTargetKind.Selected ? [.. (TargetTenantIds ?? []).Distinct()] : [],
        StartsAt = StartsAt?.ToUniversalTime(),
        EndsAt = EndsAt?.ToUniversalTime(),
    };

    /// <summary>Alan adı (istek gövdesindeki camelCase) başına ilk hata; boşsa içerik geçerlidir. Modül ve firma varlığı serviste denetlenir.</summary>
    public Dictionary<string, SystemAnnouncementError> Validate()
    {
        Dictionary<string, SystemAnnouncementError> errors = [];
        if (Title.Length == 0)
        {
            errors["title"] = SystemAnnouncementError.TitleRequired;
        }
        else if (Title.Length > SystemAnnouncement.TitleMaxLength)
        {
            errors["title"] = SystemAnnouncementError.TitleTooLong;
        }
        else if (Title.Any(char.IsControl))
        {
            // Başlık e-posta konusuna girer; satır sonu başlık enjeksiyonu olur.
            errors["title"] = SystemAnnouncementError.TitleInvalid;
        }

        if (Body.Length == 0)
        {
            errors["body"] = SystemAnnouncementError.BodyRequired;
        }
        else if (Body.Length > SystemAnnouncement.BodyMaxLength)
        {
            errors["body"] = SystemAnnouncementError.BodyTooLong;
        }

        if (!Enum.IsDefined(Kind))
        {
            errors["kind"] = SystemAnnouncementError.KindInvalid;
        }

        if (!Enum.IsDefined(Audience))
        {
            errors["audience"] = SystemAnnouncementError.AudienceInvalid;
        }

        if (!Enum.IsDefined(TargetKind))
        {
            errors["targetKind"] = SystemAnnouncementError.TargetKindInvalid;
        }
        else if (TargetKind == SystemAnnouncementTargetKind.Module && ModuleKey is null)
        {
            errors["moduleKey"] = SystemAnnouncementError.ModuleRequired;
        }
        else if (TargetKind == SystemAnnouncementTargetKind.Selected && TargetTenantIds.Count == 0)
        {
            // Boş "seçili firmalar" hedefi "bütün firmalar"a dönüşmez.
            errors["targetTenantIds"] = SystemAnnouncementError.TargetsRequired;
        }

        if (EndsAt is { } end && StartsAt is { } start && end <= start)
        {
            errors["endsAt"] = SystemAnnouncementError.EndsBeforeStart;
        }

        return errors;
    }
}

/// <summary>
/// Platform ekibinin bütün ya da seçili firmalara yazdığı sistem duyurusu (ADR-0073). Platform kaydıdır (platform şeması, RLS dışı);
/// firmaya neyin görüneceğine tek yerden (<c>SystemAnnouncementVisibility</c>) karar verilir.
/// </summary>
public sealed class SystemAnnouncement
{
    public const int TitleMaxLength = 200;
    public const int BodyMaxLength = 4000;
    public const int ModuleKeyMaxLength = 50;

    private SystemAnnouncement()
    {
        // EF Core için
    }

    public Guid Id { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string Body { get; private set; } = string.Empty;

    public SystemAnnouncementKind Kind { get; private set; }

    public SystemAnnouncementTargetKind TargetKind { get; private set; }

    public string? ModuleKey { get; private set; }

    public SystemAnnouncementAudience Audience { get; private set; }

    /// <summary>Taslakta boş olabilir; yayında doludur.</summary>
    public DateTimeOffset? StartsAt { get; private set; }

    public DateTimeOffset? EndsAt { get; private set; }

    public bool ShowBanner { get; private set; }

    public bool IsDismissible { get; private set; }

    public bool SendEmail { get; private set; }

    public SystemAnnouncementStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? PublishedAt { get; private set; }

    public DateTimeOffset? EmailQueuedAt { get; private set; }

    public int Version { get; private set; }

    /// <summary><paramref name="content"/> normalleştirilmiş ve doğrulanmış olmalıdır.</summary>
    public static SystemAnnouncement CreateDraft(SystemAnnouncementContent content, DateTimeOffset now)
    {
        SystemAnnouncement announcement = new()
        {
            Id = Guid.CreateVersion7(),
            Status = SystemAnnouncementStatus.Draft,
            CreatedAt = now,
            Version = 1,
        };
        announcement.Assign(content);
        return announcement;
    }

    /// <summary>
    /// Yayınlanan duyuruda değiştirilmek istenen kilitli alanlar (hedef, kimler görsün, başlangıç, e-posta); taslakta boştur.
    /// Başlangıç gönderilmezse (null) değişmemiş sayılır.
    /// </summary>
    public Dictionary<string, SystemAnnouncementError> LockedChanges(SystemAnnouncementContent content, IReadOnlyCollection<Guid> currentTargets)
    {
        Dictionary<string, SystemAnnouncementError> errors = [];
        if (Status != SystemAnnouncementStatus.Published)
        {
            return errors;
        }

        if (content.TargetKind != TargetKind)
        {
            errors["targetKind"] = SystemAnnouncementError.Locked;
        }
        else
        {
            if (content.ModuleKey != ModuleKey)
            {
                errors["moduleKey"] = SystemAnnouncementError.Locked;
            }

            if (!content.TargetTenantIds.ToHashSet().SetEquals(currentTargets))
            {
                errors["targetTenantIds"] = SystemAnnouncementError.Locked;
            }
        }

        if (content.Audience != Audience)
        {
            errors["audience"] = SystemAnnouncementError.Locked;
        }

        if (content.StartsAt is { } start && start != StartsAt)
        {
            errors["startsAt"] = SystemAnnouncementError.Locked;
        }

        if (content.SendEmail != SendEmail)
        {
            errors["sendEmail"] = SystemAnnouncementError.Locked;
        }

        return errors;
    }

    /// <summary>Geri çekilen düzenlenemez. Yayınlananda kilitli alanlar korunur; okundu bilgisi sıfırlanmaz.</summary>
    public void Update(SystemAnnouncementContent content)
    {
        if (Status == SystemAnnouncementStatus.Withdrawn)
        {
            throw new InvalidOperationException("Geri çekilen duyuru düzenlenemez.");
        }

        if (Status == SystemAnnouncementStatus.Published)
        {
            Title = content.Title;
            Body = content.Body;
            Kind = content.Kind;
            EndsAt = content.EndsAt;
            ShowBanner = content.ShowBanner;
            IsDismissible = content.IsDismissible;
        }
        else
        {
            Assign(content);
        }

        Version++;
    }

    /// <summary>Yayın anındaki başlangıç: yazılan değer, boşsa şimdi (dakikaya yuvarlanır; formda dakika girilir).</summary>
    public DateTimeOffset EffectiveStart(DateTimeOffset now) =>
        StartsAt ?? new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);

    /// <summary>Yayını engelleyen zaman hatası; yoksa null.</summary>
    public SystemAnnouncementError? PublishProblem(DateTimeOffset now)
    {
        if (EndsAt is not { } end)
        {
            return null;
        }

        if (end <= EffectiveStart(now))
        {
            return SystemAnnouncementError.EndsBeforeStart;
        }

        return end <= now ? SystemAnnouncementError.EndsInPast : null;
    }

    public void Publish(DateTimeOffset now)
    {
        if (Status != SystemAnnouncementStatus.Draft || PublishProblem(now) is not null)
        {
            throw new InvalidOperationException("Duyuru yayınlanamaz.");
        }

        StartsAt = EffectiveStart(now);
        Status = SystemAnnouncementStatus.Published;
        PublishedAt = now;
        Version++;
    }

    public void MarkEmailQueued(DateTimeOffset now) => EmailQueuedAt ??= now;

    public void Withdraw()
    {
        if (Status != SystemAnnouncementStatus.Published)
        {
            throw new InvalidOperationException("Yalnızca yayındaki duyuru geri çekilir.");
        }

        Status = SystemAnnouncementStatus.Withdrawn;
        Version++;
    }

    /// <summary>Firmaya görünür mü (hedef süzgeci ayrı): yayında ve başlamış.</summary>
    public bool IsStarted(DateTimeOffset now) => Status == SystemAnnouncementStatus.Published && StartsAt <= now;

    /// <summary>Güncel: başlamış, bitişi boş ya da ileride.</summary>
    public bool IsCurrent(DateTimeOffset now) => IsStarted(now) && (EndsAt is null || EndsAt > now);

    /// <summary>Geçmiş: başlamış ve bitişi geçmiş.</summary>
    public bool IsPast(DateTimeOffset now) => IsStarted(now) && EndsAt <= now;

    private void Assign(SystemAnnouncementContent content)
    {
        Title = content.Title;
        Body = content.Body;
        Kind = content.Kind;
        TargetKind = content.TargetKind;
        ModuleKey = content.ModuleKey;
        Audience = content.Audience;
        StartsAt = content.StartsAt;
        EndsAt = content.EndsAt;
        ShowBanner = content.ShowBanner;
        IsDismissible = content.IsDismissible;
        SendEmail = content.SendEmail;
    }
}

/// <summary>"Seçili firmalar" hedefinin satırı. Platform tablosudur; <c>TenantId</c> ile firma dışa aktarma/silme kapsamındadır.</summary>
public sealed class SystemAnnouncementTarget(Guid announcementId, Guid tenantId)
{
    public Guid AnnouncementId { get; private set; } = announcementId;

    public Guid TenantId { get; private set; } = tenantId;
}
