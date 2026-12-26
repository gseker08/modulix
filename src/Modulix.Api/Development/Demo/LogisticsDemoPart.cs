using System.Text.Json.Nodes;
using static Modulix.Api.Development.Demo.OperationsDemoHelper;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Lojistik örnek verisi: yer kayıtları, sürücüler (kadrolu ve taşeron) ve belgeleri, taşıyıcı anlaşmaları, taşıma talepleri, sevkiyatlar,
/// seferler ve durakları, teslim kanıtları ve sefer masrafları. Kayıtlar iş akışı komutlarıyla ilerletilir (onay, ret, sevkiyat atama,
/// plan onayı, sefere çıkış, yükleme, teslim, tamamlama, iptal), böylece her durum temsil edilir. Bölüm her iki demo firmasında çalışır:
/// Acme'de (Filo açık) seferler öz mal araçlarla, Beta'da (yalnızca Lojistik) taşeron taşıyıcıyla planlanır. Veri tabloları
/// <c>LogisticsDemoPart.Data.cs</c> dosyasındadır.
/// </summary>
public sealed partial class LogisticsDemoPart : IDemoSeedPart
{
    private const string PersonKey = "core.person";
    private const string PlaceKey = "core.place";
    private const string VehicleKey = "fleet.vehicle";
    private const string DriverKey = "logistics.driver";
    private const string CarrierTermsKey = "logistics.carrier-terms";
    private const string RequestKey = "logistics.transport-request";
    private const string ShipmentKey = "logistics.shipment";
    private const string TripKey = "logistics.trip";
    private const string StopKey = "logistics.trip-stop";
    private const string ExpenseKey = "logistics.trip-expense";
    private const string CarrierRole = "tasiyici";

    public string Name => "Lojistik (sürücüler, talepler, sevkiyatlar, seferler, masraflar)";

    public string? ModuleKey => "logistics";

    public int Order => 54;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync(DriverKey, cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        Scenario scenario = context.Tenant.Slug == "acme" ? Acme : Beta;
        Run run = new(context, scenario, cancellationToken)
        {
            Planner = await context.AsAsync(context.UserOrAdmin(scenario.PlannerKey).Key),
            Approver = await context.AsAsync(context.UserOrAdmin(scenario.ApproverKey).Key),
            Finance = await context.AsAsync(context.UserOrAdmin("deniz").Key),
        };

        // Taşıyıcı firma "Taşıyıcı" ilişki rolünü taşımalı; rol verilemezse taşeron kayıtları (sürücü, anlaşma, taşeron sefer) atlanır.
        Guid carrierId = await context.Api.RequireRecordAsync(PartyKey, scenario.Carrier, cancellationToken);
        run.Carrier = await EnsureRoleAsync(context.Api, carrierId, CarrierRole, cancellationToken) ? carrierId : null;
        run.FuelSupplier = scenario.FuelSupplier is { } supplier ? await context.Api.FindRecordAsync(PartyKey, supplier, cancellationToken) : null;

        await CreatePlacesAsync(run);
        await CreateDriversAsync(run);
        await CreateCarrierTermsAsync(run);
        await CreateRequestsAsync(run);
        foreach (TripRow trip in scenario.Trips)
        {
            await CreateTripAsync(run, trip);
        }

        await DecideExpensesAsync(run);

        // Sefere bağlanmadan iptal edilen sevkiyatlar (müşteri vazgeçti vb.).
        foreach (RequestRow row in scenario.Requests.Where(r => r.CancelShipment is not null && run.Shipments.ContainsKey(r.Ref)))
        {
            await ActAsync(run.Planner, "shipments", ShipmentKey, run.Shipments[row.Ref], "cancel", row.CancelShipment, cancellationToken);
        }
    }

    /// <summary>Bölümün çalışma durumu: oturumlar ve oluşturulan kayıtların kimlikleri.</summary>
    private sealed class Run(DemoSeedContext context, Scenario scenario, CancellationToken ct)
    {
        public DemoSeedContext Context => context;

        public Scenario Scenario => scenario;

        public CancellationToken Ct => ct;

        public required DemoApi Planner { get; init; }

        public required DemoApi Approver { get; init; }

        public required DemoApi Finance { get; init; }

        public Guid? Carrier { get; set; }

        public Guid? FuelSupplier { get; set; }

