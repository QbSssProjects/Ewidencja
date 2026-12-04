using System.Globalization;
using System.Text.Json;
using EwidencjaHomeLab.Database.Schema;
using EwidencjaHomeLab.Extensions.Contracts;
using YBNpgsql;
using YBNpgsqlTypes;

namespace EwidencjaHomeLab.Database.Extensions;

/// <summary>
/// Dane we własnych tabelach rozszerzenia. Tabela musi być aktywnym obiektem rozszerzenia w rejestrze własności;
/// kolumny i typy pochodzą z katalogu, nazwy są cytowane, wartości idą wyłącznie jako parametry.
/// Kolumny „version” (bigint) i „updated_at” są zarządzane przez host.
/// </summary>
public sealed class ExtensionDataStore
{
    public const int MaxRows = 500;
    public const int MaxTextLength = 64 * 1024;
    public const int MaxBatchOperations = 200;
    public const int MaxBatchDeletes = 200;
    public const int MaxInValues = 100;

    private const string VersionColumn = "version";
    private const string UpdatedColumn = "updated_at";

    private sealed record Col(string Name, string Type, bool Identity, bool NotNull, bool HasDefault);

    private sealed record TableInfo(
        string Schema,
        string Table,
        IReadOnlyList<Col> Columns,
        IReadOnlyList<string> PrimaryKey)
    {
        public Col? Find(string name)
        {
            return Columns.FirstOrDefault(c => c.Name == name);
        }

        public bool IsVersioned => Find(VersionColumn)?.Type == "bigint";
    }

    private static async Task<TableInfo?> ResolveAsync(NpgsqlConnection c, string extId, string table,
        CancellationToken ct)
    {
        var row = (await MetaRepository.ReadRegistryAsync(c, extId, ct))
            .FirstOrDefault(r => r.ObjectType == SchemaObjectType.Table && r.ObjectName == table &&
                                 r.State == ObjectState.Active &&
                                 r.Mode == OwnershipMode.Exclusive &&
                                 r.SchemaName.StartsWith("ext_", StringComparison.Ordinal));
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
            while (await r.ReadAsync(ct))
                cols.Add(new Col(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3), r.GetBoolean(4)));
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

    private static string Q(TableInfo t)
    {
        return $"{SqlText.Ident(t.Schema)}.{SqlText.Ident(t.Table)}";
    }

    private static OperationResult NotFound()
    {
        return OperationResult.Failure("not_found", "Table does not exist or does not belong to this extension.");
    }

    private static OperationResult Failed(PostgresException ex)
    {
        return OperationResult.Failure(ex.SqlState == "23505" ? "duplicate" : "db_error", ex.MessageText);
    }

    // ---------- odczyt ----------

    public Task<ExtensionRowsDto?> ListAsync(NpgsqlConnection c, string extId, ExtensionRowsRequest req,
        CancellationToken ct = default)
    {
        return QueryAsync(c, extId, new ExtensionQueryRequest(req.Table, null, req.OrderBy, req.Limit, req.Offset), ct);
    }

    /// <exception cref="InvalidDataException">Nieprawidłowy filtr lub sortowanie (kod „invalid”).</exception>
    public async Task<ExtensionRowsDto?> QueryAsync(NpgsqlConnection c, string extId, ExtensionQueryRequest req,
        CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, req.Table, ct);
        if (t is null) return null;

