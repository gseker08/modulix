using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Credentials;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Events;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Authorization;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Records;

/// <summary>Audit kaydı (core.AuditLog). Tenant verisidir: Row-Level Security ile korunur, uygulama değiştiremez veya silemez.</summary>
public sealed class AuditLogEntry : ITenantEntity, ICompanyShared
{
    public const int EntityKeyMaxLength = 100;
    public const int CorrelationIdMaxLength = 64;

    private AuditLogEntry()
    {
        // EF Core için
    }

    public AuditLogEntry(AuditEntry entry, DateTimeOffset now)
    {
        // Anonim yazmanın satırı (ADR-0042 bölüm 24): sıralı kimlik ve saniyeli zaman yazma anını belli ederdi; kimlik rastgele, zaman gündür.
        Id = entry.Anonymous ? Guid.NewGuid() : Guid.CreateVersion7();
        TenantId = entry.TenantId;
        UserId = entry.UserId;
        EntityKey = entry.EntityKey;
        RecordId = entry.RecordId;
        Action = entry.Action;
        Changes = entry.Changes.ToJsonString();
        Source = entry.Source;
        CorrelationId = entry.CorrelationId;
        Subscription = entry.Subscription;
        OccurredAt = entry.Anonymous ? new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero) : now;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid UserId { get; private set; }

    public string EntityKey { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    public AuditAction Action { get; private set; }

    /// <summary>JSON: { "alan": { "old": ..., "new": ... } }</summary>
    public string Changes { get; private set; } = "{}";

    public ExecutionSource Source { get; private set; }

    public string? CorrelationId { get; private set; }

    /// <summary>Değişikliği yapan olay aboneliği (ADR-0007); kişi boştur (sistem), kaynak arka plan işidir.</summary>
    public string? Subscription { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }
}

/// <summary>
/// Outbox (platform.OutboxMessages), olay zarfı (ADR-0007). Olaylar kaydın kendisiyle aynı işlemde yazılır; dağıtıcı
/// (<c>EventDispatcher</c>) sonradan abonelere teslim satırı olarak dağıtır. Dağıtıcı tüm tenant'ları tarayacağı için tablo
/// platform şemasındadır; her satır TenantId taşır ve abone olayı o tenant'ın bağlamında işler.
/// </summary>
public sealed class OutboxMessage
{
    public const int EventTypeMaxLength = 100;
    public const int ReasonMaxLength = 50;
    public const int LastErrorMaxLength = 2000;

    private OutboxMessage()
    {
        // EF Core için
    }

