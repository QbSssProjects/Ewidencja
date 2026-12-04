using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using EwidencjaHomeLab.Database.Schema;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Database.Extensions;

/// <summary>Plik migrations/&lt;id&gt;.json w pakiecie rozszerzenia: lista operacji deklaratywnych (bez SQL).</summary>
public sealed record MigrationFile(IReadOnlyList<MigrationOperation> Operations);

/// <summary>
/// Operacja deklaratywna. Op: createTable (table, columns, keys = klucz główny), addColumn (table, column),
/// createIndex (name, table, keys, unique), dropIndex (name), dropColumn (table, columnName), dropTable (table).
/// Operacje drop* są destrukcyjne: wymagają kopii zapasowej i jawnego potwierdzenia użytkownika.
/// </summary>
public sealed record MigrationOperation(
    string Op,
    string? Table = null,
    string? Name = null,
    IReadOnlyList<ColumnSpec>? Columns = null,
    IReadOnlyList<string>? Keys = null,
    ColumnSpec? Column = null,
    string? ColumnName = null,
    bool Unique = false);

/// <param name="Type">text, integer, bigint, numeric, double, boolean, date, timestamptz, jsonb, uuid, bytea.</param>
/// <param name="DefaultExpression">Dozwolone: "now", "current_date".</param>
public sealed record ColumnSpec(
    string Name,
    string Type,
    bool Nullable = true,
    bool Identity = false,
    JsonElement? Default = null,
    string? DefaultExpression = null);

public sealed record CompiledMigration(
    ExtensionMigrationRef Ref,
    IReadOnlyList<string> Statements,
    IReadOnlyList<DeclaredObject> Objects,
    IReadOnlyList<string> Summary,
    bool Destructive,
    IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;

    /// <summary>Instrukcje tworzące konkretny obiekt (do odtworzenia brakującego obiektu przez tę samą migrację).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ByObject { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>();

    public static string Key(SchemaObjectType type, string schema, string name, string parent = "")
    {
        return $"{type}:{schema}:{parent}:{name}";
    }
}