        public Dictionary<string, Guid> Parties { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, Guid> Drivers { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, Guid?> Vehicles { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, Guid> Shipments { get; } = new(StringComparer.Ordinal);

        public List<(Guid Id, ExpenseRow Row)> Expenses { get; } = [];

        public async Task<Guid> PartyAsync(string name)
        {
            if (!Parties.TryGetValue(name, out Guid id))
            {
                id = await context.Api.RequireRecordAsync(PartyKey, name, ct);
                Parties[name] = id;
            }

            return id;
        }

        /// <summary>Filo açıksa aracı plakasıyla bulur; Filo kapalıysa ya da araç yoksa null (sefer araçsız planlanır).</summary>
        public async Task<Guid?> VehicleAsync(string? plate)
        {
            if (plate is null || !context.HasModule("fleet"))
            {
                return null;
            }

            if (!Vehicles.TryGetValue(plate, out Guid? id))
            {
                id = await context.Api.FindRecordAsync(VehicleKey, plate, ct);
                Vehicles[plate] = id;
            }

            return id;
        }
    }

    private static async Task CreatePlacesAsync(Run run)
    {
        foreach (PlaceRow row in run.Scenario.Places)
        {
            await run.Planner.CreateRecordAsync(PlaceKey, WithoutNulls(new JsonObject
            {
                ["name"] = row.Name,
                ["kindKey"] = row.Kind,
                ["countryCode"] = row.Country,
                ["city"] = row.City,
                ["district"] = row.District,
                ["addressLine"] = row.Address,
                ["postalCode"] = row.PostalCode,
                ["latitude"] = row.Latitude,
                ["longitude"] = row.Longitude,
            }), run.Ct);
        }
    }

    /// <summary>Sürücü: önce kişi kaydı (ad, telefon), sonra sürücü kartı ve süreli belgeleri (ehliyet, SRC, psikoteknik …).</summary>
    private static async Task CreateDriversAsync(Run run)
    {
        DateOnly today = run.Context.Today;
        foreach (DriverRow row in run.Scenario.Drivers)
        {
            if (row.Subcontracted && run.Carrier is null)
            {
                continue;
            }

            Guid personId = await run.Planner.CreateRecordAsync(PersonKey, WithoutNulls(new JsonObject
            {
                ["firstName"] = row.FirstName,
                ["lastName"] = row.LastName,
                ["phone"] = row.Phone,
                ["title"] = row.Subcontracted ? "Taşeron sürücü" : "Sürücü",
                ["partyId"] = row.Subcontracted ? run.Carrier!.Value.ToString() : null,
            }), run.Ct);

            Guid driverId = await run.Planner.CreateRecordAsync(DriverKey, WithoutNulls(new JsonObject
            {
                ["personId"] = personId.ToString(),
                ["userId"] = run.Context.AllUsers.FirstOrDefault(u => u.Key == row.UserKey)?.UserId.ToString(),
                ["driverType"] = row.Subcontracted ? "subcontracted" : "employee",
                ["carrierPartyId"] = row.Subcontracted ? run.Carrier!.Value.ToString() : null,
                ["defaultVehicleId"] = (await run.VehicleAsync(row.Vehicle))?.ToString(),
                ["status"] = row.Status,
                ["notes"] = row.Notes,
            }), run.Ct);
            run.Drivers[row.LastName] = driverId;

            foreach (DriverCredential credential in row.Credentials)
            {
                (string prefix, string issuer, int years) = credential.Type switch
                {
                    "DrivingLicense" => ("EHL", $"{row.City} Nüfus ve Vatandaşlık İşleri", 10),
                    "Src" => ("SRC", "Ulaştırma ve Altyapı Bakanlığı", 5),
                    "Psychotechnical" => ("PSK", $"{row.City} Psikoteknik Değerlendirme Merkezi", 5),
                    "AdrCertificate" => ("ADR", "Ulaştırma ve Altyapı Bakanlığı (TMFB)", 5),
                    _ => ("TKK", "TOBB Takograf Kart Merkezi", 5),
                };
                DateOnly validTo = today.AddDays(credential.ToInDays);
                string documentNo = $"{prefix}-{row.DocumentSeed}{credential.ToInDays + 4000:D4}";
                Guid id = await CredentialAsync(
                    run.Planner, DriverKey, driverId, credential.Type, documentNo, issuer, validTo.AddYears(-years).AddDays(1), validTo,
                    credential.Notes, run.Ct, credential.Revoked);
                if (credential.Pdf)
                {
                    await AttachPdfAsync(run.Planner, CredentialKey, id, $"{documentNo}.pdf", $"{row.FirstName} {row.LastName} - {documentNo}", run.Ct);
                }
            }
        }
    }

    private static async Task CreateCarrierTermsAsync(Run run)
    {
        if (run.Carrier is not { } carrier)
        {
            return;
        }

        DateOnly today = run.Context.Today;
        foreach (CarrierTermsRow row in run.Scenario.CarrierTerms)
        {
            await run.Approver.CreateRecordAsync(CarrierTermsKey, WithoutNulls(new JsonObject
            {
                ["carrierPartyId"] = carrier.ToString(),
                ["title"] = row.Title,
                ["agreementNo"] = row.AgreementNo,
                ["validFrom"] = Iso(today.AddDays(-row.FromDaysAgo)),
                ["validTo"] = row.ToInDays is { } to ? Iso(today.AddDays(to)) : null,
                ["currency"] = row.Currency,
                ["paymentTermDays"] = row.PaymentTermDays,
                ["rateNote"] = row.RateNote,
                ["performanceNote"] = row.PerformanceNote,
                ["isActive"] = row.Active,
            }), run.Ct);
        }
    }

    /// <summary>Talepler açılır ve karara bağlanır; onaylananın sevkiyatı açılır ve navlunu girilir.</summary>
    private static async Task CreateRequestsAsync(Run run)
    {
        DateOnly today = run.Context.Today;
        foreach (RequestRow row in run.Scenario.Requests)
        {
            DemoApi requester = await run.Context.AsAsync(run.Context.UserOrAdmin(row.User).Key);
            Site from = Sites[row.From];
            Site to = Sites[row.To];
            DateOnly pickup = today.AddDays(row.PickupInDays);
            Guid requestId = await requester.CreateRecordAsync(RequestKey, WithoutNulls(new JsonObject
            {
                ["customerPartyId"] = (await run.PartyAsync(row.Customer)).ToString(),
                ["senderPartyId"] = from.Party is { } sender ? (await run.PartyAsync(sender)).ToString() : null,
                ["receiverPartyId"] = to.Party is { } receiver ? (await run.PartyAsync(receiver)).ToString() : null,
                ["transportModeKey"] = row.Mode,
                ["pickupCity"] = from.City,
                ["pickupCountry"] = from.Country,
                ["pickupAddress"] = from.Address,
                ["deliveryCity"] = to.City,
                ["deliveryCountry"] = to.Country,
                ["deliveryAddress"] = to.Address,
                ["pickupDate"] = Iso(pickup),
                ["deliveryBy"] = Iso(pickup.AddDays(row.TransitDays)),
                ["cargoDescription"] = row.Cargo,
                ["weightKg"] = row.WeightKg,
                ["volumeM3"] = row.VolumeM3,
                ["palletCount"] = row.Pallets,
                ["loadingMeters"] = row.LoadingMeters,
                ["hazardous"] = row.Hazardous,
                ["notes"] = row.Notes,
                ["source"] = row.ExternalRef is null ? "manual" : "api",
                ["externalRef"] = row.ExternalRef,
            }), run.Ct);

            if (row.Outcome == "new")
            {
                continue;
            }

            DemoApi decider = row.Outcome == "cancel" ? requester : run.Approver;
            JsonNode decided = await ActAsync(decider, "requests", RequestKey, requestId, row.Outcome, row.Reason, run.Ct);
            if (row.Outcome != "approve")
            {
                continue;
            }

            Guid shipmentId = Guid.Parse(decided["values"]!["shipmentId"]!.GetValue<string>());
            run.Shipments[row.Ref] = shipmentId;
            if (row.Freight is { } freight)
            {
                await run.Approver.UpdateRecordAsync(ShipmentKey, shipmentId, new JsonObject
                {
                    ["freightAmount"] = freight,
                    ["freightCurrency"] = row.FreightCurrency,
                }, run.Ct);
            }
        }
    }

    /// <summary>
    /// Seferi planlar ve hedef aşamasına kadar ilerletir. Uygunluk denetimi engel bulursa (ör. Filo kapalı firmada araçsız, taşıyıcısız
    /// sefer) sefer "Planlanıyor"da kalır.
    /// </summary>
    private static async Task CreateTripAsync(Run run, TripRow row)
    {
        DemoApi api = run.Planner;
        CancellationToken ct = run.Ct;
        DateOnly today = run.Context.Today;
        DateOnly start = today.AddDays(row.StartInDays);
        DateOnly end = start.AddDays(row.Days);
        bool subcontracted = row.Subcontracted && run.Carrier is not null;

        JsonObject values = WithoutNulls(new JsonObject
        {
            ["plannedStart"] = Iso(start),
            ["plannedEnd"] = Iso(end),
            ["vehicleId"] = (await run.VehicleAsync(row.Vehicle))?.ToString(),
            ["trailerId"] = (await run.VehicleAsync(row.Trailer))?.ToString(),
            ["driverId"] = row.Driver is { } driver && run.Drivers.TryGetValue(driver, out Guid driverId) ? driverId.ToString() : null,
            ["carrierPartyId"] = subcontracted ? run.Carrier!.Value.ToString() : null,
            ["settlementAmount"] = subcontracted ? row.Settlement : null,
            ["settlementCurrency"] = subcontracted && row.Settlement is not null ? row.SettlementCurrency : null,
            ["notes"] = row.Notes,
        });
        if (values.ContainsKey("driverId") && row.CoDriver is { } coDriver && run.Drivers.TryGetValue(coDriver, out Guid coDriverId))
        {
            values["coDriverId"] = coDriverId.ToString();
        }

        Guid tripId = await api.CreateRecordAsync(TripKey, values, ct);

        List<LoadRow> loads = [.. row.Loads.Where(l => run.Shipments.ContainsKey(l.Ref))];
        foreach (LoadRow load in loads)
        {
            await api.PostAsync($"/api/logistics/trips/{tripId}/shipments", new { shipmentId = run.Shipments[load.Ref] }, ct);
        }

        foreach (ExtraStop extra in row.ExtraStops)
        {
            await api.CreateRecordAsync(StopKey, WithoutNulls(new JsonObject
            {
                ["tripId"] = tripId.ToString(),
                ["sequence"] = extra.Sequence,
                ["stopType"] = extra.Type,
                ["city"] = extra.City,
                ["address"] = extra.Address,
                ["notes"] = extra.Notes,
            }), ct);
        }

        // Durak planı: yüklemeler sefer günü sabahı, boşaltmalar bitiş günü; ara duraklar ikisinin arasına dağıtılır.
        List<JsonNode> stops = await StopsAsync(api, tripId, ct);
        Dictionary<Guid, DateTimeOffset> plannedAt = [];
        DateTimeOffset first = new(start.ToDateTime(new TimeOnly(5, 30)), TimeSpan.Zero);
        DateTimeOffset last = new(end.ToDateTime(new TimeOnly(row.Days == 0 ? 13 : 9, 0)), TimeSpan.Zero);
        for (int i = 0; i < stops.Count; i++)
        {
            Guid stopId = stops[i]["id"]!.GetValue<Guid>();
            DateTimeOffset planned = stops.Count == 1 ? first : first + ((last - first) * i / (stops.Count - 1));
            planned = new DateTimeOffset(planned.Year, planned.Month, planned.Day, planned.Hour, planned.Minute / 15 * 15, 0, TimeSpan.Zero);
            plannedAt[stopId] = planned;
            await api.UpdateRecordAsync(StopKey, stopId, new JsonObject { ["plannedAt"] = Iso(planned) }, ct);
        }

        foreach (ExpenseRow expense in run.Scenario.Expenses.Where(e => e.Trip == row.Code))
        {
            run.Expenses.Add((await CreateExpenseAsync(run, tripId, start, expense), expense));
        }

        if (row.Stage == "planning")
        {
            return;
        }

        JsonNode? check = await api.GetAsync($"/api/logistics/trips/{tripId}/check", ct);
        if (check?["canConfirm"]?.GetValue<bool>() != true)
        {
            return;
        }

        await ActAsync(api, "trips", TripKey, tripId, "confirm", null, ct);
        if (row.Stage == "cancelled")
        {
            await ActAsync(run.Approver, "trips", TripKey, tripId, "cancel", row.CancelReason, ct);
            return;
        }

        if (row.Stage == "ready")
        {
            return;
        }

        await ActAsync(api, "trips", TripKey, tripId, "start", null, ct);

        // Yoldaki sefer: duraklara varış girilir, sevkiyatlar yüklenir, yola çıkar ve teslim edilir. Varış anı gelecekte olamaz.
        DateTimeOffset latest = run.Context.Now.AddMinutes(-20);
        async Task ArriveAsync(JsonNode stop)
        {
            Guid stopId = stop["id"]!.GetValue<Guid>();
            DateTimeOffset arrived = plannedAt[stopId].AddMinutes(10 + (stopId.GetHashCode() & 31));
            await api.UpdateRecordAsync(StopKey, stopId, new JsonObject { ["arrivedAt"] = Iso(arrived < latest ? arrived : latest) }, ct);
        }

        JsonNode StopOf(Guid shipmentId, string type) => stops.First(
            s => s["values"]!["shipmentId"]?.GetValue<string>() == shipmentId.ToString() && s["values"]!["stopType"]!.GetValue<string>() == type);

        bool completed = row.Stage == "completed";
        foreach (LoadRow load in loads)
        {
            Guid shipmentId = run.Shipments[load.Ref];
            string state = completed && load.State is "planned" or "loading" or "inTransit" ? "delivered" : load.State;
            if (state == "planned")
            {
                continue;
            }

            await ActAsync(api, "shipments", ShipmentKey, shipmentId, "startLoading", null, ct);
            await ArriveAsync(StopOf(shipmentId, "loading"));
            if (state == "loading")
            {
                continue;
            }

            await ActAsync(api, "shipments", ShipmentKey, shipmentId, "depart", null, ct);
            if (state == "inTransit")
            {
                continue;
            }

            await ArriveAsync(StopOf(shipmentId, "unloading"));
            DeliveryRow delivery = run.Scenario.Deliveries.FirstOrDefault(d => d.Ref == load.Ref) ?? new DeliveryRow(load.Ref, DefaultReceiver);
            await api.PostAsync($"/api/logistics/shipments/{shipmentId}/delivery", new
            {
                version = await VersionAsync(api, ShipmentKey, shipmentId, ct),
                outcome = state,
                receivedBy = state == "failed" ? null : delivery.ReceivedBy,
                damaged = delivery.Damaged,
                shortage = delivery.Shortage,
                failureReason = state == "failed" ? delivery.FailureReason : null,
                notes = delivery.Notes,
            }, ct);
        }

        if (!completed)
        {
            return;
        }

        // Sefer, bütün duraklara varış girilince tamamlanır (ara duraklar dahil).
        foreach (JsonNode stop in (await StopsAsync(api, tripId, ct)).Where(s => s["values"]!["arrivedAt"] is null))
        {
            await ArriveAsync(stop);
        }

        await ActAsync(api, "trips", TripKey, tripId, "complete", null, ct);
    }

    private static async Task<Guid> CreateExpenseAsync(Run run, Guid tripId, DateOnly tripStart, ExpenseRow row)
    {
        DateOnly day = tripStart.AddDays(row.DayOffset);
        bool vat = row.Kind is "Fuel" or "Toll" or "Parking" or "Repair";
        return await run.Planner.CreateRecordAsync(ExpenseKey, WithoutNulls(new JsonObject
        {
            ["tripId"] = tripId.ToString(),
            ["kindKey"] = row.Kind,
            ["description"] = row.Description,
            ["expenseDate"] = Iso(day > run.Context.Today ? run.Context.Today : day),
            ["amount"] = row.Amount,
            ["currency"] = row.Currency,
            ["vatAmount"] = vat ? decimal.Round(row.Amount * 20m / 120m, 2) : null,
            ["supplierPartyId"] = row.Kind == "Fuel" ? run.FuelSupplier?.ToString() : null,
            ["documentNo"] = row.DocumentNo,
            ["liters"] = row.Liters,
            ["odometerKm"] = row.OdometerKm,
            ["chargeToDriver"] = row.ChargeToDriver ? true : null,
        }), run.Ct);
    }

    /// <summary>Masrafları mali işler karara bağlar: onay, gerekçeli ret; "pending" olanlar onay bekler.</summary>
    private static async Task DecideExpensesAsync(Run run)
    {
        foreach ((Guid id, ExpenseRow row) in run.Expenses.Where(e => e.Row.Outcome != "pending"))
        {
            JsonNode expense = await ReadAsync(run.Finance, ExpenseKey, id, run.Ct);
            if (expense["values"]!["tripCancelled"]?.GetValue<bool>() == true)
            {
                continue; // İptal edilen seferin masrafı beklemede bırakılır (onayı ayrıca gerekçe ister).
            }

            await ActAsync(run.Finance, "expenses", ExpenseKey, id, row.Outcome, row.Reason, run.Ct);
        }
    }

    private static async Task<List<JsonNode>> StopsAsync(DemoApi api, Guid tripId, CancellationToken ct)
    {
        JsonNode? page = await api.GetAsync($"/api/records/{StopKey}?tripId={tripId}&pageSize=100", ct);
        return [.. page!["items"]!.AsArray().Select(s => s!).OrderBy(s => s["values"]!["sequence"]!.GetValue<int>())];
    }

    /// <summary>İş akışı komutu (<c>/api/logistics/{tür}/{id}/actions</c>); güncel sürümü kendisi okur, güncel kaydı döner.</summary>
    private static async Task<JsonNode> ActAsync(DemoApi api, string kind, string entityKey, Guid id, string action, string? reason, CancellationToken ct)
    {
        long version = await VersionAsync(api, entityKey, id, ct);
        return await api.PostAsync($"/api/logistics/{kind}/{id}/actions", new { action, version, reason }, ct)
            ?? throw new DemoSeedException($"Örnek veri: {kind}/{id} '{action}' komutu yanıt dönmedi.");
    }
}