        await using var cmd = new NpgsqlCommand { Connection = c };
        var where = BuildWhere(t, req.Where, cmd);
        var order = BuildOrder(t, req.OrderBy);
        var limit = Math.Clamp(req.Limit, 1, MaxRows);
        var offset = Math.Max(0, req.Offset);
        cmd.CommandText = $"SELECT * FROM {Q(t)}{where}{order} LIMIT {limit} OFFSET {offset}";
        return await ReadRowsAsync(cmd, t, ct);
    }

    public async Task<CountDto?> CountAsync(NpgsqlConnection c, string extId, ExtensionCountRequest req,
        CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, req.Table, ct);
        if (t is null) return null;

        await using var cmd = new NpgsqlCommand { Connection = c };
        cmd.CommandText = $"SELECT count(*) FROM {Q(t)}{BuildWhere(t, req.Where, cmd)}";
        return new CountDto(Convert(await cmd.ExecuteScalarAsync(ct) ?? 0L));
    }

    private static long Convert(object value)
    {
        return System.Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static string BuildWhere(TableInfo t, IReadOnlyList<QueryFilter>? filters, NpgsqlCommand cmd)
    {
        if (filters is not { Count: > 0 }) return "";
        if (filters.Count > 10) throw new InvalidDataException("Too many filters (max 10).");

        var parts = new List<string>();
        foreach (var f in filters)
        {
            var col = t.Find(f.Column ?? "") ?? throw new InvalidDataException($"Unknown column: {f.Column}.");
            var name = SqlText.Ident(col.Name);

            switch (f.Op)
            {
                case QueryOps.IsNull:
                    parts.Add($"{name} IS NULL");
                    continue;
                case QueryOps.NotNull:
                    parts.Add($"{name} IS NOT NULL");
                    continue;
                case QueryOps.In:
                {
                    if (f.Value is null || f.Value.Value.ValueKind != JsonValueKind.Array)
                        throw new InvalidDataException("'in' needs an array.");
                    var items = f.Value.Value.EnumerateArray().ToList();
                    if (items.Count is 0 or > MaxInValues)
                        throw new InvalidDataException($"'in' needs 1–{MaxInValues} values.");
                    parts.Add(
                        $"{name} IN ({string.Join(", ", items.Select(item => "@" + Param(col, item, cmd).ParameterName))})");
                    continue;
                }
            }

            var value = f.Value ??
                        throw new InvalidDataException($"Filter on {col.Name} needs a value (use isnull for NULL).");
            if (value.ValueKind == JsonValueKind.Null)
                throw new InvalidDataException($"Filter on {col.Name}: use isnull instead of a null value.");
            var p = "@" + Param(col, value, cmd).ParameterName;

            parts.Add(f.Op switch
            {
                QueryOps.Eq => $"{name} = {p}",
                QueryOps.Ne => $"{name} <> {p}",
                QueryOps.Lt => $"{name} < {p}",
                QueryOps.Lte => $"{name} <= {p}",
                QueryOps.Gt => $"{name} > {p}",
                QueryOps.Gte => $"{name} >= {p}",
                QueryOps.Prefix when col.Type == "text" => $"left({name}, char_length({p})) = {p}",
                QueryOps.Contains when col.Type == "text" => $"strpos(lower({name}), lower({p})) > 0",
                QueryOps.Prefix or QueryOps.Contains => throw new InvalidDataException(
                    $"'{f.Op}' works on text columns only."),
                _ => throw new InvalidDataException($"Unsupported operator: {f.Op}.")
            });
        }

        return " WHERE " + string.Join(" AND ", parts);
    }

    private static string BuildOrder(TableInfo t, IReadOnlyList<QueryOrder>? order)
    {
        var parts = new List<string>();
        foreach (var o in order ?? Array.Empty<QueryOrder>())
        {
            var col = t.Find(o.Column ?? "") ?? throw new InvalidDataException($"Unknown column: {o.Column}.");
            if (col.Type is "jsonb" or "bytea") throw new InvalidDataException($"Cannot sort by {col.Name}.");
            parts.Add(SqlText.Ident(col.Name) + (o.Descending ? " DESC" : ""));
        }

        if (parts.Count > 3) throw new InvalidDataException("Too many sort columns (max 3).");
        parts.AddRange(t.PrimaryKey.Select(SqlText.Ident)); // stabilne stronicowanie
        return parts.Count == 0 ? "" : " ORDER BY " + string.Join(", ", parts);
    }

    private static NpgsqlParameter Param(Col col, JsonElement value, NpgsqlCommand cmd)
    {
        if (!Convert(col, value, out var p, out var error)) throw new InvalidDataException(error);
        p!.ParameterName = "q" + cmd.Parameters.Count;
        cmd.Parameters.Add(p);
        return p;
    }

    private static async Task<ExtensionRowsDto> ReadRowsAsync(NpgsqlCommand cmd, TableInfo t, CancellationToken ct)
    {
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
                    DateTime dt => JsonSerializer.SerializeToElement(DateTime.SpecifyKind(dt,
                        dt.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : dt.Kind)),
                    _ => JsonSerializer.SerializeToElement(value, value.GetType())
                };
            }

            rows.Add(row);
        }

        return new ExtensionRowsDto(t.Table, columns, rows, t.PrimaryKey);
    }

    // ---------- wyszukiwanie (host przeszukuje własną tabelę rozszerzenia) ----------

    /// <summary>Wzorzec ILIKE z ucieczką znaków specjalnych: tekst użytkownika jest traktowany dosłownie.</summary>
    private static string Like(string s)
    {
        return "%" + s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
    }

    private static string AsText(Col c)
    {
        return SqlText.Ident(c.Name) + "::text";
    }

    private static bool IsSearchable(Col c)
    {
        return c.Type is not ("bytea" or "json" or "jsonb");
    }

    private static string? Cell(NpgsqlDataReader r, int i)
    {
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    /// <summary>
    /// Szybkie wyszukiwanie we wskazanym źródle: fraza jest szukana w identyfikatorze, nazwie i zadeklarowanych
    /// kolumnach dodatkowych. Nazwy kolumn pochodzą z katalogu tabeli (nieznane kolumny dodatkowe są pomijane),
    /// a fraza idzie wyłącznie jako parametr. Wynik null = tabela nie istnieje albo nie należy do rozszerzenia.
    /// </summary>
    /// <exception cref="InvalidDataException">Tabela nie ma kolumny identyfikatora lub nazwy z manifestu.</exception>
    public async Task<IReadOnlyList<ExtensionSearchHit>?> SearchAsync(
        NpgsqlConnection c, string extId, ExtensionSearchSource source, string text, int limit,
        CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, source.Table, ct);
        if (t is null) return null;

        var id = t.Find(source.IdColumn) ?? throw new InvalidDataException($"Unknown column: {source.IdColumn}.");
        var title = t.Find(source.TitleColumn) ??
                    throw new InvalidDataException($"Unknown column: {source.TitleColumn}.");

        // kolejność: [0] identyfikator, [1] nazwa, dalej kolumny dodatkowe (bez powtórzeń)
        var columns = new List<Col> { id, title };
        foreach (var extra in source.Columns ?? Array.Empty<ExtensionSearchColumn>())
            if (t.Find(extra.Column ?? "") is { } col && IsSearchable(col) && columns.All(x => x.Name != col.Name))
                columns.Add(col);

        var idText = AsText(id);
        var titleText = AsText(title);

        await using var cmd = new NpgsqlCommand { Connection = c };
        cmd.Parameters.AddWithValue("q", Like(text));
        cmd.Parameters.AddWithValue("qid", Like(text.Replace('.', '/'))); // "04.12.2026" trafia w "SPL/1/04/12/2026"
        cmd.Parameters.AddWithValue("raw", text);

        var where = string.Join(" OR ", columns.Select((col, i) =>
            i == 0 ? $"({AsText(col)} ILIKE @qid OR {AsText(col)} ILIKE @q)" : $"{AsText(col)} ILIKE @q"));

        cmd.CommandText = $"""
                           SELECT {string.Join(", ", columns.Select((col, i) => $"{AsText(col)} AS c{i}"))},
                                  CASE WHEN lower({idText}) = lower(@raw) THEN 0
                                       WHEN {titleText} ILIKE @q THEN 1
                                       ELSE 2 END AS ranga
                           FROM {Q(t)}
                           WHERE {where}
                           ORDER BY ranga, {titleText}, {idText}
                           LIMIT {Math.Clamp(limit, 1, MaxRows)}
                           """;

        return await ReadHitsAsync(cmd, columns, text, ct);
    }

    /// <summary>
    /// Wyszukiwanie zaawansowane we wskazanym źródle: kryteria dotyczą identyfikatora i nazwy, są łączone przez AND
    /// (<paramref name="all"/> = true) albo OR. Bez kryteriów zwraca pierwsze rekordy tabeli (jak rdzeń aplikacji).
    /// </summary>
    public async Task<IReadOnlyList<ExtensionSearchHit>?> FindAsync(
        NpgsqlConnection c, string extId, ExtensionSearchSource source,
        IReadOnlyList<ExtensionSearchCriterion> criteria,
        bool all, int limit, CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, source.Table, ct);
        if (t is null) return null;

        var id = t.Find(source.IdColumn) ?? throw new InvalidDataException($"Unknown column: {source.IdColumn}.");
        var title = t.Find(source.TitleColumn) ??
                    throw new InvalidDataException($"Unknown column: {source.TitleColumn}.");
        var columns = new List<Col> { id, title };

        await using var cmd = new NpgsqlCommand { Connection = c };
        var parts = new List<string>();
        foreach (var k in criteria)
        {
            var col = k.Field == ExtensionSearchField.Id ? id : title;
            var value = k.Field == ExtensionSearchField.Id ? k.Value.Replace('.', '/') : k.Value;
            var name = "p" + cmd.Parameters.Count;
            cmd.Parameters.AddWithValue(name, k.Exact ? value : Like(value));
            parts.Add(k.Exact ? $"lower({AsText(col)}) = lower(@{name})" : $"{AsText(col)} ILIKE @{name}");
        }

        var where = parts.Count == 0 ? "TRUE" : string.Join(all ? " AND " : " OR ", parts.Select(p => $"({p})"));

        cmd.CommandText = $"""
                           SELECT {AsText(id)} AS c0, {AsText(title)} AS c1, 2 AS ranga
                           FROM {Q(t)}
                           WHERE {where}
                           ORDER BY {AsText(title)}, {AsText(id)}
                           LIMIT {Math.Clamp(limit, 1, MaxRows)}
                           """;

        return await ReadHitsAsync(cmd, columns, null, ct);
    }

    /// <summary>Czyta wiersze w układzie: kolumny wyszukiwania (c0..cN), na końcu ranga. Dopasowaną kolumnę ustala po stronie aplikacji.</summary>
    private static async Task<IReadOnlyList<ExtensionSearchHit>> ReadHitsAsync(
        NpgsqlCommand cmd, IReadOnlyList<Col> columns, string? text, CancellationToken ct)
    {
        var alt = text?.Replace('.', '/');
        var hits = new List<ExtensionSearchHit>();

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var values = new string?[columns.Count];
            for (var i = 0; i < columns.Count; i++) values[i] = Cell(r, i);

            string? matchColumn = null, matchValue = null;
            if (text is not null)
                for (var i = 0; i < values.Length && matchColumn is null; i++)
                {
                    var v = values[i];
                    if (v is null) continue;

                    var hit = v.Contains(text, StringComparison.OrdinalIgnoreCase)
                              || (i == 0 && alt is not null && v.Contains(alt, StringComparison.OrdinalIgnoreCase));
                    if (hit) (matchColumn, matchValue) = (columns[i].Name, v);
                }

            var idValue = values[0] ?? "";
            var titleValue = string.IsNullOrWhiteSpace(values[1]) ? idValue : values[1]!;
            hits.Add(new ExtensionSearchHit(idValue, titleValue, matchColumn, matchValue, r.GetInt32(columns.Count)));
        }

        return hits;
    }


    // ---------- zapis pojedynczy ----------

    public async Task<OperationResult> InsertAsync(NpgsqlConnection c, string extId, ExtensionInsertRequest req,
        CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, req.Table, ct);
        return t is null ? NotFound() : await InsertCoreAsync(c, t, req.Values, null, ct);
    }

    public async Task<OperationResult> UpdateAsync(NpgsqlConnection c, string extId, ExtensionUpdateRequest req,
        CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, req.Table, ct);
        return t is null ? NotFound() : await UpdateCoreAsync(c, t, req.Key, req.Values, req.ExpectedVersion, null, ct);
    }

    public async Task<OperationResult> DeleteAsync(NpgsqlConnection c, string extId, ExtensionDeleteRequest req,
        CancellationToken ct = default)
    {
        var t = await ResolveAsync(c, extId, req.Table, ct);
        return t is null ? NotFound() : await DeleteCoreAsync(c, t, req.Key, null, ct);
    }

    // ---------- wsad: jedna transakcja ----------

    public async Task<BatchResultDto> BatchAsync(NpgsqlConnection c, string extId, ExtensionBatchRequest req,
        IReadOnlyDictionary<string, string>? idPrefixes, CancellationToken ct = default)
    {
        static BatchResultDto Fail(string code, string message, int? index = null)
        {
            return new BatchResultDto(false, Array.Empty<string?>(), message, code, index);
        }

        var ops = req.Operations;
        if (ops is not { Count: > 0 }) return Fail("invalid", "No operations.");
        if (ops.Count > MaxBatchOperations) return Fail("invalid", $"Too many operations (max {MaxBatchOperations}).");
        if (ops.Count(o => o.Op == BatchOps.Delete) > MaxBatchDeletes)
            return Fail("invalid", $"Too many deletes (max {MaxBatchDeletes}).");

        var tables = new Dictionary<string, TableInfo>(StringComparer.Ordinal);
        foreach (var name in ops.Select(o => o.Table ?? "").Distinct(StringComparer.Ordinal))
        {
            var t = await ResolveAsync(c, extId, name, ct);
            if (t is null)
                return Fail("not_found", $"Table does not exist or does not belong to this extension: {name}.");
            tables[name] = t;
        }

        await using var tx = await c.BeginTransactionAsync(ct);


        IReadOnlyDictionary<string, string>? generated;
        try
        {
            (ops, generated) = await ResolveIdsAsync(c, extId, ops, idPrefixes, tx, ct);
        }
        catch (InvalidDataException ex)
        {
            await tx.RollbackAsync(ct);
            return Fail("invalid", ex.Message);
        }


        var ids = new List<string?>();

        for (var i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            var t = tables[op.Table ?? ""];
            var result = op.Op switch
            {
                BatchOps.Insert => await InsertCoreAsync(c, t, op.Values, tx, ct),
                BatchOps.Update => await UpdateCoreAsync(c, t, op.Key, op.Values, op.ExpectedVersion, tx, ct),
                BatchOps.Delete => await DeleteCoreAsync(c, t, op.Key, tx, ct),
                _ => OperationResult.Failure("invalid", $"Unknown operation: {op.Op}.")
            };

            if (!result.Success)
            {
                await tx.RollbackAsync(ct);
                return new BatchResultDto(false, ids, result.Error, result.ErrorCode, i);
            }

            ids.Add(result.Id);
        }


        await tx.CommitAsync(ct);
        return new BatchResultDto(true, ids, null, null, null, generated);
    }

    /// <summary>Podstawia {id:klucz} numerami z licznika id_counters. Ta sama transakcja co zapis = bez dziur i kolizji.</summary>
    private async Task<(IReadOnlyList<BatchOperation> Ops, IReadOnlyDictionary<string, string>? Generated)>
        ResolveIdsAsync(
            NpgsqlConnection c, string extId, IReadOnlyList<BatchOperation> ops,
            IReadOnlyDictionary<string, string>? prefixes,
            NpgsqlTransaction tx, CancellationToken ct)
    {
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var op in ops)
        foreach (var value in op.Values?.Values ?? Enumerable.Empty<JsonElement>())
            if (value.ValueKind == JsonValueKind.String)
                foreach (var (token, key) in IdTokens.Find(value.GetString() ?? ""))
                    tokens.TryAdd(token, key);

        if (tokens.Count == 0) return (ops, null);
        if (tokens.Count > 100) throw new InvalidDataException("Too many id tokens (max 100).");

        var counters = await ResolveAsync(c, extId, "id_counters", ct)
                       ?? throw new InvalidDataException(
                           "The extension has no 'id_counters' table (prefix, counter_day, last_number).");
        if (new[] { "prefix", "counter_day", "last_number" }.Any(n => counters.Find(n) is null))
            throw new InvalidDataException(
                "The 'id_counters' table needs the columns prefix, counter_day and last_number.");

        var generated = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (token, key) in tokens)
        {
            if (prefixes is null || !prefixes.TryGetValue(key, out var prefix))
                throw new InvalidDataException($"Undeclared id key: {key}.");

            await using var cmd = new NpgsqlCommand($"""
                                                     INSERT INTO {Q(counters)} AS l ("prefix", "counter_day", "last_number") VALUES (@p, current_date, 1)
                                                     ON CONFLICT ("prefix", "counter_day") DO UPDATE SET "last_number" = l."last_number" + 1
                                                     RETURNING l."last_number", to_char(current_date, 'DD/MM/YYYY')
                                                     """, c, tx);
            cmd.Parameters.AddWithValue("p", prefix);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            generated[token] =
                $"{prefix}/{reader.GetInt32(0)}/{reader.GetString(1)}"; // format jak w generuj_id rdzenia
        }

        var resolved = ops.Select(op => op.Values is null
            ? op
            : op with { Values = op.Values.ToDictionary(kv => kv.Key, kv => Replace(kv.Value, generated)) }).ToList();
        return (resolved, generated);
    }

    private static JsonElement Replace(JsonElement value, IReadOnlyDictionary<string, string> generated)
    {
        return value.ValueKind == JsonValueKind.String && value.GetString() is { } s && IdTokens.Find(s).Any()
            ? JsonSerializer.SerializeToElement(IdTokens.Apply(s, generated))
            : value;
    }


