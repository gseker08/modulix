using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Güzergâh kaydı (ADR-0038, dilim 2a). Firma ve rol yalnızca oluştururken seçilir; rol "taşıyıcı" ise firma "Taşıyıcı" ilişki rolüne sahip
/// olmalıdır (müşteri rolünde denetlenmez: Lojistik CRM'siz çalışır). Şehir anahtarları burada (<see cref="LaneNormalizer"/>) yazılır;
/// çıkış ile varış (şehir + ülke) aynı olamaz; etkin kayıtlarda aynı firma, rol, rota ve taşıma türü tekrarlanamaz (veritabanındaki
/// filtreli benzersiz indeks yarış emniyetidir). <c>matchLaneId={id}</c> süzgeci müşteri güzergâhına uyan taşıyıcı güzergâhlarını verir.
/// Düzeltme için silinebilir.
/// </summary>
internal sealed partial class LaneRecordStore(LogisticsStoreContext context) : LogisticsRecordStore<Lane>(context)
{
    public override string EntityKey => LogisticsModule.Entities.Lane;

    protected override string ReadPermission => LogisticsModule.Permissions.LanesRead;

    protected override string WritePermission => LogisticsModule.Permissions.LanesWrite;

    protected override IReadOnlyList<RecordField<Lane>> Fields { get; } =
    [
        Field.PartyRef<Lane>("partyId", LogisticsMessages.Lane.PartyNotFound, l => l.PartyId, (l, v) => l.PartyId = v!.Value, required: true, createOnly: true),
        Field.Choice<Lane>("role", Lane.Roles, l => l.Role, (l, v) => l.Role = v, createOnly: true),
        Field.Text<Lane>("originCity", Lane.CityMaxLength, l => l.OriginCity, (l, v) => l.OriginCity = LaneNormalizer.Normalize(v), required: true),
        Field.Text<Lane>("originCountry", Lane.CountryLength, l => l.OriginCountry, (l, v) => l.OriginCountry = v ?? string.Empty, upperCase: true),
        Field.Text<Lane>("destinationCity", Lane.CityMaxLength, l => l.DestinationCity, (l, v) => l.DestinationCity = LaneNormalizer.Normalize(v), required: true),
        Field.Text<Lane>("destinationCountry", Lane.CountryLength, l => l.DestinationCountry, (l, v) => l.DestinationCountry = v ?? string.Empty, upperCase: true),
        Field.ListChoice<Lane>("transportModeKey", LogisticsModule.Lists.TransportMode, l => l.TransportModeKey, (l, v) => l.TransportModeKey = v, required: false),
        Field.Text<Lane>("vehicleType", Lane.VehicleTypeMaxLength, l => l.VehicleType, (l, v) => l.VehicleType = v),
        Field.Text<Lane>("frequency", Lane.FrequencyMaxLength, l => l.Frequency, (l, v) => l.Frequency = v),
        Field.Text<Lane>("notes", Lane.NotesMaxLength, l => l.Notes, (l, v) => l.Notes = v),
        Field.Flag<Lane>("isActive", l => l.IsActive, (l, v) => l.IsActive = v),
    ];

    // Eşleşme süzgeci kayıt kapsamlı sorguya (q) uygulanır; kaynak müşteri güzergâhı değilse (ya da görünmüyorsa) süzgeç geçersizdir (400).
    protected override IReadOnlyDictionary<string, RecordFilter<Lane>> Filters => filters ??= new Dictionary<string, RecordFilter<Lane>>
    {
        ["partyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(l => l.PartyId == id) : null,
        ["role"] = (q, v) => Lane.Roles.Contains(v) ? q.Where(l => l.Role == v) : null,
        ["isActive"] = (q, v) => bool.TryParse(v, out var flag) ? q.Where(l => l.IsActive == flag) : null,
        ["originCity"] = (q, v) => LaneNormalizer.Key(v) is { Length: > 0 } key ? q.Where(l => l.OriginKey.Contains(key)) : null,
        ["destinationCity"] = (q, v) => LaneNormalizer.Key(v) is { Length: > 0 } key ? q.Where(l => l.DestinationKey.Contains(key)) : null,
        ["originCountry"] = (q, v) => IsoCountryCodes.IsValid(v) ? q.Where(l => l.OriginCountry == v) : null,
        ["destinationCountry"] = (q, v) => IsoCountryCodes.IsValid(v) ? q.Where(l => l.DestinationCountry == v) : null,
        ["transportModeKey"] = (q, v) => q.Where(l => l.TransportModeKey == v),
        ["matchLaneId"] = (q, v) => FilterValue.Id(v) is { } id && q.Any(l => l.Id == id && l.Role == Lane.CustomerRole)
            ? LaneMatch.Candidates(q, id)
            : null,
    };

    private IReadOnlyDictionary<string, RecordFilter<Lane>>? filters;

    private IQueryable<Party> Parties => Context.Data.Set<Party>().AsNoTracking();

    // Varsayılan: firma adına, sonra çıkış ve varış şehrine göre.
    protected override IOrderedQueryable<Lane> Order(IQueryable<Lane> source) =>
        source.OrderBy(l => Parties.Where(p => p.Id == l.PartyId).Select(p => p.Name).FirstOrDefault()).ThenBy(l => l.OriginKey).ThenBy(l => l.DestinationKey);

    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        WithDescending("party", "role", "origin", "destination", "transportMode", "isActive", "createdAt");

    protected override IOrderedQueryable<Lane> Order(IQueryable<Lane> source, string? sort)
    {
        var desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "party" => By(source, l => Parties.Where(p => p.Id == l.PartyId).Select(p => p.Name).FirstOrDefault(), desc).ThenBy(l => l.OriginKey),
            "role" => By(source, l => l.Role, desc).ThenBy(l => l.OriginKey),
            "origin" => By(source, l => l.OriginKey, desc).ThenBy(l => l.DestinationKey),
            "destination" => By(source, l => l.DestinationKey, desc).ThenBy(l => l.OriginKey),
            "transportMode" => ByNullsLast(source, l => l.TransportModeKey, desc),
            "isActive" => By(source, l => l.IsActive, desc).ThenBy(l => l.OriginKey),
            "createdAt" => By(source, l => l.CreatedAt, desc),
            _ => Order(source),
        };
    }

