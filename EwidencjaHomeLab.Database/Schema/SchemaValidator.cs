namespace EwidencjaHomeLab.Database.Schema;

/// <summary>
/// Schema Validator: porównuje migawkę katalogu z manifestem Core oraz z rejestrem własności rozszerzeń
/// i klasyfikuje różnice. Nie wykonuje żadnych zmian – tylko planuje akcje (<see cref="RepairAction"/>).
/// </summary>
public static class SchemaValidator
{
    private const int OrdEnum = 20,
        OrdEnumLabel = 25,
        OrdEarlyFunction = 30,
        OrdTable = 40,
        OrdColumn = 50,
        OrdConstraint = 60,
        OrdIndex = 70,
        OrdView = 80,
        OrdFunction = 90,
        OrdTrigger = 100,
        OrdPrivilege = 110;

    /// <summary>Brakujące uprawnienie roli runtime (wyliczone przez serwis, bo wymaga zapytań has_*_privilege).</summary>
    public sealed record PrivilegeGap(ExpectedPrivilege Privilege, IReadOnlyList<string> Missing);

    public static IEnumerable<SchemaFinding> ValidateCore(
        SchemaManifest m, DatabaseCatalog cat, IReadOnlyList<RegistryObject>? registry = null,
        string? runtimeRole = null, bool runtimeRoleExists = true, IReadOnlyList<PrivilegeGap>? privilegeGaps = null)
    {
        var s = m.Schema;
        var comp = m.ComponentId;
        registry ??= Array.Empty<RegistryObject>();

        SchemaFinding F(SchemaObjectType t, string name, string? parent, DifferenceClass c, FindingSeverity sev,
            string code, string msg,
            string? exp = null, string? act = null, RepairAction? fix = null, string? note = null)
        {
            return new SchemaFinding(comp, t, s, name, parent, c, sev, code, msg, exp, act, fix, note);
        }

        // ---------- typy ----------
        foreach (var e in m.Enums)
        {
            var actual = cat.Enum(s, e.Name);
            if (actual is null)
            {
                yield return F(SchemaObjectType.Type, e.Name, null, DifferenceClass.Missing, FindingSeverity.Error,
                    "missing_type",
                    "Brak typu ENUM.", string.Join(", ", e.Labels), null,
                    new RepairAction($"create-type:{e.Name}", new[] { e.CreateSql(s) }, true, OrdEnum));
                continue;
            }

            foreach (var label in e.Labels.Where(l => !actual.Labels.Contains(l)))
                yield return F(SchemaObjectType.Type, e.Name, null, DifferenceClass.SafeRepair, FindingSeverity.Error,
                    "missing_enum_label",
                    $"Typ nie ma wartości '{label}'.", label, string.Join(", ", actual.Labels),
                    new RepairAction($"enum-label:{e.Name}:{label}",
                        new[] { $"ALTER TYPE {s}.{e.Name} ADD VALUE IF NOT EXISTS {SqlText.Literal(label)}" }, true,
                        OrdEnumLabel,
                        Transactional: false));

            var extra = actual.Labels.Where(l => !e.Labels.Contains(l)).ToList();
            if (extra.Count > 0)
                yield return F(SchemaObjectType.Type, e.Name, null, DifferenceClass.CompatibleDrift,
                    FindingSeverity.Info, "extra_enum_label",
                    "Typ ma dodatkowe wartości (nie są usuwane).", string.Join(", ", e.Labels),
                    string.Join(", ", actual.Labels));
        }

        // ---------- tabele, kolumny, ograniczenia ----------
        var sharedColumns = registry
            .Where(r => r.ObjectType == SchemaObjectType.Column && r.SchemaName == s && r.ExtensionId != comp)
            .Select(r => (r.ParentObjectName, r.ObjectName)).ToHashSet();

        foreach (var t in m.Tables)
        {
            var rel = cat.Relation(s, t.Name);
            if (rel is null)
            {
                yield return F(SchemaObjectType.Table, t.Name, null, DifferenceClass.Missing, FindingSeverity.Error,
                    "missing_table",
                    "Brak wymaganej tabeli.", fix: new RepairAction($"create-table:{t.Name}",
                        new[] { t.CreateSql }.Concat(GrantsFor(m, runtimeRole, runtimeRoleExists, t.Name, $"{t.Name}_"))
                            .ToList(), true, OrdTable), note: t.Note);
                continue;
            }

            if (rel.Kind is not ('r' or 'p'))
            {
                yield return F(SchemaObjectType.Table, t.Name, null, DifferenceClass.Conflict, FindingSeverity.Error,
                    "relation_kind",
                    "Obiekt o tej nazwie istnieje, ale nie jest tabelą.", "table", rel.Kind.ToString());
                continue;
            }

            var cols = cat.ColumnsOf(s, t.Name).ToDictionary(c => c.Name, StringComparer.Ordinal);
            foreach (var ec in t.Columns)
            foreach (var f in ValidateColumn(F, s, t, ec, cols.GetValueOrDefault(ec.Name)))
                yield return f;

            foreach (var extra in cols.Values.Where(c =>
                         t.Columns.All(e => e.Name != c.Name) && !sharedColumns.Contains((t.Name, c.Name))))
                yield return F(SchemaObjectType.Column, extra.Name, t.Name, DifferenceClass.CompatibleDrift,
                    FindingSeverity.Info,
                    "extra_column", "Dodatkowa kolumna spoza manifestu (pozostawiona bez zmian).", null, extra.Type);

            var actualCons = cat.ConstraintsOf(s, t.Name).ToList();
            var matched = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ec in t.Constraints)
            {
                var norm = SqlText.Normalize(ec.Definition, s);
                var same = actualCons.FirstOrDefault(a =>
                    a.Kind == ec.Kind && SqlText.Normalize(a.Definition, s) == norm);
                if (same is not null)
                {
                    matched.Add(same.Name);
                    if (same.Name != ec.Name)
                        yield return F(SchemaObjectType.Constraint, ec.Name, t.Name, DifferenceClass.CompatibleDrift,
                            FindingSeverity.Info,
                            "constraint_renamed", "Ograniczenie istnieje pod inną nazwą.", ec.Name, same.Name);
                    continue;
                }

                var byName = actualCons.FirstOrDefault(a => a.Name == ec.Name);
                if (byName is not null)
                {
                    matched.Add(byName.Name);
                    yield return F(SchemaObjectType.Constraint, ec.Name, t.Name, DifferenceClass.Conflict,
                        ec.Kind is 'p' or 'f' ? FindingSeverity.Error : FindingSeverity.Warning,
                        "constraint_definition", "Ograniczenie ma inną definicję niż oczekiwana.", ec.Definition,
                        byName.Definition,
                        note: t.Note);
                    continue;
                }

                var add =
                    $"ALTER TABLE {s}.{t.Name} ADD CONSTRAINT {SqlText.Ident(ec.Name)} {QualifyReferences(ec.Definition, s)}";
                yield return ec.Kind == 'p'
                    ? F(SchemaObjectType.Constraint, ec.Name, t.Name, DifferenceClass.MigrationRequired,
                        FindingSeverity.Error,
                        "missing_primary_key", "Brak klucza głównego – zmiana klucza wymaga potwierdzenia.",
                        ec.Definition, null,
                        new RepairAction($"add-constraint:{t.Name}.{ec.Name}", new[] { add }, false, OrdConstraint,
                            true,
                            true))
                    : F(SchemaObjectType.Constraint, ec.Name, t.Name, DifferenceClass.SafeRepair,
                        ec.Kind == 'f' ? FindingSeverity.Error : FindingSeverity.Warning,
                        "missing_constraint",
                        "Brak ograniczenia – zostanie dodane, jeśli istniejące dane je spełniają.", ec.Definition, null,
                        new RepairAction($"add-constraint:{t.Name}.{ec.Name}", new[] { add }, true, OrdConstraint));
            }

            foreach (var extra in actualCons.Where(a => !matched.Contains(a.Name) && !t.InferredFromCode))
                yield return F(SchemaObjectType.Constraint, extra.Name, t.Name, DifferenceClass.CompatibleDrift,
                    FindingSeverity.Info,
                    "extra_constraint", "Dodatkowe ograniczenie spoza manifestu.", null, extra.Definition);
        }

