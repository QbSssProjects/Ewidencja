namespace EwidencjaHomeLab.Database.Schema;

/// <summary>
/// Zarezerwowany schemat metadanych hosta (ehm_meta). Nie jest przestrzenią danych rozszerzeń:
/// Gateway nigdy nie przepuszcza do niego żądań, a walidator nie traktuje go jako obiektów nieznanych.
/// </summary>
public static class MetaSchema
{
    public const string Name = "ehm_meta";
    public const string Version = "1";
    public const string BootstrapMigrationId = "meta.001.bootstrap";
    public const string ComponentId = "host-meta";

    /// <summary>Instrukcje bootstrapu. Idempotentne (IF NOT EXISTS), bo wykonują się zanim istnieje tabela blokady.</summary>
    public static IReadOnlyList<string> BootstrapStatements { get; } = new[]
    {
        "CREATE SCHEMA IF NOT EXISTS ehm_meta",

        """
        CREATE TABLE IF NOT EXISTS ehm_meta.schema_info
        (
            application_id     text PRIMARY KEY,
            schema_version     text        NOT NULL,
            schema_fingerprint text,
            provider_name      text,
            provider_version   text,
            updated_at         timestamptz NOT NULL DEFAULT now()
        )
        """,

        """
        CREATE TABLE IF NOT EXISTS ehm_meta.schema_migrations
        (
            migration_id      text        NOT NULL,
            component_id      text        NOT NULL,
            from_version      text,
            to_version        text,
            checksum          text        NOT NULL,
            applied_at        timestamptz NOT NULL DEFAULT now(),
            applied_by        text        NOT NULL,
            execution_status  text        NOT NULL
                CONSTRAINT schema_migrations_status_check
                    CHECK (execution_status IN ('Started', 'Completed', 'Failed', 'Baselined')),
            execution_details text,
            PRIMARY KEY (component_id, migration_id)
        )
        """,

        """
        CREATE TABLE IF NOT EXISTS ehm_meta.extension_installations
        (
            extension_id     text PRIMARY KEY,
            version          text        NOT NULL,
            api_version      text        NOT NULL,
            schema_name      text,
            schema_version   text        NOT NULL DEFAULT '0',
            install_state    text        NOT NULL
                CONSTRAINT extension_installations_state_check
                    CHECK (install_state IN ('Installed', 'Disabled', 'Retained', 'Uninstalled')),
            enabled          boolean     NOT NULL DEFAULT false,
            installed_at     timestamptz NOT NULL DEFAULT now(),
            updated_at       timestamptz NOT NULL DEFAULT now(),
            uninstall_policy text
                CONSTRAINT extension_installations_policy_check
                    CHECK (uninstall_policy IN ('KeepData', 'DeleteData'))
        )
        """,

        """
        CREATE TABLE IF NOT EXISTS ehm_meta.extension_schema_objects
        (
            object_id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            extension_id       text        NOT NULL,
            migration_id       text        NOT NULL,
            object_type        text        NOT NULL
                CONSTRAINT extension_schema_objects_type_check
                    CHECK (object_type IN ('Schema', 'Table', 'Column', 'Index', 'Constraint', 'Sequence', 'View',
                                           'Function', 'Trigger', 'Type')),
            schema_name        text        NOT NULL,
            object_name        text        NOT NULL,
            parent_object_name text        NOT NULL DEFAULT '',
            ownership_mode     text        NOT NULL
                CONSTRAINT extension_schema_objects_mode_check CHECK (ownership_mode IN ('Exclusive', 'SharedContribution')),
            object_state       text        NOT NULL
                CONSTRAINT extension_schema_objects_state_check
                    CHECK (object_state IN ('Active', 'Retained', 'PendingDelete', 'Unknown', 'Conflict')),
            definition_hash    text,
            created_at         timestamptz NOT NULL DEFAULT now(),
            last_verified_at   timestamptz,
            CONSTRAINT extension_schema_objects_identity_key
                UNIQUE (extension_id, object_type, schema_name, parent_object_name, object_name)
        )
        """,

        """
        CREATE TABLE IF NOT EXISTS ehm_meta.schema_repair_history
        (
            id                    bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            connection_profile_id text,
            occurred_at           timestamptz NOT NULL DEFAULT now(),
            operation             text        NOT NULL,
            findings              jsonb,
            plan                  jsonb,
            result                text        NOT NULL,
            backup_info           text,
            request_id            text,
            extension_id          text,
            details               text
        )
        """,

        """
        CREATE TABLE IF NOT EXISTS ehm_meta.migration_lock
        (
            lock_name           text PRIMARY KEY,
            holder_application  text,
            holder_instance     text,
            acquired_at         timestamptz,
            refreshed_at        timestamptz,
            expires_at          timestamptz
        )
        """,

        "INSERT INTO ehm_meta.migration_lock (lock_name) VALUES ('migrations') ON CONFLICT (lock_name) DO NOTHING"
    };

    public static IReadOnlyList<string> Tables { get; } = new[]
    {
        "schema_info", "schema_migrations", "extension_installations", "extension_schema_objects",
        "schema_repair_history",
        "migration_lock"
    };

    /// <summary>
    /// Uprawnienia konta runtime do metadanych: odczyt + zapis stanu (rejestracja, baseline, historia, blokada). Bez DDL.
    /// DELETE tylko w rejestrze obiektów (aktualizacja po zweryfikowanym usunięciu).
    /// </summary>
    public static IReadOnlyList<string> RuntimeGrantStatements(string runtimeRoleIdent)
    {
        return new[]
        {
            $"GRANT USAGE ON SCHEMA ehm_meta TO {runtimeRoleIdent}",
            $"GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA ehm_meta TO {runtimeRoleIdent}",
            $"GRANT DELETE ON ehm_meta.extension_schema_objects TO {runtimeRoleIdent}"
        };
    }
}