    // Firma adıyla ve çıkış/varış şehriyle aranır.
    protected override IQueryable<Lane> Search(IQueryable<Lane> source, string term)
    {
        var parties = Parties.Where(p => p.Name.Contains(term)).Select(p => p.Id);
        return source.Where(l => parties.Contains(l.PartyId) || l.OriginCity.Contains(term) || l.DestinationCity.Contains(term));
    }

    // Tarifesi olan güzergâh silinemez (409); düzeltme için önce tarifeler silinir.
    protected override async Task BeforeDeleteAsync(Lane entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<LaneRate>().AsNoTracking().AnyAsync(r => r.LaneId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(LogisticsMessages.Lane.HasRates);
        }
    }

    protected override async Task AppliedAsync(Lane entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();

        if (isNew)
        {
            if (!Lane.Roles.Contains(entity.Role))
            {
                errors.Add(new RecordFieldError("role", LogisticsMessages.Lane.RoleRequired));
            }
            else if (entity.Role == Lane.CarrierRole)
            {
                var roles = await Parties.Where(p => p.Id == entity.PartyId).Select(p => p.RelationshipRoles).SingleOrDefaultAsync(cancellationToken);
                if (!(roles ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Contains(LogisticsModule.RelationshipRoles.Carrier))
                {
                    errors.Add(new RecordFieldError("partyId", LogisticsMessages.Carrier.RoleMissing));
                }
            }
        }

        // Ülke boşsa firma varsayılanı; geçersiz kod alan hatasıdır.
        if (string.IsNullOrEmpty(entity.OriginCountry) || string.IsNullOrEmpty(entity.DestinationCountry))
        {
            var fallback = await Context.DefaultCountryAsync(cancellationToken);
            entity.OriginCountry = string.IsNullOrEmpty(entity.OriginCountry) ? fallback : entity.OriginCountry;
            entity.DestinationCountry = string.IsNullOrEmpty(entity.DestinationCountry) ? fallback : entity.DestinationCountry;
        }

        if (!IsoCountryCodes.IsValid(entity.OriginCountry))
        {
            errors.Add(new RecordFieldError("originCountry", LogisticsMessages.Lane.CountryInvalid));
        }

        if (!IsoCountryCodes.IsValid(entity.DestinationCountry))
        {
            errors.Add(new RecordFieldError("destinationCountry", LogisticsMessages.Lane.CountryInvalid));
        }

        entity.OriginKey = LaneNormalizer.Key(entity.OriginCity);
        entity.DestinationKey = LaneNormalizer.Key(entity.DestinationCity);

        if (entity.OriginKey.Length > 0 && entity.OriginKey == entity.DestinationKey && entity.OriginCountry == entity.DestinationCountry)
        {
            errors.Add(new RecordFieldError("destinationCity", LogisticsMessages.Lane.SamePlace));
        }

        // Etkin kayıtlarda aynı firma + rol + rota + taşıma türü (boş taşıma türü ayrı değer) tekrarlanamaz.
        if (entity.IsActive && errors.Count == 0)
        {
            string? mode = entity.TransportModeKey;
            bool duplicate = await Context.Data.Set<Lane>().AsNoTracking().AnyAsync(
                l => l.Id != entity.Id && l.IsActive && l.PartyId == entity.PartyId && l.Role == entity.Role
                    && l.OriginKey == entity.OriginKey && l.OriginCountry == entity.OriginCountry
                    && l.DestinationKey == entity.DestinationKey && l.DestinationCountry == entity.DestinationCountry
                    && l.TransportModeKey == mode,
                cancellationToken);
            if (duplicate)
            {
                errors.Add(new RecordFieldError("originCity", LogisticsMessages.Lane.Duplicate));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }
}
