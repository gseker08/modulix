using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Sectors;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Opportunities;

namespace Modulix.Modules.Crm.Records;

/// <summary>Kayıt depolarının ihtiyaç duyduğu servisler: veri, tenant üyeleri, seçim listeleri ve isteği yapan kullanıcı.</summary>
internal sealed class CrmStoreContext(
    IModuleData data, ITenantMembers members, IChoiceLists choiceLists, ITenantContextAccessor tenant, IRecordAccess access,
    ICurrentAccess permissions, IEnumerable<IActivityLinkTarget> linkTargets, LeadWorkflowGate? leadGate = null,
    ActivityWorkflowGate? activityGate = null, IRecordCommandContext? command = null, OpportunityWorkflowGate? opportunityGate = null,
    IOpportunityPolicyProvider? policy = null, IActivityCodeCatalog? activityCodes = null, IIndustryCatalog? industries = null,
    IServiceProvider? services = null, CampaignLinkTrust? campaignTrust = null, TimeProvider? time = null,
    Modulix.Core.Contracts.Numbering.IDocumentNumbers? numbers = null, ICommercialCustomFields? commercialFields = null,
    Modulix.Core.Contracts.Currency.IExchangeRateReader? exchangeRates = null,
    DuplicateRuleStatusGate? duplicateRuleGate = null)
{
    /// <summary>Firmanın kur defteri okuyucusu (teklif gösterge kuru); servissiz kurulumda (birim testi) yoktur ve kur doldurma atlanır.</summary>
    public Modulix.Core.Contracts.Currency.IExchangeRateReader? ExchangeRates { get; } = exchangeRates;

    /// <summary>
    /// Teklif başlığında ticari sayılan özel alan anahtarları (ADR-0019): firmanın ticari işaretlediği alanlar ile etkin ek ücret kurallarının koşul,
    /// taban, süre ve çarpan anahtarı olarak kullandığı alanlar (kuralda kullanılan alan işaretlenmese de ticaridir). Servis yoksa (birim testi) boştur.
    /// </summary>
    public async Task<IReadOnlySet<string>> CommercialQuoteFieldsAsync(CancellationToken cancellationToken)
    {
        var keys = commercialFields is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(await commercialFields.GetKeysAsync(CrmModule.Entities.Quote, cancellationToken), StringComparer.Ordinal);
        var rules = await data.Set<Modulix.Modules.Crm.Domain.SurchargeRule>().AsNoTracking().Where(r => r.IsActive).ToListAsync(cancellationToken);
        keys.UnionWith(Modulix.Modules.Crm.Pricing.SurchargeRules.UsedKeys(rules));
        return keys;
    }

    /// <summary>Ortak belge numaralama (ADR-0049 dilim 3a): teklif numarası. Host her zaman verir; yalnızca servissiz kurulumda (birim testi) yoktur.</summary>
    public Modulix.Core.Contracts.Numbering.IDocumentNumbers Numbers =>
        numbers ?? throw new InvalidOperationException("Belge numaralama servisi kayıtlı değil.");

    /// <summary>
    /// Kampanya bağının (müşteri adayı/fırsat <c>campaignId</c>) sunucu doğrulaması: kampanya Pazarlama modülünün kaydıdır, CRM onun tablosunu görmez;
    /// kayıt boru hattından <b>çağıranın yetkisi ve veri kapsamıyla</b> okunur. Kayıt yoksa, okunamıyorsa, modül kapalıysa ya da yetki yoksa aynı sonuç
    /// (false) döner. Boru hattı yazma sırasında geç çözülür (depolar boru hattına bağlı olduğundan döngüsel bağımlılık oluşmaz). Pazarlama modülünün
    /// kendi açtığı müşteri adayında (<see cref="CampaignLinkTrust"/>) kampanya yeniden okunmaz. Servis sağlayıcı yoksa (birim testi) denetim atlanır.
    /// </summary>
    public async Task<bool> CanSeeCampaignAsync(Guid campaignId, CancellationToken cancellationToken)
    {
        if (services is null || campaignTrust?.CampaignId == campaignId)
        {
            return true;
        }

        var pipeline = (IRecordPipeline?)services.GetService(typeof(IRecordPipeline));
        if (pipeline is null)
        {
            return false;
        }

        // Şablon kampanya seçilemez.
        var campaign = await pipeline.GetAsync(new RecordRef(CrmModule.ExternalEntities.Campaign, campaignId), cancellationToken);
        return campaign.IsSuccess && campaign.Value!.Values["isTemplate"]?.GetValue<bool>() != true;
    }

    /// <summary>
    /// CRM bölümü firmada açık mı (ADR-0062)? Servis sağlayıcı yoksa (birim testi) açık sayılır. Yazma sırasında yumuşak bağımlılıkları (ör. teklifin fırsat bağı)
    /// çözmek içindir; erişim kararını kayıt boru hattı verir.
    /// </summary>
    public async Task<bool> IsFeatureOpenAsync(string featureKey, CancellationToken cancellationToken) =>
        services?.GetService(typeof(IFeatureAccess)) is not IFeatureAccess features || await features.IsFeatureOpenAsync(featureKey, cancellationToken);

    /// <summary>
    /// Ekip bu firmada var mı (hedef kapsamı doğrulaması)? Ekip Core'a aittir; <see cref="ITeamDirectory"/> aktif tenant'ın ekiplerini verir, başka firmanın
    /// ekibi görünmez. Servis sağlayıcı yoksa (birim testi) denetim atlanır.
    /// </summary>
    public async Task<bool> TeamExistsAsync(Guid teamId, CancellationToken cancellationToken) =>
        services?.GetService(typeof(ITeamDirectory)) is not ITeamDirectory teams
        || (await teams.ListAsync(cancellationToken)).Any(t => t.Id == teamId);

    /// <summary>Ekiplerin şu anki etkin üyeleri (atama havuzu). Servis sağlayıcı yoksa (birim testi) boştur.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> TeamMemberUserIdsAsync(IReadOnlyCollection<Guid> teamIds, CancellationToken cancellationToken) =>
        services?.GetService(typeof(ITeamDirectory)) is ITeamDirectory teams
            ? await teams.ActiveMemberUserIdsAsync(teamIds, cancellationToken)
            : new Dictionary<Guid, IReadOnlyList<Guid>>();

    /// <summary>Sektör kataloğunu okuma sınırı (ADR-0043); yoksa (ör. birim testi) sektör kodu denetimi atlanır.</summary>
    public IIndustryCatalog? Industries { get; } = industries;

    /// <summary>Faaliyet kataloğunu okuma sınırı (hizmet kapsamı doğrulaması); yoksa (ör. birim testi) katalog denetimi atlanır.</summary>
    public IActivityCodeCatalog? ActivityCodes { get; } = activityCodes;

    /// <summary>Şimdiki an (UTC). İş akışıyla aynı saatten okunur ki tarihçe anı ile kapanış günü birbirini tutsun; sağlayıcı yoksa sistem saati.</summary>
    public DateTimeOffset Now => (time ?? TimeProvider.System).GetUtcNow();

    /// <summary>Fırsat iş akışı kapısı (<see cref="OpportunityWorkflowGate"/>).</summary>
    public OpportunityWorkflowGate OpportunityGate { get; } = opportunityGate ?? new OpportunityWorkflowGate();

    /// <summary>Tenant ayarlarından gelen fırsat politikası; sağlayıcı yoksa varsayılan (koşulsuz) politika.</summary>
    public async Task<OpportunityPolicy> GetPolicyAsync(CancellationToken cancellationToken) =>
        policy is null ? OpportunityPolicy.Default : await policy.GetAsync(cancellationToken);

    /// <summary>Çalışan yazma komutunun nedeni (yalnızca güvenilir iç çağıranlar verir, ör. kayıt devri).</summary>
    public string? CommandReason => command?.Reason;

    public IModuleData Data => data;

    /// <summary>Kullanıcının izinleri (kayıt türünden bağımsız izin sorguları için, ör. Lead ataması).</summary>
    public ICurrentAccess Permissions => permissions;

    /// <summary>Lead iş akışı kapısı (<see cref="LeadWorkflowGate"/>).</summary>
    public LeadWorkflowGate LeadGate { get; } = leadGate ?? new LeadWorkflowGate();

    /// <summary>Aktivite iş akışı kapısı (<see cref="ActivityWorkflowGate"/>).</summary>
    public ActivityWorkflowGate ActivityGate { get; } = activityGate ?? new ActivityWorkflowGate();

    /// <summary>Mükerrer kuralı durum geçişi kapısı (<see cref="DuplicateRuleStatusGate"/>).</summary>
    public DuplicateRuleStatusGate DuplicateRuleGate { get; } = duplicateRuleGate ?? new DuplicateRuleStatusGate();

    /// <summary>Aktivite ilişkisine açılmış kayıt türleri (ADR-0015); her modül kendi hedefini kaydeder.</summary>
    public IReadOnlyList<IActivityLinkTarget> LinkTargets { get; } = [.. linkTargets];

    /// <summary>İsteği yapan kullanıcının izin ve veri kapsamı (ADR-0010).</summary>
    public IRecordAccess Access => access;

    public ITenantMembers Members => members;

    public IChoiceLists ChoiceLists => choiceLists;

    /// <summary>İsteği yapan kullanıcı; aktif tenant yoksa null.</summary>
    public Guid? CurrentUserId => tenant.Current?.UserId;

    /// <summary>İsteği yapan kullanıcının aktif tenant'taki üyeliği; aktif tenant yoksa null (toplu mükerrer taramasının sahiplik denetimi).</summary>
    public Guid? CurrentMembershipId => tenant.Current?.MembershipId;
}

