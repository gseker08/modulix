using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Fleet.Domain;

namespace Modulix.Modules.Fleet.Records;

/// <summary>
/// Bakım kayıtları (ADR-0038 dilim 1b). Araç yalnızca oluştururken seçilir. Bakım tarihi ileri bir gün olamaz; sonraki bakım tarihi bakım
/// tarihinden, sonraki bakım kilometresi bakım kilometresinden büyük olmalıdır; tutar verilirse para birimi zorunludur. Her yazma ve silmede
/// aracın türetilmiş bakım alanları (son bakım, kilometre, sonraki bakım tarihi ve kilometresi) en son bakım kaydından yeniden hesaplanır;
/// değişiklik bakım kaydıyla aynı işlemde kaydedilir (depodaki defter → bakiye kalıbı). Kayıt kapsamı aracı izler (ADR-0080): araç
/// okunamıyorsa bakım "bulunamadı", okunup güncellenemiyorsa yazma 403. Aracın türetilmiş alanları kapsamsız hesaplanır.
/// </summary>
internal sealed partial class MaintenanceRecordStore(FleetStoreContext context, IServiceProvider services) : FleetRecordStore<MaintenanceRecord>(context)
{
    public override string EntityKey => FleetModule.Entities.Maintenance;

    protected override string ReadPermission => FleetModule.Permissions.MaintenanceRead;

    protected override string WritePermission => FleetModule.Permissions.MaintenanceWrite;

    protected override string OwnerScopeKey => FleetModule.Entities.Vehicle;

    protected override bool ChecksScopeOnCreate => true;