        // ---------- indeksy ----------
        foreach (var ix in m.Indexes)
        {
            var actual = cat.Index(s, ix.Name);
            var norm = SqlText.Normalize(ix.Definition, s);
            if (actual is null)
            {
                var equivalent = cat.Indexes.FirstOrDefault(i => i.Schema == s && i.Table == ix.Table &&
                                                                 SqlText.Normalize(i.Definition, s)
                                                                     .Replace(SqlText.Normalize(i.Name), "") ==
                                                                 norm.Replace(SqlText.Normalize(ix.Name), ""));
                if (equivalent is not null)
                {
                    yield return F(SchemaObjectType.Index, ix.Name, ix.Table, DifferenceClass.CompatibleDrift,
                        FindingSeverity.Info,
                        "index_renamed", "Indeks o tej definicji istnieje pod inną nazwą.", ix.Name, equivalent.Name);
                    continue;
                }

                if (cat.Relation(s, ix.Table) is null)
                    continue; // brak tabeli zgłoszono wyżej; indeks powstanie razem z naprawą tabeli
                yield return F(SchemaObjectType.Index, ix.Name, ix.Table, DifferenceClass.SafeRepair,
                    FindingSeverity.Warning, "missing_index",
                    "Brak indeksu o znanej definicji.", ix.Definition, null,
                    new RepairAction($"create-index:{ix.Name}", new[] { m.QualifyIndex(ix.Definition) }, true,
                        OrdIndex), ix.Note);
                continue;
            }

            if (SqlText.Normalize(actual.Definition, s) != norm)
                yield return F(SchemaObjectType.Index, ix.Name, ix.Table, DifferenceClass.Conflict,
                    FindingSeverity.Warning,
                    "index_definition", "Indeks ma inną definicję niż oczekiwana.", ix.Definition, actual.Definition,
                    note: ix.Note);
        }