    public OutboxMessage(DomainEvent domainEvent, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        TenantId = domainEvent.TenantId;
        CompanyId = domainEvent.CompanyId;
        EventType = domainEvent.EventType;
        SchemaVersion = domainEvent.SchemaVersion;
        EntityKey = domainEvent.EntityKey;
        RecordId = domainEvent.RecordId;
        Sequence = domainEvent.Sequence;
        UserId = domainEvent.UserId;
        Source = domainEvent.Source;
        CorrelationId = domainEvent.CorrelationId is { Length: > AuditLogEntry.CorrelationIdMaxLength } correlation
            ? correlation[..AuditLogEntry.CorrelationIdMaxLength]
            : domainEvent.CorrelationId;
        CausationId = domainEvent.CausationId;
        Depth = domainEvent.Depth;
        Reason = domainEvent.Reason;
        Payload = domainEvent.Payload.ToJsonString();
        OccurredAt = now;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid? CompanyId { get; private set; }

    public string EventType { get; private set; } = string.Empty;

    public int SchemaVersion { get; private set; }

    public string EntityKey { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    /// <summary>Kaydın değişiklikten sonraki sürümü; aynı kaydın olayları aboneye bu sırayla teslim edilir. Boşsa sırasız.</summary>
    public long? Sequence { get; private set; }

    /// <summary>İşlemi yapan kişi; abonenin değişikliğinde boş (sistem).</summary>
    public Guid UserId { get; private set; }

    public ExecutionSource Source { get; private set; }

    public string? CorrelationId { get; private set; }

    public Guid? CausationId { get; private set; }

    public int Depth { get; private set; }

    public string? Reason { get; private set; }

    /// <summary>JSON: { "alan": { "old": ..., "new": ... } }. Hassas alanlar dahil tam fark; süzgeç teslimde uygulanır.</summary>
    public string Payload { get; private set; } = "{}";

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Abonelere dağıtıldığı (teslim satırlarının açıldığı) zaman; boşsa dağıtılmayı bekler.</summary>
    public DateTimeOffset? DispatchedAt { get; private set; }

    /// <summary>Dağıtımla ilgili not (ör. derinlik sınırı aşıldı, dağıtılmadı). Payload veya alan değeri içermez.</summary>
    public string? LastError { get; private set; }

    public void MarkDispatched(DateTimeOffset now, string? note = null)
    {
        DispatchedAt = now;
        LastError = note;
    }
}

internal sealed class AuditLogEntryConfiguration : IEntityTypeConfiguration<AuditLogEntry>
{
    public void Configure(EntityTypeBuilder<AuditLogEntry> builder)
    {
        builder.ToTable("AuditLog", DatabaseSchemas.Core);

        // Aylık bölümleme (ADR-0052): bölümlenmiş tabloda birincil anahtar bölüm sütununu içermek zorundadır; kümelenmiş anahtar zaman sıralıdır.
        // Bölüm şeması EF modelinde yoktur; dizinler migration'da şemaya hizalanır (AuditPartitionSql). Dizin eklenirse hizalamayı unutmayın.
        builder.HasKey(a => new { a.OccurredAt, a.Id });
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.EntityKey).HasMaxLength(AuditLogEntry.EntityKeyMaxLength).IsRequired();
        builder.Property(a => a.Changes).IsRequired();
        builder.Property(a => a.CorrelationId).HasMaxLength(AuditLogEntry.CorrelationIdMaxLength);
        builder.Property(a => a.Subscription).HasMaxLength(ModuleCatalog.SubscriptionKeyMaxLength);
        builder.HasIndex(a => new { a.TenantId, a.EntityKey, a.RecordId, a.OccurredAt });

        // Denetim kaydı ekranı (Y5): en yeni üstte, kullanıcıya göre filtre.
        builder.HasIndex(a => new { a.TenantId, a.OccurredAt });
        builder.HasIndex(a => new { a.TenantId, a.UserId, a.OccurredAt });
    }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages", DatabaseSchemas.Platform);
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.EventType).HasMaxLength(OutboxMessage.EventTypeMaxLength).IsRequired();
        builder.Property(o => o.SchemaVersion).HasDefaultValue(1);
        builder.Property(o => o.EntityKey).HasMaxLength(AuditLogEntry.EntityKeyMaxLength).IsRequired();
        builder.Property(o => o.Source).HasDefaultValue(ExecutionSource.Api);
        builder.Property(o => o.CorrelationId).HasMaxLength(AuditLogEntry.CorrelationIdMaxLength);
        builder.Property(o => o.Reason).HasMaxLength(OutboxMessage.ReasonMaxLength);
        builder.Property(o => o.Payload).IsRequired();
        builder.Property(o => o.LastError).HasMaxLength(OutboxMessage.LastErrorMaxLength);

        // Dağıtıcı dağıtılmamış olayları yazılış sırasıyla okur; temizlik dağıtım zamanına bakar.
        builder.HasIndex(o => new { o.DispatchedAt, o.OccurredAt });
    }
}

internal sealed class EfAuditWriter(ModulixDbContext db, TimeProvider time) : IAuditWriter
{
    public void Add(AuditEntry entry) => db.AuditLog.Add(new AuditLogEntry(entry, time.GetUtcNow()));
}

internal sealed class EfDomainEventOutbox(ModulixDbContext db, TimeProvider time) : IDomainEventOutbox
{
    public void Add(DomainEvent domainEvent) => db.OutboxMessages.Add(new OutboxMessage(domainEvent, time.GetUtcNow()));
}

internal sealed class EfUnitOfWork(ModulixDbContext db) : IUnitOfWork
{
    public async Task<IUnitOfWorkTransaction?> BeginTransactionAsync(CancellationToken cancellationToken) =>
        db.Database.CurrentTransaction is not null
            ? null
            : new EfTransaction(await db.Database.BeginTransactionAsync(cancellationToken));

