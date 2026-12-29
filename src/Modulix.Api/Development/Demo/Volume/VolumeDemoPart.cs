using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Api.Development.Demo.Volume;

/// <summary>
/// Hacim verisi (yalnızca Şeker Lojistik): öteki bölümler gerçek uçlardan gerçekçi veriyi yazdıktan sonra firmanın her
/// tablosunu en az <see cref="Target"/> satıra tamamlar. Yüzlerce tabloyu uçlardan doldurmak mümkün olmadığı için bu bölüm
/// kayıt boru hattını kullanmaz: var olan satırları veritabanı kataloğuna (benzersiz dizin, yabancı anahtar) bakarak çoğaltır
/// (<see cref="VolumeCloner"/>) ve doğrudan yazar. Bu yüzden kopyaların denetim kaydı ve olayı yoktur; yalnızca liste, sayfalama,
/// arama ve rapor ekranlarını dolu veriyle denemek içindir. Firma başına tek satırlı ya da kod anahtarlı tablolar
/// (<see cref="VolumeRules.Fixed"/>) çoğaltılmaz. Yeniden çalıştırmak güvenlidir: yalnızca eksik kalan tablolar tamamlanır.
/// </summary>
public sealed class VolumeDemoPart : IDemoSeedPart
{
    /// <summary>Tablo başına hedef satır sayısı.</summary>
    public const int Target = 50;

    public const string TenantSlug = "seker";

    public string Name => $"Hacim (her tablo en az {Target} satır)";

    public string? ModuleKey => null;

    public int Order => 99;

    /// <summary>Yalnızca Şeker Lojistik'te çalışır; <c>seed --Seed:Volume=false</c> bölümü atlar (yalnızca uçlardan yazılan veri kalır).</summary>
    public bool AppliesTo(DemoSeedContext context) =>
        context.Tenant.Slug == TenantSlug && context.Services.GetRequiredService<IConfiguration>().GetValue("Seed:Volume", true);

