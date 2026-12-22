using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Tenancy;

namespace Modulix.IntegrationTests;

/// <summary>
/// Sistem işleri veri katmanı: core.JobRuns ve core.JobStates RLS ile izoledir, (TenantId, JobKey) tekildir, tenant-export kapsar ve
/// tenant-delete siler. Tablolar kayıt boru hattına girmediği için satırlar SQL ile kurulur.
/// </summary>
public class SystemJobsDataTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task Tables_are_isolated_by_row_level_security()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid run = await AddRunAsync(a.Id, a.Id, "x.job");
        Guid state = await AddStateAsync(a.Id, a.Id, "x.job");

        Assert.Equal(1, await CountAsync(a.Id, "JobRuns", run));
        Assert.Equal(1, await CountAsync(a.Id, "JobStates", state));
        Assert.Equal(0, await CountAsync(b.Id, "JobRuns", run));
        Assert.Equal(0, await CountAsync(b.Id, "JobStates", state));

        // B tenant'ı A'nın kimliğiyle satır ekleyemez (RLS ekleme engeli).
        await Assert.ThrowsAsync<SqlException>(() => AddRunAsync(b.Id, a.Id, "x.job"));
        await Assert.ThrowsAsync<SqlException>(() => AddStateAsync(b.Id, a.Id, "y.job"));
    }

    [Fact]
    public async Task Job_key_is_unique_per_tenant_in_job_states()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();

        await AddStateAsync(a.Id, a.Id, "x.job");
        await Assert.ThrowsAsync<SqlException>(() => AddStateAsync(a.Id, a.Id, "x.job"));
        await AddStateAsync(a.Id, a.Id, "y.job");
        await AddStateAsync(b.Id, b.Id, "x.job"); // başka tenant aynı anahtarı kullanabilir
    }

    [Fact]
    public async Task Tenant_export_includes_the_tables_and_tenant_delete_removes_them()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        Guid runA = await AddRunAsync(a.Id, a.Id, "x.job");
        await AddStateAsync(a.Id, a.Id, "x.job");
        Guid runB = await AddRunAsync(b.Id, b.Id, "x.job");
        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            TenantExportResult export = await transfer.ExportAsync(a.Id, directory, CancellationToken.None);

            Assert.Contains(export.Tables, t => t is { Schema: "core", Table: "JobRuns", Rows: 1 });
            Assert.Contains(export.Tables, t => t is { Schema: "core", Table: "JobStates", Rows: 1 });
            string runs = await File.ReadAllTextAsync(Path.Combine(directory, "core.JobRuns.json"));
            Assert.Contains(runA.ToString(), runs, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(runB.ToString(), runs, StringComparison.OrdinalIgnoreCase);
            _ = JsonDocument.Parse(runs);

            TenantDeleteResult deleted = await transfer.DeleteAsync(a.Id, CancellationToken.None);

            Assert.Contains(deleted.Tables, t => t is { Schema: "core", Table: "JobRuns" });
            Assert.Contains(deleted.Tables, t => t is { Schema: "core", Table: "JobStates" });
            Assert.Equal(0, await factory.ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [core].[JobRuns]"));
            Assert.Equal(0, await factory.ScalarAsync<int>(a.Id, "SELECT COUNT(*) FROM [core].[JobStates]"));
            Assert.Equal(1, await CountAsync(b.Id, "JobRuns", runB));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private async Task<Guid> AddRunAsync(Guid sessionTenantId, Guid rowTenantId, string jobKey)
    {
        Guid id = Guid.NewGuid();
        await factory.ScalarAsync<int>(
            sessionTenantId,
            """
            INSERT INTO [core].[JobRuns] ([Id],[TenantId],[JobKey],[StartedAt],[DurationMs],[Status],[Trigger])
            VALUES (@id, @t, @key, SYSDATETIMEOFFSET(), 5, 'Completed', 'Scheduled');
            SELECT 1;
            """,
            ("@id", id), ("@t", rowTenantId), ("@key", jobKey));
        return id;
    }

    private async Task<Guid> AddStateAsync(Guid sessionTenantId, Guid rowTenantId, string jobKey)
    {
        Guid id = Guid.NewGuid();
        await factory.ScalarAsync<int>(
            sessionTenantId,
            """
            INSERT INTO [core].[JobStates] ([Id],[TenantId],[JobKey],[IsPaused])
            VALUES (@id, @t, @key, 0);
            SELECT 1;
            """,
            ("@id", id), ("@t", rowTenantId), ("@key", jobKey));
        return id;
    }

    private Task<int> CountAsync(Guid tenantId, string table, Guid id)
        => factory.ScalarAsync<int>(tenantId, $"SELECT COUNT(*) FROM [core].[{table}] WHERE [Id] = @id", ("@id", id));
}
