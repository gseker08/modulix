using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Core.Audit;
using Modulix.Core.Authorization;
using Modulix.Core.Automation;
using Modulix.Core.Communication;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Sectors;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Customization;
using Modulix.Core.FieldRules;
using Modulix.Core.Imports;
using Modulix.Core.Sectors;
using Modulix.Core.Lookups;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Core.Reporting;
using Modulix.Core.Settings;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Audit;
using Modulix.Core.Approvals;
using Modulix.Core.Notifications;
using Modulix.Infrastructure.Approvals;
using Modulix.Infrastructure.Notifications;
using Modulix.Infrastructure.Automation;
using Modulix.Infrastructure.Authorization;
using Modulix.Infrastructure.Communication;
using Modulix.Infrastructure.Customization;
using Modulix.Infrastructure.FieldRules;
using Modulix.Infrastructure.Imports;
using Modulix.Infrastructure.Sectors;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Lookups;
using Modulix.Infrastructure.Modules;
using Modulix.Infrastructure.Organization;
using Modulix.Infrastructure.Platform;
using Modulix.Infrastructure.Reporting;
using Modulix.Infrastructure.Settings;
using Modulix.Infrastructure.Teams;
using Modulix.Infrastructure.Tenancy;
using Modulix.Infrastructure.Users;

namespace Modulix.Infrastructure.Persistence;

public static class PersistenceSetup
{
    /// <summary>Uygulama bağlantısı (modulix_app): veri okur/yazar, şema değiştiremez.</summary>
    public const string AppConnectionName = "Modulix";

    /// <summary>Migration bağlantısı (modulix_migrator): yalnızca komut satırı komutları kullanır; web sunucusu için isteğe bağlıdır.</summary>
    public const string MigrationsConnectionName = "ModulixMigrations";

    private const string MigrationsHistoryTable = "__EFMigrationsHistory";

    /// <summary>Tek migration zinciri (ADR-0020, Dilim 2); geçmiş tablosu platform şemasındadır.</summary>
    private const string MigrationsHistorySchema = DatabaseSchemas.Platform;

    public static IServiceCollection AddModulixPersistence(
        this IServiceCollection services, string appConnectionString, string? migrationsConnectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appConnectionString);

        services.AddMemoryCache();
        services.AddSingleton<AccessCache>();
        services.AddSingleton(new ModulixDatabaseOptions(appConnectionString, migrationsConnectionString));

        // Tek bağlam (ADR-0020): platform tabloları ve bütün tenant'ların iş verisi aynı veritabanında. Interceptor isteğin aktif
        // tenant'ını oturuma yazar, Row-Level Security onu uygular (ADR-0002). Aktif tenant yoksa hiçbir tenant satırı görünmez
        // ve yazılamaz; platform tabloları (kimlik, üyelik, tenant kayıtları) tenant bağlamı olmadan da okunur.
        services.AddDbContext<ModulixDbContext>((serviceProvider, options) =>
        {
            var tenantAccessor = serviceProvider.GetService<ITenantContextAccessor>();
            options.UseModulixSqlServer(appConnectionString)
                .AddInterceptors(
                    new TenantSessionContextInterceptor(tenantAccessor),
                    new AccessCacheInvalidator(serviceProvider.GetRequiredService<AccessCache>()),
                    DatabaseCommandDiagnostics.Instance);
        });

        services.AddScoped<IMembershipDirectory, MembershipDirectory>();
        services.AddScoped<ITenantMembers, TenantMembers>();
        services.AddScoped<IBusinessUnitDirectory, Organization.BusinessUnitDirectory>();
        services.AddScoped<ITeamDirectory, TeamDirectory>();
        services.AddScoped<ITenantDataTransfer, TenantDataTransfer>();
        services.AddScoped<IModuleData, ModuleData>();
        services.AddScoped<IModuleReferenceData, ModuleReferenceData>();
        services.AddScoped<IPlatformReferenceStore, PlatformReferenceStore>();
        services.AddScoped<ITransactionLock, SqlTransactionLock>();
        services.AddScoped<Modulix.Core.Contracts.Numbering.IDocumentNumbers, Modulix.Infrastructure.Numbering.DocumentNumbers>();
        services.AddScoped<Modulix.Core.Numbering.INumberSeriesAdmin, Modulix.Infrastructure.Numbering.NumberSeriesAdmin>();

