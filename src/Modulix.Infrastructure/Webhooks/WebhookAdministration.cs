using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Core.Webhooks;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Webhooks;

/// <summary>
/// Giden webhook uç noktalarının firma yönetimi (ADR-0064). Seçilebilen olaylar firmada açık modüllerin beyan ettiği iş olaylarıdır. Sır sunucuda
/// üretilir, şifreli saklanır ve yalnızca oluşturmada döner. Oluşturma, değiştirme ve silme denetim kaydına yazılır (sırsız).
/// </summary>
internal sealed class WebhookAdministration(
    ModulixDbContext db, ModuleCatalog modules, ITenantContextAccessor tenantAccessor, ICurrentAccess access, IAuditWriter audit, TimeProvider time,
    WebhookSecretProtector secrets, WebhookSender sender) : IWebhookAdministration
{
    private const int DeliveryListSize = 100;

    public async Task<IReadOnlyList<WebhookEventOption>> EventOptionsAsync(CancellationToken cancellationToken)
    {
        List<WebhookEventOption> options = [];
        foreach ((string moduleKey, var definition) in modules.BusinessEvents)
        {
            if (await access.IsModuleEnabledAsync(moduleKey, cancellationToken))
            {
                options.Add(new WebhookEventOption(definition.EventType, moduleKey, definition.DisplayName, definition.SchemaVersion, definition.Fields));
            }
        }

        return options;
    }

    public async Task<IReadOnlyList<WebhookEndpointView>> ListAsync(CancellationToken cancellationToken)
    {
        List<WebhookEndpoint> rows = await db.WebhookEndpoints.AsNoTracking().OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(cancellationToken);
        return [.. rows.Select(ToView)];
    }

    public async Task<(WebhookEndpointView Endpoint, string Secret)> CreateAsync(WebhookEndpointInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        (string name, string url, IReadOnlyList<string> eventTypes, var fieldSelection) = await ValidateAsync(input, cancellationToken);
        if (await db.WebhookEndpoints.CountAsync(cancellationToken) >= WebhookRules.MaxEndpointsPerTenant)
        {
            throw new WebhookValidationException($"Firma başına en çok {WebhookRules.MaxEndpointsPerTenant} webhook tanımlanabilir.");
        }

        string secret = WebhookRules.NewSecret();
        WebhookEndpoint endpoint = WebhookEndpoint.Create(name, url, eventTypes, input.IsEnabled, secrets.Protect(secret), tenant.UserId, time.GetUtcNow(), fieldSelection);
        db.WebhookEndpoints.Add(endpoint);
        AddAudit(tenant, endpoint.Id, AuditAction.Created, null, Snapshot(endpoint));
        await db.SaveChangesAsync(cancellationToken);
        return (ToView(endpoint), secret);
    }

    public async Task<WebhookEndpointView?> UpdateAsync(Guid id, WebhookEndpointInput input, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await db.WebhookEndpoints.SingleOrDefaultAsync(e => e.Id == id, cancellationToken) is not { } endpoint)
        {
            return null;
        }

        EnsureVersion(endpoint, expectedVersion);
        (string name, string url, IReadOnlyList<string> eventTypes, var fieldSelection) = await ValidateAsync(input, cancellationToken);
        JsonObject before = Snapshot(endpoint);
        endpoint.Update(name, url, eventTypes, input.IsEnabled, tenant.UserId, time.GetUtcNow(), fieldSelection);
        AddAudit(tenant, endpoint.Id, AuditAction.Updated, before, Snapshot(endpoint));
        await SaveAsync(cancellationToken);
        return ToView(endpoint);
    }

    public async Task<bool> DeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await db.WebhookEndpoints.SingleOrDefaultAsync(e => e.Id == id, cancellationToken) is not { } endpoint)
        {
            return false;
        }

        EnsureVersion(endpoint, expectedVersion);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.WebhookDeliveries.Where(d => d.EndpointId == id).ExecuteDeleteAsync(cancellationToken);
        db.WebhookEndpoints.Remove(endpoint);
        AddAudit(tenant, endpoint.Id, AuditAction.Deleted, Snapshot(endpoint), null);
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<WebhookDeliveryView?> SendTestAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await db.WebhookEndpoints.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken) is not { } endpoint)
        {
            return null;
        }

        DateTimeOffset now = time.GetUtcNow();
        Guid eventId = Guid.CreateVersion7();
        WebhookDelivery delivery = WebhookDelivery.Create(
            endpoint.Id, eventId, WebhookRules.TestEventType, 1, WebhookRules.BuildTestBody(eventId, now), isTest: true, now);
        db.WebhookDeliveries.Add(delivery);

        // Test tek denemedir: sonuç hemen görünür, yeniden denenmez.
        await sender.SendAsync(endpoint, delivery, maxAttempts: 1, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return ToView(delivery);
    }

    public async Task<(WebhookEndpointView Endpoint, string Secret)?> RotateSecretAsync(Guid id, long expectedVersion, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await db.WebhookEndpoints.SingleOrDefaultAsync(e => e.Id == id, cancellationToken) is not { } endpoint)
        {
            return null;
        }

        EnsureVersion(endpoint, expectedVersion);
        string secret = WebhookRules.NewSecret();
        endpoint.RotateSecret(secrets.Protect(secret), tenant.UserId, time.GetUtcNow());

        // Sırrın kendisi yazılmaz; yalnızca yenilendiği.
        AddAudit(tenant, endpoint.Id, AuditAction.Updated,
            new JsonObject { ["name"] = endpoint.Name }, new JsonObject { ["name"] = endpoint.Name, ["secret"] = "Yenilendi" });
        await SaveAsync(cancellationToken);
        return (ToView(endpoint), secret);
    }

    public async Task<WebhookDeliveryView?> ResendAsync(Guid id, Guid deliveryId, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (await db.WebhookEndpoints.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken) is not { } endpoint
            || await db.WebhookDeliveries.SingleOrDefaultAsync(d => d.Id == deliveryId && d.EndpointId == id, cancellationToken) is not { } delivery)
        {
            return null;
        }

        if (!endpoint.IsEnabled)
        {
            throw new WebhookValidationException("Webhook kapalı; yeniden göndermek için önce etkinleştirin.");
        }

        if (delivery.IsTest || !delivery.Requeue(time.GetUtcNow()))
        {
            throw new WebhookValidationException("Yalnızca başarısız ya da iptal edilmiş teslim yeniden gönderilebilir.");
        }

        AddAudit(tenant, endpoint.Id, AuditAction.Updated,
            new JsonObject { ["name"] = endpoint.Name }, new JsonObject { ["name"] = endpoint.Name, ["resend"] = $"{delivery.EventType} ({delivery.EventId})" });
        await SaveAsync(cancellationToken);
        return ToView(delivery);
    }

    public async Task<IReadOnlyList<WebhookDeliveryView>?> DeliveriesAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await db.WebhookEndpoints.AnyAsync(e => e.Id == id, cancellationToken))
        {
            return null;
        }

        List<WebhookDelivery> rows = await db.WebhookDeliveries.AsNoTracking()
            .Where(d => d.EndpointId == id)
            .OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id)
            .Take(DeliveryListSize)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(ToView)];
    }

    internal static WebhookDeliveryView ToView(WebhookDelivery d) => new(
        d.Id, d.EventId, d.EventType, d.Status, d.Attempts, d.CreatedAt, d.LastAttemptAt, d.NextAttemptAt, d.LastStatusCode, d.LastError, d.IsTest);

    private static WebhookEndpointView ToView(WebhookEndpoint e) =>
        new(e.Id, e.Name, e.Url, e.EventTypeList, e.IsEnabled, e.CreatedAt, e.UpdatedAt, e.Version)
        {
            AutoDisabledAt = e.AutoDisabledAt,
            PreviousSecretExpiresAt = e.PreviousProtectedSecret is null ? null : e.PreviousSecretExpiresAt,
            FieldSelection = WebhookRules.ParseFieldSelection(e.FieldSelection),
        };

    private async Task<(string Name, string Url, IReadOnlyList<string> EventTypes, IReadOnlyDictionary<string, IReadOnlyList<string>>? FieldSelection)> ValidateAsync(WebhookEndpointInput input, CancellationToken cancellationToken)
    {
        string name = input.Name?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > WebhookEndpoint.NameMaxLength)
        {
            throw new WebhookValidationException($"Ad zorunludur ve en çok {WebhookEndpoint.NameMaxLength} karakter olabilir.", "name");
        }

        if (WebhookRules.ValidateUrl(input.Url) is { } urlError)
        {
            throw new WebhookValidationException(urlError, "url");
        }

        List<string> eventTypes = [.. (input.EventTypes ?? []).Select(t => t?.Trim() ?? string.Empty).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal)];
        if (eventTypes.Count == 0)
        {
            throw new WebhookValidationException("En az bir olay seçilmeli.", "eventTypes");
        }

        Dictionary<string, WebhookEventOption> allowed = (await EventOptionsAsync(cancellationToken)).ToDictionary(o => o.EventType, StringComparer.Ordinal);
        if (eventTypes.FirstOrDefault(t => !allowed.ContainsKey(t)) is { } unknown)
        {
            throw new WebhookValidationException($"Bilinmeyen ya da firmada açık olmayan olay: {unknown}.", "eventTypes");
        }

        if (WebhookEndpoint.JoinEventTypes(eventTypes).Length > WebhookEndpoint.EventTypesMaxLength)
        {
            throw new WebhookValidationException("Çok fazla olay seçildi.", "eventTypes");
        }

        // Alan seçimi: yalnızca seçili olaylar için, olayın beyan ettiği alanlardan. Bütün alanları seçmek "seçim yok" demektir.
        Dictionary<string, IReadOnlyList<string>> fieldSelection = new(StringComparer.Ordinal);
        foreach ((string eventType, IReadOnlyList<string> requested) in input.FieldSelection ?? new Dictionary<string, IReadOnlyList<string>>())
        {
            if (!eventTypes.Contains(eventType, StringComparer.Ordinal) || requested is null)
            {
                continue;
            }

            List<string> fields = [.. requested.Select(f => f?.Trim() ?? string.Empty).Where(f => f.Length > 0).Distinct(StringComparer.Ordinal)];
            IReadOnlyList<string> declared = allowed[eventType].Fields;
            if (fields.FirstOrDefault(f => !declared.Contains(f, StringComparer.Ordinal)) is { } unknownField)
            {
                throw new WebhookValidationException($"{eventType} olayında böyle bir alan yok: {unknownField}.", "fieldSelection");
            }

            if (fields.Count == 0)
            {
                throw new WebhookValidationException($"{eventType} olayı için en az bir alan seçilmeli.", "fieldSelection");
            }

            if (fields.Count < declared.Count)
            {
                fieldSelection[eventType] = fields;
            }
        }

        if ((WebhookRules.SerializeFieldSelection(fieldSelection)?.Length ?? 0) > WebhookEndpoint.FieldSelectionMaxLength)
        {
            throw new WebhookValidationException("Alan seçimi çok uzun.", "fieldSelection");
        }

        return (name, input.Url!.Trim(), eventTypes, fieldSelection);
    }

    private static void EnsureVersion(WebhookEndpoint endpoint, long expectedVersion)
    {
        if (endpoint.Version != expectedVersion)
        {
            throw new WebhookConflictException("Webhook başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }
    }

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Webhook tenant bağlamı olmadan yönetilemez.");

    private static JsonObject Snapshot(WebhookEndpoint endpoint) => new()
    {
        ["name"] = endpoint.Name,
        ["url"] = endpoint.Url,
        ["eventTypes"] = endpoint.EventTypes,
        ["fieldSelection"] = endpoint.FieldSelection,
        ["isEnabled"] = endpoint.IsEnabled,
    };

    private void AddAudit(TenantContext tenant, Guid id, AuditAction action, JsonObject? before, JsonObject? after)
    {
        JsonObject changes = RecordDiff.Compute(before, after);
        if (changes.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(
            tenant.TenantId, tenant.UserId, CoreModule.AuditedEntityKeys.Webhook, id, action, changes, ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new WebhookConflictException("Webhook başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }
    }
}
