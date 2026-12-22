namespace Modulix.Shared.Crm;

// Toplu silme uçlarının (/api/crm/bulk-deletes) sözleşmeleri. Önizleme ve silme çağıranın izin ve veri kapsamıyla yapılır;
// çalışma sonuçlarında yalnızca sayılar ve kayıt kimlikleri saklanır (kayıt verisi saklanmaz).

/// <summary>
/// Önizleme isteği: <paramref name="EntityType"/> activity ya da lead; <paramref name="Criteria"/> "anahtar=değer;" biçimli ölçüt (en çok 10 süzgeç);
/// <paramref name="AgeMonths"/> "N aydan eski" (her çalışmada yeniden hesaplanır). Ölçüt ve yaş birlikte boş olamaz.
/// </summary>
public sealed record BulkDeletePreviewRequest(string EntityType, string? Criteria, int? AgeMonths);

/// <summary>Önizlemedeki örnek kayıt (çağıranın kapsamıyla çözülmüş ad).</summary>
public sealed record BulkDeleteSampleDto(Guid Id, string Name);

/// <summary>
/// Önizleme sonucu. <paramref name="Count"/> çağıranın silebileceği kayıt sayısıdır (dönüştürülmüş müşteri adayları ve kapsam dışı kayıtlar sayılmaz);
/// <paramref name="ConvertedSkipCount"/> atlanacak dönüştürülmüş müşteri adayı sayısı; <paramref name="CriteriaHash"/> oluşturma isteğinde geri gönderilir.
/// </summary>
public sealed record BulkDeletePreviewDto(
    string EntityType, string Criteria, int? AgeMonths, int Count, int ConvertedSkipCount, string CriteriaHash, IReadOnlyList<BulkDeleteSampleDto> Samples);

/// <summary>
/// Toplu silme işi oluşturma isteği. <paramref name="ConfirmedCount"/> kullanıcının yazarak onayladığı kayıt sayısıdır ve sunucunun yeniden saydığı sayıya
/// eşit olmalıdır; <paramref name="CriteriaHash"/> önizlemedeki değerdir. <paramref name="MaxPerRun"/> 1-5000.
/// <paramref name="Mode"/> Now (varsayılan; iş taslak açılır, elle çalıştırılır) ya da Scheduled (zamanlı; <paramref name="FirstRunAt"/> zorunlu ve
/// oluşturmadan en az 5 dakika sonra). <paramref name="Recurrence"/> yalnızca zamanlı işte None/Daily/Weekly/Monthly. Zamanlı ve yinelenen işte kayıt
/// sayısı her çalışmada değiştiği için <paramref name="ConfirmedCount"/> <paramref name="MaxPerRun"/> değerine eşit olmalıdır (üst sınırı yazarak onay).
/// </summary>
public sealed record CreateBulkDeleteRequest(
    string Name, string EntityType, string? Criteria, int? AgeMonths, int MaxPerRun, int ConfirmedCount, string CriteriaHash, bool NotifyOwner = true,
    string? Mode = null, string? Recurrence = null, DateTimeOffset? FirstRunAt = null);

/// <summary>
/// Toplu silme işi. <paramref name="Status"/>: Draft, Scheduled, Running, Completed, Stopped, Cancelled, Failed. <paramref name="StopReason"/> kararlı kod
/// (user, criteria-grew, error, cancelled, stale, owner-not-active-member, tenant-not-operational, module-not-writable, permission-lost, invalid-criteria). <paramref name="IsMine"/> işin sahibi çağıranmış.
/// </summary>
public sealed record BulkDeleteJobDto(
    Guid Id, string Name, string EntityType, string Criteria, int? AgeMonths, string Mode, string Recurrence, DateTimeOffset? NextRunAt, string Status,
    string? StopReason, Guid OwnerUserId, int MaxPerRun, int ConfirmedCount, bool NotifyOwner, int TotalDeleted, int TotalSkipped, int TotalFailed,
    DateTimeOffset? LastRunAt, DateTimeOffset CreatedAt, bool IsMine);

/// <summary>İş listesi sayfası.</summary>
public sealed record BulkDeleteListDto(IReadOnlyList<BulkDeleteJobDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>
/// Bir çalışma. <paramref name="Skipped"/> atlananlar (izin/kapsam dışı, bulunamadı, bağlı kaydı olan, dönüştürülmüş müşteri adayı); <paramref name="Remaining"/>
/// bu çalışmadan sonra işlenmemiş kalan tahmini kayıt sayısı. <paramref name="Mode"/>: Api ya da Job.
/// </summary>
public sealed record BulkDeleteRunDto(
    Guid Id, Guid JobId, string Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, int Matched, int Deleted, int Skipped, int Failed, int Remaining,
    string? StopReason, string Mode);

/// <summary>Çalıştırma sonucu: güncel iş ve bu çalışma.</summary>
public sealed record BulkDeleteRunResultDto(BulkDeleteJobDto Job, BulkDeleteRunDto Run);
