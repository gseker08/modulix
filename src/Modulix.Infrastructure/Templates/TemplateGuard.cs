using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Templates;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Templates;

/// <summary>E-posta ve belge şablonlarının ortak görünürlük ve yazma kuralları (ADR-0066).</summary>
internal sealed class TemplateGuard(ModulixDbContext db, ICurrentAccess access)
{
    /// <summary>Çağıranın gördüğü şablonlar: kuruluş, üyesi olduğu ekipler, kendi kişiselleri (şablon yöneticisi tüm ekip şablonlarını da görür).</summary>
    public async Task<IQueryable<T>> VisibleAsync<T>(IQueryable<T> source, TenantContext tenant, CancellationToken cancellationToken)
        where T : class, ITemplateScoped
    {
        Guid userId = tenant.UserId;
        Guid membershipId = tenant.MembershipId;
        bool manager = await access.HasPermissionAsync(CoreModule.Permissions.ManageTemplates, cancellationToken);
        IQueryable<Guid> myTeams = db.TeamMembers.Where(m => m.MembershipId == membershipId).Select(m => m.TeamId);
        return source.Where(t =>
            t.Scope == TemplateScope.Organization
            || (t.Scope == TemplateScope.Team && (manager || (t.TeamId != null && myTeams.Contains(t.TeamId.Value))))
            || (t.Scope == TemplateScope.Personal && t.OwnerUserId == userId));
    }

    public async Task<bool> CanUseEntityAsync(string moduleKey, string? readPermission, CancellationToken cancellationToken) =>
        await access.IsModuleEnabledAsync(moduleKey, cancellationToken)
        && (readPermission is null || await access.HasPermissionAsync(readPermission, cancellationToken));

    public async Task EnsureActiveMemberAsync(TenantContext tenant, CancellationToken cancellationToken)
    {
        // Destek erişimi (ve salt okunur anahtar) şablon tanımlamaz (ADR-0028).
        bool active = !tenant.ReadOnly
            && await db.Memberships.AsNoTracking().AnyAsync(m => m.Id == tenant.MembershipId && m.Status == MembershipStatus.Active, cancellationToken);
        if (!active)
        {
            throw new TemplateForbiddenException(TemplateMessages.ActiveMemberRequired);
        }
    }

    public async Task EnsureCanWriteScopeAsync(TemplateScope scope, CancellationToken cancellationToken)
    {
        // Kişisel şablonu sahibi okuma izniyle yönetir (uç nokta denetler); kuruluş ve ekip şablonu yönetim izni ister.
        if (scope != TemplateScope.Personal && !await access.HasPermissionAsync(CoreModule.Permissions.ManageTemplates, cancellationToken))
        {
            throw new TemplateForbiddenException(TemplateMessages.ManageRequired);
        }
    }
}
