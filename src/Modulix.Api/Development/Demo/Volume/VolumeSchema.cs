using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Modulix.Api.Development.Demo.Volume;

/// <summary>Tablonun bir sütunu (katalogdan). <see cref="MaxLength"/> karakter sayısıdır; -1 sınırsız, 0 metin değil.</summary>
internal sealed record VolumeColumn(string Name, string Type, int MaxLength, bool Nullable, bool Writable, int Ordinal)
{
    public bool IsGuid => Type == "uniqueidentifier";

    public bool IsText => Type is "nvarchar" or "varchar" or "nchar" or "char";

    public bool IsNumber => Type is "int" or "bigint" or "tinyint" or "smallint" or "decimal";

    public bool IsDate => Type is "date" or "datetimeoffset" or "datetime2";
}

/// <summary>Tek sütunlu yabancı anahtar (bileşik anahtarlardaki TenantId çifti atılmıştır).</summary>
internal sealed record VolumeForeignKey(int Column, VolumeTable Principal, bool Cascade);

/// <summary>Benzersiz dizin ya da birincil anahtar; süzgeçli dizinde <see cref="Applies"/> satırın dizine girip girmediğini söyler.</summary>
internal sealed partial class VolumeUnique
{
    private readonly List<Func<object?[], bool>>? terms;
    private readonly int[] columns;

    public VolumeUnique(int[] columns, string? filter, VolumeTable table)
    {
        this.columns = columns;
        terms = Parse(filter, table);
    }

    public int[] Columns => columns;

    public HashSet<string> Seen { get; } = new(StringComparer.Ordinal);

    /// <summary>Süzgeçte geçen sütunlar (kaçış denemeleri için).</summary>
    public List<(int Column, string Term)> FilterColumns { get; } = [];

    public bool Applies(object?[] row) => terms is null || terms.All(t => t(row));

    public string KeyOf(object?[] row) => string.Join('\u001f', columns.Select(c => Normalize(row[c])));

    private static string Normalize(object? value) => value switch
    {
        null or DBNull => "\u2205",
        string text => text.Trim().ToUpperInvariant(),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>
    /// SQL Server'ın saklı süzgeç metnini (ör. <c>([Status]='Active' AND [LeadId] IS NOT NULL)</c>) basit terimlere ayırır.
    /// Çözülemeyen terim "her zaman doğru" sayılır: dizin gereğinden sıkı uygulanır, veri bozulmaz.
    /// </summary>
    private List<Func<object?[], bool>>? Parse(string? text, VolumeTable owner)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string body = text.Trim();
        while (body.StartsWith('(') && body.EndsWith(')') && Balanced(body[1..^1]))
        {
            body = body[1..^1].Trim();
        }

        List<Func<object?[], bool>> result = [];
        foreach (string raw in body.Split(" AND ", StringSplitOptions.TrimEntries))
        {
            string term = raw.Trim();
            Match isNull = NullTerm().Match(term);
            if (isNull.Success && owner.Index.TryGetValue(isNull.Groups[1].Value, out int nullColumn))
            {
                bool not = isNull.Groups[2].Success;
                result.Add(row => (row[nullColumn] is null) != not);
                FilterColumns.Add((nullColumn, not ? "notnull" : "null"));
                continue;
            }

            Match compare = CompareTerm().Match(term);
            if (compare.Success && owner.Index.TryGetValue(compare.Groups[1].Value, out int compareColumn))
            {
                bool equal = compare.Groups[2].Value == "=";
                string literal = Unquote(compare.Groups[3].Value);
                result.Add(row => Same(row[compareColumn], literal) == equal);
                FilterColumns.Add((compareColumn, equal ? "eq" : "ne"));
                continue;
            }

            Match list = InTerm().Match(term);
            if (list.Success && owner.Index.TryGetValue(list.Groups[1].Value, out int listColumn))
            {
                string[] literals = [.. list.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries).Select(Unquote)];
                result.Add(row => literals.Any(l => Same(row[listColumn], l)));
                FilterColumns.Add((listColumn, "in"));
            }
        }