    private sealed class EfTransaction(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction) : IUnitOfWorkTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }

    public IPendingChanges TrackChanges() => new PendingChanges(db);

    /// <summary>
    /// İzleme süresince oluşan değişiklikleri <see cref="Discard"/> ile geri alır. İlk kez izlenen satırlar izleyiciden çıkarılır (sonraki
    /// okuma veritabanından taze yükler); önceden izlenen satırlar yerinde eski haline döner (çağıran referans tutuyor olabilir).
    /// İzleme öncesinde bekleyen ekleme, güncelleme ve silmeler başlangıçtaki halleriyle kalır. Önceden izlenip izleme süresince kaydedilen
    /// satırlar da izleyiciden çıkarılır: işlem geri alındıysa özgün değerleri kaydetmeyle kaybolmuştur; işlemsiz yolda gerçekten yazılmış
    /// olsalar da (ya da iç içe bir geri almayla Unchanged'a dönmüş olsalar da) çıkarmak zararsızdır, sonraki okuma veritabanından yükler.
    /// </summary>
    private sealed class PendingChanges : IPendingChanges
    {
        private readonly ModulixDbContext _db;
        private readonly List<Dirty> _dirty;
        private readonly List<EntityEntry> _tracked = [];
        private readonly List<EntityEntry> _saved = [];

        public PendingChanges(ModulixDbContext db)
        {
            _db = db;

            // Zaten bekleyen satırlar işlem tarafından yeniden değiştirilirse durum olayı doğmaz; başlangıç halleri kopyalanır.
            _dirty = [.. db.ChangeTracker.Entries()
                .Where(e => e.State != EntityState.Unchanged)
                .Select(e => new Dirty(
                    e,
                    e.State,
                    e.OriginalValues.Clone(),
                    e.CurrentValues.Clone(),
                    [.. e.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name)]))];
            _db.ChangeTracker.Tracked += OnTracked;
            _db.ChangeTracker.StateChanged += OnStateChanged;
        }

        public void Discard()
        {
            // Geri almanın kendi durum değişiklikleri listelere eklenmemeli (liste gezilirken değişirdi).
            Unsubscribe();

            // Geri alma sırasında EF bağımlı satırları kendiliğinden silmesin ya da ilişkiyi kopmuş saymasın.
            CascadeTiming cascade = _db.ChangeTracker.CascadeDeleteTiming;
            CascadeTiming orphans = _db.ChangeTracker.DeleteOrphansTiming;
            _db.ChangeTracker.CascadeDeleteTiming = CascadeTiming.Never;
            _db.ChangeTracker.DeleteOrphansTiming = CascadeTiming.Never;
            try
            {
                // Depo DetectChanges'ten önce hata atmış olabilir: değişen varlık henüz Unchanged görünür.
                _db.ChangeTracker.DetectChanges();

                HashSet<object> dirty = new(_dirty.Select(d => d.Entry.Entity), ReferenceEqualityComparer.Instance);
                HashSet<EntityEntry> done = [];
                // Kaydedilmiş satırlar özgün değere döndürme döngüsünden önce çıkarılır; başlangıçta bekleyenleri aşağıda Restore geri koyar.
                foreach (EntityEntry entry in _tracked.Concat(_saved))
                {
                    if (!dirty.Contains(entry.Entity))
                    {
                        Detach(entry, done);
                    }
                }

                _tracked.Clear();
                _saved.Clear();

                foreach (EntityEntry entry in _db.ChangeTracker.Entries().ToList())
                {
                    if (entry.State != EntityState.Unchanged && !dirty.Contains(entry.Entity))
                    {
                        entry.CurrentValues.SetValues(entry.OriginalValues);
                        entry.State = EntityState.Unchanged;
                    }
                }

                foreach (Dirty before in _dirty)
                {
                    Restore(before);
                }
            }
            catch
            {
                // Geri alma yarıda kalırsa (depo izleyiciyi tutarsız bıraktıysa) reddedilen değişiklik bekleyenlerde kalmamalı: izleyici
                // bütünüyle boşaltılır ve hata çağırana yükselir; sessizce devam edilmez.
                _db.ChangeTracker.Clear();
                throw;
            }
            finally
            {
                _db.ChangeTracker.CascadeDeleteTiming = cascade;
                _db.ChangeTracker.DeleteOrphansTiming = orphans;
            }
        }

        private static void Restore(Dirty before)
        {
            EntityEntry entry = before.Entry;
            if (before.State == EntityState.Modified)
            {
                // Özgün değerler korunur: yalnız başlangıçta değişmiş olan alanlar yeniden değişmiş sayılır.
                entry.State = EntityState.Unchanged;
                entry.OriginalValues.SetValues(before.Original);
                entry.CurrentValues.SetValues(before.Current);
                entry.State = EntityState.Modified;
                foreach (PropertyEntry property in entry.Properties)
                {
                    if (!before.Modified.Contains(property.Metadata.Name) && property.IsModified)
                    {
                        property.IsModified = false;
                    }
                }

                return;
            }

            entry.CurrentValues.SetValues(before.Current);
            entry.State = before.State;
        }

        // Sahibi çıkarılan bağımlı satır hâlâ izleniyorsa EF zorunlu ilişkiyi koparılmış sayıp hata verir (ör. Party → Company);
        // bu yüzden bir satırdan önce, bu izlemede izlenmeye başlayıp ona yabancı anahtarla bağlanan satırlar çıkarılır.
        private void Detach(EntityEntry entry, HashSet<EntityEntry> done)
        {
            if (!done.Add(entry) || entry.State == EntityState.Detached)
            {
                return;
            }

            foreach (EntityEntry other in _tracked)
            {
                if (!done.Contains(other) && other.State != EntityState.Detached && DependsOn(other, entry))
                {
                    Detach(other, done);
                }
            }

            entry.State = EntityState.Detached;
        }

        private static bool DependsOn(EntityEntry dependent, EntityEntry principal)
        {
            foreach (IForeignKey foreignKey in dependent.Metadata.GetForeignKeys())
            {
                if (foreignKey.PrincipalEntityType.IsAssignableFrom(principal.Metadata)
                    && foreignKey.Properties.Select(p => dependent.Property(p.Name).CurrentValue)
                        .SequenceEqual(foreignKey.PrincipalKey.Properties.Select(p => principal.Property(p.Name).CurrentValue)))
                {
                    return true;
                }
            }

            return false;
        }

        public void Dispose() => Unsubscribe();

        private void Unsubscribe()
        {
            _db.ChangeTracker.Tracked -= OnTracked;
            _db.ChangeTracker.StateChanged -= OnStateChanged;
        }

        private void OnTracked(object? sender, EntityTrackedEventArgs e) => _tracked.Add(e.Entry);

        private void OnStateChanged(object? sender, EntityStateChangedEventArgs e)
        {
            if (e.OldState is EntityState.Added or EntityState.Modified && e.NewState == EntityState.Unchanged)
            {
                _saved.Add(e.Entry);
            }
        }

        private sealed record Dirty(
            EntityEntry Entry, EntityState State, PropertyValues Original, PropertyValues Current, HashSet<string> Modified);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new RecordConflictException(ServerMessages.Record.Concurrency, exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new RecordConflictException(ServerMessages.Record.DuplicateKey, exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 547 })
        {
            // Yabancı anahtar: silinmek istenen kayda bağlı başka kayıtlar var.
            throw new RecordConflictException(ServerMessages.Record.HasDependents, exception);
        }
    }
}