    protected override async Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(record.Values["vehicleId"]?.GetValue<string>(), out var vehicleId))
        {
            return false;
        }

        var vehicles = await FleetOwnerScope.RestrictReadAsync(Context, Context.Data.Set<Vehicle>().AsNoTracking(), owners, cancellationToken);
        return await vehicles.AnyAsync(v => v.Id == vehicleId, cancellationToken);
    }

    protected override async Task<IQueryable<MaintenanceRecord>> ScopeToOwnersAsync(
        IQueryable<MaintenanceRecord> source, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        var readable = await FleetOwnerScope.RestrictReadAsync(Context, Context.Data.Set<Vehicle>().AsNoTracking(), owners, cancellationToken);
        var vehicles = readable.Select(v => v.Id);
        return source.Where(m => vehicles.Contains(m.VehicleId));
    }

    protected override Task<bool> CanWriteAsync(MaintenanceRecord entity, CancellationToken cancellationToken) =>
        FleetOwnerScope.CanUpdateVehicleAsync(Context, entity.VehicleId, cancellationToken);

    protected override IReadOnlyList<RecordField<MaintenanceRecord>> Fields { get; } =
    [
        Field.Reference<MaintenanceRecord, Vehicle>("vehicleId", FleetMessages.NotFound.Vehicle, m => m.VehicleId, (m, v) => m.VehicleId = v!.Value, required: true, createOnly: true),
        Field.CompanyRef<MaintenanceRecord>("companyId", m => m.CompanyId, (m, v) => m.CompanyId = v),
        Field.ListChoice<MaintenanceRecord>("kindKey", FleetModule.Lists.MaintenanceKind, m => m.KindKey, (m, v) => m.KindKey = v ?? string.Empty),
        Field.Date<MaintenanceRecord>("performedOn", m => m.PerformedOn, (m, v) => m.PerformedOn = v!.Value, required: true),
        Field.Integer<MaintenanceRecord>("odometerKm", m => m.OdometerKm, (m, v) => m.OdometerKm = v, 0, MaintenanceRecord.MaxKm),
        Field.PartyRef<MaintenanceRecord>("supplierPartyId", "Servis firması bulunamadı.", m => m.SupplierPartyId, (m, v) => m.SupplierPartyId = v),
        Field.Decimal<MaintenanceRecord>("cost", m => m.Cost, (m, v) => m.Cost = v, 2, 0m, 100_000_000m),
        Field.Text<MaintenanceRecord>("currency", 3, m => m.Currency, (m, v) => m.Currency = v, upperCase: true),
        Field.Date<MaintenanceRecord>("nextDueDate", m => m.NextDueDate, (m, v) => m.NextDueDate = v),
        Field.Integer<MaintenanceRecord>("nextDueKm", m => m.NextDueKm, (m, v) => m.NextDueKm = v, 0, MaintenanceRecord.MaxKm),
        Field.Text<MaintenanceRecord>("description", MaintenanceRecord.DescriptionMaxLength, m => m.Description, (m, v) => m.Description = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<MaintenanceRecord>> Filters { get; } = new Dictionary<string, RecordFilter<MaintenanceRecord>>
    {
        ["vehicleId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(m => m.VehicleId == id) : null,
        ["kindKey"] = (q, v) => v.Length is > 0 and <= 100 ? q.Where(m => m.KindKey == v) : null,
        ["supplierPartyId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(m => m.SupplierPartyId == id) : null,
        // Müşteri zaman çizelgesi sayfalaması (ADR-0053): bu andan önce oluşturulanlar.
        ["createdBefore"] = (q, v) => FilterValue.Time(v) is { } time ? q.Where(m => m.CreatedAt < time) : null,
        ["performedFrom"] = (q, v) => FilterValue.Day(v) is { } day ? q.Where(m => m.PerformedOn >= day) : null,
    };

    // Varsayılan: en yeni bakım üstte.
    protected override IOrderedQueryable<MaintenanceRecord> Order(IQueryable<MaintenanceRecord> source) =>
        source.OrderByDescending(m => m.PerformedOn).ThenByDescending(m => m.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        WithDescending("performedOn", "kindKey", "odometerKm", "cost", "nextDueDate", "createdAt");

    protected override IOrderedQueryable<MaintenanceRecord> Order(IQueryable<MaintenanceRecord> source, string? sort)
    {
        var desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "performedOn" => By(source, m => m.PerformedOn, desc).ThenByDescending(m => m.CreatedAt),
            "kindKey" => By(source, m => m.KindKey, desc).ThenByDescending(m => m.PerformedOn),
            "odometerKm" => ByNullsLast(source, m => m.OdometerKm, desc).ThenByDescending(m => m.PerformedOn),
            "cost" => ByNullsLast(source, m => m.Cost, desc).ThenByDescending(m => m.PerformedOn),
            "nextDueDate" => ByNullsLast(source, m => m.NextDueDate, desc).ThenByDescending(m => m.PerformedOn),
            "createdAt" => By(source, m => m.CreatedAt, desc),
            _ => Order(source),
        };
    }

    // Plakayla ve açıklamayla aranır (plaka boşluksuz büyük harfe çevrilerek).
    protected override IQueryable<MaintenanceRecord> Search(IQueryable<MaintenanceRecord> source, string term)
    {
        var plate = VehicleRecordStore.Normalize(term);
        var vehicles = Context.Data.Set<Vehicle>().AsNoTracking().Where(v => v.Plate.Contains(plate)).Select(v => v.Id);
        return source.Where(m => vehicles.Contains(m.VehicleId) || (m.Description != null && m.Description.Contains(term)));
    }

    protected override async Task AppliedAsync(MaintenanceRecord entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();

        // Tenant saat dilimi farkı için bir gün pay bırakılır; ileri tarihli plan "sonraki bakım" alanına yazılır.
        if (entity.PerformedOn > DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1))
        {
            errors.Add(new RecordFieldError("performedOn", FleetMessages.Maintenance.PerformedInFuture));
        }

        if (entity.NextDueDate is { } nextDate && nextDate <= entity.PerformedOn)
        {
            errors.Add(new RecordFieldError("nextDueDate", FleetMessages.Maintenance.NextDueDateOrder));
        }

        if (entity.NextDueKm is { } nextKm && entity.OdometerKm is { } km && nextKm <= km)
        {
            errors.Add(new RecordFieldError("nextDueKm", FleetMessages.Maintenance.NextDueKmOrder));
        }

        if (entity.Currency is { } currency && !CurrencyPattern().IsMatch(currency))
        {
            errors.Add(new RecordFieldError("currency", ServerMessages.Validation.Currency));
        }
        else if (entity.Cost is not null && entity.Currency is null)
        {
            errors.Add(new RecordFieldError("currency", FleetMessages.Maintenance.CurrencyRequired));
        }

        var company = services.GetRequiredService<ICompanyContextAccessor>().Current;

        // Anahtar hiç gönderilmediyse ve tek erişilebilir şirket varsa o yazılır; açıkça null boş bırakır.
        if (isNew && !values.ContainsKey("companyId") && company is { AccessibleCompanyIds.Count: 1 })
        {
            entity.CompanyId = company.AccessibleCompanyIds.Single();
        }

        // Yalnızca yeni ya da değişen şirket denetlenir; değişmeyen erişilemez değer kalabilir.
        if (entity.CompanyId is { } companyId && !(company?.CanAccess(companyId) ?? false)
            && (isNew || !await Context.Data.Set<MaintenanceRecord>().AsNoTracking().AnyAsync(m => m.Id == entity.Id && m.CompanyId == companyId, cancellationToken)))
        {
            errors.Add(new RecordFieldError("companyId", ServerMessages.Record.CompanyDenied));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        await RefreshVehicleAsync(entity.VehicleId, entity, null, cancellationToken);
        await PostJournalAsync(entity, isNew, cancellationToken);
    }

    protected override async Task BeforeDeleteAsync(MaintenanceRecord entity, CancellationToken cancellationToken)
    {
        await RefreshVehicleAsync(entity.VehicleId, null, entity.Id, cancellationToken);
        if (services.GetService<IExpenseJournalPoster>() is { } poster)
        {
            EnsureJournal(await poster.ReverseAsync(ExpenseJournalSources.FleetMaintenance, entity.Id, "Bakım kaydı silindi.", cancellationToken));
        }
    }

    /// <summary>
    /// Muhasebe masraf fişi (isteğe bağlı bağımlılık), kayıtla aynı işlemde: yeni tutarlı kayıtta ya da tutar ilk kez girilince yazılır;
    /// tutar, para birimi, tarih ya da şirket değişince eski fiş terslenip yenisi yazılır (tutar kalmadıysa yalnızca ters kayıt; hiç fişi olmamış kayıtta
    /// bir şey yazılmaz).
    /// </summary>
    private async Task PostJournalAsync(MaintenanceRecord entity, bool isNew, CancellationToken cancellationToken)
    {
        if (services.GetService<IExpenseJournalPoster>() is not { } poster)
        {
            return;
        }

        var request = new ExpenseJournalRequest(
            ExpenseJournalSources.FleetMaintenance, entity.Id, SourceNumber: null, entity.CompanyId, entity.PerformedOn,
            entity.Currency ?? "TRY", entity.Cost ?? 0m, VatAmount: null);
        if (isNew)
        {
            if (entity.Cost > 0m)
            {
                EnsureJournal(await poster.PostAsync(request, cancellationToken));
            }

            return;
        }

        // Eski değerler veritabanından okunur: izlenen kayıt yeni değerleri taşır.
        var saved = await Context.Data.Set<MaintenanceRecord>().AsNoTracking().Where(m => m.Id == entity.Id)
            .Select(m => new { m.CompanyId, m.Cost, m.Currency, m.PerformedOn }).SingleAsync(cancellationToken);
        if (saved.Cost != entity.Cost || saved.Currency != entity.Currency || saved.PerformedOn != entity.PerformedOn
            || saved.CompanyId != entity.CompanyId)
        {
            // Tutar ilk kez giriliyorsa fiş yazılır; aksi halde yalnızca daha önce fişi olan kayıtta yenilenir.
            EnsureJournal((saved.Cost ?? 0m) == 0m && entity.Cost > 0m
                ? await poster.PostAsync(request, cancellationToken)
                : await poster.ReplaceAsync(request, cancellationToken));
        }
    }

    /// <summary>Fiş yazılamadıysa bakım kaydı işlemi de geri alınır; atlanan fiş sessiz geçer.</summary>
    private static void EnsureJournal(ExpenseJournalResult journal)
    {
        if (journal.Outcome == ExpenseJournalOutcome.Failed)
        {
            ServerMessage message = new(journal.Message ?? string.Empty, journal.MessageKey, [.. journal.MessageArgs]);
            throw new RecordValidationException([new RecordFieldError(journal.Field ?? "journal", message)]);
        }
    }

    /// <summary>
    /// Aracın türetilmiş bakım alanlarını yeniden hesaplar: en son bakım (tarih, sonra kayıt anı) son bakım ve sonraki bakım değerlerini,
    /// kayıtların en yüksek kilometresi aracın kilometresini verir. <paramref name="current"/> henüz kaydedilmemiş (yeni ya da değişmiş)
    /// kayıttır; <paramref name="removed"/> silinmekte olan kayıttır.
    /// </summary>
    private async Task RefreshVehicleAsync(Guid vehicleId, MaintenanceRecord? current, Guid? removed, CancellationToken cancellationToken)
    {
        var vehicle = await Context.Data.Set<Vehicle>().SingleAsync(v => v.Id == vehicleId, cancellationToken);
        var skip = current?.Id ?? removed ?? Guid.Empty;
        var records = await Context.Data.Set<MaintenanceRecord>().AsNoTracking()
            .Where(m => m.VehicleId == vehicleId && m.Id != skip)
            .Select(m => new { m.PerformedOn, m.CreatedAt, m.OdometerKm, m.NextDueDate, m.NextDueKm })
            .ToListAsync(cancellationToken);
        if (current is not null)
        {
            records.Add(new { current.PerformedOn, current.CreatedAt, current.OdometerKm, current.NextDueDate, current.NextDueKm });
        }

        var latest = records.OrderByDescending(r => r.PerformedOn).ThenByDescending(r => r.CreatedAt).FirstOrDefault();
        vehicle.ApplyMaintenance(latest?.PerformedOn, records.Max(r => r.OdometerKm), latest?.NextDueDate, latest?.NextDueKm);
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyPattern();
}
