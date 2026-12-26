using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Sürücü kartları (ADR-0038 K2, dilim 3). Kişi yalnızca oluştururken seçilir ve bir kişinin tek sürücü kartı olur. Taşeron sürücüde
/// "Taşıyıcı" rollü firma zorunludur, kadrolu sürücüde taşıyıcı seçilmez. Varsayılan araç Filo'dan okunur (<see cref="Modulix.Modules.Fleet.Contracts.IVehicleDirectory"/>):
/// araç bu tenant'ta olmalı, motorlu (dorse/römork değil) ve pasif olmamalıdır; Filo kapalıysa araç seçilemez. Sürücü silinmez (K12).
/// Kart isteğe bağlı olarak bir kullanıcı hesabına bağlanır (<c>userId</c>): etkin üye, en çok bir kart; bağı yalnız sefer okuma kapsamı
/// "Tümü" olan kullanıcı kurar, değiştirir ya da kaldırır.
/// Liste kişinin adına göre sıralanır ve kişinin adı, soyadı, telefonu ve e-postasıyla aranır.
/// </summary>
internal sealed partial class DriverRecordStore(LogisticsStoreContext context) : LogisticsRecordStore<Driver>(context), IRecordLabelProvider
{
    /// <summary>Sürücüyü başka listelerde (süreli belge) kişinin adı soyadıyla tanıtır.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> LabelsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        Guid[] wanted = [.. ids];
        return await Context.Data.Set<Driver>().AsNoTracking().Where(d => wanted.Contains(d.Id))
            .Join(Context.Data.Set<Person>().AsNoTracking(), d => d.PersonId, p => p.Id, (d, p) => new { d.Id, Name = p.FirstName + " " + p.LastName })
            .ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
    }

    public override string EntityKey => LogisticsModule.Entities.Driver;

    protected override string ReadPermission => LogisticsModule.Permissions.DriversRead;

    protected override string WritePermission => LogisticsModule.Permissions.DriversWrite;

    protected override IReadOnlyList<RecordField<Driver>> Fields { get; } =
    [
        Field.PersonRef<Driver>("personId", LogisticsMessages.NotFound.Person, d => d.PersonId, (d, v) => d.PersonId = v!.Value, required: true, createOnly: true),
        Field.Id<Driver>("userId", d => d.UserId, (d, v) => d.UserId = v),
        Field.Choice<Driver>("driverType", Driver.Types.All, d => d.DriverType, (d, v) => d.DriverType = v),
        Field.PartyRef<Driver>("carrierPartyId", LogisticsMessages.NotFound.Carrier, d => d.CarrierPartyId, (d, v) => d.CarrierPartyId = v),
        Field.Id<Driver>("defaultVehicleId", d => d.DefaultVehicleId, (d, v) => d.DefaultVehicleId = v),
        Field.Choice<Driver>("status", Driver.Statuses.All, d => d.Status, (d, v) => d.Status = v),
        Field.Text<Driver>("notes", Driver.NotesMaxLength, d => d.Notes, (d, v) => d.Notes = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Driver>> Filters { get; } = new Dictionary<string, RecordFilter<Driver>>
    {
        ["status"] = (q, v) => Driver.Statuses.All.Contains(v) ? q.Where(d => d.Status == v) : null,
        ["driverType"] = (q, v) => Driver.Types.All.Contains(v) ? q.Where(d => d.DriverType == v) : null,
        ["carrierPartyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(d => d.CarrierPartyId == id) : null,
        ["personId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(d => d.PersonId == id) : null,
        ["defaultVehicleId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(d => d.DefaultVehicleId == id) : null,
    };

    private IQueryable<Person> People => Context.Data.Set<Person>().AsNoTracking();

    protected override IOrderedQueryable<Driver> Order(IQueryable<Driver> source) =>
        source.OrderBy(d => People.Where(p => p.Id == d.PersonId).Select(p => p.LastName).FirstOrDefault())
            .ThenBy(d => People.Where(p => p.Id == d.PersonId).Select(p => p.FirstName).FirstOrDefault());

    // Başlığa göre sıralama: ad (kişinin soyadı, adı), tür, durum, kayıt zamanı; eşitler ada göre.
    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("name", "driverType", "status", "createdAt");

    protected override IOrderedQueryable<Driver> Order(IQueryable<Driver> source, string? sort)
    {
        var desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "name" => By(source, d => People.Where(p => p.Id == d.PersonId).Select(p => p.LastName + " " + p.FirstName).FirstOrDefault(), desc),
            "driverType" => By(source, d => d.DriverType, desc).ThenBy(d => d.CreatedAt),
            "status" => By(source, d => d.Status, desc).ThenBy(d => d.CreatedAt),
            "createdAt" => By(source, d => d.CreatedAt, desc),
            _ => Order(source),
        };
    }

    protected override IQueryable<Driver> Search(IQueryable<Driver> source, string term)
    {
        var matches = People.Where(p => p.FirstName.Contains(term) || p.LastName.Contains(term) || (p.FirstName + " " + p.LastName).Contains(term)
            || (p.Phone != null && p.Phone.Contains(term)) || (p.Email != null && p.Email.Contains(term))).Select(p => p.Id);
        return source.Where(d => matches.Contains(d.PersonId));
    }

    protected override async Task AppliedAsync(Driver entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();

        if (values.ContainsKey("userId"))
        {
            await CheckUserLinkAsync(entity, isNew, errors, cancellationToken);
        }

        if (isNew && await Context.Data.Set<Driver>().AsNoTracking().AnyAsync(d => d.PersonId == entity.PersonId && d.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("personId", LogisticsMessages.Driver.Duplicate));
        }

        if (entity.DriverType == Driver.Types.Subcontracted)
        {
            if (entity.CarrierPartyId is not { } carrier)
            {
                errors.Add(new RecordFieldError("carrierPartyId", LogisticsMessages.Driver.SubcontractNeedsCarrier));
            }
            else if (isNew || values.ContainsKey("carrierPartyId") || values.ContainsKey("driverType"))
            {
                // Rol, taşıyıcı ya da tür değişince denetlenir; firmadan rol sonradan kalksa da kayıtlı kart bozulmaz.
                var roles = await Context.Data.Set<Party>().AsNoTracking()
                    .Where(p => p.Id == carrier).Select(p => p.RelationshipRoles).SingleOrDefaultAsync(cancellationToken);
                if (!(roles ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Contains(LogisticsModule.RelationshipRoles.Carrier))
                {
                    errors.Add(new RecordFieldError(
                        "carrierPartyId", LogisticsMessages.Carrier.RoleMissing));
                }
            }
        }
        else if (entity.CarrierPartyId is not null)
        {
            errors.Add(new RecordFieldError("carrierPartyId", LogisticsMessages.Driver.CarrierOnlySubcontract));
        }

        if (entity.DefaultVehicleId is { } vehicleId && (isNew || values.ContainsKey("defaultVehicleId")))
        {
            if (!await Context.Vehicles.IsAvailableAsync(cancellationToken))
            {
                errors.Add(new RecordFieldError("defaultVehicleId", LogisticsMessages.Vehicle.FleetClosed));
            }
            else if ((await Context.Vehicles.GetAsync([vehicleId], cancellationToken)).SingleOrDefault() is not { } vehicle)
            {
                errors.Add(new RecordFieldError("defaultVehicleId", LogisticsMessages.NotFound.Vehicle));
            }
            else if (vehicle.KindCategory == LogisticsModule.VehicleKindTowed)
            {
                errors.Add(new RecordFieldError("defaultVehicleId", LogisticsMessages.Vehicle.NoTrailerAsDefault));
            }
            else if (vehicle.Status == "passive")
            {
                errors.Add(new RecordFieldError("defaultVehicleId", LogisticsMessages.Vehicle.InactiveDriver));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    /// <summary>
    /// Kullanıcı bağı yalnız değiştiğinde denetlenir: değişmeyen değer, kullanıcı sonradan devre dışı kalmış olsa da kabul edilir. Kurmak,
    /// değiştirmek ve kaldırmak bütün seferleri görmeyi gerektirir; yoksa kısıtlı kullanıcı kendini bağlayıp erişimini genişletebilirdi.
    /// </summary>
    private async Task CheckUserLinkAsync(Driver entity, bool isNew, List<RecordFieldError> errors, CancellationToken cancellationToken)
    {
        var drivers = Context.Data.Set<Driver>().AsNoTracking();
        Guid? previous = isNew ? null : await drivers.Where(d => d.Id == entity.Id).Select(d => d.UserId).SingleOrDefaultAsync(cancellationToken);
        if (entity.UserId == previous)
        {
            return;
        }

        if (!await LogisticsOwnerScope.SeesAllTripsAsync(Context.Access, cancellationToken))
        {
            throw new RecordAccessDeniedException(LogisticsMessages.Driver.UserLinkForbidden);
        }

        if (entity.UserId is not { } user)
        {
            return;
        }

        if (!await Context.Members.IsActiveMemberAsync(user, cancellationToken))
        {
            errors.Add(new RecordFieldError("userId", ServerMessages.Validation.NotMember));
        }
        else if (await drivers.AnyAsync(d => d.UserId == user && d.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("userId", LogisticsMessages.Driver.UserTaken));
        }
    }

    protected override Task BeforeDeleteAsync(Driver entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(LogisticsMessages.Driver.NoDelete);
}