/// <summary>
/// Boru hattının lisans adımı: özelliğin modülü (FeatureKey'in ilk bölümü, ör. "crm.company" → "crm")
/// aktif tenant için açık mı ve kayıt türünün bölümü firmada kapatılmamış mı (ADR-0062)? Core özellikleri her zaman açıktır.
/// </summary>
internal sealed class ModuleEntitlementService(ITenantContextAccessor tenantAccessor, ICurrentAccess access, IFeatureAccess features) : IEntitlementService
{
    public async Task<bool> CanUseAsync(Guid tenantId, string featureKey, CancellationToken cancellationToken) =>
        tenantAccessor.Current?.TenantId == tenantId
        && await access.IsModuleEnabledAsync(AccessKeys.ModuleOf(featureKey), cancellationToken)
        && await features.IsEntityOpenAsync(featureKey, cancellationToken);
}

/// <summary>
/// Boru hattının yetki adımı: kayıt deposunun işlem için istediği izin (<see cref="IRecordStore.PermissionFor"/>)
/// kullanıcının rollerinde var ve modülü açık mı? İzin istemeyen depo için aktif tenant yeterlidir. Depo birden fazla
/// izin sayıyorsa (<see cref="IRecordStore.AnyPermissionFor"/>) biri yeterlidir.
/// </summary>
internal sealed class StorePermissionService(IRecordStoreRegistry stores, ICurrentAccess access) : IPermissionService
{
    public async Task<bool> HasPermissionAsync(TenantContext tenant, string entityKey, RecordOperation operation, CancellationToken cancellationToken)
    {
        var store = stores.Find(entityKey);
        if (store?.AnyPermissionFor(operation) is { } any)
        {
            var granted = await access.GetPermissionsAsync(cancellationToken);
            return any.Any(granted.Contains);
        }

        return store?.PermissionFor(operation) is not { } permission
            || await access.HasPermissionAsync(permission, cancellationToken);
    }
}

