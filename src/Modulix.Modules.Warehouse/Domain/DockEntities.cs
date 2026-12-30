namespace Modulix.Modules.Warehouse.Domain;

/// <summary>
/// Rampa: bir tesisin araç yanaştırma noktası. Tesisi sonradan değişmez; kod tesis içinde benzersizdir. Pasif rampaya yeni randevu
/// verilmez, geçmiş randevuları korunur.
/// </summary>
public sealed class Dock : WarehouseEntity
{
    public const int CodeMaxLength = 30;
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 1000;

    public Guid FacilityId { get; internal set; }

    /// <summary>Tesis içinde benzersiz kısa kod (ör. "R-01"); büyük harfe çevrilir.</summary>
    public string Code { get; internal set; } = string.Empty;

    public string Name { get; internal set; } = string.Empty;

    public string? Description { get; internal set; }

    public bool IsActive { get; internal set; } = true;
}

/// <summary>
/// Rampa randevusu: bir aracın belirli bir rampada [<see cref="StartsAt"/>, <see cref="EndsAt"/>) aralığı için sözü. Silinmez, iptal
/// edilir. Durum ve varış, rampaya alınma, tamamlanma anlarını yalnızca sunucu yazar.
/// </summary>
public sealed class DockAppointment : WarehouseEntity
{
    public const int DirectionMaxLength = 10;
    public const int StatusMaxLength = 20;
    public const int MinDurationMinutes = 5;
    public const int MaxDurationMinutes = 1440;
    public const int PlateMaxLength = 20;
    public const int DriverNameMaxLength = 200;
    public const int DriverPhoneMaxLength = 30;
    public const int ReferenceMaxLength = 100;
    public const int NoteMaxLength = 1000;

    /// <summary>Yön anahtarı (<see cref="WarehouseModule.AppointmentDirections"/>).</summary>
    public string Direction { get; internal set; } = string.Empty;

    public Guid FacilityId { get; internal set; }

    public Guid DockId { get; internal set; }

    public DateTimeOffset StartsAt { get; internal set; }

    public int DurationMinutes { get; internal set; }

    /// <summary>Başlangıç + süre; sunucu hesaplar (çakışma sorgusu için saklanır).</summary>
    public DateTimeOffset EndsAt { get; internal set; }

    /// <summary>Aracın firması (Core ortak kaydı); isteğe bağlı.</summary>
    public Guid? PartyId { get; internal set; }

    public string? Plate { get; internal set; }

    /// <summary>Plakanın büyük harfli ve boşluksuz hali; arama için.</summary>
    public string? PlateKey { get; internal set; }

    public string? DriverName { get; internal set; }

    public string? DriverPhone { get; internal set; }

    public int? PalletCount { get; internal set; }

    public string? Reference { get; internal set; }

    public string? Note { get; internal set; }

    /// <summary>Durum anahtarı (<see cref="WarehouseModule.AppointmentStatuses"/>).</summary>
    public string Status { get; internal set; } = WarehouseModule.AppointmentStatuses.Planned;

    public DateTimeOffset? ArrivedAt { get; internal set; }

    public DateTimeOffset? DockedAt { get; internal set; }

    public DateTimeOffset? CompletedAt { get; internal set; }
}