        foreach (var t in m.Tables.Where(t => !t.InferredFromCode))
        foreach (var extra in cat.Indexes.Where(i =>
                     i.Schema == s && i.Table == t.Name && !i.BacksConstraint && m.Indexes.All(e => e.Name != i.Name)))
            yield return F(SchemaObjectType.Index, extra.Name, t.Name, DifferenceClass.CompatibleDrift,
                FindingSeverity.Info,
                "extra_index", "Dodatkowy indeks spoza manifestu.", null, extra.Definition);

        // ---------- widoki ----------
        foreach (var v in m.Views)
        {
            var rel = cat.Relation(s, v.Name);
            if (rel is null)
            {
                yield return F(SchemaObjectType.View, v.Name, null, DifferenceClass.SafeRepair, FindingSeverity.Error,
                    "missing_view",
                    "Brak widoku.", string.Join(", ", v.Columns), null, new RepairAction($"create-view:{v.Name}",
                        new[] { v.CreateSql }.Concat(GrantsFor(m, runtimeRole, runtimeRoleExists, v.Name)).ToList(),
                        true, OrdView));
                continue;
            }

            var actualCols = cat.ColumnsOf(s, v.Name).Select(c => c.Name).ToList();
            if (rel.Kind != 'v' || !actualCols.SequenceEqual(v.Columns))
                yield return F(SchemaObjectType.View, v.Name, null, DifferenceClass.Conflict, FindingSeverity.Warning,
                    "view_definition",
                    "Widok ma inne kolumny lub nie jest widokiem.", string.Join(", ", v.Columns),
                    $"{rel.Kind}: {string.Join(", ", actualCols)}");
        }