public static class RecordsSetup
{
    /// <summary>
    /// Kayıt boru hattı ve Core'un kayıt türleri. Lisans adımı modül haklarını, yetki adımı rollerin izinlerini
    /// denetler (E4), veri kapsamı adımı rollerin kayıt kapsamını ve ekipleri uygular (Y8), hassas alanlar izinlere göre gizlenir (Y8b).
    /// </summary>
    public static IServiceCollection AddModulixRecords(this IServiceCollection services)
    {
        services.TryAddScoped<IFeatureAccess, Modulix.Infrastructure.Modules.FeatureAccess>();
        services.TryAddScoped<IEntitlementService, ModuleEntitlementService>();
        services.TryAddScoped<IPermissionService, StorePermissionService>();
        services.TryAddScoped<ManagerHierarchyScope>();
        services.TryAddScoped<IDataScopeService, MembershipDataScope>();
        services.TryAddScoped<IRecordShareResolver, RecordShareResolver>();
        services.TryAddScoped<IRecordShareCleanup, RecordShareCleanup>();
        services.TryAddScoped<IRecordShareService, RecordShareService>();
        services.TryAddScoped<IRecordAccessExplainer, RecordAccessExplainer>();
        services.TryAddScoped<IRecordAccess, RecordAccess>();
        services.TryAddScoped<IFieldAccessService, PermissionFieldAccess>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<EventHandlingScope>();
        services.AddScoped<IAuditWriter, EfAuditWriter>();
        services.AddScoped<IDomainEventOutbox, EfDomainEventOutbox>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<IRecordExportAudit, RecordExportAudit>();
        services.AddScoped<IRecordViewAudit, Audit.RecordViewAudit>();
        services.AddScoped<IRecordStoreRegistry, RecordStoreRegistry>();
        services.AddScoped<ISharedReferenceMerger, SharedReferenceMerger>();
        services.AddScoped<IRecordAttachmentMover, RecordAttachmentMover>();
        services.AddScoped<RecordCommandContext>();
        services.AddScoped<IRecordCommandContext>(sp => sp.GetRequiredService<RecordCommandContext>());
        services.AddScoped<ClosedFeatureFields>();
        services.AddScoped<IRecordPipeline, RecordPipeline>();
        services.AddScoped<Modulix.Core.Contracts.Events.IBusinessEventPublisher, Modulix.Core.Events.BusinessEventPublisher>();

        services.AddScoped<IRecordStore, TenantSettingRecordStore>();
        services.AddScoped<IRecordStore, PartyRecordStore>();
        services.AddScoped<IRecordStore, PersonRecordStore>();
        services.AddScoped<IRecordStore, PartyRelationshipRecordStore>();
        services.AddScoped<IRecordStore, PlaceRecordStore>();
        services.AddScoped<IRecordStore, CredentialRecordStore>();
        services.AddScoped<IRecordStore, NoteRecordStore>();
        services.AddScoped<IRecordStore, HolidayRecordStore>();
        services.AddScoped<IRecordStore, ExchangeRateRecordStore>();
        services.AddScoped<Modulix.Core.Contracts.Currency.IExchangeRateReader, ExchangeRateReader>();
        services.AddScoped<Modulix.Core.Contracts.Calendar.IHolidayCalendar, HolidayCalendar>();
        services.AddScoped<Modulix.Core.Contracts.Calendar.ITenantWorkCalendar, TenantWorkCalendar>();
        services.AddScoped<ICredentialDirectory, CredentialDirectory>();
        return services;
    }
}