/// <summary>
/// Güvenilen kampanya bağı (istek ömürlü): Pazarlama modülü kampanya yanıtından müşteri adayı açarken kendi kampanyasının kimliğini verir. Yanıtı işleyen
/// kullanıcının kampanyayı okuma izni olmayabilir; bağ yine de yazılır, çünkü kimliği istemci değil kampanyanın sahibi modül sağlamıştır. İstemci bu
/// nesneye erişemez: yalnızca <see cref="CrmCampaignLeads"/> açar.
/// </summary>
internal sealed class CampaignLinkTrust
{
    public Guid? CampaignId { get; private set; }

    public IDisposable Allow(Guid campaignId)
    {
        CampaignId = campaignId;
        return new Closer(this);
    }

    private sealed class Closer(CampaignLinkTrust trust) : IDisposable
    {
        public void Dispose() => trust.CampaignId = null;
    }
}

/// <summary>
/// Liste filtresi: değeri okuyup sorguya uygular. Değer geçersizse null döner (doğrulama hatası olur).
/// </summary>
internal delegate IQueryable<TEntity>? RecordFilter<TEntity>(IQueryable<TEntity> source, string value, CrmStoreContext context);

/// <summary>Veri okuması gereken filtre (ör. firmanın listesindeki kategoriye göre süzme).</summary>
internal delegate Task<IQueryable<TEntity>?> AsyncRecordFilter<TEntity>(
    IQueryable<TEntity> source, string value, CrmStoreContext context, CancellationToken cancellationToken);