// ---------- operacje bazowe (z opcjonalną transakcją) ----------

    private static async Task<OperationResult> InsertCoreAsync(
        NpgsqlConnection c, TableInfo t, IReadOnlyDictionary<string, JsonElement>? values, NpgsqlTransaction? tx,
        CancellationToken ct)
    {
        if (values is not { Count: > 0 }) return OperationResult.Failure("invalid", "No values.");

        await using var cmd = new NpgsqlCommand { Connection = c, Transaction = tx };
        var names = new List<string>();
        var ps = new List<string>();
        foreach (var (key, value) in values)
        {
            var col = t.Find(key);
            if (col is null) return OperationResult.Failure("invalid", $"Unknown column: {key}.");
            if (key == VersionColumn)
                return OperationResult.Failure("invalid", "Column is managed by the host: version.");
            if (!Convert(col, value, out var p, out var err)) return OperationResult.Failure("invalid", err!);

            p!.ParameterName = "p" + names.Count;
            cmd.Parameters.Add(p);
            names.Add(SqlText.Ident(col.Name));
            ps.Add("@" + p.ParameterName);
        }

        var returning = t.PrimaryKey.Count == 1 ? $" RETURNING {SqlText.Ident(t.PrimaryKey[0])}::text" : "";
        cmd.CommandText =
            $"INSERT INTO {Q(t)} ({string.Join(", ", names)}) VALUES ({string.Join(", ", ps)}){returning}";
        try
        {
            return OperationResult.Ok(await cmd.ExecuteScalarAsync(ct) as string);
        }
        catch (PostgresException ex)
        {
            return Failed(ex);
        }
    }

    private static async Task<OperationResult> UpdateCoreAsync(
        NpgsqlConnection c, TableInfo t, IReadOnlyDictionary<string, JsonElement>? key,
        IReadOnlyDictionary<string, JsonElement>? values,
        long? expectedVersion, NpgsqlTransaction? tx, CancellationToken ct)
    {
        if (values is not { Count: > 0 }) return OperationResult.Failure("invalid", "No values.");
        if (expectedVersion is not null && !t.IsVersioned)
            return OperationResult.Failure("invalid", "The table has no bigint 'version' column.");

        await using var cmd = new NpgsqlCommand { Connection = c, Transaction = tx };
        var sets = new List<string>();
        foreach (var (name, value) in values)
        {
            var col = t.Find(name);
            if (col is null || t.PrimaryKey.Contains(name) || name == VersionColumn)
                return OperationResult.Failure("invalid", $"Column not allowed: {name}.");
            if (!Convert(col, value, out var p, out var err)) return OperationResult.Failure("invalid", err!);

            p!.ParameterName = "v" + sets.Count;
            cmd.Parameters.Add(p);
            sets.Add($"{SqlText.Ident(col.Name)} = @{p.ParameterName}");
        }

        if (t.IsVersioned) sets.Add($"{SqlText.Ident(VersionColumn)} = {SqlText.Ident(VersionColumn)} + 1");
        if (t.Find(UpdatedColumn)?.Type == "timestamp with time zone" && !values.ContainsKey(UpdatedColumn))
            sets.Add($"{SqlText.Ident(UpdatedColumn)} = now()");

        var clause = KeyClause(t, key, cmd);
        if (clause is null)
            return OperationResult.Failure("invalid", "The key must contain exactly the primary key columns.");

        if (expectedVersion is { } expected)
        {
            cmd.Parameters.Add(new NpgsqlParameter("ev", expected));
            clause += $" AND {SqlText.Ident(VersionColumn)} = @ev";
        }

        cmd.CommandText = $"UPDATE {Q(t)} SET {string.Join(", ", sets)} WHERE {clause}";
        try
        {
            if (await cmd.ExecuteNonQueryAsync(ct) == 1) return OperationResult.Ok();
            if (expectedVersion is not null && await RowExistsAsync(c, t, key, tx, ct))
                return OperationResult.Failure("conflict", "The row was modified by someone else (version mismatch).");
            return OperationResult.Failure("not_found", "Row does not exist.");
        }
        catch (PostgresException ex)
        {
            return Failed(ex);
        }
    }

    private static async Task<OperationResult> DeleteCoreAsync(
        NpgsqlConnection c, TableInfo t, IReadOnlyDictionary<string, JsonElement>? key, NpgsqlTransaction? tx,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand { Connection = c, Transaction = tx };
        if (KeyClause(t, key, cmd) is not { } where)
            return OperationResult.Failure("invalid", "The key must contain exactly the primary key columns.");

        cmd.CommandText = $"DELETE FROM {Q(t)} WHERE {where}";
        try
        {
            return await cmd.ExecuteNonQueryAsync(ct) == 1
                ? OperationResult.Ok()
                : OperationResult.Failure("not_found", "Row does not exist.");
        }
        catch (PostgresException ex)
        {
            return Failed(ex);
        }
    }

    private static async Task<bool> RowExistsAsync(
        NpgsqlConnection c, TableInfo t, IReadOnlyDictionary<string, JsonElement>? key, NpgsqlTransaction? tx,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand { Connection = c, Transaction = tx };
        if (KeyClause(t, key, cmd) is not { } where) return false;

        cmd.CommandText = $"SELECT 1 FROM {Q(t)} WHERE {where}";
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    private static string? KeyClause(TableInfo t, IReadOnlyDictionary<string, JsonElement>? key, NpgsqlCommand cmd)
    {
        if (key is null || t.PrimaryKey.Count == 0 || key.Count != t.PrimaryKey.Count ||
            t.PrimaryKey.Any(k => !key.ContainsKey(k))) return null;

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
                "text" or "character varying" => v.ValueKind == JsonValueKind.String
                    ? v.GetString()!
                    : throw new FormatException(),
                "integer" => v.GetInt32(),
                "bigint" => v.GetInt64(),
                "numeric" => v.GetDecimal(),
                "double precision" => v.GetDouble(),
                "boolean" => v.GetBoolean(),
                "date" => DateOnly.Parse(v.GetString()!, CultureInfo.InvariantCulture),
                "timestamp with time zone" => DateTimeOffset.Parse(v.GetString()!, CultureInfo.InvariantCulture)
                    .UtcDateTime,
                "uuid" => Guid.Parse(v.GetString()!),
                "bytea" => System.Convert.FromBase64String(v.GetString()!),
                "jsonb" => v.GetRawText(),
                _ => throw new NotSupportedException()
            };

            if (value is string s && s.Length > MaxTextLength)
            {
                error = $"Value of {col.Name} is too long.";
                return false;
            }

            p = col.Type == "jsonb"
                ? new NpgsqlParameter { Value = value, NpgsqlDbType = NpgsqlDbType.Jsonb }
                : new NpgsqlParameter { Value = value };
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