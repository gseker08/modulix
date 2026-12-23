using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;

namespace Modulix.IntegrationTests;

/// <summary>Belge şablonu veri katmanı (ADR-0066 d4): kapsam içinde benzersizlik, tenant izolasyonu, dışa aktarma ve silme.</summary>
public sealed class DocumentTemplateDataTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task Name_is_unique_per_scope_and_tenant()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid owner = Guid.CreateVersion7();

        await AddAsync(a.Id, "Teklif mektubu", TemplateScope.Organization, owner);

        // Başka kapsam ve başka tenant aynı adı kullanabilir.
        await AddAsync(a.Id, "Teklif mektubu", TemplateScope.Personal, owner);
        await AddAsync(b.Id, "Teklif mektubu", TemplateScope.Organization, owner);

        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(a.Id, "  teklif   MEKTUBU ", TemplateScope.Organization, owner));
    }

    [Fact]
    public async Task Other_tenant_cannot_see_the_rows_and_delete_removes_only_own_rows()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid owner = Guid.CreateVersion7();
        Guid idA = await AddAsync(a.Id, "A şablonu", TemplateScope.Organization, owner);
        Guid idB = await AddAsync(b.Id, "B şablonu", TemplateScope.Organization, owner);

        // Query filter atlansa da Row-Level Security başka tenant'ın satırını göstermez.
        foreach (string table in new[] { "DocumentTemplates", "DocumentTemplateTexts" })
        {
            string sql = $"SELECT COUNT(*) FROM [core].[{table}] WHERE [TenantId] = @t";
            Assert.Equal(1, await factory.ScalarAsync<int>(a.Id, sql, ("@t", a.Id)));
            Assert.Equal(0, await factory.ScalarAsync<int>(b.Id, sql, ("@t", a.Id)));
        }

        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();

            await transfer.ExportAsync(a.Id, directory, CancellationToken.None);
            string exported = await File.ReadAllTextAsync(Path.Combine(directory, "core.DocumentTemplates.json"));
            Assert.Contains(idA.ToString(), exported, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(idB.ToString(), exported, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(Path.Combine(directory, "core.DocumentTemplateTexts.json")));

            await transfer.DeleteAsync(a.Id, CancellationToken.None);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        const string remaining = "SELECT COUNT(*) FROM [core].[DocumentTemplateTexts] WHERE [TenantId] = @t";
        Assert.Equal(0, await factory.ScalarAsync<int>(a.Id, remaining, ("@t", a.Id)));
        Assert.Equal(1, await factory.ScalarAsync<int>(b.Id, remaining, ("@t", b.Id)));
    }

    private async Task<Guid> AddAsync(Guid tenantId, string name, TemplateScope templateScope, Guid owner)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Modulix.Api.Tenancy.HttpTenantContextAccessor>().Current = new TenantContext(tenantId, owner, Guid.Empty);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        DocumentTemplate template = DocumentTemplate.Create(
            name, "crm.quote", null, templateScope, null, TemplateStatus.Draft, DocumentTemplate.DefaultMarginMm, true, true, owner,
            DateTimeOffset.UtcNow);
        db.DocumentTemplates.Add(template);
        db.DocumentTemplateTexts.Add(new DocumentTemplateText(template.Id, "tr", "<p>Gövde</p>", string.Empty, string.Empty));
        await db.SaveChangesAsync();
        return template.Id;
    }
}
