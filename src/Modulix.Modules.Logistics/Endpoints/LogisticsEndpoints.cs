using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Hosting;
using Modulix.Modules.Logistics;
using Modulix.Modules.Logistics.Lifecycle;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;

namespace Modulix.Modules.Logistics.Endpoints;

/// <summary>
/// Lojistik iş akışı uçları (ADR-0038 K7, dilim 4–5): taşıma talebi, sevkiyat ve seferin durum eylemleri; seferin uygunluk denetimi ve
/// sevkiyat ekleme/çıkarma. Kayıtlar genel kayıt uçlarındadır
/// (<c>/api/records/logistics.transport-request</c>, <c>/api/records/logistics.shipment</c>); durum yalnızca buradaki komutlarla değişir.
/// Eylemin izni serviste denetlenir (talep onayı ayrı izindir); tenant oturumdan gelir. Salt okunur lisans evresinde POST 403'tür.
/// </summary>
internal static class LogisticsEndpoints
{
    private static IResult ToResponse(Modulix.Core.Contracts.Records.RecordResult<Modulix.Core.Contracts.Records.RecordData> result) =>
        result.IsSuccess
            ? Results.Ok(new RecordResponse(result.Value!.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
            : RecordProblems.ToProblem(result.Error!);

    /// <summary>Kârlılık aralığını (yyyy-MM-dd, bitiş >= başlangıç, en çok 366 gün) ayrıştırır; hata varsa 400 yanıtı döner.</summary>
    private static IResult? ParseProfitabilityRange(string? from, string? to, out DateOnly start, out DateOnly end)
    {
        start = default;
        end = default;
        bool ok = DateOnly.TryParseExact(from, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out start)
            && DateOnly.TryParseExact(to, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out end)
            && end >= start;
        if (!ok)
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]> { ["from"] = [LogisticsMessages.Profitability.RangeRequired.Text] },
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (!Modulix.Modules.Logistics.Profitability.ProfitabilityRange.IsValid(start, end))
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]> { ["to"] = [LogisticsMessages.Profitability.RangeTooLong(Modulix.Modules.Logistics.Profitability.ProfitabilityRange.MaxDays.ToString(System.Globalization.CultureInfo.InvariantCulture)).Text] },
                statusCode: StatusCodes.Status400BadRequest);
        }

        return null;
    }

    // Geçersiz dağıtım tipi sorgu parametresi hatasıdır (400). Denetim serviste, izinden sonra yapılır (yetkisize 403); burada yalnız yanıt kodu seçilir.
    private static IResult ProfitabilityProblem(Core.Contracts.Records.RecordError error) =>
        error.FieldErrors?.FirstOrDefault(e => e.Field == "allocation") is { } invalid
            ? Results.ValidationProblem(
                new Dictionary<string, string[]> { [invalid.Field] = [invalid.Message] }, statusCode: StatusCodes.Status400BadRequest)
            : RecordProblems.ToProblem(error);

    private static readonly Dictionary<string, string> EntityOf = new(StringComparer.Ordinal)
    {
        ["requests"] = LogisticsModule.Entities.TransportRequest,
        ["shipments"] = LogisticsModule.Entities.Shipment,
        ["trips"] = LogisticsModule.Entities.Trip,
        ["expenses"] = LogisticsModule.Entities.TripExpense,
    };

    /// <summary><paramref name="routes"/> host tarafından <c>/api/logistics</c> grubu olarak, oturum ve modül kontrolüyle sarılmış gelir (ADR-0046).</summary>
    public static void MapEndpoints(IEndpointRouteBuilder routes)
    {
        // İzin uç noktada değil serviste denetlenir (talep onayı ayrı izindir): eylemin izni iş akışında belirlenir.
        var group = routes.MapGroup(string.Empty)
            .WithTags("Lojistik")
            .PermissionCheckedInService();

        group.MapGet("/{kind}/{id:guid}/actions", async (string kind, Guid id, ILogisticsWorkflow workflow, CancellationToken ct) =>
        {
            if (!EntityOf.TryGetValue(kind, out var entityKey))
            {
                return Results.NotFound();
            }

            var result = await workflow.ActionsAsync(entityKey, id, ct);
            return result.IsSuccess
                ? Results.Ok(result.Value!.Select(a => new LogisticsActionDto(a.Action, a.Label, a.Allowed, a.Message, a.RequiresReason, a.Destructive, a.Warning)).ToList())
                : RecordProblems.ToProblem(result.Error!);
        });

        group.MapPost("/{kind}/{id:guid}/actions", async (string kind, Guid id, RunLogisticsActionRequest request, ILogisticsWorkflow workflow, CancellationToken ct) =>
        {
            if (!EntityOf.TryGetValue(kind, out var entityKey))
            {
                return Results.NotFound();
            }

            var result = await workflow.RunAsync(entityKey, id, request.Action ?? string.Empty, request.Version, request.Reason, ct);
            return result.IsSuccess
                ? Results.Ok(new RecordResponse(result.Value!.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
                : RecordProblems.ToProblem(result.Error!);
        });

        // Masrafı başka sefere aktarma (ADR-0038 bölüm 28): yalnızca iptal edilen seferin beklemedeki masrafı; izin, gerekçe ve kurallar serviste ve depoda.
        group.MapPost("/expenses/{id:guid}/transfer", async (Guid id, TransferExpenseRequest request, ILogisticsWorkflow workflow, CancellationToken ct) =>
            ToResponse(await workflow.TransferExpenseAsync(id, request.TripId, request.Version, request.Reason, ct)));

        // Kârlılık dağıtım tipi: iptal edilen sefer dışında her durumda (tamamlanmış sefer dahil) yalnız bu alan yazılır.
        group.MapPut("/trips/{id:guid}/cost-allocation", async (Guid id, SetTripCostAllocationRequest request, ILogisticsWorkflow workflow, CancellationToken ct) =>
            ToResponse(await workflow.SetTripCostAllocationAsync(id, request.CostAllocation, request.Version, ct)))
            .RequirePermission(LogisticsModule.Permissions.TripsWrite);

        // Teslim (dilim 6): yoldaki sevkiyat teslim edilir, kısmen teslim edilir ya da teslim edilemez. Değişmez teslim kanıtı, durum ve iş olayı tek işlemde
        // yazılır. Yazan POST salt okunur lisans evresinde 403'tür; sunucu zamanı verir, istemci zamanı yok sayılır.
        group.MapPost("/shipments/{id:guid}/delivery", async (Guid id, RecordDeliveryRequest request, IShipmentDelivery delivery, CancellationToken ct) =>
        {
            var result = await delivery.RecordAsync(
                id, request.Version, new DeliveryCommand(request.Outcome ?? string.Empty, request.ReceivedBy, request.Damaged, request.Shortage, request.FailureReason, request.Notes), ct);
            if (!result.IsSuccess)
            {
                return RecordProblems.ToProblem(result.Error!);
            }

            var (shipment, proof) = (result.Value!.Shipment, result.Value.Proof);
            return Results.Ok(new DeliveryResponse(
                new RecordResponse(shipment.EntityKey, shipment.Id, shipment.Version, shipment.Values),
                new RecordResponse(proof.EntityKey, proof.Id, proof.Version, proof.Values)));
        });

        // Tekliften taşıma talebi (köprü): kabul edilmiş CRM teklifinden "Yeni" talep açar. İzin (logistics.requests.write), teklif bölümü ve teklif
        // görünürlüğü serviste denetlenir; önizleme yanıtında fiyat yoktur. Yazan POST salt okunur lisans evresinde 403'tür.
        group.MapGet("/requests/from-quote/{quoteId:guid}/preview", async (Guid quoteId, ITransportRequestFromQuote bridge, CancellationToken ct) =>
        {
            var result = await bridge.PreviewAsync(quoteId, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        });

        group.MapPost("/requests/from-quote/{quoteId:guid}", async (Guid quoteId, CreateTransportRequestFromQuoteRequest request, ITransportRequestFromQuote bridge, CancellationToken ct) =>
        {
            var result = await bridge.CreateAsync(quoteId, request, ct);
            return result.IsSuccess
                ? Results.Created($"/api/records/{LogisticsModule.Entities.TransportRequest}/{result.Value!.Id}",
                    new RecordResponse(result.Value.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
                : RecordProblems.ToProblem(result.Error!);
        });

        // Sipariş teslimatından taşıma talebi (köprü).
        LogisticsOrderEndpoints.MapEndpoints(group);

        // Sefer planlama (dilim 5): uygunluk denetimi, sevkiyat ekleme ve çıkarma. Yazma izni ve sefer durumu serviste denetlenir.
        // Operasyon panosu (dilim 9a): bölümler okuma iznine göre gelir; hiçbir bölümü okuyamayan için 403.
        group.MapGet("/dashboard", async (Modulix.Modules.Logistics.Dashboard.ILogisticsDashboard dashboard, CancellationToken ct) =>
        {
            var result = await dashboard.GetAsync(ct);
            return result.IsEmpty
                ? LocalizedProblems.Problem(StatusCodes.Status403Forbidden, ServerMessages.Access.ForbiddenTitle, LogisticsMessages.Dashboard.Forbidden)
                : Results.Ok(result);
        });

        // Firma kartı müşteri sevkiyat özeti (dilim 4): yalnız aggregate, tutar yok; bilinmeyen müşteri için 200 ve boş özet. Sevkiyat ve teslim kanıtı şirket kapsamlıdır (ICompanyScoped): özet yalnızca kullanıcının erişebildiği şirketlerin kayıtlarını sayar (ScopedSet); sahip/takım kapsamı yoktur, görünürlük sevkiyat listesiyle aynıdır (logistics.shipments.read).
        group.MapGet("/customers/{partyId:guid}/summary", async (Guid partyId, Modulix.Modules.Logistics.Customers.ICustomerShipmentSummary summary, CancellationToken ct) =>
            Results.Ok(await summary.GetAsync(partyId, ct)))
            .RequirePermission(LogisticsModule.Permissions.ShipmentsRead);

        // Güzergâh marj önizlemesi (dilim 3): müşteri güzergâhının satış tarifesi ve eşleşen taşıyıcı güzergâhlarının maliyet/marjı. Üç izin serviste
        // denetlenir (tarife okuma, navlun, güzergâh okuma); yazmaz. onDate yyyy-MM-dd; geçersizse 400.
        group.MapGet("/lanes/{id:guid}/margin", async (Guid id, string? onDate, Modulix.Modules.Logistics.Lanes.ILaneMargin margin, CancellationToken ct) =>
        {
            DateOnly? day = null;
            if (!string.IsNullOrWhiteSpace(onDate))
            {
                if (!DateOnly.TryParseExact(onDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateOnly parsed))
                {
                    return Results.ValidationProblem(
                        new Dictionary<string, string[]> { ["onDate"] = [ServerMessages.Validation.DateFormat.Text] },
                        statusCode: StatusCodes.Status400BadRequest);
                }

                day = parsed;
            }

            var result = await margin.GetAsync(id, day, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        });

        // Sefer kârlılığı (dilim 9b ilk adım, ADR-0038 K11): yalnız tamamlanmış seferler, kur çevrimi yok. Üç izin (navlun, sefer, masraf okuma) serviste
        // sorgudan önce denetlenir; from/to yyyy-MM-dd zorunlu, en çok 366 gün (aksi 400). Yazmaz; CSV denetim kaydı yazar. Müşteri ve güzergâh uçlarında
        // allocation (none|freight|weight|equal) ortak sefer maliyetinin dağıtım tipidir; verilmezse firma ayarı, bilinmeyen değer 400.
        group.MapGet("/profitability/trips", async (string? from, string? to, int? page, int? pageSize, Modulix.Modules.Logistics.Profitability.ITripProfitability profitability, CancellationToken ct) =>
        {
            if (ParseProfitabilityRange(from, to, out DateOnly start, out DateOnly end) is { } problem)
            {
                return problem;
            }

            if (page is < 1 || pageSize is < 1 or > 100)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]> { [page is < 1 ? "page" : "pageSize"] = [LogisticsMessages.Profitability.RangeRequired.Text] },
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var result = await profitability.TripsAsync(start, end, page ?? 1, pageSize ?? 25, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        });

        group.MapGet("/profitability/customers", async (string? from, string? to, string? allocation, Modulix.Modules.Logistics.Profitability.ITripProfitability profitability, CancellationToken ct) =>
        {
            if (ParseProfitabilityRange(from, to, out DateOnly start, out DateOnly end) is { } problem)
            {
                return problem;
            }

            var result = await profitability.CustomersAsync(start, end, allocation, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ProfitabilityProblem(result.Error!);
        });

        group.MapGet("/profitability/routes", async (string? from, string? to, string? allocation, Modulix.Modules.Logistics.Profitability.ITripProfitability profitability, CancellationToken ct) =>
        {
            if (ParseProfitabilityRange(from, to, out DateOnly start, out DateOnly end) is { } problem)
            {
                return problem;
            }

            var result = await profitability.RoutesAsync(start, end, allocation, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ProfitabilityProblem(result.Error!);
        });

        group.MapGet("/profitability/trips/export", async (string? from, string? to, Modulix.Modules.Logistics.Profitability.ITripProfitability profitability, CancellationToken ct) =>
        {
            if (ParseProfitabilityRange(from, to, out DateOnly start, out DateOnly end) is { } problem)
            {
                return problem;
            }

            var result = await profitability.ExportAsync(start, end, ct);
            return result.IsSuccess
                ? Results.File(System.Text.Encoding.UTF8.GetBytes(result.Value!), "text/csv; charset=utf-8", $"lojistik-karlilik-{from}-{to}.csv")
                : RecordProblems.ToProblem(result.Error!);
        });

        group.MapGet("/profitability/routes/export", async (string? from, string? to, string? allocation, Modulix.Modules.Logistics.Profitability.ITripProfitability profitability, CancellationToken ct) =>
        {
            if (ParseProfitabilityRange(from, to, out DateOnly start, out DateOnly end) is { } problem)
            {
                return problem;
            }

            var result = await profitability.ExportRoutesAsync(start, end, allocation, ct);
            return result.IsSuccess
                ? Results.File(System.Text.Encoding.UTF8.GetBytes(result.Value!), "text/csv; charset=utf-8", $"lojistik-karlilik-guzergah-{start:yyyy-MM-dd}-{end:yyyy-MM-dd}.csv")
                : ProfitabilityProblem(result.Error!);
        });

        group.MapGet("/trips/{id:guid}/check", async (Guid id, ITripPlanner planner, CancellationToken ct) =>
        {
            var result = await planner.CheckAsync(id, ct);
            if (!result.IsSuccess)
            {
                return RecordProblems.ToProblem(result.Error!);
            }

            var (issues, load) = (result.Value!.Issues, result.Value.Load);
            return Results.Ok(new TripCheckDto(
                result.Value.CanConfirm,
                [.. issues.Select(i => new TripCheckIssueDto(i.Code, i.Message, i.Blocking))],
                new TripLoadDto(load.ShipmentCount, load.StopCount, load.WeightKg, load.PayloadKg, load.Pallets, load.PalletCapacity, load.LoadingMeters,
                    load.LoadingMetersCapacity, load.VolumeM3, load.VolumeCapacity)));
        });

        group.MapPost("/trips/{id:guid}/shipments", async (Guid id, AssignShipmentRequest request, ITripPlanner planner, CancellationToken ct) =>
            ToResponse(await planner.AssignAsync(id, request.ShipmentId, ct)));

        group.MapDelete("/trips/{id:guid}/shipments/{shipmentId:guid}", async (Guid id, Guid shipmentId, ITripPlanner planner, CancellationToken ct) =>
            ToResponse(await planner.UnassignAsync(id, shipmentId, ct)));
    }
}

/// <summary>Lojistik politikası: tenant ayarlarından okunur (ayar okuma sözleşmesiyle, ADR-0046).</summary>
internal sealed class LogisticsPolicyProvider(IServiceProvider services) : ILogisticsPolicyProvider
{
    public async Task<string> CredentialCheckAsync(CancellationToken cancellationToken)
    {
        var value = await services.GetRequiredService<Modulix.Core.Contracts.Settings.ITenantSettingReader>()
            .GetValueAsync(LogisticsModule.SettingKeys.CredentialCheck, cancellationToken);
        return value == LogisticsModule.CredentialCheckModes.Block ? LogisticsModule.CredentialCheckModes.Block : LogisticsModule.CredentialCheckModes.Warn;
    }

    public async Task<string?> DefaultCountryAsync(CancellationToken cancellationToken)
    {
        var value = await services.GetRequiredService<Modulix.Core.Contracts.Settings.ITenantSettingReader>()
            .GetValueAsync(LogisticsModule.SettingKeys.DefaultCountry, cancellationToken);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
    }

    public async Task<bool> RejectPendingExpensesOnCancelAsync(CancellationToken cancellationToken) =>
        await services.GetRequiredService<Modulix.Core.Contracts.Settings.ITenantSettingReader>()
            .GetValueAsync(LogisticsModule.SettingKeys.CancelPendingExpenses, cancellationToken) == LogisticsModule.CancelPendingExpenseModes.Reject;
}