        // Modül hakları ve izinler; ModuleCatalog'u host kaydeder (AddModulixModules).
        services.AddScoped<IModuleEntitlements, ModuleEntitlements>();
        services.AddScoped<IModuleLicense, ModuleLicense>();
        // Uç nokta süzgeçlerinin (Core.Hosting) yazılabilirlik sorusu; aynı kapsamdaki IModuleLicense örneğini verir.
        services.AddScoped<IModuleWriteAccess>(provider => provider.GetRequiredService<IModuleLicense>());
        services.AddScoped<IEntitlementResolver, Modulix.Infrastructure.Platform.EntitlementResolver>();
        services.AddScoped<IPlanAdministration, Modulix.Infrastructure.Platform.PlanAdministration>();
        services.AddScoped<ITenantUsage, Modulix.Infrastructure.Platform.TenantUsage>();
        services.AddScoped<IFeatureLicenseAdministration, Modulix.Infrastructure.Platform.FeatureLicenseAdministration>();
        services.AddScoped<ILicenseApplier, Modulix.Infrastructure.Platform.LicenseApplier>();
        services.AddScoped<IBillingLedger, Modulix.Infrastructure.Platform.BillingLedger>();
        services.AddScoped<IPlatformHealth, Modulix.Infrastructure.Platform.PlatformHealth>();
        services.AddScoped<ISupportAccess, Modulix.Infrastructure.Platform.SupportAccessService>();
        services.AddScoped<IPlatformTeam, Modulix.Infrastructure.Platform.PlatformTeam>();
        services.AddScoped<AdministratorGuard>();
        services.AddScoped<IRoleService, RoleService>();
        services.AddScoped<IRoleMenuLayouts, RoleMenuLayouts>();
        services.AddScoped<MembershipPermissions>();
        services.AddScoped<ScopeLimits>();
        services.AddScoped<ScopedRecordTypes>();
        services.AddScoped<ITeamService, TeamService>();
        services.AddScoped<IDefaultTeamSync, DefaultTeamSync>();

        // Ortak iletişim tercihi (ADR-0025): modüller okuma sözleşmesini, API yönetimi kullanır.
        services.AddScoped<CommunicationService>();
        services.AddScoped<ICommunicationPreferences>(sp => sp.GetRequiredService<CommunicationService>());
        services.AddScoped<ICommunicationAdministration>(sp => sp.GetRequiredService<CommunicationService>());
        services.AddScoped<ICommunicationTopics>(sp => sp.GetRequiredService<CommunicationService>());
        services.AddScoped<IFrequencyLimiter, FrequencyLimiter>();
        services.AddScoped<IUnsubscribeLinks, UnsubscribeLinks>();
        services.AddScoped<CommunicationCleanup>();
        services.AddScoped<IOptOutRecorder, OptOutRecorder>();
        services.AddScoped<IDeliverySuppressions, DeliverySuppressions>();
        services.AddScoped<ICommunicationPortal, CommunicationPortal>();
        services.AddScoped<IJournalWriter, JournalWriter>();
        services.AddScoped<ICompanyAdministration, CompanyAdministration>();
        services.AddScoped<IBranchAdministration, BranchAdministration>();
        services.AddScoped<IBusinessUnitService, BusinessUnitService>();
        services.AddScoped<IMembershipScope, MembershipScope>();
        services.AddScoped<IAutomationRuleService, AutomationRuleService>();
        services.AddScoped<ApprovalService>();
        services.AddScoped<IApprovalService>(sp => sp.GetRequiredService<ApprovalService>());
        services.AddScoped<Core.Contracts.Approvals.IApprovalStatusReader>(sp => sp.GetRequiredService<ApprovalService>());
        services.AddScoped<Core.Contracts.Approvals.IApprovalGate>(sp => sp.GetRequiredService<ApprovalService>());
        services.AddScoped<Core.Contracts.Approvals.IRecordApprovalInvalidation>(sp => sp.GetRequiredService<ApprovalService>());
        services.AddSingleton<ApprovalEscalationRunner>();
        services.AddScoped<NotificationCenter>();
        services.AddScoped<INotificationInbox>(sp => sp.GetRequiredService<NotificationCenter>());
        services.AddScoped<INotificationCenter>(sp => sp.GetRequiredService<NotificationCenter>());
        services.AddScoped<IAutomationRunStore, AutomationRunStore>();
        services.AddScoped<IAutomationRunService, AutomationRunService>();
        services.AddSingleton<AutomationScanner>();
        services.AddScoped<AutomationRetention>();
        services.AddScoped<Modulix.Infrastructure.Audit.AuditArchiver>();
        services.AddSingleton<AutomationRunner>();
        services.AddScoped<IImportLog, ImportLog>();
        services.AddScoped<ImportSchema>();
        services.AddScoped<IImportDesignStore, ImportDesignStore>();
        services.AddScoped<IImportDesignService, ImportDesignService>();