        // ---------- funkcje ----------
        foreach (var fn in m.Functions)
        {
            var candidates = cat.FunctionsNamed(s, fn.Name).ToList();
            var actual = candidates.FirstOrDefault(c =>
                SqlText.NormalizeType(c.IdentityArgs) == SqlText.NormalizeType(fn.IdentityArgs));
            if (actual is null)
            {
                yield return F(SchemaObjectType.Function, fn.Signature, null, DifferenceClass.SafeRepair,
                    FindingSeverity.Error,
                    "missing_function", "Brak funkcji.", fn.Signature,
                    candidates.Count == 0
                        ? null
                        : string.Join("; ", candidates.Select(c => $"{c.Name}({c.IdentityArgs})")),
                    new RepairAction($"create-function:{fn.Name}",
                        new[] { fn.CreateSql(s) }.Concat(GrantsFor(m, runtimeRole, runtimeRoleExists, fn.Name + "("))
                            .ToList(), candidates.Count == 0,
                        fn.RequiredBeforeTables ? OrdEarlyFunction : OrdFunction, candidates.Count > 0));
                continue;
            }

            if (SqlText.NormalizeType(actual.Result) != SqlText.NormalizeType(fn.Result) ||
                actual.Language != fn.Language)
            {
                yield return F(SchemaObjectType.Function, fn.Signature, null, DifferenceClass.Conflict,
                    FindingSeverity.Error,
                    "function_signature", "Funkcja ma inny typ zwracany lub język.", $"{fn.Result} / {fn.Language}",
                    $"{actual.Result} / {actual.Language}");
                continue;
            }

            if (SqlText.NormalizeBody(actual.Body) != SqlText.NormalizeBody(fn.Body))
                yield return F(SchemaObjectType.Function, fn.Signature, null, DifferenceClass.Conflict,
                    FindingSeverity.Warning,
                    "function_body",
                    "Treść funkcji różni się od definicji w manifeście (nie jest nadpisywana automatycznie).",
                    SqlText.Sha256(SqlText.NormalizeBody(fn.Body)), SqlText.Sha256(SqlText.NormalizeBody(actual.Body)),
                    new RepairAction($"replace-function:{fn.Name}",
                        new[] { fn.CreateSql(s).Replace("CREATE FUNCTION", "CREATE OR REPLACE FUNCTION") },
                        false, OrdFunction, true));
        }

        // ---------- triggery ----------
        foreach (var tg in m.Triggers)
        {
            if (cat.Relation(s, tg.Table) is null) continue;
            var actual = cat.Trigger(s, tg.Table, tg.Name);
            if (actual is null)
            {
                yield return F(SchemaObjectType.Trigger, tg.Name, tg.Table, DifferenceClass.SafeRepair,
                    FindingSeverity.Error, "missing_trigger",
                    "Brak triggera.", $"{tg.Timing} {string.Join("/", tg.Events)} → {tg.Function}", null,
                    new RepairAction($"create-trigger:{tg.Name}", new[] { tg.CreateSql(s) }, true, OrdTrigger));
                continue;
            }

            if (actual.Function != tg.Function || actual.Timing != tg.Timing ||
                !actual.Events.OrderBy(x => x).SequenceEqual(tg.Events.OrderBy(x => x)))
                yield return F(SchemaObjectType.Trigger, tg.Name, tg.Table, DifferenceClass.Conflict,
                    FindingSeverity.Warning,
                    "trigger_definition", "Trigger ma inną definicję.",
                    $"{tg.Timing} {string.Join("/", tg.Events)} → {tg.Function}",
                    $"{actual.Timing} {string.Join("/", actual.Events)} → {actual.Function}");
            else if (!actual.Enabled)
                yield return F(SchemaObjectType.Trigger, tg.Name, tg.Table, DifferenceClass.MigrationRequired,
                    FindingSeverity.Warning,
                    "trigger_disabled", "Trigger jest wyłączony.", "enabled", "disabled",
                    new RepairAction($"enable-trigger:{tg.Name}",
                        new[] { $"ALTER TABLE {s}.{tg.Table} ENABLE TRIGGER {tg.Name}" }, false,
                        OrdTrigger, true));
        }

        // ---------- uprawnienia roli runtime ----------
        if (runtimeRole is not null && !runtimeRoleExists)
            yield return F(SchemaObjectType.Privilege, runtimeRole, null, DifferenceClass.MigrationRequired,
                FindingSeverity.Warning,
                "runtime_role_missing", "Rola runtime nie istnieje – role tworzy administrator osobnym skryptem.");

        foreach (var gap in privilegeGaps ?? Array.Empty<PrivilegeGap>())
        {
            var p = gap.Privilege;
            var kind = p.ObjectKind switch { "sequence" => "SEQUENCE", "function" => "FUNCTION", _ => "TABLE" };
            yield return F(SchemaObjectType.Privilege, p.ObjectName, null, DifferenceClass.SafeRepair,
                FindingSeverity.Warning,
                "missing_privilege", $"Rola {runtimeRole} nie ma uprawnień: {string.Join(", ", gap.Missing)}.",
                p.Privileges,
                null, new RepairAction($"grant:{p.ObjectName}",
                    new[]
                    {
                        $"GRANT {string.Join(", ", gap.Missing)} ON {kind} {s}.{p.ObjectName} TO {SqlText.Ident(runtimeRole!)}"
                    }, true, OrdPrivilege));
        }