/// <summary>Filtre değerlerini okuma yardımcıları.</summary>
internal static class FilterValue
{
    public static Guid? Id(string value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    /// <summary>Virgülle ayrılmış kimlikler (toplu görünürlük sorgusu); biri bile geçersizse null.</summary>
    public static List<Guid>? Ids(string value)
    {
        var parts = value.Split(',');
        var ids = parts.Select(Id).OfType<Guid>().ToList();
        return ids.Count == parts.Length ? ids : null;
    }

    /// <summary>"me" isteği yapan kullanıcıdır; aksi halde kullanıcı kimliği beklenir.</summary>
    public static Guid? User(string value, CrmStoreContext context) =>
        string.Equals(value, "me", StringComparison.OrdinalIgnoreCase) ? context.CurrentUserId : Id(value);

    public static bool? Bool(string value) => bool.TryParse(value, out var flag) ? flag : null;

    /// <summary>Firmanın listesindeki değer (Y9b, pasifler dahil); listede yoksa null. Kayıttaki anahtarı döner.</summary>
    public static async Task<string?> ChoiceAsync(string value, string listKey, CrmStoreContext context, CancellationToken cancellationToken) =>
        ChoiceValueKeys.IsValid(value) ? (await context.ChoiceLists.GetAsync(listKey, cancellationToken)).Find(value)?.Key : null;

    public static DateOnly? Date(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
            ? date
            : null;

    public static DateTimeOffset? Time(string value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var time)
            ? time.ToUniversalTime()
            : null;
}
