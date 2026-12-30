using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Warehouse.Domain;
using Statuses = Modulix.Modules.Warehouse.WarehouseModule.AppointmentStatuses;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>
/// Rampa randevusu kayıtları. Yazma yalnızca modül uçlarından (rampa kilidi altında, <see cref="DockAppointmentGate"/>) yapılır. Aynı rampada
/// açık (planlandı, kapıda, rampada) randevuların [başlangıç, bitiş) aralıkları çakışamaz. Durum yalnız geçiş uçlarıyla ilerler ve her durumda
/// düzenlenebilen alanlar sınırlıdır; sonuçlanmış randevu salt okunurdur. Randevu silinmez.
/// </summary>
internal sealed partial class DockAppointmentRecordStore(WarehouseStoreContext context, DockAppointmentGate gate, IServiceProvider services)
    : WarehouseRecordStore<DockAppointment>(context)
{
    private static readonly string[] Directions = [WarehouseModule.AppointmentDirections.Inbound, WarehouseModule.AppointmentDirections.Outbound];

    // Listenin görünümü varsayılan sıralamayı belirler; süzgeçler sıralamadan önce uygulanır.
    private string? view;

    // Saat ilk kullanımda çözülür: firma saati ayarlar üzerinden kayıt boru hattına, o da depolara bağlıdır (kurucuda döngü olur).
    private ITenantClock Clock => services.GetRequiredService<ITenantClock>();

    public override string EntityKey => WarehouseModule.Entities.DockAppointment;

    protected override string ReadPermission => WarehouseModule.Permissions.AppointmentsRead;

    protected override string WritePermission => WarehouseModule.Permissions.AppointmentsWrite;

    protected override ServerMessage? CreateBlockedMessage => gate.IsOpen ? null : WarehouseMessages.Appointment.ModuleOnly;

    // Güncelleme ve silme: kapı yalnız modül uçlarında açıktır ve silme ucu yoktur.
    protected override ServerMessage? ImmutableMessage => gate.IsOpen ? null : WarehouseMessages.Appointment.ModuleOnly;

    protected override IReadOnlyList<RecordField<DockAppointment>> Fields { get; } =
    [
        Field.Choice<DockAppointment>("direction", Directions, a => a.Direction, (a, v) => a.Direction = v),
        Field.Reference<DockAppointment, Facility>("facilityId", WarehouseMessages.NotFound.Facility, a => a.FacilityId, (a, v) => a.FacilityId = v!.Value, required: true),
        Field.Reference<DockAppointment, Dock>("dockId", WarehouseMessages.Appointment.DockNotFound, a => a.DockId, (a, v) => a.DockId = v!.Value, required: true),
        DockFields.Moment<DockAppointment>("startsAt", a => a.StartsAt, (a, v) => a.StartsAt = v!.Value, required: true),
        Field.Integer<DockAppointment>("durationMinutes", a => a.DurationMinutes, (a, v) => a.DurationMinutes = v!.Value,
            DockAppointment.MinDurationMinutes, DockAppointment.MaxDurationMinutes, required: true),
        Field.Computed<DockAppointment>("endsAt", a => DockFields.Format(a.EndsAt)),
        Field.PartyRef<DockAppointment>("partyId", WarehouseMessages.Appointment.PartyNotFound, a => a.PartyId, (a, v) => a.PartyId = v),
        Field.Text<DockAppointment>("plate", DockAppointment.PlateMaxLength, a => a.Plate, (a, v) => a.Plate = v, upperCase: true),
        Field.Text<DockAppointment>("driverName", DockAppointment.DriverNameMaxLength, a => a.DriverName, (a, v) => a.DriverName = v),
        Field.Text<DockAppointment>("driverPhone", DockAppointment.DriverPhoneMaxLength, a => a.DriverPhone, (a, v) => a.DriverPhone = v),
        Field.Integer<DockAppointment>("palletCount", a => a.PalletCount, (a, v) => a.PalletCount = v, 0, 100_000),
        Field.Text<DockAppointment>("reference", DockAppointment.ReferenceMaxLength, a => a.Reference, (a, v) => a.Reference = v),
        Field.Text<DockAppointment>("note", DockAppointment.NoteMaxLength, a => a.Note, (a, v) => a.Note = v),
        Field.Computed<DockAppointment>("status", a => a.Status),
        Field.Computed<DockAppointment>("arrivedAt", a => DockFields.Format(a.ArrivedAt)),
        Field.Computed<DockAppointment>("dockedAt", a => DockFields.Format(a.DockedAt)),
        Field.Computed<DockAppointment>("completedAt", a => DockFields.Format(a.CompletedAt)),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<DockAppointment>> Filters { get; } = new Dictionary<string, RecordFilter<DockAppointment>>
    {
        ["facilityId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(a => a.FacilityId == id) : null,
        ["dockId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(a => a.DockId == id) : null,
        // Firma silme koruması bu süzgeçle kullanım sayar (SharedRecordReferences).
        ["partyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(a => a.PartyId == id) : null,
        ["status"] = (q, v) => q.Where(a => a.Status == v),
        ["direction"] = (q, v) => Directions.Contains(v) ? q.Where(a => a.Direction == v) : null,
    };

    protected override bool IsContextFilter(string name) => name == "view";

    protected override async Task<IQueryable<DockAppointment>?> ApplyContextFilterAsync(
        IQueryable<DockAppointment> source, string name, string value, CancellationToken cancellationToken)
    {
        view = value;
        switch (value)
        {
            case "today":
                // "Bugün" firmanın saat dilimindeki gündür.
                TenantDay day = await Clock.GetAsync(cancellationToken);
                DateTimeOffset from = day.StartOfDay(day.Today).ToUniversalTime();
                DateTimeOffset to = day.StartOfDay(day.Today.AddDays(1)).ToUniversalTime();
                return source.Where(a => a.StartsAt >= from && a.StartsAt < to);
            case "queue":
                return source.Where(a => a.Status == Statuses.AtGate);
            case "upcoming":
                DateTimeOffset now = (await Clock.GetAsync(cancellationToken)).UtcNow;
                return source.Where(a => a.Status == Statuses.Planned && a.StartsAt >= now);
            case "completed":
                return source.Where(a => a.Status == Statuses.Completed);
            case "all":
                return source;
            default:
                return null;
        }
    }

    protected override IOrderedQueryable<DockAppointment> Order(IQueryable<DockAppointment> source)
    {
        string? current = view;
        view = null;
        return current switch
        {
            // Araç sırası: önce gelen önde.
            "queue" => source.OrderBy(a => a.ArrivedAt),
            "completed" => source.OrderByDescending(a => a.CompletedAt),
            "all" => source.OrderByDescending(a => a.StartsAt),
            _ => source.OrderBy(a => a.StartsAt),
        };
    }

    // Firma adına göre sıralanmaz: firma görünürlüğü (CRM kapsamı) sıralamayla dolanılmasın.
    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending(
        "startsAt", "direction", "status", "facility", "dock", "plate", "driverName", "palletCount", "reference", "arrivedAt", "createdAt");

    protected override IOrderedQueryable<DockAppointment> Order(IQueryable<DockAppointment> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        IQueryable<Facility> facilities = Context.Data.Set<Facility>();
        IQueryable<Dock> docks = Context.Data.Set<Dock>();
        return sort?.TrimStart('-') switch
        {
            "startsAt" => By(source, a => a.StartsAt, desc),
            "direction" => By(source, a => a.Direction, desc).ThenBy(a => a.StartsAt),
            "status" => By(source, a => a.Status, desc).ThenBy(a => a.StartsAt),
            "facility" => By(source, a => facilities.Where(f => f.Id == a.FacilityId).Select(f => f.Code).FirstOrDefault(), desc).ThenBy(a => a.StartsAt),
            "dock" => By(source, a => docks.Where(d => d.Id == a.DockId).Select(d => d.Code).FirstOrDefault(), desc).ThenBy(a => a.StartsAt),
            "plate" => ByNullsLast(source, a => a.PlateKey, desc).ThenBy(a => a.StartsAt),
            "driverName" => ByNullsLast(source, a => a.DriverName, desc).ThenBy(a => a.StartsAt),
            "palletCount" => ByNullsLast(source, a => a.PalletCount, desc).ThenBy(a => a.StartsAt),
            "reference" => ByNullsLast(source, a => a.Reference, desc).ThenBy(a => a.StartsAt),
            "arrivedAt" => ByNullsLast(source, a => a.ArrivedAt, desc).ThenBy(a => a.StartsAt),
            "createdAt" => By(source, a => a.CreatedAt, desc),
            _ => Order(source),
        };
    }

    // Plaka boşluksuz ve büyük harfli anahtarla, firma adı alt sorguyla aranır.
    protected override IQueryable<DockAppointment> Search(IQueryable<DockAppointment> source, string term)
    {
        string plate = PlateKeyOf(term) ?? term;
        IQueryable<Guid> parties = Context.Data.Set<Party>().Where(p => p.Name.Contains(term)).Select(p => p.Id);
        return source.Where(a => (a.PlateKey != null && a.PlateKey.Contains(plate))
            || (a.DriverName != null && a.DriverName.Contains(term))
            || (a.Reference != null && a.Reference.Contains(term))
            || (a.PartyId != null && parties.Contains(a.PartyId.Value)));
    }

    protected override Task BeforeDeleteAsync(DockAppointment entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(WarehouseMessages.Appointment.ModuleOnly);

    protected override async Task AppliedAsync(DockAppointment entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        DockAppointment? stored = isNew
            ? null
            : await Context.Data.Set<DockAppointment>().AsNoTracking().SingleAsync(a => a.Id == entity.Id, cancellationToken);
        TenantDay day = await Clock.GetAsync(cancellationToken);
        List<RecordFieldError> errors = [];

        if (gate.Target is { } target)
        {
            await MoveToAsync(entity, stored!, target, day.UtcNow, cancellationToken);
        }
        else if (stored is not null)
        {
            CheckLockedFields(entity, stored, values, errors);
        }

        if (entity.Direction.Length == 0)
        {
            errors.Add(new RecordFieldError("direction", ServerMessages.Validation.Required));
        }

        entity.PlateKey = PlateKeyOf(entity.Plate);
        if (entity.PlateKey is null && entity.Status is Statuses.AtGate or Statuses.AtDock)
        {
            errors.Add(new RecordFieldError("plate", WarehouseMessages.Appointment.PlateRequired));
        }

        bool placeChanged = stored is null || stored.FacilityId != entity.FacilityId || stored.DockId != entity.DockId;
        bool startChanged = stored is null || stored.StartsAt != entity.StartsAt;
        bool slotChanged = placeChanged || startChanged || stored!.DurationMinutes != entity.DurationMinutes;

        // Değişmeyen geçmiş başlangıç düzenlemeyi engellemez.
        if (startChanged && (entity.StartsAt.Year > 9000 || DayOf(entity.StartsAt, day.Zone) < day.Today))
        {
            errors.Add(new RecordFieldError("startsAt", WarehouseMessages.Appointment.StartInPast));
        }

        if (errors.Count == 0 && slotChanged)
        {
            entity.EndsAt = entity.StartsAt.AddMinutes(entity.DurationMinutes);
            await CheckSlotAsync(entity, errors, cancellationToken);
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    /// <summary>Geçiş tablosu: Planlandı → Kapıda → Rampada → Tamamlandı; Planlandı/Kapıda → İptal; Planlandı → Gelmedi.</summary>
    private async Task MoveToAsync(DockAppointment entity, DockAppointment stored, string target, DateTimeOffset now, CancellationToken cancellationToken)
    {
        bool allowed = target switch
        {
            Statuses.AtGate or Statuses.NoShow => stored.Status == Statuses.Planned,
            Statuses.AtDock => stored.Status == Statuses.AtGate,
            Statuses.Completed => stored.Status == Statuses.AtDock,
            Statuses.Cancelled => stored.Status is Statuses.Planned or Statuses.AtGate,
            _ => false,
        };
        if (!allowed)
        {
            throw new RecordConflictException(WarehouseMessages.Appointment.InvalidTransition);
        }

        if (target == Statuses.NoShow && stored.StartsAt > now)
        {
            throw new RecordConflictException(WarehouseMessages.Appointment.NotStartedYet);
        }

        if (target == Statuses.AtDock && await Context.Data.Set<DockAppointment>().AsNoTracking()
            .AnyAsync(a => a.DockId == entity.DockId && a.Status == Statuses.AtDock && a.Id != entity.Id, cancellationToken))
        {
            throw new RecordConflictException(WarehouseMessages.Appointment.DockOccupied);
        }

        entity.Status = target;
        switch (target)
        {
            case Statuses.AtGate:
                entity.ArrivedAt = now;
                break;
            case Statuses.AtDock:
                entity.DockedAt = now;
                break;
            case Statuses.Completed:
                entity.CompletedAt = now;
                break;
        }
    }

    /// <summary>Duruma göre kilitli alanlar; sonuçlanmış randevunun hiçbir alanı değişmez.</summary>
    private void CheckLockedFields(DockAppointment entity, DockAppointment stored, JsonObject values, List<RecordFieldError> errors)
    {
        if (!Statuses.Open.Contains(stored.Status))
        {
            if (!JsonNode.DeepEquals(ToData(stored).Values, ToData(entity).Values))
            {
                throw new RecordConflictException(WarehouseMessages.Appointment.Closed);
            }

            return;
        }

        string[] locked = stored.Status switch
        {
            Statuses.AtGate => ["direction", "facilityId", "startsAt"],
            Statuses.AtDock => ["direction", "facilityId", "dockId", "startsAt", "durationMinutes"],
            _ => [],
        };
        JsonObject before = ToData(stored).Values;
        JsonObject after = ToData(entity).Values;
        errors.AddRange(locked.Where(name => values.ContainsKey(name) && !JsonNode.DeepEquals(before[name], after[name]))
            .Select(name => new RecordFieldError(name, WarehouseMessages.Appointment.FieldLocked)));
    }

    /// <summary>Tesis ve rampa etkin, rampa tesise ait olmalı; aralık rampanın açık randevularıyla çakışmamalı (rampa kilidi altında).</summary>
    private async Task CheckSlotAsync(DockAppointment entity, List<RecordFieldError> errors, CancellationToken cancellationToken)
    {
        if (!await Context.Data.Set<Facility>().AsNoTracking().AnyAsync(f => f.Id == entity.FacilityId && f.IsActive, cancellationToken))
        {
            errors.Add(new RecordFieldError("facilityId", WarehouseMessages.Appointment.FacilityInactive));
        }

        var dock = await Context.Data.Set<Dock>().AsNoTracking().Where(d => d.Id == entity.DockId)
            .Select(d => new { d.FacilityId, d.IsActive }).SingleOrDefaultAsync(cancellationToken);
        if (dock is null || dock.FacilityId != entity.FacilityId)
        {
            errors.Add(new RecordFieldError("dockId", WarehouseMessages.Appointment.DockOfOtherFacility));
        }
        else if (!dock.IsActive)
        {
            errors.Add(new RecordFieldError("dockId", WarehouseMessages.Appointment.DockInactive));
        }
        else if (await Context.Data.Set<DockAppointment>().AsNoTracking().AnyAsync(
            a => a.DockId == entity.DockId && a.Id != entity.Id && Statuses.Open.Contains(a.Status)
                && a.StartsAt < entity.EndsAt && a.EndsAt > entity.StartsAt,
            cancellationToken))
        {
            errors.Add(new RecordFieldError("startsAt", WarehouseMessages.Appointment.Overlap));
        }
    }

    private static DateOnly DayOf(DateTimeOffset moment, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, zone).DateTime);

    private static string? PlateKeyOf(string? plate)
    {
        string key = string.Concat((plate ?? string.Empty).Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        return key.Length == 0 ? null : key;
    }
}