        // Ortak rapor merkezi (ADR-0035, dilim 3): veri kümeleri modüllerden gelir, okumalar kayıt boru hattından geçer.
        services.AddScoped<ReportColumnResolver>();
        services.AddScoped<IReportRunner, ReportRunner>();
        services.AddScoped<IReportCatalog, ReportCatalogService>();
        services.AddScoped<IReportCenter, ReportCenter>();
        services.AddScoped<IDashboards, Dashboards>();
        services.AddScoped<ReportAccessStamp>();
        services.AddScoped<IReportExports, ReportExports>();
        services.AddScoped<Modulix.Core.Contracts.Reporting.IReportTableExports, ReportTableExports>();
        services.AddScoped<IReportSchedules, ReportSchedules>();
        services.AddScoped<CustomFieldService>();
        services.AddScoped<ICustomFieldService>(sp => sp.GetRequiredService<CustomFieldService>());
        services.AddScoped<ICustomFieldProvider>(sp => sp.GetRequiredService<CustomFieldService>());
        services.AddScoped<Modulix.Core.Contracts.Customization.ICommercialCustomFields>(sp => sp.GetRequiredService<CustomFieldService>());
        services.AddScoped<ChoiceListService>();
        services.AddScoped<IChoiceListService>(sp => sp.GetRequiredService<ChoiceListService>());
        services.AddScoped<IChoiceLists>(sp => sp.GetRequiredService<ChoiceListService>());
        services.AddScoped<LookupService>();
        services.AddScoped<ILookupSettings>(sp => sp.GetRequiredService<LookupService>());
        services.AddScoped<ILookupSearch>(sp => sp.GetRequiredService<LookupService>());
        services.AddScoped<Modulix.Core.Contracts.Records.ILookupLabels, LookupLabels>();
        services.AddSingleton<Modulix.Core.Currency.ICentralBankFeed>(sp => new Modulix.Infrastructure.Currency.TcmbRateFeed(
            new HttpClient { Timeout = TimeSpan.FromSeconds(10) },
            sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Modulix.Infrastructure.Currency.TcmbRateFeed>>()));
        // Yaptırım listesi taraması (ADR-0085). İndirici fabrikasız istemci kullanır: adres (AB belirteci) günlüğe yazılmasın.
        services.TryAddSingleton<Modulix.Core.Sanctions.ISanctionsListDownloader>(_ => new Modulix.Infrastructure.Sanctions.SanctionsListDownloader(
            new HttpClient { Timeout = TimeSpan.FromMinutes(5) }));
        services.AddSingleton<Modulix.Core.Sanctions.ISanctionsIndexProvider, Modulix.Infrastructure.Sanctions.SanctionsIndexCache>();
        services.AddScoped<Modulix.Core.Sanctions.ISanctionsScreeningStore, Modulix.Infrastructure.Sanctions.SanctionsScreeningStore>();
        services.AddScoped<Modulix.Infrastructure.Sanctions.SanctionsListRefresh>();
        services.AddScoped<Modulix.Infrastructure.Sanctions.SanctionsReviewService>();
        services.AddScoped<Modulix.Core.Contracts.Sanctions.ISanctionsScreening>(
            sp => sp.GetRequiredService<Modulix.Infrastructure.Sanctions.SanctionsReviewService>());
        services.AddScoped<ISectorProfileService, SectorProfileService>();
        services.AddScoped<Modulix.Core.Contracts.Customization.ISectorCatalogSuggestions, SectorCatalogSuggestions>();
        services.AddScoped<ISubProfileService, SubProfileService>();
        services.TryAddSingleton<CustomizationLimits>(); // varsayılan: sınırsız (ADR-0041 K7); uygulama yapılandırmadan üzerine yazar
        services.AddScoped<ISectorCatalog, SectorCatalogService>();
        services.AddScoped<IStarterPackages, StarterPackageInstaller>();
        services.AddScoped<IRelationshipRoles, RelationshipRoleService>();
        services.AddScoped<IndustryService>();
        services.AddScoped<IIndustries>(sp => sp.GetRequiredService<IndustryService>());
        services.AddScoped<IIndustryCatalog>(sp => sp.GetRequiredService<IndustryService>());
        services.AddSingleton<ITabularFileReader, Modulix.Infrastructure.Files.TabularFileReader>();
        services.AddSingleton<IImportWorkbookReader, ImportWorkbookReader>();
        services.AddScoped<IActivityCodeCatalog, ActivityCodeCatalog>();
        services.AddScoped<ITenantActivitySelection, TenantActivitySelectionService>();
        services.AddScoped<IRulePackageService, RulePackageService>();
        services.AddScoped<ITenantFieldRules, TenantFieldRulesService>();
        services.AddScoped<ITenantRuleSimulation>(sp => (TenantFieldRulesService)sp.GetRequiredService<ITenantFieldRules>());
        services.AddScoped<FormLayoutService>();
        services.AddScoped<IFormLayoutService>(sp => sp.GetRequiredService<FormLayoutService>());
        services.AddScoped<Modulix.Core.Views.IGridViewService, Modulix.Infrastructure.Views.GridViewService>();
        // Depo türü Storage:Provider ile seçilir: yerel disk ya da S3 uyumlu nesne deposu (mimari değerlendirme A4).
        services.AddSingleton<Modulix.Core.Files.IBlobStorage>(sp =>
        {
            Microsoft.Extensions.Options.IOptions<Modulix.Core.Files.FileStorageOptions> storage = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Modulix.Core.Files.FileStorageOptions>>();
            return storage.Value.Provider == Modulix.Core.Files.BlobStorageProvider.S3
                ? new Modulix.Infrastructure.Files.S3BlobStorage(storage)
                : new Modulix.Infrastructure.Files.LocalBlobStorage(storage);
        });
        services.AddScoped<Modulix.Infrastructure.Files.FileStore>();
        services.AddScoped<Modulix.Core.Contracts.Files.IFileStore>(sp => sp.GetRequiredService<Modulix.Infrastructure.Files.FileStore>());
        services.AddScoped<Modulix.Core.Contracts.Files.IFileLimits>(sp => sp.GetRequiredService<Modulix.Infrastructure.Files.FileStore>());
        services.AddScoped<Modulix.Core.Contracts.Files.IModuleFiles>(sp => sp.GetRequiredService<Modulix.Infrastructure.Files.FileStore>());
        services.AddScoped<Modulix.Core.Contracts.Files.ILegacyFileImport>(sp => sp.GetRequiredService<Modulix.Infrastructure.Files.FileStore>());
        services.AddScoped<Modulix.Core.Contracts.Files.IGeneratedModuleFiles>(sp => sp.GetRequiredService<Modulix.Infrastructure.Files.FileStore>());
        services.AddScoped<Modulix.Infrastructure.Files.IGeneratedFileStore>(sp => sp.GetRequiredService<Modulix.Infrastructure.Files.FileStore>());

