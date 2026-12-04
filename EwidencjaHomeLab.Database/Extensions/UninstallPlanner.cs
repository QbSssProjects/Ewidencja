using EwidencjaHomeLab.Database.Schema;

namespace EwidencjaHomeLab.Database.Extensions;

/// <summary>Zależność obiektu spoza zakresu rozszerzenia od jego obiektu (FK z innego schematu, widok, …).</summary>
public sealed record ExternalDependency(
    string DependentSchema,
    string DependentObject,
    string DependentKind,
    string TargetSchema,
    string TargetObject);

public sealed record UninstallPlan(
    string ExtensionId,
    UninstallPolicy Policy,
    IReadOnlyList<RegistryObject> Objects,
    IReadOnlyList<RegistryObject> ToDrop,
    IReadOnlyList<RegistryObject> AlreadyMissing,
    IReadOnlyList<string> Statements,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Liczba rekordów w tabelach rozszerzenia (uzupełnia serwis).</summary>
    public long RecordCount { get; init; }

    public bool CanExecute => Policy == UninstallPolicy.KeepData || Blockers.Count == 0;

    public int CountOf(SchemaObjectType t)
    {
        return Objects.Count(o => o.ObjectType == t);
    }
}

/// <summary>
/// Planista usuwania danych rozszerzenia. Zasady (sekcja 5.5–5.6):
///  • tylko obiekty jednoznacznie należące do rozszerzenia (Exclusive, w jego schemacie) albo jego wkład (SharedContribution = sama kolumna);
///  • nigdy obiekty Unknown/Conflict, obiekty innych właścicieli ani obiekty Core;
///  • zależności z zewnątrz (FK, widoki) blokują operację zamiast ją kaskadować;
///  • kolejność według zależności, bez DROP ... CASCADE; schemat usuwany tylko wtedy, gdy będzie pusty.
/// </summary>
public static class UninstallPlanner
{
    public static UninstallPlan Plan(
        string extensionId, UninstallPolicy policy, IReadOnlyList<RegistryObject> registry, DatabaseCatalog cat,
        IReadOnlyList<ExternalDependency> externalDependencies)
    {
        var mine = registry.Where(r => r.ExtensionId == extensionId).ToList();
        var blockers = new List<string>();
        var warnings = new List<string>();

        if (policy == UninstallPolicy.KeepData)
            return new UninstallPlan(extensionId, policy, mine, Array.Empty<RegistryObject>(),
                Array.Empty<RegistryObject>(),
                Array.Empty<string>(), blockers, warnings);

        var toDrop = new List<RegistryObject>();
        var missing = new List<RegistryObject>();
        var ownSchemas = mine.Where(o => o.ObjectType == SchemaObjectType.Schema).Select(o => o.ObjectName)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var o in mine)
        {
            if (o.State is ObjectState.Unknown or ObjectState.Conflict)
            {
                blockers.Add($"{o.ObjectType} {o.Path}: state {o.State} – requires a separate resolution procedure");
                continue;
            }

            var others = registry.Where(r => r.ExtensionId != extensionId && r.ObjectType == o.ObjectType &&
                                             r.SchemaName == o.SchemaName &&
                                             r.ObjectName == o.ObjectName && r.ParentObjectName == o.ParentObjectName)
                .ToList();
            if (others.Count > 0)
            {
                blockers.Add(
                    $"{o.ObjectType} {o.Path}: also owned by {string.Join(", ", others.Select(x => x.ExtensionId))}");
                continue;
            }

            var inOwnSchema = ownSchemas.Contains(o.SchemaName);
            if (o.Mode == OwnershipMode.SharedContribution)
            {
                if (o.ObjectType != SchemaObjectType.Column)
                {
                    blockers.Add(
                        $"{o.ObjectType} {o.Path}: shared object – only column contributions can be removed automatically");
                    continue;
                }
            }
            else if (!inOwnSchema)
            {
                blockers.Add(
                    $"{o.ObjectType} {o.Path}: exclusive object outside the extension schema – not removed automatically");
                continue;
            }

            if (!SchemaValidator.ObjectExists(cat, o)) missing.Add(o);
            else toDrop.Add(o);
        }

        // tabele/widoki, od których zależy coś spoza zakresu usuwania
        var dropTables = toDrop.Where(o => o.ObjectType is SchemaObjectType.Table or SchemaObjectType.View)
            .Select(o => (o.SchemaName, o.ObjectName)).ToHashSet();
        foreach (var d in externalDependencies.Where(d => dropTables.Contains((d.TargetSchema, d.TargetObject))))
            if (!dropTables.Contains((d.DependentSchema, d.DependentObject)))
                blockers.Add(
                    $"{d.DependentKind} {d.DependentSchema}.{d.DependentObject} depends on {d.TargetSchema}.{d.TargetObject}");

