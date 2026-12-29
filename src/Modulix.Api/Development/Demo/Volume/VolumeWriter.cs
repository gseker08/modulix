using System.Data.Common;
using System.Text;

namespace Modulix.Api.Development.Demo.Volume;

/// <summary>
/// Üretilen satırları tablo sırasıyla (üst kayıt önce) yazar. Henüz yazılmamış bir satıra giden boş bırakılabilir başvuru önce
/// boş yazılır, bütün tablolar bitince güncellenir. Toplu yazma hata verirse tablo satır satır yazılır; yazılamayan satır ve ona
/// zorunlu bağlı satırlar atlanır ve günlüğe düşer (seed yarıda kalmaz).
/// </summary>
internal sealed class VolumeWriter(DbConnection connection, Guid tenantId, Action<string> log)
{
    private readonly HashSet<Guid> persisted = [];
    private readonly HashSet<Guid> skipped = [];
    private readonly List<(VolumeTable Table, Guid Id, int Column, Guid Value)> deferred = [];

    public int Written { get; private set; }

    public int Skipped => skipped.Count;

    public void MarkPersisted(IEnumerable<Guid> ids) => persisted.UnionWith(ids);

    public async Task WriteAsync(IReadOnlyList<VolumeTable> order, CancellationToken ct)
    {
        HashSet<Guid> pending = [];
        foreach (VolumeTable table in order)
        {
            foreach (object?[] row in table.Added)
            {
                pending.Add((Guid)row[table.IdColumn]!);
            }
        }

        foreach (VolumeTable table in order.Where(t => t.Added.Count > 0))
        {
            List<object?[]> rows = [];
            foreach (object?[] source in SelfOrdered(table))
            {
                object?[] row = (object?[])source.Clone();
                Guid id = (Guid)row[table.IdColumn]!;
                bool drop = false;
                foreach (VolumeForeignKey key in table.ForeignKeys)
                {
                    if (row[key.Column] is not Guid value)
                    {
                        continue;
                    }

                    bool nullable = table.Columns[key.Column].Nullable;
                    if (skipped.Contains(value))
                    {
                        drop |= !nullable;
                        row[key.Column] = null;
                    }
                    else if (!persisted.Contains(value) && pending.Contains(value) && nullable && key.Principal != table)
                    {
                        // Üst kayıt sonraki bir tabloda (ya da aynı tabloda sonraki bir toplu yazmada) yazılacak.
                        deferred.Add((table, id, key.Column, value));
                        row[key.Column] = null;
                    }
                }

                if (drop)
                {
                    skipped.Add(id);
                }
                else
                {
                    rows.Add(row);
                }
            }

            await InsertAsync(table, rows, ct);
        }

        foreach ((VolumeTable table, Guid id, int column, Guid value) in deferred)
        {
            if (!persisted.Contains(id) || !persisted.Contains(value))
            {
                continue;
            }

            await using DbCommand command = connection.CreateCommand();
            command.CommandText = $"UPDATE {table.Sql} SET [{table.Columns[column].Name}] = @v WHERE [{table.Columns[table.IdColumn].Name}] = @id"
                + (table.IsTenant ? $" AND [{table.Columns[table.TenantColumn].Name}] = @tenant" : string.Empty);
            Add(command, "@v", value);
            if (table.IsTenant)
            {
                Add(command, "@tenant", tenantId);
            }

            Add(command, "@id", id);
            try
            {
                await command.ExecuteNonQueryAsync(ct);
            }
            catch (DbException error)
            {
                log($"    {table.FullName}: ertelenen bağ yazılamadı ({First(error.Message)})");
            }
        }
    }

    /// <summary>Kendine başvuran tabloda (üst departman, üst kategori) üst satırı alt satırdan önce sıralar.</summary>
    private List<object?[]> SelfOrdered(VolumeTable table)
    {
        int[] self = [.. table.ForeignKeys.Where(f => f.Principal == table).Select(f => f.Column)];
        if (self.Length == 0)
        {
            return table.Added;
        }

        List<object?[]> ordered = [];
        List<object?[]> waiting = [.. table.Added];
        HashSet<Guid> placed = [];
        while (waiting.Count > 0)
        {
            List<object?[]> ready = [.. waiting.Where(r => self.All(c => r[c] is not Guid parent || persisted.Contains(parent) || placed.Contains(parent)))];
            if (ready.Count == 0)
            {
                ready = [waiting[0]];
            }

            foreach (object?[] row in ready)
            {
                ordered.Add(row);
                placed.Add((Guid)row[table.IdColumn]!);
                waiting.Remove(row);
            }
        }

        return ordered;
    }

    private async Task InsertAsync(VolumeTable table, List<object?[]> rows, CancellationToken ct)
    {
        VolumeColumn[] columns = [.. table.Columns.Where(c => c.Writable)];
        // Kendine başvuran tabloda üst satır alt satırdan önce yazılmış olmalı: satırlar tek tek yazılır.
        int size = table.ForeignKeys.Any(f => f.Principal == table) ? 1 : Math.Clamp(2000 / columns.Length, 1, 100);
        int failures = 0;
        for (int start = 0; start < rows.Count; start += size)
        {
            List<object?[]> batch = rows.GetRange(start, Math.Min(size, rows.Count - start));
            try
            {
                await ExecuteAsync(table, columns, batch, ct);
                Mark(table, batch);
            }
            catch (DbException)
            {
                foreach (object?[] row in batch)
                {
                    try
                    {
                        await ExecuteAsync(table, columns, [row], ct);
                        Mark(table, [row]);
                    }
                    catch (DbException error)
                    {
                        skipped.Add((Guid)row[table.IdColumn]!);
                        if (failures++ < 2)
                        {
                            log($"    {table.FullName}: satır yazılamadı ({First(error.Message)})");
                        }
                    }
                }
            }
        }

        if (failures > 2)
        {
            log($"    {table.FullName}: toplam {failures} satır yazılamadı.");
        }
    }

    private void Mark(VolumeTable table, List<object?[]> rows)
    {
        Written += rows.Count;
        foreach (object?[] row in rows)
        {
            persisted.Add((Guid)row[table.IdColumn]!);
        }
    }

    private async Task ExecuteAsync(VolumeTable table, VolumeColumn[] columns, List<object?[]> rows, CancellationToken ct)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandTimeout = 120;
        StringBuilder sql = new($"INSERT INTO {table.Sql} ({string.Join(", ", columns.Select(c => $"[{c.Name}]"))}) VALUES ");
        int parameter = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            sql.Append(r == 0 ? "(" : ", (");
            for (int c = 0; c < columns.Length; c++)
            {
                object? value = rows[r][columns[c].Ordinal];
                if (c > 0)
                {
                    sql.Append(", ");
                }

                if (value is null)
                {
                    sql.Append("NULL");
                }
                else
                {
                    string name = $"@p{parameter++}";
                    sql.Append(name);
                    Add(command, name, value);
                }
            }

            sql.Append(')');
        }

        command.CommandText = sql.ToString();
        await command.ExecuteNonQueryAsync(ct);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string First(string message) => message.Split('\n')[0].Trim();
}