        // Zararlı içerik taraması (ADR-0040 K3): varsayılan kapalı; geçersiz ayar açılışta durdurur.
        services.AddSingleton<Modulix.Core.Files.IFileScanner, Modulix.Infrastructure.Files.ClamAvScanner>();
        services.AddScoped<Modulix.Core.Contracts.Files.IFileScanGate, Modulix.Infrastructure.Files.FileScanGate>();
        services.AddOptions<Modulix.Core.Files.FileStorageOptions>()
            .Validate(o => Enum.IsDefined(o.Scan.Provider), "Storage:Scan:Provider yalnızca None ya da ClamAv olabilir.")
            .Validate(o => Enum.IsDefined(o.Scan.OnUnavailable), "Storage:Scan:OnUnavailable yalnızca Reject ya da Allow olabilir.")
            .Validate(o => o.Scan.Provider != Modulix.Core.Files.FileScanProvider.ClamAv || !string.IsNullOrWhiteSpace(o.Scan.Host),
                "Storage:Scan:Provider ClamAv iken Storage:Scan:Host zorunludur.")
            .Validate(o => o.Scan.Provider != Modulix.Core.Files.FileScanProvider.ClamAv || o.Scan.Port is >= 1 and <= 65535,
                "Storage:Scan:Port 1-65535 aralığında olmalıdır.")
            .Validate(o => o.Scan.Provider != Modulix.Core.Files.FileScanProvider.ClamAv || o.Scan.TimeoutSeconds is >= 1 and <= 300,
                "Storage:Scan:TimeoutSeconds 1-300 aralığında olmalıdır.")
            .ValidateOnStart();