        // ---------- obiekty nieznane w schemacie Core ----------
        var known = m.Tables.Select(t => t.Name).Concat(m.Views.Select(v => v.Name)).ToHashSet(StringComparer.Ordinal);
        var registered = registry
            .Where(r => r.SchemaName == s && r.ObjectType is SchemaObjectType.Table or SchemaObjectType.View)
            .Select(r => r.ObjectName).ToHashSet(StringComparer.Ordinal);
        foreach (var rel in cat.Relations.Where(r => r.Schema == s && r.Kind is 'r' or 'p' or 'v' or 'm'))
            if (!known.Contains(rel.Name) && !registered.Contains(rel.Name))
                yield return F(rel.Kind == 'v' ? SchemaObjectType.View : SchemaObjectType.Table, rel.Name, null,
                    DifferenceClass.Unknown,
                    FindingSeverity.Info, "unknown_object",
                    "Obiekt bez właściciela w rejestrze i bez definicji w manifeście – pozostawiony bez zmian.");

        var knownFunctions = m.Functions.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var fn in cat.Functions.Where(f => f.Schema == s && !knownFunctions.Contains(f.Name)))
            if (registry.All(r =>
                    !(r.ObjectType == SchemaObjectType.Function && r.SchemaName == s && r.ObjectName == fn.Name)))
                yield return F(SchemaObjectType.Function, $"{fn.Name}({fn.IdentityArgs})", null,
                    DifferenceClass.Unknown, FindingSeverity.Info,
                    "unknown_object",
                    "Funkcja bez właściciela w rejestrze i bez definicji w manifeście – pozostawiona bez zmian.");
    }

    private static IEnumerable<SchemaFinding> ValidateColumn(
        Func<SchemaObjectType, string, string?, DifferenceClass, FindingSeverity, string, string, string?, string?,
            RepairAction?, string?, SchemaFinding> F,
        string s, ExpectedTable t, ExpectedColumn ec, CatalogColumn? actual)
    {
        var expectedDesc =
            $"{ec.Type}{(ec.NotNull ? " NOT NULL" : "")}{(ec.Default is null ? "" : " DEFAULT " + ec.Default)}";

        if (actual is null)
        {
            var addSql = $"ALTER TABLE {s}.{t.Name} ADD COLUMN {SqlText.Ident(ec.Name)} {ec.Type}" +
                         (ec.Default is null ? "" : $" DEFAULT {ec.Default}") + (ec.NotNull ? " NOT NULL" : "");

            if (ec.ReviewNote is not null)
            {
                yield return F(SchemaObjectType.Column, ec.Name, t.Name, DifferenceClass.MigrationRequired,
                    FindingSeverity.Error,
                    "missing_column_review",
                    "Brak kolumny, która wymaga przeglądu przed dodaniem – brak automatycznej naprawy.",
                    expectedDesc, null, new RepairAction($"add-column:{t.Name}.{ec.Name}", new[] { addSql }, false,
                        OrdColumn,
                        true), ec.ReviewNote);
                yield break;
            }

            var safe = !ec.NotNull || ec.Default is not null;
            yield return F(SchemaObjectType.Column, ec.Name, t.Name,
                safe ? DifferenceClass.Missing : DifferenceClass.MigrationRequired,
                FindingSeverity.Error, safe ? "missing_column" : "missing_column_not_null",
                safe
                    ? "Brak kolumny – zostanie dodana (NULL/wartość domyślna nie narusza danych)."
                    : "Brak kolumny NOT NULL bez wartości domyślnej – wymaga migracji.",
                expectedDesc, null,
                new RepairAction($"add-column:{t.Name}.{ec.Name}", new[] { addSql }, safe, OrdColumn, !safe), null);
            yield break;
        }

        var actualDesc =
            $"{actual.Type}{(actual.NotNull ? " NOT NULL" : "")}{(actual.Default is null ? "" : " DEFAULT " + actual.Default)}";

        if (SqlText.NormalizeType(actual.Type) != SqlText.NormalizeType(ec.Type))
        {
            yield return F(SchemaObjectType.Column, ec.Name, t.Name, DifferenceClass.Conflict, FindingSeverity.Error,
                "column_type",
                "Kolumna ma inny typ – konwersja wymaga jawnej migracji, brak automatycznej zmiany.", expectedDesc,
                actualDesc, null, ec.ReviewNote);
            yield break;
        }

        if (ec.NotNull && !actual.NotNull)
            yield return F(SchemaObjectType.Column, ec.Name, t.Name, DifferenceClass.MigrationRequired,
                FindingSeverity.Warning, "column_nullable",
                "Kolumna dopuszcza NULL, a powinna być NOT NULL (zmiana może odrzucić istniejące rekordy).",
                expectedDesc, actualDesc,
                new RepairAction($"set-not-null:{t.Name}.{ec.Name}",
                    new[] { $"ALTER TABLE {s}.{t.Name} ALTER COLUMN {SqlText.Ident(ec.Name)} SET NOT NULL" },
                    false, OrdColumn, true, true), ec.ReviewNote);
        else if (!ec.NotNull && actual.NotNull && !t.InferredFromCode)
            yield return F(SchemaObjectType.Column, ec.Name, t.Name, DifferenceClass.Conflict, FindingSeverity.Warning,
                "column_not_null",
                "Kolumna ma NOT NULL, którego aplikacja nie zakłada.", expectedDesc, actualDesc, null, ec.ReviewNote);

        // autonumeracja
        var hasSerial = actual.Default?.StartsWith("nextval(", StringComparison.OrdinalIgnoreCase) == true;
        switch (ec.Identity)
        {
            case '?' when actual.Identity == '\0' && !hasSerial:
            case 'a' or 'd' when actual.Identity == '\0':
                yield return F(SchemaObjectType.Sequence, ec.Name, t.Name, DifferenceClass.Conflict,
                    FindingSeverity.Error, "identity_missing",
                    "Kolumna nie ma autonumeracji (identity/sekwencji).", "identity", actualDesc, null, null);
                yield break;
            case 'a' or 'd' when actual.Identity != ec.Identity:
                yield return F(SchemaObjectType.Sequence, ec.Name, t.Name, DifferenceClass.CompatibleDrift,
                    FindingSeverity.Info, "identity_mode",
                    "Identity w innym trybie (ALWAYS/BY DEFAULT).", ec.Identity.ToString(), actual.Identity.ToString(),
                    null, null);
                break;
        }

        if (ec.Identity != '\0' || ec.Default is null) yield break;

        if (actual.Default is null)
            yield return F(SchemaObjectType.Column, ec.Name, t.Name, DifferenceClass.SafeRepair,
                FindingSeverity.Warning, "missing_default",
                "Brak wartości domyślnej.", ec.Default, null,
                new RepairAction($"set-default:{t.Name}.{ec.Name}",
                    new[]
                    {
                        $"ALTER TABLE {s}.{t.Name} ALTER COLUMN {SqlText.Ident(ec.Name)} SET DEFAULT {QualifyDefault(ec.Default, s)}"
                    },
                    true, OrdColumn), ec.ReviewNote);
        else if (SqlText.Normalize(actual.Default, s) != SqlText.Normalize(ec.Default, s))
            yield return F(SchemaObjectType.Column, ec.Name, t.Name, DifferenceClass.Conflict, FindingSeverity.Warning,
                "default_definition",
                "Inna wartość domyślna niż oczekiwana.", ec.Default, actual.Default, null, ec.ReviewNote);
    }

    /// <summary>Granty roli runtime dla obiektu tworzonego przez naprawę (nowa tabela nie ma jeszcze uprawnień).</summary>
    private static IEnumerable<string> GrantsFor(SchemaManifest m, string? role, bool roleExists, string objectName,
        string? sequencePrefix = null)
    {
        if (role is null || !roleExists) yield break;
        foreach (var p in m.RuntimePrivileges)
        {
            var match = p.ObjectKind switch
            {
                "function" => p.ObjectName.StartsWith(objectName, StringComparison.Ordinal) && objectName.EndsWith('('),
                "sequence" => sequencePrefix is not null &&
                              p.ObjectName.StartsWith(sequencePrefix, StringComparison.Ordinal),
                _ => p.ObjectName == objectName
            };
            if (!match) continue;
            var kind = p.ObjectKind switch { "sequence" => "SEQUENCE", "function" => "FUNCTION", _ => "TABLE" };
            yield return
                $"GRANT {p.Privileges.Replace(",", ", ")} ON {kind} {m.Schema}.{p.ObjectName} TO {SqlText.Ident(role)}";
        }
    }

    private static string QualifyDefault(string def, string schema)
    {
        return def.StartsWith("generuj_id(", StringComparison.Ordinal) ? schema + "." + def : def;
    }

    private static string QualifyReferences(string def, string schema)
    {
        return System.Text.RegularExpressions.Regex.Replace(def,
            @"REFERENCES\s+(?!" + schema + @"\.)([a-z_][a-z0-9_]*)", "REFERENCES " + schema + ".$1");
    }

    // =====================================================================================
    // Schematy rozszerzeń: rejestr własności → stan każdego obiektu (Active / Retained / brak / konflikt / nieznany).
    // =====================================================================================

    public static IEnumerable<SchemaFinding> ValidateExtensions(
        IReadOnlyList<RegistryObject> registry, IReadOnlyList<ExtensionInstallation> installations, DatabaseCatalog cat,
        Func<RegistryObject, RepairAction?>? repairFor = null)
    {
        var ext = registry.Where(r => r.ExtensionId != CoreSchemaManifest.ComponentId).ToList();

        // wielu właścicieli tego samego obiektu = konflikt
        foreach (var g in ext.GroupBy(r => (r.ObjectType, r.SchemaName, r.ParentObjectName, r.ObjectName))
                     .Where(g => g.Select(x => x.ExtensionId).Distinct().Count() > 1))
        {
            var first = g.First();
            yield return new SchemaFinding(string.Join(",", g.Select(x => x.ExtensionId).Distinct()), first.ObjectType,
                first.SchemaName,
                first.ObjectName, NullIfEmpty(first.ParentObjectName), DifferenceClass.Conflict, FindingSeverity.Error,
                "multiple_owners",
                "Obiekt ma wielu właścicieli w rejestrze – naprawa wstrzymana.");
        }

        foreach (var o in ext)
        {
            var install = installations.FirstOrDefault(i => i.ExtensionId == o.ExtensionId);
            var exists = ObjectExists(cat, o);
            var hash = CurrentHash(cat, o);
            var parent = NullIfEmpty(o.ParentObjectName);

            SchemaFinding F(DifferenceClass c, FindingSeverity sev, string code, string msg, RepairAction? fix = null,
                string? exp = null, string? act = null)
            {
                return new SchemaFinding(o.ExtensionId, o.ObjectType, o.SchemaName, o.ObjectName, parent, c, sev, code,
                    msg, exp, act,
                    fix);
            }

            switch (o.State)
            {
                case ObjectState.Retained:
                    yield return exists
                        ? F(DifferenceClass.Retained, FindingSeverity.Info, "retained",
                            "Obiekt zachowany po odinstalowaniu rozszerzenia (celowo, nie jest błędem).")
                        : F(DifferenceClass.Retained, FindingSeverity.Warning, "retained_missing",
                            "Obiekt oznaczony jako zachowany już nie istnieje w bazie.");
                    break;

                case ObjectState.PendingDelete:
                    yield return F(DifferenceClass.Conflict, FindingSeverity.Warning, "pending_delete",
                        exists
                            ? "Usuwanie obiektu zostało przerwane – obiekt nadal istnieje."
                            : "Obiekt usunięty, ale rejestr nie został zaktualizowany.");
                    break;

                case ObjectState.Conflict or ObjectState.Unknown:
                    yield return F(o.State == ObjectState.Conflict ? DifferenceClass.Conflict : DifferenceClass.Unknown,
                        FindingSeverity.Warning,
                        "registry_state", "Obiekt ma w rejestrze stan wymagający rozstrzygnięcia.");
                    break;

                default:
                    if (install?.State is InstallState.Retained or InstallState.Uninstalled)
                    {
                        yield return F(DifferenceClass.Conflict, FindingSeverity.Warning, "orphan_active",
                            "Obiekt aktywny w rejestrze, ale rozszerzenie nie jest zainstalowane.");
                        break;
                    }

                    if (!exists)
                    {
                        var fix = repairFor?.Invoke(o);
                        yield return F(DifferenceClass.Missing, FindingSeverity.Error, "extension_object_missing",
                            "Brak obiektu rozszerzenia – zostanie odtworzony przez migrację tego rozszerzenia.", fix);
                    }
                    else if (o.DefinitionHash is not null && hash is not null && hash != o.DefinitionHash)
                    {
                        yield return F(DifferenceClass.Conflict, FindingSeverity.Warning, "extension_object_changed",
                            "Definicja obiektu różni się od zarejestrowanej.", null, o.DefinitionHash, hash);
                    }

                    break;
            }
        }

        // obiekty w schematach rozszerzeń bez wpisu w rejestrze
        var extSchemas = cat.Schemas.Where(sc => sc.StartsWith("ext_", StringComparison.Ordinal)).ToList();
        foreach (var schema in extSchemas)
        {
            if (registry.All(r => !(r.ObjectType == SchemaObjectType.Schema && r.ObjectName == schema)))
                yield return new SchemaFinding("?", SchemaObjectType.Schema, schema, schema, null,
                    DifferenceClass.Unknown, FindingSeverity.Info,
                    "unknown_schema", "Schemat rozszerzenia bez wpisu w rejestrze – pozostawiony bez zmian.");

            foreach (var rel in cat.Relations.Where(r => r.Schema == schema && r.Kind is 'r' or 'p' or 'v' or 'm'))
                if (registry.All(r =>
                        !(r.SchemaName == schema && r.ObjectName == rel.Name &&
                          r.ObjectType is SchemaObjectType.Table or SchemaObjectType.View)))
                    yield return new SchemaFinding("?", SchemaObjectType.Table, schema, rel.Name, null,
                        DifferenceClass.Unknown, FindingSeverity.Info,
                        "unknown_object", "Obiekt bez właściciela w rejestrze – nie jest modyfikowany automatycznie.");
        }
    }

    private static string? NullIfEmpty(string? s)
    {
        return string.IsNullOrEmpty(s) ? null : s;
    }

    public static bool ObjectExists(DatabaseCatalog cat, RegistryObject o)
    {
        return o.ObjectType switch
        {
            SchemaObjectType.Schema => cat.Schemas.Contains(o.ObjectName),
            SchemaObjectType.Table => cat.Relation(o.SchemaName, o.ObjectName, 'r', 'p') is not null,
            SchemaObjectType.View => cat.Relation(o.SchemaName, o.ObjectName, 'v', 'm') is not null,
            SchemaObjectType.Sequence => cat.Relation(o.SchemaName, o.ObjectName, 'S') is not null,
            SchemaObjectType.Column => cat.Columns.Any(c =>
                c.Schema == o.SchemaName && c.Table == o.ParentObjectName && c.Name == o.ObjectName),
            SchemaObjectType.Index => cat.Index(o.SchemaName, o.ObjectName) is not null,
            SchemaObjectType.Constraint => cat.Constraints.Any(c =>
                c.Schema == o.SchemaName && c.Table == o.ParentObjectName && c.Name == o.ObjectName),
            SchemaObjectType.Function => cat.FunctionsNamed(o.SchemaName, o.ObjectName).Any(),
            SchemaObjectType.Trigger => cat.Trigger(o.SchemaName, o.ParentObjectName, o.ObjectName) is not null,
            SchemaObjectType.Type => cat.Enum(o.SchemaName, o.ObjectName) is not null,
            _ => false
        };
    }

    public static string? CurrentHash(DatabaseCatalog cat, RegistryObject o)
    {
        return o.ObjectType switch
        {
            SchemaObjectType.Table => cat.Relation(o.SchemaName, o.ObjectName, 'r', 'p') is null
                ? null
                : cat.TableHash(o.SchemaName, o.ObjectName),
            SchemaObjectType.Index => cat.IndexHash(o.SchemaName, o.ObjectName),
            SchemaObjectType.Column => cat.ColumnHash(o.SchemaName, o.ParentObjectName, o.ObjectName),
            _ => null
        };
    }
}