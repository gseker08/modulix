using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Sanctions;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Sanctions;
using Modulix.Infrastructure.Tenancy;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0020 Dilim 3: bir tenant'ın bütün verisi TenantId ile eksiksiz dışa aktarılır ve silinir; diğer tenant'lar
/// etkilenmez, kullanıcı hesapları kalır.
/// </summary>
public class TenantDataTransferTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task Export_writes_only_the_tenants_rows_as_json_files_with_a_manifest()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(a);
        var companyA = await factory.CreateCompanyAsync(a.Id, $"A Şirketi {Guid.NewGuid():N}");
        var companyB = await factory.CreateCompanyAsync(b.Id, $"B Şirketi {Guid.NewGuid():N}");
        var directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using var scope = factory.Services.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>().ExportAsync(a.Id, directory, CancellationToken.None);

            Assert.Equal(a.Slug, result.Slug);
            Assert.Contains(result.Tables, t => t is { Schema: "core", Table: "Companies", Rows: 2 });
            Assert.Contains(result.Tables, t => t is { Schema: "platform", Table: "Memberships", Rows: 1 });
            Assert.Contains(result.Tables, t => t.Schema == "crm"); // modül tabloları kataloğdan bulunur

            var companies = await File.ReadAllTextAsync(Path.Combine(directory, "core.Companies.json"));
            Assert.Contains(companyA.Name, companies);
            Assert.DoesNotContain(companyB.Name, companies);

            var memberships = await File.ReadAllTextAsync(Path.Combine(directory, "platform.Memberships.json"));
            Assert.Contains(user.Id.ToString(), memberships);

            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "manifest.json")));
            Assert.Equal(a.Id.ToString(), manifest.RootElement.GetProperty("tenantId").GetString());
            Assert.Equal(result.Tables.Count, manifest.RootElement.GetProperty("tables").GetArrayLength());

            using var tenant = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "tenant.json")));
            Assert.Equal(a.Slug, tenant.RootElement.GetProperty("slug").GetString());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Delete_removes_every_row_of_the_tenant_but_keeps_other_tenants_and_user_accounts()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(a, b);
        await factory.MakeAdministratorAsync(a.Id, user); // rol ataması: üyeliğe yabancı anahtarla bağlı satır
        var companyA = await factory.CreateCompanyAsync(a.Id, "Silinecek");
        var companyB = await factory.CreateCompanyAsync(b.Id, "Kalacak");

        using var scope = factory.Services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>().DeleteAsync(a.Id, CancellationToken.None);

        Assert.True(result.TotalRows >= 4, "şirket, üyelik, rol ve tenant satırları silinmeli");
        Assert.Contains(result.Tables, t => t is { Schema: "platform", Table: "Tenants", Rows: 1 });

        const string companies = "SELECT COUNT(*) FROM [core].[Companies] WHERE [TenantId] = @t AND [Id] = @id";
        Assert.Equal(0, await factory.ScalarAsync<int>(a.Id, companies, ("@t", a.Id), ("@id", companyA.Id)));
        Assert.Equal(1, await factory.ScalarAsync<int>(b.Id, companies, ("@t", b.Id), ("@id", companyB.Id)));
        Assert.Equal(0, await factory.ScalarAsync<int>(null, "SELECT COUNT(*) FROM [platform].[Tenants] WHERE [Id] = @t", ("@t", a.Id)));
        Assert.Equal(0, await factory.ScalarAsync<int>(null, "SELECT COUNT(*) FROM [platform].[Memberships] WHERE [TenantId] = @t", ("@t", a.Id)));
        Assert.Equal(1, await factory.ScalarAsync<int>(null, "SELECT COUNT(*) FROM [platform].[Memberships] WHERE [TenantId] = @t", ("@t", b.Id)));
        Assert.Equal(1, await factory.ScalarAsync<int>(null, "SELECT COUNT(*) FROM [platform].[Users] WHERE [Id] = @u", ("@u", user.Id)));
    }

    [Fact]
    public async Task Sanctions_screening_rows_are_exported_and_deleted_with_the_tenant()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        await SeedSanctionsAsync(a.Id, "Zorvan A Kaydı");
        await SeedSanctionsAsync(b.Id, "Zorvan B Kaydı");
        string[] tables = ["SanctionsScreeningStates", "SanctionsMatches", "SanctionsDecisions"];
        var directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using var scope = factory.Services.CreateScope();
            var transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            var exported = await transfer.ExportAsync(a.Id, directory, CancellationToken.None);
            foreach (var table in tables)
            {
                Assert.Contains(exported.Tables, t => t.Schema == "core" && t.Table == table && t.Rows == 1);
            }

            var matches = await File.ReadAllTextAsync(Path.Combine(directory, "core.SanctionsMatches.json"));
            Assert.Contains("ofac", matches);
            Assert.DoesNotContain(b.Id.ToString(), matches, StringComparison.OrdinalIgnoreCase);

            await transfer.DeleteAsync(a.Id, CancellationToken.None);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        foreach (var table in tables)
        {
            var count = $"SELECT COUNT(*) FROM [core].[{table}] WHERE [TenantId] = @t";
            Assert.Equal(0, await factory.ScalarAsync<int>(a.Id, count, ("@t", a.Id)));
            Assert.Equal(1, await factory.ScalarAsync<int>(b.Id, count, ("@t", b.Id)));
        }
    }

    private async Task SeedSanctionsAsync(Guid tenantId, string name)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var now = DateTimeOffset.UtcNow;
        var partyId = Guid.NewGuid();
        var matchId = Guid.NewGuid();
        db.Set<SanctionsScreeningState>().Add(new SanctionsScreeningState
        {
            Id = Guid.NewGuid(), TenantId = tenantId, PartyId = partyId, ScreenedName = name, ListStamp = "v1:test", ScreenedAt = now,
        });
        db.Set<SanctionsMatch>().Add(new SanctionsMatch
        {
            Id = matchId, TenantId = tenantId, PartyId = partyId, Source = "ofac", EntryKey = "1", EntryName = name, SubjectName = name,
            SubjectFingerprint = new string('0', 64), EntryFingerprint = new string('0', 64), EntrySnapshotJson = "{}",
            Status = SanctionsMatchState.Confirmed, ListVersionId = Guid.NewGuid(), DetectedAt = now, UpdatedAt = now, Version = 1,
        });
        db.Set<SanctionsDecision>().Add(new SanctionsDecision
        {
            Id = Guid.NewGuid(), TenantId = tenantId, MatchId = matchId, Decision = SanctionsMatchState.Confirmed, Reason = "Test",
            DecidedByUserId = Guid.NewGuid(), DecidedAt = now, ListVersionId = Guid.NewGuid(), EntrySnapshotJson = "{}",
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Unknown_tenant_is_rejected()
    {
        using var scope = factory.Services.CreateScope();
        var transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => transfer.DeleteAsync(Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => transfer.ExportAsync(Guid.NewGuid(), Path.GetTempPath(), CancellationToken.None));
    }
}