        // Giden webhook (ADR-0064): yönetim, olaydan teslim satırı, teslim işi; taşıyıcı iç ağ engelini bağlantı anında uygular.
        services.AddSingleton<Modulix.Core.Webhooks.IWebhookTransport, Modulix.Infrastructure.Webhooks.HttpWebhookTransport>();
        services.AddSingleton<Modulix.Infrastructure.Webhooks.WebhookSecretProtector>();
        services.AddSingleton<Modulix.Infrastructure.Webhooks.WebhookMetrics>();
        services.AddScoped<Modulix.Infrastructure.Webhooks.WebhookSender>();
        services.AddScoped<Modulix.Core.Webhooks.IWebhookAdministration, Modulix.Infrastructure.Webhooks.WebhookAdministration>();
        services.AddScoped<Modulix.Core.Webhooks.IWebhookOutbox, Modulix.Infrastructure.Webhooks.WebhookOutbox>();
        services.AddScoped<Modulix.Core.Jobs.IJobHistoryStore, Modulix.Infrastructure.Jobs.JobHistoryStore>();
        services.AddScoped<Modulix.Core.Contracts.Modules.IPendingWorkProvider, Modulix.Infrastructure.Jobs.EmailQueuePendingProvider>();
        services.AddScoped<Modulix.Core.Contracts.Modules.IPendingWorkProvider, Modulix.Infrastructure.Jobs.ImportPendingProvider>();
        services.AddScoped<Modulix.Core.Jobs.PendingWorkAggregator>();
        services.AddScoped<Modulix.Core.Webhooks.IWebhookDispatcher, Modulix.Infrastructure.Webhooks.WebhookDispatcher>();
        services.AddScoped<Modulix.Core.Templates.ITemplateAdministration, Modulix.Infrastructure.Templates.TemplateAdministration>();
        services.AddScoped<Modulix.Infrastructure.Templates.TemplateGuard>();
        services.AddScoped<Modulix.Core.Templates.Documents.IDocumentTemplateAdministration, Modulix.Infrastructure.Templates.DocumentTemplateAdministration>();
        services.AddScoped<Modulix.Core.Contracts.Notifications.IEmailComposer, Modulix.Infrastructure.Templates.TemplateAdministration>();
        services.AddScoped<Modulix.Core.Templates.ITemplateAutomationMail, Modulix.Infrastructure.Templates.TemplateAdministration>();
        services.AddScoped<Modulix.Core.Templates.ISignatureAdministration, Modulix.Infrastructure.Templates.SignatureAdministration>();
        services.AddScoped<Modulix.Core.Templates.ITemplateSignatureProvider, Modulix.Infrastructure.Templates.TemplateSignatureProvider>();