        return result;
    }

    private static bool Balanced(string text)
    {
        int depth = 0;
        foreach (char c in text)
        {
            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            if (depth < 0)
            {
                return false;
            }
        }

        return depth == 0;
    }

    private static string Unquote(string literal)
    {
        string value = literal.Trim().Trim('(', ')');
        if (value.StartsWith('N'))
        {
            value = value[1..];
        }

        return value.Trim('\'');
    }

    private static bool Same(object? value, string literal) => value switch
    {
        null or DBNull => false,
        bool flag => flag == (literal == "1"),
        string text => string.Equals(text.Trim(), literal, StringComparison.OrdinalIgnoreCase),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture) == literal,
        _ => false,
    };

    [GeneratedRegex(@"^\[(\w+)\] IS (NOT )?NULL$")]
    private static partial Regex NullTerm();

    [GeneratedRegex(@"^\[(\w+)\]\s*(=|<>)\s*(\(?N?'[^']*'\)?|\(?-?\d+\)?)$")]
    private static partial Regex CompareTerm();

    [GeneratedRegex(@"^\[(\w+)\] IN \((.*)\)$")]
    private static partial Regex InTerm();
}

/// <summary>Bir tablonun kataloğu ve (firma tablosuysa) firmanın satırları.</summary>
internal sealed class VolumeTable(string schema, string name)
{
    public string Schema => schema;

    public string Name => name;

    public string FullName { get; } = $"{schema}.{name}";

    public string Sql { get; } = $"[{schema}].[{name}]";

    public List<VolumeColumn> Columns { get; } = [];

    public Dictionary<string, int> Index { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int TenantColumn { get; set; } = -1;

    /// <summary>Tek sütunlu uniqueidentifier birincil anahtarın sütunu; yoksa -1.</summary>
    public int IdColumn { get; set; } = -1;

    public List<VolumeUnique> Uniques { get; } = [];

    public List<VolumeForeignKey> ForeignKeys { get; } = [];

    /// <summary>Bu tablonun sahibi olduğu alt tablolar: sahibi çoğaltılınca satırları da çoğaltılır.</summary>
    public List<(VolumeTable Child, int Column)> Owned { get; } = [];

    /// <summary>Firmanın var olan satırları (çoğaltma kalıpları).</summary>
    public List<object?[]> Rows { get; } = [];

    /// <summary>Var olan satırların kimlikleri (firma dışı tablolarda bütün satırlar).</summary>
    public List<Guid> Ids { get; } = [];

    /// <summary>Bu çalıştırmada eklenecek satırlar.</summary>
    public List<object?[]> Added { get; } = [];

    public int Count => Rows.Count + Added.Count;

    public bool IsTenant => TenantColumn >= 0;

    public VolumeForeignKey? ForeignKeyOf(int column) => ForeignKeys.FirstOrDefault(f => f.Column == column);
}

/// <summary>Veritabanı kataloğunu (sütunlar, benzersiz dizinler, yabancı anahtarlar) ve firmanın satırlarını okur.</summary>
internal static class VolumeSchema
{
    /// <param name="modelFilters">
    /// Uygulama kullanıcısı katalogdaki süzgeç metnini göremez (tanım görme izni yoktur); o durumda süzgeç EF modelinden,
    /// "şema.tablo/dizin adı" anahtarıyla alınır. İkisi de yoksa dizin süzgeçsiz sayılır (gereğinden sıkı, ama güvenli).
    /// </param>
    public static async Task<Dictionary<string, VolumeTable>> LoadAsync(DbConnection connection, IReadOnlyDictionary<string, string> modelFilters, CancellationToken ct)
    {
        Dictionary<string, VolumeTable> tables = new(StringComparer.OrdinalIgnoreCase);

        await ReadAsync(connection, """
            SELECT s.name, t.name, c.name, ty.name,
                   CASE WHEN ty.name IN ('nvarchar', 'nchar') AND c.max_length > 0 THEN c.max_length / 2 ELSE c.max_length END,
                   c.is_nullable,
                   CASE WHEN c.is_computed = 1 OR c.is_identity = 1 OR c.generated_always_type <> 0 OR ty.name = 'timestamp' THEN 0 ELSE 1 END
            FROM sys.tables t
            JOIN sys.schemas s ON s.schema_id = t.schema_id
            JOIN sys.columns c ON c.object_id = t.object_id
            JOIN sys.types ty ON ty.user_type_id = c.user_type_id
            WHERE t.is_ms_shipped = 0
            ORDER BY s.name, t.name, c.column_id;
            """, reader =>
        {
            string key = $"{reader.GetString(0)}.{reader.GetString(1)}";
            if (!tables.TryGetValue(key, out VolumeTable? table))
            {
                tables[key] = table = new VolumeTable(reader.GetString(0), reader.GetString(1));
            }

            string type = reader.GetString(3);
            bool text = type is "nvarchar" or "varchar" or "nchar" or "char";
            VolumeColumn column = new(
                reader.GetString(2), type, text ? Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture) : 0,
                reader.GetBoolean(5), reader.GetInt32(6) == 1, table.Columns.Count);
            table.Index[column.Name] = column.Ordinal;
            table.Columns.Add(column);
            if (column.Name == "TenantId" && column.IsGuid)
            {
                table.TenantColumn = column.Ordinal;
            }
        }, ct);

