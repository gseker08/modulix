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