        // Dosya yaşam döngüsü temizliği (ADR-0040 dilim 3): silinen kaydın dosyaları ve yetim içerik.
        services.AddScoped<Modulix.Infrastructure.Files.FileCleanup>();
        services.AddScoped<Modulix.Core.Contracts.Files.IRecordFileCleanup>(sp => sp.GetRequiredService<Modulix.Infrastructure.Files.FileCleanup>());
        services.AddScoped<Modulix.Core.Files.IOrphanBlobSweeper>(sp => sp.GetRequiredService<Modulix.Infrastructure.Files.FileCleanup>());
        services.AddScoped<IFormLayoutProvider>(sp => sp.GetRequiredService<FormLayoutService>());
        services.AddScoped<ICurrentAccess, CurrentAccess>();

        // Kullanıcı yönetimi (Y2); UserManager'ı host kaydeder (AddModulixAuth).
        services.AddScoped<UserAdministration>();
        services.AddScoped<IUserAdministration>(sp => sp.GetRequiredService<UserAdministration>());
        services.AddScoped<IManagerAssignmentService, ManagerAssignmentService>();
        services.AddScoped<IPositionService, PositionService>();
        services.AddScoped<IPositionAssignmentService, PositionAssignmentService>();
        services.AddScoped<AccountLinks>();
        services.AddScoped<AccountAudit>();
        services.AddScoped<UserSessions>();
        services.AddScoped<PersonalAccessKeys>();
        services.AddScoped<Modulix.Infrastructure.Ai.AiProposalService>();
        services.AddScoped<Modulix.Core.Contracts.Ai.IAiUsageLedger, Modulix.Infrastructure.Ai.AiUsageLedger>();
        services.AddScoped<AccountSecurity>();
        services.AddScoped<TwoFactorAccounts>();
        services.AddScoped<RecordHandover>();
        services.AddScoped<INotificationRecipients, NotificationRecipients>();

        // Platform yönetimi (Y4); ITenantScopeFactory'yi host kaydeder (tenant bağlamını o kurar).
        services.AddScoped<IPlatformAdministration, PlatformAdministration>();
        services.AddScoped<Modulix.Infrastructure.Announcements.SystemAnnouncementVisibility>();
        services.AddScoped<Modulix.Core.Announcements.ISystemAnnouncementAdministration, Modulix.Infrastructure.Announcements.SystemAnnouncementAdministration>();
        services.AddScoped<Modulix.Core.Announcements.ISystemAnnouncementInbox, Modulix.Infrastructure.Announcements.SystemAnnouncementInbox>();

