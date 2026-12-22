using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Tenancy;

namespace Modulix.IntegrationTests;

/// <summary>
/// Toplu silme veri katmanı: üç tablo RLS ile izoledir, tenant-export kapsar ve tenant-delete siler; tenant başına tek Running çalışma,
/// (JobId, Slot) benzersizliği ve çalışma → kayıt sonucu cascade silmesi veritabanında zorlanır. Tablolar kayıt boru hattına girmediği için satırlar SQL ile kurulur.
/// </summary>
public class BulkDeleteDataTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task Tables_are_isolated_by_row_level_security()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid job = await AddJobAsync(a.Id);
        Guid run = await AddRunAsync(a.Id, job, "Completed", DateTimeOffset.UtcNow);
        await AddItemAsync(a.Id, run);

        Assert.Equal(1, await CountAsync(a.Id, "BulkDeleteJobs", job));
        Assert.Equal(1, await CountAsync(a.Id, "BulkDeleteRuns", run));
        Assert.Equal(0, await CountAsync(b.Id, "BulkDeleteJobs", job));
        Assert.Equal(0, await CountAsync(b.Id, "BulkDeleteRuns", run));
        Assert.Equal(0, await factory.ScalarAsync<int>(b.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteRunItems] WHERE [RunId] = @id", ("@id", run)));

        // B tenant'ı A'nın kimliğiyle satır ekleyemez (RLS ekleme engeli).
        await Assert.ThrowsAsync<SqlException>(() => InsertJobAsync(b.Id, a.Id, Guid.NewGuid()));
    }

    [Fact]
    public async Task Only_one_running_run_is_allowed_per_tenant()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid jobA = await AddJobAsync(a.Id);
        Guid jobA2 = await AddJobAsync(a.Id);
        Guid jobB = await AddJobAsync(b.Id);

        await AddRunAsync(a.Id, jobA, "Running", DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<SqlException>(() => AddRunAsync(a.Id, jobA2, "Running", DateTimeOffset.UtcNow));
        await AddRunAsync(a.Id, jobA2, "Completed", DateTimeOffset.UtcNow); // Running olmayan satır serbesttir
        await AddRunAsync(b.Id, jobB, "Running", DateTimeOffset.UtcNow);     // başka tenant ayrı kilittir
    }

    [Fact]
    public async Task Run_slot_is_unique_per_job()
    {
        var a = await factory.CreateTenantAsync();
        Guid job = await AddJobAsync(a.Id);
        DateTimeOffset slot = DateTimeOffset.UtcNow.AddMinutes(-5);

        await AddRunAsync(a.Id, job, "Completed", slot);
        await Assert.ThrowsAsync<SqlException>(() => AddRunAsync(a.Id, job, "Completed", slot));
        await AddRunAsync(a.Id, job, "Completed", slot.AddDays(1));
    }

    [Fact]
    public async Task Deleting_a_run_or_job_cascades_to_items_and_runs()
    {
        var a = await factory.CreateTenantAsync();
        Guid job = await AddJobAsync(a.Id);
        Guid run = await AddRunAsync(a.Id, job, "Completed", DateTimeOffset.UtcNow);
        await AddItemAsync(a.Id, run);
        await AddItemAsync(a.Id, run);

        await factory.ScalarAsync<int>(a.Id, "DELETE FROM [crm].[BulkDeleteRuns] WHERE [Id] = @id; SELECT 1;", ("@id", run));
        Assert.Equal(0, await factory.ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteRunItems] WHERE [RunId] = @id", ("@id", run)));

        Guid run2 = await AddRunAsync(a.Id, job, "Completed", DateTimeOffset.UtcNow.AddDays(1));
        await AddItemAsync(a.Id, run2);
        await factory.ScalarAsync<int>(a.Id, "DELETE FROM [crm].[BulkDeleteJobs] WHERE [Id] = @id; SELECT 1;", ("@id", job));
        Assert.Equal(0, await CountAsync(a.Id, "BulkDeleteRuns", run2));
        Assert.Equal(0, await factory.ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteRunItems] WHERE [RunId] = @id", ("@id", run2)));
    }

    [Fact]
    public async Task Tenant_export_includes_the_tables_and_tenant_delete_removes_them()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid jobA = await AddJobAsync(a.Id);
        Guid runA = await AddRunAsync(a.Id, jobA, "Completed", DateTimeOffset.UtcNow);
        await AddItemAsync(a.Id, runA);
        Guid jobB = await AddJobAsync(b.Id);
        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            TenantExportResult export = await transfer.ExportAsync(a.Id, directory, CancellationToken.None);

            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "BulkDeleteJobs", Rows: 1 });
            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "BulkDeleteRuns", Rows: 1 });
            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "BulkDeleteRunItems", Rows: 1 });
            string jobs = await File.ReadAllTextAsync(Path.Combine(directory, "crm.BulkDeleteJobs.json"));
            Assert.Contains(jobA.ToString(), jobs, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(jobB.ToString(), jobs, StringComparison.OrdinalIgnoreCase);
            _ = JsonDocument.Parse(jobs);

            TenantDeleteResult deleted = await transfer.DeleteAsync(a.Id, CancellationToken.None);

            Assert.Contains(deleted.Tables, t => t is { Schema: "crm", Table: "BulkDeleteRunItems" });
            Assert.Contains(deleted.Tables, t => t is { Schema: "crm", Table: "BulkDeleteRuns" });
            Assert.Contains(deleted.Tables, t => t is { Schema: "crm", Table: "BulkDeleteJobs" });
            Assert.Equal(0, await CountAsync(a.Id, "BulkDeleteRuns", runA));
            Assert.Equal(0, await factory.ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [crm].[BulkDeleteRunItems]"));
            Assert.Equal(0, await CountAsync(a.Id, "BulkDeleteJobs", jobA));
            Assert.Equal(1, await CountAsync(b.Id, "BulkDeleteJobs", jobB));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private async Task<Guid> AddJobAsync(Guid tenantId)
    {
        Guid id = Guid.NewGuid();
        await InsertJobAsync(tenantId, tenantId, id);
        return id;
    }

    private Task<int> InsertJobAsync(Guid sessionTenantId, Guid rowTenantId, Guid id) => factory.ScalarAsync<int>(
        sessionTenantId,
        """
        INSERT INTO [crm].[BulkDeleteJobs] ([Id],[Name],[EntityType],[Criteria],[Mode],[Recurrence],[Status],[OwnerUserId],[OwnerMembershipId],[MaxPerRun],[ConfirmedCount],[CriteriaHash],[NotifyOwner],[TotalDeleted],[TotalSkipped],[TotalFailed],[TenantId],[CreatedAt],[UpdatedAt],[Version])
        VALUES (@id, N'Test', 'activity', N'status=done;', 'Now', 'None', 'Draft', NEWID(), NEWID(), 1000, 0, REPLICATE('a', 64), 1, 0, 0, 0, @t, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1);
        SELECT 1;
        """,
        ("@id", id), ("@t", rowTenantId));

    private async Task<Guid> AddRunAsync(Guid tenantId, Guid jobId, string status, DateTimeOffset slot)
    {
        Guid id = Guid.NewGuid();
        await factory.ScalarAsync<int>(
            tenantId,
            """
            INSERT INTO [crm].[BulkDeleteRuns] ([Id],[JobId],[Slot],[Status],[StartedAt],[LastHeartbeatAt],[Matched],[Deleted],[Skipped],[Failed],[Remaining],[Mode],[TenantId],[CreatedAt],[UpdatedAt],[Version])
            VALUES (@id, @job, @slot, @status, @slot, @slot, 0, 0, 0, 0, 0, 'Job', @t, @slot, @slot, 1);
            SELECT 1;
            """,
            ("@id", id), ("@job", jobId), ("@slot", slot), ("@status", status), ("@t", tenantId));
        return id;
    }

    private Task<int> AddItemAsync(Guid tenantId, Guid runId) => factory.ScalarAsync<int>(
        tenantId,
        """
        INSERT INTO [crm].[BulkDeleteRunItems] ([Id],[RunId],[RecordId],[Outcome],[TenantId],[CreatedAt],[UpdatedAt],[Version])
        VALUES (NEWID(), @run, NEWID(), 'Deleted', @t, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1);
        SELECT 1;
        """,
        ("@run", runId), ("@t", tenantId));

    private Task<int> CountAsync(Guid tenantId, string table, Guid id)
        => factory.ScalarAsync<int>(tenantId, $"SELECT COUNT(*) FROM [crm].[{table}] WHERE [Id] = @id", ("@id", id));
}
