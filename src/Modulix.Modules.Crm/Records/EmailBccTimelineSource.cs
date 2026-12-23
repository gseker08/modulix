using System.Globalization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Contracts.Timeline;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Müşteri zaman çizelgesinin BCC e-posta kaynağı: firmaya ya da kişiye bağlanmış (eşleşen veya elle atanan) iletiler; satırda konu, gönderen
/// ve alınma zamanı vardır, gövde yoktur; durum alanı gönderen doğrulama sonucudur ("Passed" ya da "Unverified"). Satırlar ileti deposundan kayıt boru hattıyla okunur: izin (<c>crm.email-bcc.use</c>) ve yalnız
/// sahibin kendi iletisini görmesi orada uygulanır (başkası ve yönetici dahil görmez). Ayar kapalıysa ya da modül yazılabilir değilse kaynak boştur.
/// Firma/kişi erişimi çizelge ucunda hedef kayıt okunarak denetlenir.
/// </summary>
internal sealed class EmailBccTimelineSource(
    IRecordPipeline pipeline, ITenantSettingReader settings, ITenantContextAccessor tenant, IModuleWriteAccess writeAccess) : ICustomerTimelineSource
{
    public const string SourceKey = "crm.email-bcc";

    public bool SupportsPerson => true;

    public string Key => SourceKey;

    public async Task<CustomerTimelineSlice?> ReadAsync(CustomerTimelineQuery query, CancellationToken cancellationToken)
    {
        if (!await IsAvailableAsync(cancellationToken))
        {
            // Özellik kapalıysa (ayar ya da lisans) kaynak çizelgede hiç görünmez.
            return null;
        }

        var filters = new Dictionary<string, string>();
        if (query.IsPerson)
        {
            // Yalnız CRM kişisine bağlı iletiler vardır; kişi kimliği yoksa satır yoktur.
            if (query.ContactId is not { } contactId)
            {
                return new CustomerTimelineSlice([], false);
            }

            filters["linkedContactId"] = contactId.ToString();
        }
        else
        {
            filters["linkedCompanyId"] = query.CompanyId.ToString();
        }

        if (query.Before is { } before)
        {
            filters["receivedBefore"] = before.ToString("O", CultureInfo.InvariantCulture);
        }

        var take = Math.Clamp(query.Take, 1, RecordQuery.MaxPageSize);
        var page = await pipeline.QueryAsync(new RecordQuery(CrmModule.Entities.EmailBccMessage, 1, take, Filters: filters), cancellationToken);
        if (!page.IsSuccess)
        {
            // Çağıran iletileri okuyamıyorsa (use izni yok) kaynak yoktur; başka hata sessizce boş çizelgeye çevrilmez.
            return page.Error!.Code is RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed
                ? null
                : throw new InvalidOperationException($"Zaman çizelgesi okunamadı ({Key}): {page.Error.Message}");
        }

        var items = page.Value!.Items;
        return new CustomerTimelineSlice(
            [
                .. items.Select(i => new CustomerTimelineEntry(
                    CrmModule.Entities.EmailBccMessage,
                    i.Id,
                    DateTimeOffset.Parse(i.Values["receivedAt"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    i.Values["subject"]?.GetValue<string>() ?? string.Empty,
                    Status: i.Values["authState"]?.GetValue<string>(),
                    OwnerId: Guid.TryParse(i.Values["userId"]?.GetValue<string>(), out var owner) ? owner : null,
                    Reference: i.Values["fromAddress"]?.GetValue<string>())),
            ],
            page.Value.TotalCount > items.Count);
    }

    private async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return false;
        }

        return string.Equals(await settings.GetValueAsync(CrmModule.SettingKeys.EmailBccEnabled, cancellationToken), "true", StringComparison.OrdinalIgnoreCase)
            && await writeAccess.IsWritableAsync(current.TenantId, CrmModule.ModuleKey, cancellationToken);
    }
}
