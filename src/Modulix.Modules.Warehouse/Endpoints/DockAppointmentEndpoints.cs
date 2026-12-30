using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Modules.Warehouse.Records;
using Modulix.Shared.Records;
using Modulix.Shared.Warehouse;
using Statuses = Modulix.Modules.Warehouse.WarehouseModule.AppointmentStatuses;

namespace Modulix.Modules.Warehouse.Endpoints;

/// <summary>
/// Rampa randevusu yazma uçları (<c>/api/warehouse/dock-appointments</c>): oluşturma, düzenleme ve durum geçişleri. Okuma ve listeleme genel
/// kayıt ucundandır (<c>/api/records/warehouse.dock-appointment</c>). Bütün yazmalar rampa kilidi altında, kayıt boru hattından geçer.
/// </summary>
internal static class DockAppointmentEndpoints
{
    public static void MapEndpoints(IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder group = routes.MapGroup("/dock-appointments").WithTags("Warehouse");

        group.MapPost(string.Empty, CreateAsync).RequirePermission(WarehouseModule.Permissions.AppointmentsWrite);
        group.MapPut("/{id:guid}", UpdateAsync).RequirePermission(WarehouseModule.Permissions.AppointmentsWrite);

        MapTransition(group, "check-in", Statuses.AtGate);
        MapTransition(group, "dock", Statuses.AtDock);
        MapTransition(group, "complete", Statuses.Completed);
        MapTransition(group, "cancel", Statuses.Cancelled);
        MapTransition(group, "no-show", Statuses.NoShow);
    }

    private static void MapTransition(RouteGroupBuilder group, string action, string target) =>
        group.MapPost($"/{{id:guid}}/{action}", (Guid id, DockAppointmentActionRequest request, IRecordPipeline pipeline, ITransactionLock locks,
                ITenantContextAccessor tenant, DockAppointmentGate gate, CancellationToken ct) =>
            {
                // Varışta plaka ve şoför bilgisi aynı istekte girilebilir; diğer geçişler yalnız sürüm alır.
                JsonObject values = [];
                if (target == Statuses.AtGate)
                {
                    AddIfGiven(values, "plate", request.Plate);
                    AddIfGiven(values, "driverName", request.DriverName);
                    AddIfGiven(values, "driverPhone", request.DriverPhone);
                }

                return WriteAsync(id, values, request.Version, target, pipeline, locks, tenant, gate, ct);
            })
            .RequirePermission(WarehouseModule.Permissions.AppointmentsWrite);

    private static async Task<IResult> CreateAsync(RecordWriteRequest request, IRecordPipeline pipeline, ITransactionLock locks,
        ITenantContextAccessor tenant, DockAppointmentGate gate, CancellationToken ct)
    {
        JsonObject values = request.Values ?? [];
        RecordResult<RecordData> result = await pipeline.RunAtomicAsync(async token =>
        {
            // Rampa verilmemiş ya da bozuksa kilit gerekmez: oluşturma doğrulamada reddedilir.
            if (DockOf(values) is { } dockId)
            {
                await LockAsync(locks, tenant, dockId, token);
            }

            using IDisposable open = gate.Open();
            return await pipeline.CreateAsync(new RecordCommand(WarehouseModule.Entities.DockAppointment, null, values), token);
        }, ct);

        if (!result.IsSuccess)
        {
            return RecordProblems.ToProblem(result.Error!);
        }

        RecordData created = result.Value!;
        return Results.Created($"/api/records/{created.EntityKey}/{created.Id}", ToResponse(created));
    }

    private static Task<IResult> UpdateAsync(Guid id, RecordWriteRequest request, IRecordPipeline pipeline, ITransactionLock locks,
        ITenantContextAccessor tenant, DockAppointmentGate gate, CancellationToken ct) =>
        WriteAsync(id, request.Values ?? [], request.Version, null, pipeline, locks, tenant, gate, ct);

    private static async Task<IResult> WriteAsync(Guid id, JsonObject values, long? version, string? target, IRecordPipeline pipeline,
        ITransactionLock locks, ITenantContextAccessor tenant, DockAppointmentGate gate, CancellationToken ct)
    {
        if (version is null)
        {
            return RecordProblems.ToProblem(new RecordError(
                RecordErrorCode.ValidationFailed, ServerMessages.Validation.Required, [new RecordFieldError("version", ServerMessages.Validation.Required)]));
        }

        RecordResult<RecordData> result = await pipeline.RunAtomicAsync(async token =>
        {
            RecordResult<RecordData> current = await pipeline.GetAsync(new RecordRef(WarehouseModule.Entities.DockAppointment, id), token);
            if (!current.IsSuccess)
            {
                return current;
            }

            // Kilit hedef rampanındır (kilit izleyiciyi temizler; depo kaydı bundan sonra yükler). Arada kayıt değiştiyse sürüm uyuşmaz.
            if ((DockOf(values) ?? DockOf(current.Value!.Values)) is { } dockId)
            {
                await LockAsync(locks, tenant, dockId, token);
            }

            using IDisposable open = gate.Open(target);
            return await pipeline.UpdateAsync(new RecordCommand(WarehouseModule.Entities.DockAppointment, id, values, version), token);
        }, ct);

        return result.IsSuccess ? Results.Ok(ToResponse(result.Value!)) : RecordProblems.ToProblem(result.Error!);
    }

    private static Task LockAsync(ITransactionLock locks, ITenantContextAccessor tenant, Guid dockId, CancellationToken ct) =>
        locks.AcquireAsync($"warehouse.dock:{tenant.Current?.TenantId:N}:{dockId:N}", ct);

    private static Guid? DockOf(JsonObject values) =>
        values["dockId"] is { } node && node.GetValueKind() == JsonValueKind.String && Guid.TryParse(node.GetValue<string>(), out Guid id) ? id : null;

    private static void AddIfGiven(JsonObject values, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            values[name] = value;
        }
    }

    private static RecordResponse ToResponse(RecordData data) => new(data.EntityKey, data.Id, data.Version, data.Values);
}
