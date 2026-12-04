using YBNpgsql;

namespace EwidencjaHomeLab.Database.Schema;

public sealed record CatalogRelation(string Schema, string Name, char Kind, string Owner);

public sealed record CatalogColumn(
    string Schema,
    string Table,
    string Name,
    string Type,
    bool NotNull,
    string? Default,
    char Identity,
    int Ordinal);

public sealed record CatalogConstraint(string Schema, string Table, string Name, char Kind, string Definition);

public sealed record CatalogIndex(string Schema, string Table, string Name, string Definition, bool BacksConstraint);

public sealed record CatalogFunction(
    string Schema,
    string Name,
    string IdentityArgs,
    string Result,
    string Language,
    string Body,
    char Volatility);

public sealed record CatalogTrigger(
    string Schema,
    string Table,
    string Name,
    string Function,
    string Timing,
    IReadOnlyList<string> Events,
    bool Enabled);

public sealed record CatalogEnum(string Schema, string Name, IReadOnlyList<string> Labels);

/// <summary>Migawka katalogów systemowych dla wybranych schematów. Porównania odbywają się na właściwościach z katalogu, nie na tekście DDL.</summary>
public sealed class DatabaseCatalog
{
    public HashSet<string> Schemas { get; } = new(StringComparer.Ordinal);
    public List<CatalogRelation> Relations { get; } = new();
    public List<CatalogColumn> Columns { get; } = new();
    public List<CatalogConstraint> Constraints { get; } = new();
    public List<CatalogIndex> Indexes { get; } = new();
    public List<CatalogFunction> Functions { get; } = new();
    public List<CatalogTrigger> Triggers { get; } = new();
    public List<CatalogEnum> Enums { get; } = new();

    public CatalogRelation? Relation(string schema, string name, params char[] kinds)
    {
        return Relations.FirstOrDefault(r =>
            r.Schema == schema && r.Name == name && (kinds.Length == 0 || kinds.Contains(r.Kind)));
    }

    public IEnumerable<CatalogColumn> ColumnsOf(string schema, string table)
    {
        return Columns.Where(c => c.Schema == schema && c.Table == table).OrderBy(c => c.Ordinal);
    }

    public IEnumerable<CatalogConstraint> ConstraintsOf(string schema, string table)
    {
        return Constraints.Where(c => c.Schema == schema && c.Table == table);
    }

    public CatalogIndex? Index(string schema, string name)
    {
        return Indexes.FirstOrDefault(i => i.Schema == schema && i.Name == name);
    }

    public IEnumerable<CatalogFunction> FunctionsNamed(string schema, string name)
    {
        return Functions.Where(f => f.Schema == schema && f.Name == name);
    }

    public CatalogTrigger? Trigger(string schema, string table, string name)
    {
        return Triggers.FirstOrDefault(t => t.Schema == schema && t.Table == table && t.Name == name);
    }

    public CatalogEnum? Enum(string schema, string name)
    {
        return Enums.FirstOrDefault(e => e.Schema == schema && e.Name == name);
    }

    /// <summary>Odcisk tabeli z katalogu: posortowane kolumny z typem i NOT NULL. Używany w rejestrze własności.</summary>
    public string TableHash(string schema, string table)
    {
        return SqlText.Sha256(string.Join("|", ColumnsOf(schema, table).OrderBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => $"{c.Name}:{SqlText.NormalizeType(c.Type)}:{(c.NotNull ? 1 : 0)}")));
    }

    public string? IndexHash(string schema, string name)
    {
        return Index(schema, name) is { } i ? SqlText.Sha256(SqlText.Normalize(i.Definition, schema)) : null;
    }

    public string? ColumnHash(string schema, string table, string column)
    {
        return Columns.FirstOrDefault(c => c.Schema == schema && c.Table == table && c.Name == column) is { } c
            ? SqlText.Sha256(
                $"{SqlText.NormalizeType(c.Type)}:{(c.NotNull ? 1 : 0)}:{SqlText.Normalize(c.Default, schema)}")
            : null;
    }
}

/// <summary>Odczyt katalogów pg_catalog (wspólnych dla PostgreSQL i YugabyteDB YSQL). Tylko SELECT.</summary>
public static class CatalogReader
{
    public static async Task<IReadOnlyList<string>> ListSchemasAsync(NpgsqlConnection conn,
        CancellationToken ct = default)
    {
        var list = new List<string>();
        await using var cmd = new NpgsqlCommand("""
                                                SELECT nspname FROM pg_namespace
                                                WHERE nspname NOT IN ('pg_catalog', 'information_schema') AND nspname NOT LIKE 'pg\_%'
                                                ORDER BY nspname
                                                """, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }

    public static async Task<DatabaseCatalog> ReadAsync(NpgsqlConnection conn, IEnumerable<string> schemas,
        CancellationToken ct = default)
    {
        var cat = new DatabaseCatalog();
        var existing = await ListSchemasAsync(conn, ct);
        var wanted = schemas.Distinct().ToArray();
        foreach (var s in wanted.Where(existing.Contains)) cat.Schemas.Add(s);

        async Task Each(string sql, Action<NpgsqlDataReader> row)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("s", wanted);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) row(r);
        }

        static char Ch(NpgsqlDataReader r, int i)
        {
            return r.IsDBNull(i) ? '\0' : r.GetFieldValue<char>(i);
        }