        // Denetim kaydı okuma (Y5).
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<IAuditArchives, AuditArchives>();
        services.AddScoped<ITenantSettings, TenantSettings>();
        // Modüllerin ayar okuma sözleşmesi (ADR-0046); aynı kapsamdaki ITenantSettings örneğini verir.
        services.AddScoped<ITenantSettingReader>(provider => provider.GetRequiredService<ITenantSettings>());
        services.AddScoped<ITenantClock, TenantClock>();
        services.AddScoped<ICurrentTenantInfo, Modulix.Infrastructure.Platform.CurrentTenantInfo>();
        services.AddScoped<ITenantLogo, TenantLogoStore>();
        services.AddScoped<TenantDisplayNames>();
        return services;
    }

    /// <summary>migrate komutunda tek SQL komutunun azami süresi.</summary>
    public static readonly TimeSpan MigrationCommandTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Bekleyen migration'ları migration kullanıcısıyla uygular ('migrate' komutu). Tek veritabanı bütün tenant'ları
    /// etkilediği için migration'lar geriye uyumlu ve kesintisiz yazılır (ADR-0020).
    /// </summary>
    public static async Task MigrateAsync(string migrationsConnectionString, ModuleCatalog modules, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationsConnectionString);
        ArgumentNullException.ThrowIfNull(modules);

        await using var context = CreateContext(migrationsConnectionString, modules);

        // Varsayılan 30 sn büyük tabloda dizin yeniden kurmaya yetmez (ör. denetim kaydının bölümlenmesi, ADR-0052); migration işletmen komutudur.
        context.Database.SetCommandTimeout(MigrationCommandTimeout);
        await context.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>
    /// Departman varsayılan ekiplerini bütün tenant'lar için tamamlar (ADR-0068): her departmana ekip, her departman üyesine (destek hariç)
    /// ekip üyeliği. Veri geri doldurması migration'da değil burada yapılır; idempotenttir, 'migrate' komutunun sonunda çalışır. Her tenant
    /// kendi oturum bağlamıyla ve kendi işleminde işlenir (Row-Level Security). Eklenen/silinen toplam satır sayısını döner.
    /// </summary>
    public static async Task<int> BackfillDefaultTeamsAsync(string connectionString, ModuleCatalog modules, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(modules);

        List<Guid> tenantIds;
        await using (var platform = CreateContext(connectionString, modules))
        {
            tenantIds = await platform.Tenants.AsNoTracking().Select(t => t.Id).ToListAsync(cancellationToken);
        }

        var total = 0;
        foreach (var tenantId in tenantIds)
        {
            var accessor = new FixedTenantAccessor(new TenantContext(tenantId, Guid.Empty, Guid.Empty));
            var options = new DbContextOptionsBuilder<ModulixDbContext>();
            options.UseModulixSqlServer(connectionString).AddInterceptors(new TenantSessionContextInterceptor(accessor));
            await using var context = new ModulixDbContext(options.Options, accessor, modules);
            context.Database.SetCommandTimeout(MigrationCommandTimeout);
            total += await new DefaultTeamSync(context).BackfillAsync(cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
        }

        return total;
    }

    private sealed class FixedTenantAccessor(TenantContext tenant) : ITenantContextAccessor
    {
        public TenantContext? Current { get; } = tenant;
    }

    /// <summary>
    /// Aktif tenant'ı olmayan DbContext: 'migrate' komutu ve 'dotnet ef migrations add' (tasarım zamanı)
    /// içindir. Tenant satır kuralları yine çalışır ama aktif tenant yoktur; veri okumak için kullanılmaz.
    /// </summary>
    public static ModulixDbContext CreateContext(string connectionString, ModuleCatalog modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var options = new DbContextOptionsBuilder<ModulixDbContext>();
        options.UseModulixSqlServer(connectionString);
        return new ModulixDbContext(options.Options, tenantAccessor: null, modules);
    }

    internal static DbContextOptionsBuilder UseModulixSqlServer(this DbContextOptionsBuilder builder, string connectionString) =>
        builder
            .UseSqlServer(
                connectionString,
                sql => sql.MigrationsHistoryTable(MigrationsHistoryTable, MigrationsHistorySchema))
            .ReplaceService<IModelCacheKeyFactory, ModuleModelCacheKeyFactory>();
}
