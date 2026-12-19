using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Core.Contracts.Modules;
using Modulix.Infrastructure.Tenancy;
using Modulix.Modules.Crm;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Leads;

namespace Modulix.IntegrationTests;

/// <summary>
/// Toplu mükerrer taraması veri katmanı (ADR-0013 eki, dilim 2, PR-A1): temizleme işi 30 günden eski taramaları (grupları cascade) siler ve başka
/// tenant'a dokunmaz; üç yeni tablo RLS ile izoledir, tenant-export kapsar ve tenant-delete siler; "mükerrer değil" çifti tenant başına tektir.
/// Tablolar kayıt boru hattına girmediği için satırlar doğrudan SQL ile kurulur.
/// </summary>
public class DuplicateScanDataTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string InsertScan = """
        INSERT INTO [crm].[DuplicateScans] ([Id],[EntityType],[Status],[StartedByMembershipId],[StartedAt],[ReadCount],[GroupCount],[IsPartial],[TenantId],[CreatedAt],[UpdatedAt],[Version])
        VALUES (@id, N'company', N'Completed', @m, @started, 10, 1, 0, @t, @started, @started, 1);
        INSERT INTO [crm].[DuplicateScanGroups] ([Id],[ScanId],[Position],[Strength],[RuleNames],[MemberIds],[TenantId],[CreatedAt],[UpdatedAt],[Version])
        VALUES (@gid, @id, 0, N'Exact', N'[]', N'[]', @t, @started, @started, 1);
        SELECT 1;
        """;

    [Fact]
    public async Task Cleanup_job_deletes_scans_older_than_30_days_with_their_groups_and_leaves_other_tenants_alone()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(a.Id, CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(b.Id, CrmModule.ModuleKey, enabled: true);
        Guid old = await AddScanAsync(a.Id, DateTimeOffset.UtcNow.AddDays(-31));
        Guid recent = await AddScanAsync(a.Id, DateTimeOffset.UtcNow.AddDays(-29));
        Guid otherTenantOld = await AddScanAsync(b.Id, DateTimeOffset.UtcNow.AddDays(-40));

        var run = await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("crm.duplicate-scan-cleanup", a.Id, CancellationToken.None);

        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        Assert.Equal(new DuplicateScanCleanupRun(1), run.Result?.Details);
        Assert.Equal(0, await CountAsync(a.Id, "DuplicateScans", old));
        Assert.Equal(0, await CountGroupsAsync(a.Id, old));
        Assert.Equal(1, await CountAsync(a.Id, "DuplicateScans", recent));
        Assert.Equal(1, await CountGroupsAsync(a.Id, recent));
        Assert.Equal(1, await CountAsync(b.Id, "DuplicateScans", otherTenantOld));
    }

    [Fact]
    public async Task Scan_tables_are_isolated_by_row_level_security()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid scanA = await AddScanAsync(a.Id, DateTimeOffset.UtcNow);

        Assert.Equal(1, await CountAsync(a.Id, "DuplicateScans", scanA));
        Assert.Equal(0, await CountAsync(b.Id, "DuplicateScans", scanA));
        Assert.Equal(0, await CountGroupsAsync(b.Id, scanA));
        Assert.Equal(1, await CountGroupsAsync(a.Id, scanA));

        // B tenant'ı A'nın kimliğiyle satır ekleyemez (RLS ekleme engeli).
        await Assert.ThrowsAsync<SqlException>(() => AddDismissalAsync(b.Id, a.Id, Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public async Task Dismissal_pair_is_unique_per_tenant_and_type()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid low = Guid.NewGuid();
        Guid high = Guid.NewGuid();

        await AddDismissalAsync(a.Id, a.Id, low, high);
        await Assert.ThrowsAsync<SqlException>(() => AddDismissalAsync(a.Id, a.Id, low, high));
        await AddDismissalAsync(b.Id, b.Id, low, high); // aynı çift başka tenant'ta ayrı karardır
    }

    [Fact]
    public async Task Tenant_export_includes_the_scan_tables_and_tenant_delete_removes_them()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid scanA = await AddScanAsync(a.Id, DateTimeOffset.UtcNow);
        Guid scanB = await AddScanAsync(b.Id, DateTimeOffset.UtcNow);
        await AddDismissalAsync(a.Id, a.Id, Guid.NewGuid(), Guid.NewGuid());
        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            TenantExportResult export = await transfer.ExportAsync(a.Id, directory, CancellationToken.None);

            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "DuplicateScans", Rows: 1 });
            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "DuplicateScanGroups", Rows: 1 });
            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "DuplicateDismissals", Rows: 1 });
            string scans = await File.ReadAllTextAsync(Path.Combine(directory, "crm.DuplicateScans.json"));
            Assert.Contains(scanA.ToString(), scans, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(scanB.ToString(), scans, StringComparison.OrdinalIgnoreCase);
            _ = JsonDocument.Parse(scans);

            TenantDeleteResult deleted = await transfer.DeleteAsync(a.Id, CancellationToken.None);

            Assert.Contains(deleted.Tables, t => t is { Schema: "crm", Table: "DuplicateScanGroups", Rows: 1 });
            Assert.Contains(deleted.Tables, t => t is { Schema: "crm", Table: "DuplicateScans", Rows: 1 });
            Assert.Equal(0, await CountAsync(a.Id, "DuplicateScans", scanA));
            Assert.Equal(1, await CountAsync(b.Id, "DuplicateScans", scanB));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private async Task<Guid> AddScanAsync(Guid tenantId, DateTimeOffset startedAt)
    {
        Guid id = Guid.NewGuid();
        await factory.ScalarAsync<int>(
            tenantId, InsertScan, ("@id", id), ("@gid", Guid.NewGuid()), ("@m", Guid.NewGuid()), ("@started", startedAt), ("@t", tenantId));
        return id;
    }

    private Task<int> AddDismissalAsync(Guid sessionTenantId, Guid rowTenantId, Guid low, Guid high) => factory.ScalarAsync<int>(
        sessionTenantId,
        """
        INSERT INTO [crm].[DuplicateDismissals] ([Id],[EntityType],[LowId],[HighId],[DismissedByMembershipId],[TenantId],[CreatedAt],[UpdatedAt],[Version])
        VALUES (NEWID(), N'company', @low, @high, NEWID(), @t, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1);
        SELECT 1;
        """,
        ("@low", low), ("@high", high), ("@t", rowTenantId));

    private async Task<int> CountAsync(Guid tenantId, string table, Guid id)
        => await factory.ScalarAsync<int>(tenantId, $"SELECT COUNT(*) FROM [crm].[{table}] WHERE [Id] = @id", ("@id", id));

    private async Task<int> CountGroupsAsync(Guid tenantId, Guid scanId)
        => await factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM [crm].[DuplicateScanGroups] WHERE [ScanId] = @id", ("@id", scanId));

    [Fact]
    public void Dismissal_pair_order_is_the_same_for_both_directions()
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        Assert.Equal(DuplicateDismissal.Order(a, b), DuplicateDismissal.Order(b, a));
        Assert.True(DuplicateDismissal.Order(a, b).Low.CompareTo(DuplicateDismissal.Order(a, b).High) <= 0);
    }
}