        await Each("""
                   SELECT n.nspname, c.relname, c.relkind, pg_get_userbyid(c.relowner)
                   FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                   WHERE n.nspname = ANY(@s) AND c.relkind IN ('r', 'p', 'v', 'm', 'S')
                   """,
            r => cat.Relations.Add(new CatalogRelation(r.GetString(0), r.GetString(1), Ch(r, 2), r.GetString(3))));

        await Each("""
                   SELECT n.nspname, c.relname, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull,
                          pg_get_expr(d.adbin, d.adrelid), a.attidentity, a.attnum
                   FROM pg_attribute a
                   JOIN pg_class c ON c.oid = a.attrelid
                   JOIN pg_namespace n ON n.oid = c.relnamespace
                   LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
                   WHERE n.nspname = ANY(@s) AND c.relkind IN ('r', 'p', 'v', 'm') AND a.attnum > 0 AND NOT a.attisdropped
                   """, r => cat.Columns.Add(new CatalogColumn(r.GetString(0), r.GetString(1), r.GetString(2),
            r.GetString(3), r.GetBoolean(4),
            r.IsDBNull(5) ? null : r.GetString(5), Ch(r, 6), r.GetInt16(7))));

        await Each("""
                   SELECT n.nspname, c.relname, con.conname, con.contype, pg_get_constraintdef(con.oid)
                   FROM pg_constraint con
                   JOIN pg_class c ON c.oid = con.conrelid
                   JOIN pg_namespace n ON n.oid = c.relnamespace
                   WHERE n.nspname = ANY(@s) AND con.contype IN ('p', 'u', 'f', 'c')
                   """,
            r => cat.Constraints.Add(new CatalogConstraint(r.GetString(0), r.GetString(1), r.GetString(2), Ch(r, 3),
                r.GetString(4))));

        await Each("""
                   SELECT n.nspname, t.relname, i.relname, pg_get_indexdef(i.oid),
                          EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conindid = i.oid AND k.contype IN ('p', 'u', 'x'))
                   FROM pg_index x
                   JOIN pg_class i ON i.oid = x.indexrelid
                   JOIN pg_class t ON t.oid = x.indrelid
                   JOIN pg_namespace n ON n.oid = t.relnamespace
                   WHERE n.nspname = ANY(@s)
                   """,
            r => cat.Indexes.Add(new CatalogIndex(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.GetBoolean(4))));

        await Each("""
                   SELECT n.nspname, p.proname, pg_get_function_identity_arguments(p.oid), COALESCE(pg_get_function_result(p.oid), ''),
                          l.lanname, COALESCE(p.prosrc, ''), p.provolatile
                   FROM pg_proc p
                   JOIN pg_namespace n ON n.oid = p.pronamespace
                   JOIN pg_language l ON l.oid = p.prolang
                   WHERE n.nspname = ANY(@s)
                   """, r => cat.Functions.Add(new CatalogFunction(r.GetString(0), r.GetString(1), r.GetString(2),
            r.GetString(3), r.GetString(4),
            r.GetString(5), Ch(r, 6))));

        await Each("""
                   SELECT n.nspname, c.relname, t.tgname, p.proname, t.tgtype, t.tgenabled
                   FROM pg_trigger t
                   JOIN pg_class c ON c.oid = t.tgrelid
                   JOIN pg_namespace n ON n.oid = c.relnamespace
                   JOIN pg_proc p ON p.oid = t.tgfoid
                   WHERE NOT t.tgisinternal AND n.nspname = ANY(@s)
                   """, r =>
        {
            int type = r.GetInt16(4);
            var events = new List<string>();
            if ((type & 4) != 0) events.Add("INSERT");
            if ((type & 16) != 0) events.Add("UPDATE");
            if ((type & 8) != 0) events.Add("DELETE");
            if ((type & 32) != 0) events.Add("TRUNCATE");
            var timing = (type & 2) != 0 ? "BEFORE" : (type & 64) != 0 ? "INSTEAD OF" : "AFTER";
            cat.Triggers.Add(new CatalogTrigger(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), timing,
                events, Ch(r, 5) != 'D'));
        });

        await Each("""
                   SELECT n.nspname, t.typname, array_agg(e.enumlabel::text ORDER BY e.enumsortorder)
                   FROM pg_type t
                   JOIN pg_enum e ON e.enumtypid = t.oid
                   JOIN pg_namespace n ON n.oid = t.typnamespace
                   WHERE n.nspname = ANY(@s)
                   GROUP BY n.nspname, t.typname
                   """,
            r => cat.Enums.Add(new CatalogEnum(r.GetString(0), r.GetString(1), r.GetFieldValue<string[]>(2))));

        return cat;
    }

    public static async Task<bool> RoleExistsAsync(NpgsqlConnection conn, string role, CancellationToken ct = default)
    {
        await using var cmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r)", conn);
        cmd.Parameters.AddWithValue("r", role);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>Które z wymaganych uprawnień rola już ma (dla obiektów, które istnieją).</summary>
    public static async Task<bool> HasPrivilegeAsync(NpgsqlConnection conn, string role, ExpectedPrivilege p,
        string schema, string privilege,
        CancellationToken ct = default)
    {
        var fn = p.ObjectKind switch
        {
            "sequence" => "has_sequence_privilege",
            "function" => "has_function_privilege",
            _ => "has_table_privilege"
        };
        await using var cmd = new NpgsqlCommand($"SELECT {fn}(@r, @o, @p)", conn);
        cmd.Parameters.AddWithValue("r", role);
        cmd.Parameters.AddWithValue("o", $"{schema}.{p.ObjectName}");
        cmd.Parameters.AddWithValue("p", privilege);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }
}