    // Tamamlanmış tablo yeniden çoğaltılmaz; bölüm her çalıştırmada yalnızca eksikleri kapatır.
    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) => Task.FromResult(false);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        using IServiceScope scope = context.Services.CreateScope();

        // Firma tabloları satır düzeyinde korunur: bağlantı firmanın bağlamıyla açılmalıdır.
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = new TenantContext(context.Tenant.Id, Guid.Empty, Guid.Empty);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.Database.OpenConnectionAsync(cancellationToken);
        DbConnection connection = db.Database.GetDbConnection();

        Dictionary<string, string> filters = new(StringComparer.OrdinalIgnoreCase);
        foreach (IEntityType entity in db.Model.GetEntityTypes())
        {
            foreach (IIndex index in entity.GetIndexes().Where(i => i.IsUnique && i.GetFilter() is not null))
            {
                filters[$"{entity.GetSchema() ?? "dbo"}.{entity.GetTableName()}/{index.GetDatabaseName()}"] = index.GetFilter()!;
            }
        }

        Dictionary<string, VolumeTable> tables = await VolumeSchema.LoadAsync(connection, filters, cancellationToken);
        List<(Guid Membership, Guid User)> members = [];
        await VolumeSchema.ReadAsync(connection, $"SELECT Id, UserId FROM platform.Memberships WHERE TenantId = '{context.Tenant.Id}' ORDER BY CreatedAt, Id",
            reader => members.Add((reader.GetGuid(0), reader.GetGuid(1))), cancellationToken);

        VolumeCloner cloner = new(tables, context.Tenant.Id, [.. members.Select(m => m.User)], [.. members.Select(m => m.Membership)]);
        VolumeWriter writer = new(connection, context.Tenant.Id, Console.WriteLine);
        foreach (VolumeTable table in tables.Values.OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            await LoadRowsAsync(connection, table, context.Tenant.Id, cloner, writer, cancellationToken);
        }

        FindOwners(tables);
        List<VolumeTable> order = Sort(tables);
        cloner.Index();
        foreach (VolumeTable table in order)
        {
            if (!VolumeRules.Fixed.Contains(table.FullName) && table.Count < Target)
            {
                cloner.TopUp(table, Target);
            }
        }

        await writer.WriteAsync(order, cancellationToken);
        Report(order, writer, cloner);
    }

    /// <summary>Firma tablosunun satırlarını, öteki tabloların yalnızca kimliklerini okur (kimlik "var olan kayıt" tanımı içindir).</summary>
    private static async Task LoadRowsAsync(DbConnection connection, VolumeTable table, Guid tenantId, VolumeCloner cloner, VolumeWriter writer, CancellationToken ct)
    {
        if (table.IdColumn < 0)
        {
            return;
        }

        string id = table.Columns[table.IdColumn].Name;
        List<Guid> ids = [];
        if (!table.IsTenant || VolumeRules.Fixed.Contains(table.FullName))
        {
            string filter = table.IsTenant ? $" WHERE TenantId = '{tenantId}'" : string.Empty;
            await VolumeSchema.ReadAsync(connection, $"SELECT [{id}] FROM {table.Sql}{filter}", reader => ids.Add(reader.GetGuid(0)), ct);
            if (table.IsTenant)
            {
                // Sabit tablonun satır sayısı rapor için tutulur; satırların kendisi gerekmez.
                table.Rows.AddRange(ids.Select(_ => Array.Empty<object?>()));
            }
        }
        else
        {
            string columns = string.Join(", ", table.Columns.Select(c => $"[{c.Name}]"));
            string order = table.Index.ContainsKey("CreatedAt") ? "[CreatedAt], " : string.Empty;
            await VolumeSchema.ReadAsync(connection, $"SELECT {columns} FROM {table.Sql} WHERE TenantId = '{tenantId}' ORDER BY {order}[{id}]", reader =>
            {
                object?[] row = new object?[reader.FieldCount];
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }

                table.Rows.Add(row);
                ids.Add((Guid)row[table.IdColumn]!);
            }, ct);
        }

        table.Ids.AddRange(ids);
        cloner.Register(ids);
        writer.MarkPersisted(ids);
    }

    /// <summary>
    /// Sahiplik: alt tablonun üst tabloya zorunlu bağı, silme basamaklıysa, alt tablo adı üst tablonun tekil adıyla başlıyorsa
    /// (QuoteLines → Quotes) ya da bağ bir benzersiz dizinin ilk sütunuysa (TripId + Sequence) "sahibinin parçası" sayılır.
    /// </summary>
    private static void FindOwners(Dictionary<string, VolumeTable> tables)
    {
        foreach (VolumeTable child in tables.Values.Where(t => t.IsTenant && t.IdColumn >= 0 && !VolumeRules.Fixed.Contains(t.FullName)))
        {
            foreach (VolumeForeignKey key in child.ForeignKeys)
            {
                VolumeTable parent = key.Principal;
                if (!parent.IsTenant || parent == child || VolumeRules.Fixed.Contains(parent.FullName))
                {
                    continue;
                }

                string column = child.Columns[key.Column].Name;
                bool listed = VolumeRules.Owners.Contains($"{child.FullName}.{column}");
                bool excluded = VolumeRules.NotOwners.Contains($"{child.FullName}.{column}");
                bool prefix = child.Name.StartsWith(Singular(parent.Name), StringComparison.Ordinal) && child.Schema == parent.Schema;
                bool leading = child.Uniques.Any(u => u.Columns.Length > 1 && u.Columns[0] == key.Column && u.Columns.Skip(1).Any(c => !child.Columns[c].IsGuid));
                if (!excluded && !child.Columns[key.Column].Nullable && (listed || key.Cascade || prefix || leading))
                {
                    parent.Owned.Add((child, key.Column));
                }
            }
        }
    }

    private static string Singular(string name) =>
        name.EndsWith("ies", StringComparison.Ordinal) ? name[..^3] + "y" : name.EndsWith('s') ? name[..^1] : name;

    /// <summary>Tabloları zorunlu yabancı anahtara göre sıralar (üst tablo önce); döngü kalırsa ada göre eklenir.</summary>
    private static List<VolumeTable> Sort(Dictionary<string, VolumeTable> tables)
    {
        List<VolumeTable> pending = [.. tables.Values.Where(t => t.IsTenant && t.IdColumn >= 0).OrderBy(t => t.FullName, StringComparer.Ordinal)];
        List<VolumeTable> order = [];
        HashSet<VolumeTable> done = [];
        while (pending.Count > 0)
        {
            // Önce bütün üst tabloları yazılmış olanlar; döngüde yalnızca zorunlu bağlara bakılır (boş bırakılabilen bağ sonradan güncellenir).
            List<VolumeTable> ready = [.. pending.Where(t => Ready(t, done, requiredOnly: false))];
            if (ready.Count == 0)
            {
                ready = [.. pending.Where(t => Ready(t, done, requiredOnly: true)).Take(1)];
            }

            if (ready.Count == 0)
            {
                ready = [pending[0]];
            }

            foreach (VolumeTable table in ready)
            {
                order.Add(table);
                done.Add(table);
                pending.Remove(table);
            }
        }

        return order;
    }

    private static bool Ready(VolumeTable table, HashSet<VolumeTable> done, bool requiredOnly) =>
        table.ForeignKeys.All(f =>
            f.Principal == table || !f.Principal.IsTenant || f.Principal.IdColumn < 0 || done.Contains(f.Principal)
            || (requiredOnly && table.Columns[f.Column].Nullable));

    private static void Report(List<VolumeTable> order, VolumeWriter writer, VolumeCloner cloner)
    {
        Console.WriteLine($"    {writer.Written} satır eklendi{(writer.Skipped > 0 ? $", {writer.Skipped} satır yazılamadı" : string.Empty)}.");
        List<VolumeTable> low = [.. order.Where(t => t.Count < Target).OrderBy(t => t.FullName, StringComparer.Ordinal)];
        Console.WriteLine($"    {order.Count - low.Count} tablo {Target} satır ve üstünde, {low.Count} tablo altında:");
        foreach (VolumeTable table in low)
        {
            string reason = VolumeRules.Fixed.Contains(table.FullName) ? "sabit: firma başına tek satır, kod anahtarı ya da günlük"
                : table.Count == 0 ? "kalıp satır yok"
                : $"benzersizlik: {cloner.Blocked.GetValueOrDefault(table, "?")}";
            Console.WriteLine($"      {table.FullName}: {table.Count} ({reason})");
        }
    }
}
