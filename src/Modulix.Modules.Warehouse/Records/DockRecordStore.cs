using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>
/// Rampa kayıtları. Rampa bir tesise bağlıdır (sonradan değiştirilemez); kod tesis içinde benzersizdir. Açık randevusu olan rampa
/// pasifleştirilemez, herhangi bir randevusu olan rampa silinemez.
/// </summary>
internal sealed partial class DockRecordStore(WarehouseStoreContext context) : WarehouseRecordStore<Dock>(context)
{
    public override string EntityKey => WarehouseModule.Entities.Dock;

    protected override string ReadPermission => WarehouseModule.Permissions.DocksRead;

    protected override string WritePermission => WarehouseModule.Permissions.DocksWrite;

    protected override IReadOnlyList<RecordField<Dock>> Fields { get; } =
    [
        Field.Reference<Dock, Facility>("facilityId", WarehouseMessages.NotFound.Facility, d => d.FacilityId, (d, v) => d.FacilityId = v!.Value, required: true, createOnly: true),
        Field.Text<Dock>("code", Dock.CodeMaxLength, d => d.Code, (d, v) => d.Code = v!, required: true),
        Field.Text<Dock>("name", Dock.NameMaxLength, d => d.Name, (d, v) => d.Name = v!, required: true),
        Field.Text<Dock>("description", Dock.DescriptionMaxLength, d => d.Description, (d, v) => d.Description = v),
        Field.Flag<Dock>("isActive", d => d.IsActive, (d, v) => d.IsActive = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Dock>> Filters { get; } = new Dictionary<string, RecordFilter<Dock>>
    {
        ["facilityId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(d => d.FacilityId == id) : null,
        ["isActive"] = (q, v) => FilterValue.Bool(v) is { } flag ? q.Where(d => d.IsActive == flag) : null,
    };

    protected override IOrderedQueryable<Dock> Order(IQueryable<Dock> source) => Order(source, "facility");

    // Liste başlıklarına göre sıralama; tesis, tesisin koduna göre sıralanır. Eşit kayıtlar rampa koduna göre sıralanır.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        WithDescending("code", "name", "facility", "isActive", "createdAt");

    protected override IOrderedQueryable<Dock> Order(IQueryable<Dock> source, string? sort)
    {
        var desc = sort?.StartsWith('-') == true;
        var facilities = Context.Data.Set<Facility>();
        return sort?.TrimStart('-') switch
        {
            "code" => By(source, d => d.Code, desc).ThenBy(d => d.FacilityId),
            "name" => By(source, d => d.Name, desc).ThenBy(d => d.Code),
            "facility" => By(source, d => facilities.Where(f => f.Id == d.FacilityId).Select(f => f.Code).FirstOrDefault(), desc).ThenBy(d => d.Code),
            "isActive" => By(source, d => d.IsActive, desc).ThenBy(d => d.Code),
            "createdAt" => By(source, d => d.CreatedAt, desc).ThenBy(d => d.Code),
            _ => Order(source),
        };
    }

    protected override IQueryable<Dock> Search(IQueryable<Dock> source, string term) =>
        source.Where(d => d.Code.Contains(term) || d.Name.Contains(term));

    protected override async Task AppliedAsync(Dock entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();

        entity.Code = entity.Code.ToUpperInvariant();
        if (!CodePattern().IsMatch(entity.Code))
        {
            errors.Add(new RecordFieldError("code", WarehouseMessages.Dock.CodeFormat));
        }
        else if (await Context.Data.Set<Dock>().AsNoTracking()
            .AnyAsync(d => d.FacilityId == entity.FacilityId && d.Code == entity.Code && d.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("code", WarehouseMessages.Dock.CodeTaken));
        }

        if (!isNew && !entity.IsActive && await Context.Data.Set<DockAppointment>().AsNoTracking()
            .AnyAsync(a => a.DockId == entity.Id && WarehouseModule.AppointmentStatuses.Open.Contains(a.Status), cancellationToken))
        {
            errors.Add(new RecordFieldError("isActive", WarehouseMessages.Dock.OpenAppointments));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task BeforeDeleteAsync(Dock entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<DockAppointment>().AsNoTracking().AnyAsync(a => a.DockId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(WarehouseMessages.Dock.HasAppointments);
        }
    }

    [GeneratedRegex("^[A-Z0-9_-]+$")]
    private static partial Regex CodePattern();
}
