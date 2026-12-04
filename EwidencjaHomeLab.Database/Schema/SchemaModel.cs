using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace EwidencjaHomeLab.Database.Schema;

public enum SchemaObjectType
{
    Schema,
    Table,
    Column,
    Index,
    Constraint,
    Sequence,
    View,
    Function,
    Trigger,
    Type,
    Privilege,
    Migration
}

/// <summary>Oczekiwana kolumna. Typ w postaci zwracanej przez format_type(), domyślna wartość jak z pg_get_expr().</summary>
/// <param name="Identity">'a' = GENERATED ALWAYS, 'd' = BY DEFAULT, '\0' = brak, '?' = dowolny mechanizm autonumeracji (identity albo serial).</param>
/// <param name="ReviewNote">Kolumna wymaga przeglądu człowieka: nawet bezpieczna operacja nie jest wykonywana automatycznie.</param>
public sealed record ExpectedColumn(
    string Name,
    string Type,
    bool NotNull,
    string? Default = null,
    char Identity = '\0',
    string? ReviewNote = null);

/// <param name="Kind">p = PRIMARY KEY, u = UNIQUE, f = FOREIGN KEY, c = CHECK.</param>
/// <param name="Definition">Definicja w stylu pg_get_constraintdef().</param>
public sealed record ExpectedConstraint(string Name, char Kind, string Definition);

public sealed record ExpectedTable(
    string Name,
    IReadOnlyList<ExpectedColumn> Columns,
    IReadOnlyList<ExpectedConstraint> Constraints,
    string CreateSql,
    string? Note = null)
{
    /// <summary>Tabela odtworzona z kodu aplikacji (brak jej w eksporcie DDL): sprawdzamy tylko to, czego używa kod.</summary>
    public bool InferredFromCode { get; init; }
}

/// <param name="Definition">Pełne CREATE [UNIQUE] INDEX w stylu pg_get_indexdef() (bez prefiksu schematu).</param>
public sealed record ExpectedIndex(string Name, string Table, string Definition, string? Note = null);

public sealed record ExpectedEnum(string Name, IReadOnlyList<string> Labels)
{
    public string CreateSql(string schema)
    {
        return
            $"CREATE TYPE {schema}.{Name} AS ENUM ({string.Join(", ", Labels.Select(l => "'" + l.Replace("'", "''") + "'"))})";
    }
}

public sealed record ExpectedFunction(
    string Name,
    string IdentityArgs,
    string ArgsDeclaration,
    string Result,
    string Language,
    string Body,
    string Volatility = "VOLATILE")
{
    /// <summary>Funkcja potrzebna już przy tworzeniu tabel (np. DEFAULT generuj_id(...)).</summary>
    public bool RequiredBeforeTables { get; init; }

    public string Signature => $"{Name}({IdentityArgs})";

    public string CreateSql(string schema)
    {
        return
            $"CREATE FUNCTION {schema}.{Name}({ArgsDeclaration}) RETURNS {Result}\n    {(Volatility == "VOLATILE" ? "" : Volatility + "\n    ")}LANGUAGE {Language}\nAS\n$ehm${Body}$ehm$";
    }
}

/// <param name="Timing">BEFORE / AFTER.</param>
/// <param name="Events">INSERT / UPDATE / DELETE.</param>
public sealed record ExpectedTrigger(
    string Name,
    string Table,
    string Function,
    string Timing,
    IReadOnlyList<string> Events)
{
    public string CreateSql(string schema)
    {
        return
            $"CREATE TRIGGER {Name} {Timing} {string.Join(" OR ", Events)} ON {schema}.{Table} FOR EACH ROW EXECUTE PROCEDURE {schema}.{Function}()";
    }
}

public sealed record ExpectedView(string Name, IReadOnlyList<string> Columns, string CreateSql);

/// <param name="ObjectKind">table / sequence / function.</param>
/// <param name="Privileges">Lista uprawnień oddzielona przecinkami, np. "SELECT,INSERT".</param>
public sealed record ExpectedPrivilege(string ObjectKind, string ObjectName, string Privileges);

/// <summary>Manifest schematu komponentu (Core albo rozszerzenia): kanoniczna, wersjonowana definicja struktury.</summary>
public sealed class SchemaManifest
{
    public required string ComponentId { get; init; }
    public required string Schema { get; init; }
    public required string Version { get; init; }
    public IReadOnlyList<ExpectedEnum> Enums { get; init; } = Array.Empty<ExpectedEnum>();
    public IReadOnlyList<ExpectedTable> Tables { get; init; } = Array.Empty<ExpectedTable>();
    public IReadOnlyList<ExpectedIndex> Indexes { get; init; } = Array.Empty<ExpectedIndex>();
    public IReadOnlyList<ExpectedFunction> Functions { get; init; } = Array.Empty<ExpectedFunction>();
    public IReadOnlyList<ExpectedTrigger> Triggers { get; init; } = Array.Empty<ExpectedTrigger>();
    public IReadOnlyList<ExpectedView> Views { get; init; } = Array.Empty<ExpectedView>();
    public IReadOnlyList<ExpectedPrivilege> RuntimePrivileges { get; init; } = Array.Empty<ExpectedPrivilege>();

