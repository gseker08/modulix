namespace Modulix.Core.Jobs;

/// <summary>Bir iş turunun sonucu (core.JobRuns, core.JobStates). Değerler runner'ın tur durumlarıyla aynı numaradadır.</summary>
public enum JobRunStatus
{
    /// <summary>Tur tamamlandı.</summary>
    Completed = 1,

    /// <summary>Modül tenant için kapalı ya da salt okunur; iş çalışmadı.</summary>
    Skipped = 2,

    /// <summary>Aynı iş aynı tenant için başka yerde çalışıyordu; tur atlandı.</summary>
    Locked = 3,

    /// <summary>Firma işi duraklatmıştı; tur atlandı.</summary>
    Paused = 4,

    /// <summary>Tur hata verdi.</summary>
    Failed = 5,
}

/// <summary>Turu başlatan: zamanlayıcı ya da yönetici ("Şimdi çalıştır").</summary>
public enum ModuleJobTrigger
{
    Scheduled = 0,
    Manual = 1,
}