/// <summary>
/// Kompilator migracji deklaratywnych → DDL. Gwarancje: wyłącznie schemat rozszerzenia, nazwy z białej listy znaków,
/// typy z białej listy, żadnego tekstu SQL od rozszerzenia, żadnego CASCADE, granty DML tylko dla roli runtime.
/// </summary>
public static class ExtensionMigrationCompiler
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly Regex NameRegex = new("^[a-z][a-z0-9_]{0,62}$", RegexOptions.Compiled);

    private static readonly HashSet<string> ReservedSchemas = new(StringComparer.Ordinal)
        { "public", MetaSchema.Name, "pg_catalog", "information_schema" };

    public static readonly IReadOnlyDictionary<string, string> Types =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["text"] = "text", ["integer"] = "integer", ["bigint"] = "bigint", ["numeric"] = "numeric",
            ["double"] = "double precision",
            ["boolean"] = "boolean", ["date"] = "date", ["timestamptz"] = "timestamp with time zone",
            ["jsonb"] = "jsonb",
            ["uuid"] = "uuid", ["bytea"] = "bytea"
        };

    public static string FileChecksum(byte[] content)
    {
        return "SHA256:" + Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
    }

    public static MigrationFile Parse(byte[] content)
    {
        return JsonSerializer.Deserialize<MigrationFile>(content, Json) ??
               throw new InvalidDataException("empty migration file");
    }

    /// <param name="createSchema">Pierwsza migracja: host tworzy schemat rozszerzenia i nadaje roli runtime USAGE.</param>
    /// <param name="ownedTables">Tabele już należące do rozszerzenia (dla addColumn/createIndex/drop*).</param>
    public static CompiledMigration Compile(
        string schema, ExtensionMigrationRef r, MigrationFile file, string? runtimeRole, bool createSchema,
        ISet<string> ownedTables,
        ISet<string>? ownedIndexes = null)
    {
        var errors = new List<string>();
        var sql = new List<string>();
        var objects = new List<DeclaredObject>();
        var summary = new List<string>();
        var destructive = false;
        var byObject = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        ownedIndexes ??= new HashSet<string>(StringComparer.Ordinal);
        var tables = new HashSet<string>(ownedTables, StringComparer.Ordinal);
        var s = SqlText.Ident(schema);
        var grantee = string.IsNullOrWhiteSpace(runtimeRole) ? null : SqlText.Ident(runtimeRole);

        if (!Regex.IsMatch(schema, "^ext_[a-z0-9_]{1,59}$") || ReservedSchemas.Contains(schema))
            return new CompiledMigration(r, sql, objects, summary, false, new[] { $"schema not allowed: {schema}" });

        if (createSchema)
        {
            sql.Add($"CREATE SCHEMA IF NOT EXISTS {s}"); // może pozostać po usunięciu danych, jeśli zawierał obiekty spoza rejestru
            if (grantee is not null) sql.Add($"GRANT USAGE ON SCHEMA {s} TO {grantee}");
            objects.Add(new DeclaredObject(SchemaObjectType.Schema, schema, schema));
            summary.Add($"schema {schema}");
        }

        if (file.Operations is not { Count: > 0 }) errors.Add("migration has no operations");

        foreach (var op in file.Operations ?? Array.Empty<MigrationOperation>())
            switch (op.Op)
            {
                case "createTable":
                {
                    if (!ValidName(op.Table, "table", errors)) break;
                    if (tables.Contains(op.Table!))
                    {
                        errors.Add($"table already exists: {op.Table}");
                        break;
                    }

                    if (op.Columns is not { Count: > 0 } || op.Columns.Count > 100)
                    {
                        errors.Add($"table {op.Table}: 1..100 columns required");
                        break;
                    }

                    var defs = new List<string>();
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var c in op.Columns)
                    {
                        if (!names.Add(c.Name ?? ""))
                        {
                            errors.Add($"duplicate column {c.Name}");
                            continue;
                        }

                        if (ColumnSql(c, errors, true) is { } d) defs.Add(d);
                    }

                    if (op.Keys is { Count: > 0 })
                    {
                        if (op.Keys.Any(k => !names.Contains(k)))
                            errors.Add($"table {op.Table}: primary key column not defined");
                        else defs.Add($"PRIMARY KEY ({string.Join(", ", op.Keys.Select(SqlText.Ident))})");
                    }
                    else
                    {
                        errors.Add($"table {op.Table}: primary key (keys) is required");
                    }

                    var create = new List<string>
                        { $"CREATE TABLE {s}.{SqlText.Ident(op.Table!)} (\n    {string.Join(",\n    ", defs)}\n)" };
                    if (grantee is not null)
                        create.Add(
                            $"GRANT SELECT, INSERT, UPDATE, DELETE ON {s}.{SqlText.Ident(op.Table!)} TO {grantee}");
                    sql.AddRange(create);
                    byObject[CompiledMigration.Key(SchemaObjectType.Table, schema, op.Table!)] = create;
                    objects.Add(new DeclaredObject(SchemaObjectType.Table, schema, op.Table!));
                    tables.Add(op.Table!);
                    summary.Add($"create table {op.Table} ({string.Join(", ", op.Columns.Select(c => c.Name))})");
                    break;
                }

                case "addColumn":
                {
                    if (!ValidName(op.Table, "table", errors) || op.Column is null)
                    {
                        errors.Add("addColumn requires table and column");
                        break;
                    }

                    if (!tables.Contains(op.Table!))
                    {
                        errors.Add($"addColumn: table {op.Table} does not belong to this extension");
                        break;
                    }

                    // bezpieczne dodanie: NULL albo wartość domyślna – istniejące rekordy pozostają poprawne
                    if (ColumnSql(op.Column, errors, false) is not { } d) break;
                    sql.Add($"ALTER TABLE {s}.{SqlText.Ident(op.Table!)} ADD COLUMN {d}");
                    byObject[CompiledMigration.Key(SchemaObjectType.Column, schema, op.Column.Name, op.Table!)] =
                        new[] { sql[^1] };
                    objects.Add(new DeclaredObject(SchemaObjectType.Column, schema, op.Column.Name, op.Table!));
                    summary.Add($"add column {op.Table}.{op.Column.Name}");
                    break;
                }

                case "createIndex":
                {
                    if (!ValidName(op.Name, "index", errors) || !ValidName(op.Table, "table", errors)) break;
                    if (!tables.Contains(op.Table!))
                    {
                        errors.Add($"createIndex: table {op.Table} does not belong to this extension");
                        break;
                    }

                    if (op.Keys is not { Count: > 0 } || op.Keys.Any(k => !NameRegex.IsMatch(k)))
                    {
                        errors.Add($"index {op.Name}: invalid keys");
                        break;
                    }

                    sql.Add(
                        $"CREATE {(op.Unique ? "UNIQUE " : "")}INDEX {SqlText.Ident(op.Name!)} ON {s}.{SqlText.Ident(op.Table!)} ({string.Join(", ", op.Keys.Select(SqlText.Ident))})");
                    byObject[CompiledMigration.Key(SchemaObjectType.Index, schema, op.Name!, op.Table!)] =
                        new[] { sql[^1] };
                    objects.Add(new DeclaredObject(SchemaObjectType.Index, schema, op.Name!, op.Table!));
                    ownedIndexes.Add(op.Name!);
                    summary.Add($"create {(op.Unique ? "unique " : "")}index {op.Name} on {op.Table}");
                    break;
                }

                case "dropIndex":
                    if (!ValidName(op.Name, "index", errors)) break;
                    if (!ownedIndexes.Contains(op.Name!))
                    {
                        errors.Add($"dropIndex: index {op.Name} does not belong to this extension");
                        break;
                    }

                    sql.Add($"DROP INDEX {s}.{SqlText.Ident(op.Name!)}");
                    objects.Add(new DeclaredObject(SchemaObjectType.Index, schema, op.Name!, op.Table ?? "",
                        Action: "drop"));
                    summary.Add($"DROP index {op.Name}");
                    destructive = true;
                    break;

                case "dropColumn":
                    if (!ValidName(op.Table, "table", errors) || !ValidName(op.ColumnName, "column", errors)) break;
                    if (!tables.Contains(op.Table!))
                    {
                        errors.Add($"dropColumn: table {op.Table} does not belong to this extension");
                        break;
                    }

                    sql.Add($"ALTER TABLE {s}.{SqlText.Ident(op.Table!)} DROP COLUMN {SqlText.Ident(op.ColumnName!)}");
                    objects.Add(new DeclaredObject(SchemaObjectType.Column, schema, op.ColumnName!, op.Table!,
                        Action: "drop"));
                    summary.Add($"DROP column {op.Table}.{op.ColumnName}");
                    destructive = true;
                    break;

                case "dropTable":
                    if (!ValidName(op.Table, "table", errors)) break;
                    if (!tables.Contains(op.Table!))
                    {
                        errors.Add($"dropTable: table {op.Table} does not belong to this extension");
                        break;
                    }

                    sql.Add($"DROP TABLE {s}.{SqlText.Ident(op.Table!)}");
                    objects.Add(new DeclaredObject(SchemaObjectType.Table, schema, op.Table!, Action: "drop"));
                    tables.Remove(op.Table!);
                    summary.Add($"DROP table {op.Table}");
                    destructive = true;
                    break;

                default:
                    errors.Add($"unsupported operation: {op.Op}");
                    break;
            }

        return new CompiledMigration(r, sql, objects, summary, destructive, errors) { ByObject = byObject };
    }

    private static bool ValidName(string? name, string what, List<string> errors)
    {
        if (name is not null && NameRegex.IsMatch(name)) return true;
        errors.Add($"invalid {what} name: {name}");
        return false;
    }

    private static string? ColumnSql(ColumnSpec c, List<string> errors, bool allowNotNullWithoutDefault)
    {
        if (!ValidName(c.Name, "column", errors)) return null;
        if (!Types.TryGetValue(c.Type ?? "", out var type))
        {
            errors.Add($"column {c.Name}: unsupported type {c.Type}");
            return null;
        }

        var parts = new List<string> { SqlText.Ident(c.Name), type };
        if (c.Identity)
        {
            if (c.Type is not ("integer" or "bigint"))
            {
                errors.Add($"column {c.Name}: identity requires integer/bigint");
                return null;
            }

            parts.Add("GENERATED BY DEFAULT AS IDENTITY");
        }

        string? def = null;
        if (c.DefaultExpression is not null)
        {
            def = c.DefaultExpression switch { "now" => "now()", "current_date" => "CURRENT_DATE", _ => null };
            if (def is null)
            {
                errors.Add($"column {c.Name}: unsupported defaultExpression {c.DefaultExpression}");
                return null;
            }
        }
        else if (c.Default is { } d && d.ValueKind != JsonValueKind.Null)
        {
            def = d.ValueKind switch
            {
                JsonValueKind.String => SqlText.Literal(d.GetString()!),
                JsonValueKind.True => "TRUE",
                JsonValueKind.False => "FALSE",
                JsonValueKind.Number when double.TryParse(d.GetRawText(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out _) => d.GetRawText(),
                _ => null
            };
            if (def is null)
            {
                errors.Add($"column {c.Name}: unsupported default");
                return null;
            }
        }

        if (def is not null) parts.Add("DEFAULT " + def);
        if (!c.Nullable)
        {
            if (!allowNotNullWithoutDefault && def is null && !c.Identity)
            {
                errors.Add($"column {c.Name}: NOT NULL column added to an existing table needs a default");
                return null;
            }

            parts.Add("NOT NULL");
        }

        return string.Join(" ", parts);
    }
}