    /// <summary>
    /// Kanoniczna kolejność tworzenia na pustej bazie: typy → funkcje wymagane przez DEFAULT → tabele → indeksy →
    /// widoki → pozostałe funkcje → triggery. (Eksport DataGrip miał generuj_id za tabelami, co psuło odtworzenie.)
    /// </summary>
    public IReadOnlyList<string> CreationStatements()
    {
        var list = new List<string>();
        list.AddRange(Enums.Select(e => e.CreateSql(Schema)));
        list.AddRange(Functions.Where(f => f.RequiredBeforeTables).Select(f => f.CreateSql(Schema)));
        list.AddRange(Tables.Select(t => t.CreateSql));
        list.AddRange(Indexes.Select(i => QualifyIndex(i.Definition)));
        list.AddRange(Views.Select(v => v.CreateSql));
        list.AddRange(Functions.Where(f => !f.RequiredBeforeTables).Select(f => f.CreateSql(Schema)));
        list.AddRange(Triggers.Select(t => t.CreateSql(Schema)));
        return list;
    }

    public string QualifyIndex(string definition)
    {
        return Regex.Replace(definition, @"\bON\s+(?!" + Regex.Escape(Schema) + @"\.)([a-z_][a-z0-9_]*)",
            "ON " + Schema + ".$1");
    }

    /// <summary>Odcisk manifestu: zmienia się przy każdej zmianie definicji.</summary>
    public string Fingerprint()
    {
        return SqlText.Sha256(string.Join("\n", CreationStatements()));
    }

    public IEnumerable<string> ObjectKeys()
    {
        foreach (var e in Enums) yield return Key(SchemaObjectType.Type, e.Name);
        foreach (var t in Tables) yield return Key(SchemaObjectType.Table, t.Name);
        foreach (var i in Indexes) yield return Key(SchemaObjectType.Index, i.Name);
        foreach (var v in Views) yield return Key(SchemaObjectType.View, v.Name);
        foreach (var f in Functions) yield return Key(SchemaObjectType.Function, f.Name);
        foreach (var t in Triggers) yield return Key(SchemaObjectType.Trigger, t.Name);
    }

    public string Key(SchemaObjectType type, string name, string? parent = null)
    {
        return parent is null ? $"{type}:{Schema}.{name}" : $"{type}:{Schema}.{parent}.{name}";
    }
}

/// <summary>Normalizacja tekstów SQL z katalogu do porównań semantycznych (bez zależności od formatowania wersji silnika).</summary>
public static class SqlText
{
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex Casts = new(@"::[a-z_0-9]+(\[\])?", RegexOptions.Compiled);

    private static readonly Regex Using = new(@"\s+USING\s+(btree|lsm)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex YbSortTokens = new(@"\s(HASH|ASC)\b", RegexOptions.Compiled);

    /// <summary>Usuwa: wielkość liter, białe znaki, prefiks public., rzutowania (::text), nawiasy, cudzysłowy identyfikatorów, USING btree/lsm, HASH/ASC (YSQL).</summary>
    public static string Normalize(string? sql, string schema = "public")
    {
        if (string.IsNullOrWhiteSpace(sql)) return "";
        var s = Using.Replace(sql, "");
        s = YbSortTokens.Replace(s, "");
        s = s.ToLowerInvariant().Replace(schema.ToLowerInvariant() + ".", "");
        s = Spaces.Replace(s, "");
        s = Casts.Replace(s, "");
        return s.Replace("(", "").Replace(")", "").Replace("\"", "");
    }

    public static string NormalizeType(string type)
    {
        return Spaces.Replace(type.Trim().ToLowerInvariant(), " ");
    }

    public static string NormalizeBody(string? body)
    {
        return Spaces.Replace((body ?? "").Trim(), " ");
    }

    public static string Sha256(string text)
    {
        return "SHA256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    /// <summary>Bezpieczny identyfikator SQL (cudzysłów, jeśli potrzeba). Nazwy pochodzą z manifestów, ale i tak je cytujemy.</summary>
    public static string Ident(string name)
    {
        if (Regex.IsMatch(name, "^[a-z_][a-z0-9_]*$") && !Reserved.Contains(name)) return name;
        return "\"" + name.Replace("\"", "\"\"") + "\"";
    }

    public static string Literal(string value)
    {
        return "'" + value.Replace("'", "''") + "'";
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "user", "table", "select", "order", "group", "where", "from", "to", "check", "default", "primary", "references",
        "column", "constraint", "index", "view", "all", "and", "or", "not", "null", "true", "false", "limit", "offset"
    };
}