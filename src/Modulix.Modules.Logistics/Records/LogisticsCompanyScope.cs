using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Lojistikte şirket kapsamı (ADR-0008, ADR-0038 bölüm 3): talep, sevkiyat, sefer, durak, teslim kanıtı ve masraf (<see cref="LogisticsCompanyEntity"/>)
/// yalnızca erişilebilir şirketlerde görünür. Kayıt boru hattı bunu <see cref="Modulix.Core.Contracts.Records.RecordQuery.Companies"/> ile uygular;
/// boru hattını atlayan okumalar (pano, firma özeti, planlama, iş akışı, otomasyon taraması) aynı kuralı buradan alır
/// (<see cref="LogisticsStoreContext.ScopedSet{TEntity}"/>). Süzgeç yoksa (<c>null</c>) bütün şirketler görünür: bütün şirketlere erişen yönetici
/// ya da şirket bağlamı olmayan arka plan işi. Hiç şirkete erişimi olmayan kullanıcı için küme boştur ve hiçbir kayıt görünmez.
/// </summary>
internal static class LogisticsCompanyScope
{
    /// <summary>Kayıt alanının adı (JSON) ve süzgeç anahtarı.</summary>
    public const string CompanyField = "companyId";

    private const string CompanyProperty = nameof(ICompanyScoped.CompanyId);

    /// <summary>Okunabilir şirketler; <c>null</c> = süzgeç yok (yönetici ya da şirket bağlamı olmayan arka plan).</summary>
    public static IReadOnlySet<Guid>? Visible(CompanyContext? company) =>
        company is null || company.IsAllCompanies ? null : company.AccessibleCompanyIds;

    /// <summary>Şirket süzgeçli, izlenmeyen sorgu; kayıt deposu bağlamı kurulamayan yerlerde de aynı süzgeç uygulanır.</summary>
    public static IQueryable<TEntity> ScopedSet<TEntity>(IModuleData data, CompanyContext? company)
        where TEntity : LogisticsEntityBase =>
        Restrict(data.Set<TEntity>().AsNoTracking(), Visible(company));

    /// <summary>Türün şirket kapsamlı olup olmadığı.</summary>
    public static bool IsScoped<TEntity>() => typeof(LogisticsCompanyEntity).IsAssignableFrom(typeof(TEntity));

    /// <summary>Şirket kapsamlı türde sorguyu verilen şirketlerle sınırlar; kapsamsız türde ya da süzgeç yoksa değiştirmez.</summary>
    public static IQueryable<TEntity> Restrict<TEntity>(IQueryable<TEntity> source, IReadOnlySet<Guid>? companies)
        where TEntity : class
    {
        if (companies is null || !IsScoped<TEntity>())
        {
            return source;
        }

        List<Guid> ids = [.. companies];
        return source.Where(e => ids.Contains(EF.Property<Guid>(e, CompanyProperty)));
    }

    /// <summary>Şirket kapsamlı türde sorguyu tek şirkete sınırlar (liste süzgeci <c>companyId</c>).</summary>
    public static IQueryable<TEntity> InCompany<TEntity>(IQueryable<TEntity> source, Guid companyId)
        where TEntity : class =>
        IsScoped<TEntity>() ? source.Where(e => EF.Property<Guid>(e, CompanyProperty) == companyId) : source;
}