        // Benzersiz dizinler ve birincil anahtarlar (TenantId sütunu anahtardan atılır: bütün satırlar aynı firmanındır).
        Dictionary<string, (VolumeTable Table, List<int> Columns, string? Filter, bool Primary)> uniques = new(StringComparer.Ordinal);
        await ReadAsync(connection, """
            SELECT s.name, t.name, i.name, c.name, i.filter_definition, i.is_primary_key, i.has_filter
            FROM sys.indexes i
            JOIN sys.tables t ON t.object_id = i.object_id
            JOIN sys.schemas s ON s.schema_id = t.schema_id
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.is_unique = 1 AND t.is_ms_shipped = 0
            ORDER BY s.name, t.name, i.name, ic.key_ordinal;
            """, reader =>
        {
            VolumeTable table = tables[$"{reader.GetString(0)}.{reader.GetString(1)}"];
            string key = $"{table.FullName}/{reader.GetString(2)}";
            if (!uniques.TryGetValue(key, out (VolumeTable Table, List<int> Columns, string? Filter, bool Primary) entry))
            {
                string? filter = !reader.IsDBNull(4) ? reader.GetString(4) : reader.GetBoolean(6) ? modelFilters.GetValueOrDefault(key) : null;
                uniques[key] = entry = (table, [], filter, reader.GetBoolean(5));
            }

            entry.Columns.Add(table.Index[reader.GetString(3)]);
        }, ct);

        foreach ((VolumeTable table, List<int> columns, string? filter, bool primary) in uniques.Values)
        {
            int[] key = [.. columns.Where(c => c != table.TenantColumn)];
            if (primary && columns.Count == 1 && table.Columns[columns[0]].IsGuid)
            {
                table.IdColumn = columns[0];
                continue;
            }

            if (primary && key.Length == 1 && table.Columns[key[0]].IsGuid && table.Columns[key[0]].Name == "Id")
            {
                table.IdColumn = key[0];
                continue;
            }

            // Anahtarı yalnızca TenantId olan dizin (firma başına tek satır) boş anahtarla kalır: ikinci satır her zaman çakışır.
            table.Uniques.Add(new VolumeUnique(key, filter, table));
        }

        // Yabancı anahtarlar: TenantId çifti atıldıktan sonra tek sütuna inenler.
        Dictionary<string, (VolumeTable Table, VolumeTable Principal, List<(string Column, string PrincipalColumn)> Pairs, bool Cascade)> keys = new(StringComparer.Ordinal);
        await ReadAsync(connection, """
            SELECT ps.name, pt.name, fk.name, pc.name, rs.name, rt.name, rc.name, fk.delete_referential_action
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
            JOIN sys.tables pt ON pt.object_id = fk.parent_object_id
            JOIN sys.schemas ps ON ps.schema_id = pt.schema_id
            JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
            JOIN sys.tables rt ON rt.object_id = fk.referenced_object_id
            JOIN sys.schemas rs ON rs.schema_id = rt.schema_id
            JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
            ORDER BY fk.object_id, fkc.constraint_column_id;
            """, reader =>
        {
            VolumeTable table = tables[$"{reader.GetString(0)}.{reader.GetString(1)}"];
            string key = $"{table.FullName}/{reader.GetString(2)}";
            if (!keys.TryGetValue(key, out (VolumeTable Table, VolumeTable Principal, List<(string Column, string PrincipalColumn)> Pairs, bool Cascade) entry))
            {
                keys[key] = entry = (table, tables[$"{reader.GetString(4)}.{reader.GetString(5)}"], [], Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture) == 1);
            }

            entry.Pairs.Add((reader.GetString(3), reader.GetString(6)));
        }, ct);

        foreach ((VolumeTable table, VolumeTable principal, List<(string Column, string PrincipalColumn)> pairs, bool cascade) in keys.Values)
        {
            (string Column, string PrincipalColumn)[] rest = [.. pairs.Where(p => p.Column != "TenantId")];
            if (rest.Length == 1 && principal.IdColumn >= 0 && principal.Columns[principal.IdColumn].Name == rest[0].PrincipalColumn)
            {
                table.ForeignKeys.Add(new VolumeForeignKey(table.Index[rest[0].Column], principal, cascade));
            }
        }

        return tables;
    }

    public static async Task ReadAsync(DbConnection connection, string sql, Action<DbDataReader> row, CancellationToken ct)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await using DbDataReader reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            row(reader);
        }
    }
}