        // schemat: tylko gdy po usunięciu nie zostanie w nim nic niezarejestrowanego
        foreach (var schema in toDrop.Where(o => o.ObjectType == SchemaObjectType.Schema).ToList())
        {
            var leftovers = cat.Relations
                .Where(r => r.Schema == schema.ObjectName && r.Kind is 'r' or 'p' or 'v' or 'm')
                .Where(r => !dropTables.Contains((r.Schema, r.Name))).Select(r => r.Name).ToList();
            leftovers.AddRange(cat.Functions
                .Where(f => f.Schema == schema.ObjectName && mine.All(m => m.ObjectName != f.Name))
                .Select(f => f.Name + "()"));
            if (leftovers.Count > 0)
            {
                toDrop.Remove(schema);
                warnings.Add(
                    $"schema {schema.ObjectName} is kept: it contains unregistered objects ({string.Join(", ", leftovers)})");
            }
        }

        var statements = new List<string>();
        if (blockers.Count == 0)
        {
            string Q(string n)
            {
                return SqlText.Ident(n);
            }

            foreach (var o in toDrop.Where(o => o.ObjectType == SchemaObjectType.Trigger))
                statements.Add($"DROP TRIGGER {Q(o.ObjectName)} ON {Q(o.SchemaName)}.{Q(o.ParentObjectName)}");
            foreach (var o in toDrop.Where(o => o.ObjectType == SchemaObjectType.View))
                statements.Add($"DROP VIEW {Q(o.SchemaName)}.{Q(o.ObjectName)}");
            foreach (var o in toDrop.Where(o =>
                         o.ObjectType == SchemaObjectType.Index &&
                         !dropTables.Contains((o.SchemaName, o.ParentObjectName))))
                statements.Add($"DROP INDEX {Q(o.SchemaName)}.{Q(o.ObjectName)}");
            foreach (var o in toDrop.Where(o =>
                         o.ObjectType == SchemaObjectType.Column &&
                         !dropTables.Contains((o.SchemaName, o.ParentObjectName))))
                statements.Add($"ALTER TABLE {Q(o.SchemaName)}.{Q(o.ParentObjectName)} DROP COLUMN {Q(o.ObjectName)}");
            foreach (var o in OrderTablesForDrop(toDrop.Where(o => o.ObjectType == SchemaObjectType.Table).ToList(),
                         cat))
                statements.Add($"DROP TABLE {Q(o.SchemaName)}.{Q(o.ObjectName)}");
            foreach (var o in toDrop.Where(o => o.ObjectType == SchemaObjectType.Function))
                statements.Add($"DROP FUNCTION {Q(o.SchemaName)}.{Q(o.ObjectName)}");
            foreach (var o in toDrop.Where(o => o.ObjectType == SchemaObjectType.Type))
                statements.Add($"DROP TYPE {Q(o.SchemaName)}.{Q(o.ObjectName)}");
            foreach (var o in toDrop.Where(o => o.ObjectType == SchemaObjectType.Schema))
                statements.Add($"DROP SCHEMA {Q(o.ObjectName)}");
        }

        return new UninstallPlan(extensionId, policy, mine, toDrop, missing, statements, blockers, warnings);
    }

    /// <summary>Najpierw tabele, do których nikt (z usuwanego zbioru) się nie odwołuje – FK między tabelami rozszerzenia.</summary>
    private static IEnumerable<RegistryObject> OrderTablesForDrop(List<RegistryObject> tables, DatabaseCatalog cat)
    {
        var remaining = tables.ToList();
        var result = new List<RegistryObject>();
        while (remaining.Count > 0)
        {
            var next =
                remaining.FirstOrDefault(t => !remaining.Any(other => other != t && References(cat, other, t))) ??
                remaining[0];
            result.Add(next);
            remaining.Remove(next);
        }

        return result;
    }

    private static bool References(DatabaseCatalog cat, RegistryObject from, RegistryObject to)
    {
        return cat.ConstraintsOf(from.SchemaName, from.ObjectName).Any(c => c.Kind == 'f' &&
                                                                            (c.Definition.Contains(
                                                                                 $"REFERENCES {to.SchemaName}.{to.ObjectName}(",
                                                                                 StringComparison.Ordinal) ||
                                                                             c.Definition.Contains(
                                                                                 $"REFERENCES {to.ObjectName}(",
                                                                                 StringComparison.Ordinal)));
    }
}