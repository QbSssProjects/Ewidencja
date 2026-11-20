using System.Globalization;
using System.Text.Json;
using EwidencjaHomeLab.Database.Schema;
using EwidencjaHomeLab.Extensions.Contracts;
using YBNpgsql;
using YBNpgsqlTypes;

namespace EwidencjaHomeLab.Database.Extensions;

/// <summary>
/// Dane we własnych tabelach rozszerzenia. Tabela musi być zarejestrowana w rejestrze własności jako aktywny obiekt
/// tego rozszerzenia; kolumny i typy pochodzą z katalogu. Nazwy są cytowane, wartości zawsze idą jako parametry.
/// </summary>
public sealed class ExtensionDataStore
{
    public const int MaxRows = 500;
    public const int MaxTextLength = 64 * 1024;

    private sealed record Col(string Name, string Type, bool Identity, bool NotNull, bool HasDefault);
    private sealed record TableInfo(string Schema, string Table, IReadOnlyList<Col> Columns, IReadOnlyList<string> PrimaryKey);

    private static async Task<TableInfo?> ResolveAsync(NpgsqlConnection c, string extId, string table, CancellationToken ct)
    {
        var row = (await MetaRepository.ReadRegistryAsync(c, extId, ct))
            .FirstOrDefault(r => r.ObjectType == SchemaObjectType.Table && r.ObjectName == table && r.State == ObjectState.Active &&
                                 r.Mode == OwnershipMode.Exclusive && r.SchemaName.StartsWith("ext_", StringComparison.Ordinal));
        if (row is null) return null;

        var cols = new List<Col>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT a.attname, format_type(a.atttypid, a.atttypmod), a.attidentity <> '', a.attnotnull, a.atthasdef
            FROM pg_attribute a JOIN pg_class t ON t.oid = a.attrelid JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = @s AND t.relname = @t AND a.attnum > 0 AND NOT a.attisdropped ORDER BY a.attnum
            """, c))
        {
            cmd.Parameters.AddWithValue("s", row.SchemaName);
            cmd.Parameters.AddWithValue("t", table);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) cols.Add(new Col(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3), r.GetBoolean(4)));
        }

        var pk = new List<string>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT a.attname FROM pg_index i
            JOIN pg_class t ON t.oid = i.indrelid JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = ANY(i.indkey)
            WHERE i.indisprimary AND n.nspname = @s AND t.relname = @t
            """, c))
        {
            cmd.Parameters.AddWithValue("s", row.SchemaName);
            cmd.Parameters.AddWithValue("t", table);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) pk.Add(r.GetString(0));
        }

        return cols.Count == 0 ? null : new TableInfo(row.SchemaName, table, cols, pk);
    }

    private static string Q(TableInfo t) => $"{SqlText.Ident(t.Schema)}.{SqlText.Ident(t.Table)}";

    public async Task<ExtensionRowsDto?> ListAsync(NpgsqlConnection c, string extId, ExtensionRowsRequest req, CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, req.Table, ct);
        if (t is null) return null;

        var limit = Math.Clamp(req.Limit, 1, MaxRows);
        var offset = Math.Max(0, req.Offset);
        var order = t.PrimaryKey.Count > 0 ? " ORDER BY " + string.Join(", ", t.PrimaryKey.Select(SqlText.Ident)) : "";
        await using var cmd = new NpgsqlCommand($"SELECT * FROM {Q(t)}{order} LIMIT {limit} OFFSET {offset}", c);
        await using var r = await cmd.ExecuteReaderAsync(ct);

        var columns = Enumerable.Range(0, r.FieldCount).Select(r.GetName).ToList();
        var rows = new List<IReadOnlyDictionary<string, JsonElement>>();
        while (await r.ReadAsync(ct))
        {
            var row = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            for (var i = 0; i < r.FieldCount; i++)
            {
                var value = r.IsDBNull(i) ? null : r.GetValue(i);
                row[columns[i]] = value switch
                {
                    null => JsonSerializer.SerializeToElement<object?>(null),
                    DateTime dt => JsonSerializer.SerializeToElement(DateTime.SpecifyKind(dt, dt.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : dt.Kind)),
                    _ => JsonSerializer.SerializeToElement(value, value.GetType())
                };
            }
            rows.Add(row);
        }

        return new ExtensionRowsDto(t.Table, columns, rows);
    }

    public async Task<OperationResult> InsertAsync(NpgsqlConnection c, string extId, ExtensionInsertRequest req, CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, req.Table, ct);
        if (t is null) return OperationResult.Failure("not_found", "Table does not exist or does not belong to this extension.");
        if (req.Values is not { Count: > 0 }) return OperationResult.Failure("invalid", "No values.");

        var cmd = new NpgsqlCommand { Connection = c };
        await using var _ = cmd;
        var names = new List<string>();
        var ps = new List<string>();
        foreach (var (key, value) in req.Values)
        {
            var col = t.Columns.FirstOrDefault(x => x.Name == key);
            if (col is null) return OperationResult.Failure("invalid", $"Unknown column: {key}.");
            if (Convert(col, value, out var p, out var err) is false) return OperationResult.Failure("invalid", err!);
            p!.ParameterName = "p" + names.Count;
            cmd.Parameters.Add(p);
            names.Add(SqlText.Ident(col.Name));
            ps.Add("@" + p.ParameterName);
        }

        var returning = t.PrimaryKey.Count == 1 ? $" RETURNING {SqlText.Ident(t.PrimaryKey[0])}::text" : "";
        cmd.CommandText = $"INSERT INTO {Q(t)} ({string.Join(", ", names)}) VALUES ({string.Join(", ", ps)}){returning}";
        try
        {
            var id = await cmd.ExecuteScalarAsync(ct);
            return OperationResult.Ok(id as string);
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }

    public async Task<OperationResult> UpdateAsync(NpgsqlConnection c, string extId, ExtensionUpdateRequest req, CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, req.Table, ct);
        if (t is null) return OperationResult.Failure("not_found", "Table does not exist or does not belong to this extension.");
        if (req.Values is not { Count: > 0 }) return OperationResult.Failure("invalid", "No values.");

        await using var cmd = new NpgsqlCommand { Connection = c };
        var sets = new List<string>();
        foreach (var (key, value) in req.Values)
        {
            var col = t.Columns.FirstOrDefault(x => x.Name == key);
            if (col is null || t.PrimaryKey.Contains(key)) return OperationResult.Failure("invalid", $"Column not allowed: {key}.");
            if (!Convert(col, value, out var p, out var err)) return OperationResult.Failure("invalid", err!);
            p!.ParameterName = "v" + sets.Count;
            cmd.Parameters.Add(p);
            sets.Add($"{SqlText.Ident(col.Name)} = @{p.ParameterName}");
        }

        if (KeyClause(t, req.Key, cmd) is not { } where) return OperationResult.Failure("invalid", "The key must contain exactly the primary key columns.");
        cmd.CommandText = $"UPDATE {Q(t)} SET {string.Join(", ", sets)} WHERE {where}";
        try
        {
            var n = await cmd.ExecuteNonQueryAsync(ct);
            return n == 1 ? OperationResult.Ok() : OperationResult.Failure("not_found", "Row does not exist.");
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }

    public async Task<OperationResult> DeleteAsync(NpgsqlConnection c, string extId, ExtensionDeleteRequest req, CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, req.Table, ct);
        if (t is null) return OperationResult.Failure("not_found", "Table does not exist or does not belong to this extension.");

        await using var cmd = new NpgsqlCommand { Connection = c };
        if (KeyClause(t, req.Key, cmd) is not { } where) return OperationResult.Failure("invalid", "The key must contain exactly the primary key columns.");
        cmd.CommandText = $"DELETE FROM {Q(t)} WHERE {where}";
        try
        {
            var n = await cmd.ExecuteNonQueryAsync(ct);
            return n == 1 ? OperationResult.Ok() : OperationResult.Failure("not_found", "Row does not exist.");
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }

    private static string? KeyClause(TableInfo t, IReadOnlyDictionary<string, JsonElement>? key, NpgsqlCommand cmd)
    {
        if (key is null || t.PrimaryKey.Count == 0 || key.Count != t.PrimaryKey.Count || t.PrimaryKey.Any(k => !key.ContainsKey(k))) return null;
        var parts = new List<string>();
        foreach (var k in t.PrimaryKey)
        {
            var col = t.Columns.First(x => x.Name == k);
            if (!Convert(col, key[k], out var p, out _) || p!.Value is DBNull) return null;
            p.ParameterName = "k" + parts.Count;
            cmd.Parameters.Add(p);
            parts.Add($"{SqlText.Ident(k)} = @{p.ParameterName}");
        }

        return string.Join(" AND ", parts);
    }

    /// <summary>JSON → wartość parametru zgodna z typem kolumny z katalogu.</summary>
    private static bool Convert(Col col, JsonElement v, out NpgsqlParameter? p, out string? error)
    {
        p = null;
        error = null;
        if (v.ValueKind == JsonValueKind.Null)
        {
            p = new NpgsqlParameter { Value = DBNull.Value };
            return true;
        }

        try
        {
            object value = col.Type switch
            {
                "text" or "character varying" => v.ValueKind == JsonValueKind.String ? v.GetString()! : throw new FormatException(),
                "integer" => v.GetInt32(),
                "bigint" => v.GetInt64(),
                "numeric" => v.GetDecimal(),
                "double precision" => v.GetDouble(),
                "boolean" => v.GetBoolean(),
                "date" => DateOnly.Parse(v.GetString()!, CultureInfo.InvariantCulture),
                "timestamp with time zone" => DateTimeOffset.Parse(v.GetString()!, CultureInfo.InvariantCulture).UtcDateTime,
                "uuid" => Guid.Parse(v.GetString()!),
                "bytea" => System.Convert.FromBase64String(v.GetString()!),
                "jsonb" => v.GetRawText(),
                _ => throw new NotSupportedException()
            };

            if (value is string s && s.Length > MaxTextLength) { error = $"Value of {col.Name} is too long."; return false; }
            p = col.Type == "jsonb" ? new NpgsqlParameter { Value = value, NpgsqlDbType = NpgsqlDbType.Jsonb } : new NpgsqlParameter { Value = value };
            return true;
        }
        catch (NotSupportedException)
        {
            error = $"Column type not supported: {col.Name} ({col.Type}).";
            return false;
        }
        catch
        {
            error = $"Invalid value for {col.Name} ({col.Type}).";
            return false;
        }
    }
}
