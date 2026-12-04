namespace EwidencjaHomeLab.Database.Schema;

/// <summary>
/// Manifest bazowej struktury EwidencjaHomeLab (Schema Core), wersja 1.
/// Źródło: eksport DDL z DataGrip (załącznik A) + to, czego faktycznie używa kod aplikacji.
/// Rozbieżności eksportu (sekcja 8.2 dokumentacji) są tu rozwiązane jawnie i opisane w notatkach:
///  • kolumna definicje_parametrow.wielokrotny – brak w eksporcie, ale używa jej CHECK i kod (InwentarzRepository.Rodzaje);
///  • generuj_id – tworzona przed tabelami, które mają ją w DEFAULT;
///  • zapisane_wyszukiwania – używana przez kod, nieobecna w eksporcie (minimalna definicja, sprawdzana łagodnie);
///  • właściciele (OWNER TO postgres) i role nie są częścią migracji – role tworzy administrator.
/// </summary>
public static class CoreSchemaManifest
{
    public const string ComponentId = "core";
    public const string ApplicationId = "EwidencjaHomeLab";
    public const string CurrentVersion = "1";
    public const string InitialMigrationId = "core.001.initial";

    private static ExpectedColumn C(string name, string type, bool nn = false, string? def = null, char identity = '\0',
        string? review = null)
    {
        return new ExpectedColumn(name, type, nn, def, identity, review);
    }

    private static ExpectedConstraint Pk(string table, string cols)
    {
        return new ExpectedConstraint($"{table}_pkey", 'p', $"PRIMARY KEY ({cols})");
    }

    private static ExpectedConstraint Uq(string name, string cols)
    {
        return new ExpectedConstraint(name, 'u', $"UNIQUE ({cols})");
    }

    private static ExpectedConstraint Ck(string name, string def)
    {
        return new ExpectedConstraint(name, 'c', $"CHECK ({def})");
    }

    private static ExpectedConstraint Fk(string name, string cols, string target, string? onDelete = null)
    {
        return new ExpectedConstraint(name, 'f',
            $"FOREIGN KEY ({cols}) REFERENCES {target}" + (onDelete is null ? "" : $" ON DELETE {onDelete}"));
    }

    public const string WielokrotnyNote =
        "Kolumny nie ma w eksporcie DDL, ale odwołuje się do niej CHECK definicje_wielokrotny_chk oraz kod aplikacji " +
        "(odczyt jako boolean NOT NULL). Na pustej bazie migracja tworzy ją jako boolean NOT NULL DEFAULT false; " +
        "w istniejącej bazie brak lub inna definicja NIE jest naprawiana automatycznie.";

    public const string MultiChoiceIndexNote =
        "Kod zapisuje listę wielokrotnego wyboru jako kilka wierszy (urzadzenie_id, parametr_id); indeks unikalny z eksportu " +
        "na to nie pozwala. Jeżeli w bazie jest inna definicja, walidator zgłasza konflikt i niczego nie zmienia.";

    public static SchemaManifest Instance { get; } = Build();

    private static SchemaManifest Build()
    {
        const string s = "public";
        const string reportTypes =
            "(typ_raportu = ANY (ARRAY['naprawa'::text, 'scrap'::text, 'status'::text, 'zmiana'::text]))";

        var tables = new List<ExpectedTable>
        {
            new("liczniki_id",
                new[]
                {
                    C("prefiks", "character(1)", true), C("dzien", "date", true), C("ostatni", "integer", true, "0")
                },
                new[] { Pk("liczniki_id", "prefiks, dzien") },
                """
                CREATE TABLE public.liczniki_id
                (
                    prefiks char              NOT NULL,
                    dzien   date              NOT NULL,
                    ostatni integer DEFAULT 0 NOT NULL,
                    PRIMARY KEY (prefiks, dzien)
                )
                """),

            new("zestawy",
                new[]
                {
                    C("id", "text", true, "generuj_id('Z'::bpchar)"), C("nazwa", "text", true), C("opis", "text"),
                    C("utworzono", "timestamp with time zone", true, "now()"), C("version", "bigint", true, "1")
                },
                new[] { Pk("zestawy", "id"), Uq("zestawy_nazwa_key", "nazwa") },
                """
                CREATE TABLE public.zestawy
                (
                    id        text                     DEFAULT public.generuj_id('Z'::bpchar) NOT NULL PRIMARY KEY,
                    nazwa     text                     NOT NULL UNIQUE,
                    opis      text,
                    utworzono timestamp with time zone DEFAULT now() NOT NULL,
                    version   bigint                   DEFAULT 1     NOT NULL
                )
                """),

            new("definicje_parametrow",
                new[]
                {
                    C("id", "bigint", true, identity: 'a'), C("nazwa", "text", true), C("typ", "typ_parametru", true),
                    C("opis", "text"), C("rola", "text"),
                    C("wielokrotny", "boolean", true, "false", review: WielokrotnyNote)
                },
                new[]
                {
                    Pk("definicje_parametrow", "id"), Uq("definicje_parametrow_nazwa_key", "nazwa"),
                    Uq("definicje_parametrow_rola_key", "rola"),
                    Ck("definicje_parametrow_rola_check", "(rola = 'status'::text)"),
                    Ck("definicje_wielokrotny_chk",
                        "((NOT wielokrotny) OR ((typ = 'wybor'::typ_parametru) AND (rola IS NULL)))")
                },
                """
                CREATE TABLE public.definicje_parametrow
                (
                    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    nazwa       text                  NOT NULL UNIQUE,
                    typ         public.typ_parametru  NOT NULL,
                    opis        text,
                    rola        text UNIQUE
                        CONSTRAINT definicje_parametrow_rola_check CHECK (rola = 'status'::text),
                    wielokrotny boolean DEFAULT false NOT NULL,
                    CONSTRAINT definicje_wielokrotny_chk
                        CHECK ((NOT wielokrotny) OR ((typ = 'wybor'::public.typ_parametru) AND (rola IS NULL)))
                )
                """,
                WielokrotnyNote),

            new("opcje_parametrow",
                new[]
                {
                    C("id", "bigint", true, identity: 'a'), C("parametr_id", "bigint", true),
                    C("wartosc", "text", true), C("typ_raportu", "text")
                },
                new[]
                {
                    Pk("opcje_parametrow", "id"),
                    Fk("opcje_parametrow_parametr_id_fkey", "parametr_id", "definicje_parametrow(id)", "CASCADE"),
                    Ck("opcje_parametrow_typ_raportu_check", reportTypes),
                    Uq("opcje_parametrow_parametr_id_wartosc_key", "parametr_id, wartosc")
                },
                """
                CREATE TABLE public.opcje_parametrow
                (
                    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    parametr_id bigint NOT NULL REFERENCES public.definicje_parametrow ON DELETE CASCADE,
                    wartosc     text   NOT NULL,
                    typ_raportu text
                        CONSTRAINT opcje_parametrow_typ_raportu_check
                            CHECK (typ_raportu = ANY (ARRAY ['naprawa'::text, 'scrap'::text, 'status'::text, 'zmiana'::text])),
                    UNIQUE (parametr_id, wartosc)
                )
                """),

            new("rodzaje_urzadzen",
                new[]
                {
                    C("id", "bigint", true, identity: 'a'), C("nazwa", "text", true),
                    C("wbudowany", "boolean", true, "false")
                },
                new[] { Pk("rodzaje_urzadzen", "id"), Uq("rodzaje_urzadzen_nazwa_key", "nazwa") },
                """
                CREATE TABLE public.rodzaje_urzadzen
                (
                    id        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    nazwa     text                  NOT NULL UNIQUE,
                    wbudowany boolean DEFAULT false NOT NULL
                )
                """),

            new("urzadzenia",
                new[]
                {
                    C("id", "text", true, "generuj_id('U'::bpchar)"), C("nazwa", "text", true), C("producent", "text"),
                    C("model", "text"), C("numer_seryjny", "text"), C("zestaw_id", "text"),
                    C("utworzono", "timestamp with time zone", true, "now()"), C("rodzaj_id", "bigint"),
                    C("version", "bigint", true, "1")
                },
                new[]
                {
                    Pk("urzadzenia", "id"),
                    Fk("urzadzenia_zestaw_id_fkey", "zestaw_id", "zestawy(id)", "SET NULL"),
                    Fk("urzadzenia_rodzaj_id_fkey", "rodzaj_id", "rodzaje_urzadzen(id)", "SET NULL")
                },
                """
                CREATE TABLE public.urzadzenia
                (
                    id            text DEFAULT public.generuj_id('U'::bpchar) NOT NULL PRIMARY KEY,
                    nazwa         text NOT NULL,
                    producent     text,
                    model         text,
                    numer_seryjny text,
                    zestaw_id     text REFERENCES public.zestawy ON DELETE SET NULL,
                    utworzono     timestamp with time zone DEFAULT now() NOT NULL,
                    rodzaj_id     bigint REFERENCES public.rodzaje_urzadzen ON DELETE SET NULL,
                    version       bigint DEFAULT 1 NOT NULL
                )
                """),

            new("rodzaje_parametry",
                new[] { C("rodzaj_id", "bigint", true), C("parametr_id", "bigint", true) },
                new[]
                {
                    Pk("rodzaje_parametry", "rodzaj_id, parametr_id"),
                    Fk("rodzaje_parametry_rodzaj_id_fkey", "rodzaj_id", "rodzaje_urzadzen(id)", "CASCADE"),
                    Fk("rodzaje_parametry_parametr_id_fkey", "parametr_id", "definicje_parametrow(id)", "CASCADE")
                },
                """
                CREATE TABLE public.rodzaje_parametry
                (
                    rodzaj_id   bigint NOT NULL REFERENCES public.rodzaje_urzadzen ON DELETE CASCADE,
                    parametr_id bigint NOT NULL REFERENCES public.definicje_parametrow ON DELETE CASCADE,
                    PRIMARY KEY (rodzaj_id, parametr_id)
                )
                """),

            new("jednostki",
                new[]
                {
                    C("id", "bigint", true, identity: 'a'), C("symbol", "text", true), C("nazwa", "text"),
                    C("grupa", "text"),
                    C("mnoznik", "numeric", true, "1")
                },
                new[]
                {
                    Pk("jednostki", "id"), Uq("jednostki_symbol_key", "symbol"),
                    Ck("jednostki_mnoznik_check", "(mnoznik > (0)::numeric)")
                },
                """
                CREATE TABLE public.jednostki
                (
                    id      bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    symbol  text              NOT NULL UNIQUE,
                    nazwa   text,
                    grupa   text,
                    mnoznik numeric DEFAULT 1 NOT NULL CONSTRAINT jednostki_mnoznik_check CHECK (mnoznik > (0)::numeric)
                )
                """),

            new("parametry_jednostki",
                new[]
                {
                    C("parametr_id", "bigint", true), C("jednostka_id", "bigint", true),
                    C("domyslna", "boolean", true, "false")
                },
                new[]
                {
                    Pk("parametry_jednostki", "parametr_id, jednostka_id"),
                    Fk("parametry_jednostki_parametr_id_fkey", "parametr_id", "definicje_parametrow(id)", "CASCADE"),
                    Fk("parametry_jednostki_jednostka_id_fkey", "jednostka_id", "jednostki(id)", "RESTRICT")
                },
                """
                CREATE TABLE public.parametry_jednostki
                (
                    parametr_id  bigint                NOT NULL REFERENCES public.definicje_parametrow ON DELETE CASCADE,
                    jednostka_id bigint                NOT NULL REFERENCES public.jednostki ON DELETE RESTRICT,
                    domyslna     boolean DEFAULT false NOT NULL,
                    PRIMARY KEY (parametr_id, jednostka_id)
                )
                """),

            new("wartosci_parametrow",
                new[]
                {
                    C("id", "bigint", true, identity: 'a'), C("urzadzenie_id", "text"), C("zestaw_id", "text"),
                    C("parametr_id", "bigint", true), C("w_tekst", "text"), C("w_liczba", "numeric"),
                    C("w_bajty", "bigint"),
                    C("w_bool", "boolean"), C("w_data", "date"), C("w_opcja_id", "bigint"),
                    C("w_jednostka_id", "bigint")
                },
                new[]
                {
                    Pk("wartosci_parametrow", "id"),
                    Fk("wartosci_parametrow_urzadzenie_id_fkey", "urzadzenie_id", "urzadzenia(id)", "CASCADE"),
                    Fk("wartosci_parametrow_zestaw_id_fkey", "zestaw_id", "zestawy(id)", "CASCADE"),
                    Fk("wartosci_parametrow_parametr_id_fkey", "parametr_id", "definicje_parametrow(id)", "RESTRICT"),
                    Fk("wartosci_parametrow_w_opcja_id_fkey", "w_opcja_id", "opcje_parametrow(id)"),
                    Fk("fk_wartosc_jednostka", "parametr_id, w_jednostka_id",
                        "parametry_jednostki(parametr_id, jednostka_id)"),
                    Ck("wartosci_parametrow_check", "(num_nonnulls(urzadzenie_id, zestaw_id) = 1)"),
                    Ck("wartosci_parametrow_check1",
                        "(num_nonnulls(w_tekst, w_liczba, w_bajty, w_bool, w_data, w_opcja_id) = 1)")
                },
                """
                CREATE TABLE public.wartosci_parametrow
                (
                    id             bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    urzadzenie_id  text REFERENCES public.urzadzenia ON DELETE CASCADE,
                    zestaw_id      text REFERENCES public.zestawy ON DELETE CASCADE,
                    parametr_id    bigint NOT NULL REFERENCES public.definicje_parametrow ON DELETE RESTRICT,
                    w_tekst        text,
                    w_liczba       numeric,
                    w_bajty        bigint,
                    w_bool         boolean,
                    w_data         date,
                    w_opcja_id     bigint REFERENCES public.opcje_parametrow,
                    w_jednostka_id bigint,
                    CONSTRAINT fk_wartosc_jednostka FOREIGN KEY (parametr_id, w_jednostka_id) REFERENCES public.parametry_jednostki,
                    CONSTRAINT wartosci_parametrow_check CHECK (num_nonnulls(urzadzenie_id, zestaw_id) = 1),
                    CONSTRAINT wartosci_parametrow_check1 CHECK (num_nonnulls(w_tekst, w_liczba, w_bajty, w_bool, w_data, w_opcja_id) = 1)
                )
                """),

            new("raporty",
                new[]
                {
                    C("id", "bigint", true, identity: 'a'), C("numer", "text"), C("obiekt_id", "text", true),
                    C("typ", "text", true),
                    C("stan", "text", true, "'szkic'::text"), C("tytul", "text", true, "''::text"), C("opis", "text"),
                    C("wykonawca", "text"), C("uwagi", "text"),
                    C("utworzono", "timestamp with time zone", true, "now()"),
                    C("wygenerowano", "timestamp with time zone"), C("wygasa", "timestamp with time zone"),
                    C("pdf", "bytea")
                },
                new[]
                {
                    Pk("raporty", "id"), Uq("raporty_numer_key", "numer"),
                    Ck("raporty_typ_check",
                        "(typ = ANY (ARRAY['naprawa'::text, 'scrap'::text, 'status'::text, 'zmiana'::text]))"),
                    Ck("raporty_stan_check", "(stan = ANY (ARRAY['szkic'::text, 'gotowy'::text]))"),
                    Ck("raporty_check",
                        "((stan = 'szkic'::text) OR ((numer IS NOT NULL) AND (pdf IS NOT NULL) AND (wygenerowano IS NOT NULL) AND (wygasa IS NOT NULL)))")
                },
                """
                CREATE TABLE public.raporty
                (
                    id           bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    numer        text UNIQUE,
                    obiekt_id    text NOT NULL,
                    typ          text NOT NULL
                        CONSTRAINT raporty_typ_check CHECK (typ = ANY (ARRAY ['naprawa'::text, 'scrap'::text, 'status'::text, 'zmiana'::text])),
                    stan         text DEFAULT 'szkic'::text NOT NULL
                        CONSTRAINT raporty_stan_check CHECK (stan = ANY (ARRAY ['szkic'::text, 'gotowy'::text])),
                    tytul        text DEFAULT ''::text NOT NULL,
                    opis         text,
                    wykonawca    text,
                    uwagi        text,
                    utworzono    timestamp with time zone DEFAULT now() NOT NULL,
                    wygenerowano timestamp with time zone,
                    wygasa       timestamp with time zone,
                    pdf          bytea,
                    CONSTRAINT raporty_check CHECK ((stan = 'szkic'::text) OR
                        ((numer IS NOT NULL) AND (pdf IS NOT NULL) AND (wygenerowano IS NOT NULL) AND (wygasa IS NOT NULL)))
                )
                """),

            new("zmiany",
                new[]
                {
                    C("id", "bigint", true, identity: 'a'), C("raport_id", "bigint", true), C("pole", "text", true),
                    C("stara", "text"), C("nowa", "text"), C("zapisano", "timestamp with time zone", true, "now()")
                },
                new[] { Pk("zmiany", "id"), Fk("zmiany_raport_id_fkey", "raport_id", "raporty(id)", "CASCADE") },
                """
                CREATE TABLE public.zmiany
                (
                    id        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    raport_id bigint NOT NULL REFERENCES public.raporty ON DELETE CASCADE,
                    pole      text NOT NULL,
                    stara     text,
                    nowa      text,
                    zapisano  timestamp with time zone DEFAULT now() NOT NULL
                )
                """),

            Archive("urzadzenia_archiwum"),
            Archive("zestawy_archiwum"),

            new("zapisane_wyszukiwania",
                    new[]
                    {
                        C("id", "bigint", true, identity: '?'), C("nazwa", "text", true), C("definicja", "jsonb", true)
                    },
                    new[] { Pk("zapisane_wyszukiwania", "id"), Uq("zapisane_wyszukiwania_nazwa_key", "nazwa") },
                    """
                    CREATE TABLE public.zapisane_wyszukiwania
                    (
                        id        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                        nazwa     text  NOT NULL UNIQUE,
                        definicja jsonb NOT NULL
                    )
                    """,
                    "Tabela używana przez kod (InwentarzRepository.Wyszukiwanie), nieobecna w eksporcie DDL. " +
                    "Sprawdzane są tylko kolumny i unikalność, z których korzysta kod.")
                { InferredFromCode = true }
        };

        var indexes = new List<ExpectedIndex>
        {
            new("idx_urzadzenia_zestaw", "urzadzenia",
                "CREATE INDEX idx_urzadzenia_zestaw ON urzadzenia USING btree (zestaw_id)"),
            new("idx_urzadzenia_rodzaj", "urzadzenia",
                "CREATE INDEX idx_urzadzenia_rodzaj ON urzadzenia USING btree (rodzaj_id)"),
            new("uq_rodzaj_wbudowany", "rodzaje_urzadzen",
                "CREATE UNIQUE INDEX uq_rodzaj_wbudowany ON rodzaje_urzadzen USING btree ((true)) WHERE wbudowany"),
            new("uq_wartosc_urzadzenie", "wartosci_parametrow",
                "CREATE UNIQUE INDEX uq_wartosc_urzadzenie ON wartosci_parametrow USING btree (urzadzenie_id, parametr_id) WHERE (urzadzenie_id IS NOT NULL)",
                MultiChoiceIndexNote),
            new("uq_wartosc_zestaw", "wartosci_parametrow",
                "CREATE UNIQUE INDEX uq_wartosc_zestaw ON wartosci_parametrow USING btree (zestaw_id, parametr_id) WHERE (zestaw_id IS NOT NULL)",
                MultiChoiceIndexNote),
            new("uq_parametr_domyslna", "parametry_jednostki",
                "CREATE UNIQUE INDEX uq_parametr_domyslna ON parametry_jednostki USING btree (parametr_id) WHERE domyslna"),
            new("idx_raporty_obiekt", "raporty", "CREATE INDEX idx_raporty_obiekt ON raporty USING btree (obiekt_id)"),
            new("idx_raporty_wygasa", "raporty",
                "CREATE INDEX idx_raporty_wygasa ON raporty USING btree (wygasa) WHERE (stan = 'gotowy'::text)"),
            new("idx_zmiany_raport", "zmiany", "CREATE INDEX idx_zmiany_raport ON zmiany USING btree (raport_id)")
        };

        var functions = new List<ExpectedFunction>
        {
            new("generuj_id", "p_prefiks character", "p_prefiks character", "text", "plpgsql", """

                DECLARE
                    v_nr INT;
                BEGIN
                    INSERT INTO liczniki_id AS l (prefiks, dzien, ostatni)
                    VALUES (p_prefiks, current_date, 1)
                    ON CONFLICT (prefiks, dzien)
                        DO UPDATE SET ostatni = l.ostatni + 1
                    RETURNING l.ostatni INTO v_nr;

                    RETURN p_prefiks || '/' || v_nr || '/' || to_char(current_date, 'DD/MM/YYYY');
                END;

                """) { RequiredBeforeTables = true },

            new("sprawdz_typ_wartosci", "", "", "trigger", "plpgsql", """

                                                                      DECLARE
                                                                          v_typ typ_parametru;
                                                                      BEGIN
                                                                          SELECT typ INTO v_typ FROM definicje_parametrow WHERE id = NEW.parametr_id;

                                                                          IF (v_typ = 'tekst'     AND NEW.w_tekst  IS NULL)
                                                                              OR (v_typ = 'liczba'    AND NEW.w_liczba IS NULL)
                                                                              OR (v_typ = 'pojemnosc' AND NEW.w_bajty  IS NULL)
                                                                              OR (v_typ = 'tak_nie'   AND NEW.w_bool   IS NULL)
                                                                              OR (v_typ = 'data'      AND NEW.w_data   IS NULL)
                                                                              OR (v_typ = 'wybor'     AND NEW.w_opcja_id IS NULL) THEN
                                                                              RAISE EXCEPTION 'Wartość nie pasuje do typu parametru (%)', v_typ;
                                                                          END IF;

                                                                          IF v_typ = 'wybor' AND NOT EXISTS (
                                                                              SELECT 1 FROM opcje_parametrow
                                                                              WHERE id = NEW.w_opcja_id AND parametr_id = NEW.parametr_id
                                                                          ) THEN
                                                                              RAISE EXCEPTION 'Opcja nie należy do tego parametru';
                                                                          END IF;

                                                                          RETURN NEW;
                                                                      END;

                                                                      """),

            new("na_bajty", "ilosc numeric, jednostka text", "ilosc numeric, jednostka text", "bigint", "sql", """

                SELECT (ilosc * CASE upper(jednostka)
                                    WHEN 'B'  THEN 1::NUMERIC
                                    WHEN 'KB' THEN 1024::NUMERIC
                                    WHEN 'MB' THEN 1024::NUMERIC ^ 2
                                    WHEN 'GB' THEN 1024::NUMERIC ^ 3
                                    WHEN 'TB' THEN 1024::NUMERIC ^ 4
                    END)::BIGINT;

                """, "IMMUTABLE"),

            new("chron_wbudowany_rodzaj", "", "", "trigger", "plpgsql", """

                                                                        BEGIN
                                                                            IF TG_OP = 'DELETE' THEN
                                                                                IF OLD.wbudowany THEN
                                                                                    RAISE EXCEPTION 'Wbudowanego rodzaju "%" nie można usunąć.', OLD.nazwa;
                                                                                END IF;
                                                                                RETURN OLD;
                                                                            END IF;

                                                                            IF OLD.wbudowany AND (NEW.nazwa <> OLD.nazwa OR NOT NEW.wbudowany) THEN
                                                                                RAISE EXCEPTION 'Wbudowanego rodzaju "%" nie można zmienić.', OLD.nazwa;
                                                                            END IF;
                                                                            RETURN NEW;
                                                                        END;

                                                                        """),

            new("usun_wygasle_raporty", "", "", "integer", "sql", """

                                                                  WITH usuniete AS (
                                                                      DELETE FROM raporty WHERE stan = 'gotowy' AND wygasa <= now() RETURNING id
                                                                  )
                                                                  SELECT count(*)::integer FROM usuniete;

                                                                  """),

            new("chron_parametr_rolowy", "", "", "trigger", "plpgsql", """

                                                                       BEGIN
                                                                           IF TG_OP = 'DELETE' THEN
                                                                               IF OLD.rola IS NOT NULL THEN
                                                                                   RAISE EXCEPTION 'Parametru wbudowanego "%" nie można usunąć.', OLD.nazwa;
                                                                               END IF;
                                                                               RETURN OLD;
                                                                           END IF;

                                                                           IF OLD.rola IS NOT NULL AND (NEW.typ <> OLD.typ OR NEW.rola IS DISTINCT FROM OLD.rola) THEN
                                                                               RAISE EXCEPTION 'Typu ani roli parametru wbudowanego "%" nie można zmienić.', OLD.nazwa;
                                                                           END IF;
                                                                           RETURN NEW;
                                                                       END;

                                                                       """),

            new("ustaw_domyslny_status", "", "", "trigger", "plpgsql", """

                                                                       BEGIN
                                                                           INSERT INTO wartosci_parametrow (urzadzenie_id, parametr_id, w_opcja_id)
                                                                           SELECT NEW.id, d.id, o.id
                                                                           FROM definicje_parametrow d
                                                                                    JOIN opcje_parametrow o ON o.parametr_id = d.id AND o.wartosc = 'Sprawny'
                                                                           WHERE d.rola = 'status';
                                                                           RETURN NEW;
                                                                       END;

                                                                       """),

            new("urzadzenia_bump_version", "", "", "trigger", "plpgsql", """

                                                                         BEGIN
                                                                             NEW.version := OLD.version + 1;
                                                                             RETURN NEW;
                                                                         END;

                                                                         """),

            new("zestawy_bump_version", "", "", "trigger", "plpgsql", """

                                                                      BEGIN
                                                                          NEW.version := OLD.version + 1;
                                                                          RETURN NEW;
                                                                      END;

                                                                      """)
        };

        var triggers = new List<ExpectedTrigger>
        {
            new("trg_sprawdz_typ", "wartosci_parametrow", "sprawdz_typ_wartosci", "BEFORE",
                new[] { "INSERT", "UPDATE" }),
            new("trg_chron_wbudowany", "rodzaje_urzadzen", "chron_wbudowany_rodzaj", "BEFORE",
                new[] { "UPDATE", "DELETE" }),
            new("trg_chron_parametr_rolowy", "definicje_parametrow", "chron_parametr_rolowy", "BEFORE",
                new[] { "UPDATE", "DELETE" }),
            new("trg_domyslny_status", "urzadzenia", "ustaw_domyslny_status", "AFTER", new[] { "INSERT" }),
            new("trg_urzadzenia_version", "urzadzenia", "urzadzenia_bump_version", "BEFORE", new[] { "UPDATE" }),
            new("trg_zestawy_version", "zestawy", "zestawy_bump_version", "BEFORE", new[] { "UPDATE" })
        };

        var views = new List<ExpectedView>
        {
            new("v_parametry", new[] { "obiekt_id", "parametr", "typ", "wartosc" }, """
                CREATE VIEW public.v_parametry(obiekt_id, parametr, typ, wartosc) AS
                SELECT COALESCE(w.urzadzenie_id, w.zestaw_id) AS obiekt_id,
                       d.nazwa                                AS parametr,
                       d.typ,
                       CASE d.typ
                           WHEN 'tekst'::public.typ_parametru THEN w.w_tekst
                           WHEN 'liczba'::public.typ_parametru THEN w.w_liczba::text || COALESCE(' '::text || j.symbol, ''::text)
                           WHEN 'pojemnosc'::public.typ_parametru THEN pg_size_pretty(w.w_bajty)
                           WHEN 'tak_nie'::public.typ_parametru THEN
                               CASE
                                   WHEN w.w_bool THEN 'tak'::text
                                   ELSE 'nie'::text
                                   END
                           WHEN 'data'::public.typ_parametru THEN to_char(w.w_data::timestamp with time zone, 'DD/MM/YYYY'::text)
                           WHEN 'wybor'::public.typ_parametru THEN o.wartosc
                           ELSE NULL::text
                           END                                AS wartosc
                FROM public.wartosci_parametrow w
                         JOIN public.definicje_parametrow d ON d.id = w.parametr_id
                         LEFT JOIN public.opcje_parametrow o ON o.id = w.w_opcja_id
                         LEFT JOIN public.jednostki j ON j.id = w.w_jednostka_id
                """)
        };

        const string dml = "SELECT,INSERT,UPDATE,DELETE";
        var privileges = new List<ExpectedPrivilege>();
        foreach (var t in new[]
                 {
                     "liczniki_id", "zestawy", "definicje_parametrow", "opcje_parametrow", "rodzaje_urzadzen",
                     "urzadzenia",
                     "rodzaje_parametry", "jednostki", "parametry_jednostki", "wartosci_parametrow", "raporty",
                     "zmiany",
                     "zapisane_wyszukiwania"
                 })
            privileges.Add(new ExpectedPrivilege("table", t, dml));

        // archiwa: eksport nie ma dla nich grantów, a usunięcie urządzenia z rozszerzenia dopisuje migawkę (INSERT + nextval)
        privileges.Add(new ExpectedPrivilege("table", "urzadzenia_archiwum", "SELECT,INSERT"));
        privileges.Add(new ExpectedPrivilege("table", "zestawy_archiwum", "SELECT,INSERT"));
        privileges.Add(new ExpectedPrivilege("sequence", "urzadzenia_archiwum_lp_seq", "USAGE"));
        privileges.Add(new ExpectedPrivilege("sequence", "zestawy_archiwum_lp_seq", "USAGE"));
        privileges.Add(new ExpectedPrivilege("table", "v_parametry", "SELECT"));
        privileges.Add(new ExpectedPrivilege("function", "generuj_id(character)", "EXECUTE"));
        privileges.Add(new ExpectedPrivilege("function", "na_bajty(numeric, text)", "EXECUTE"));
        privileges.Add(new ExpectedPrivilege("function", "usun_wygasle_raporty()", "EXECUTE"));

        return new SchemaManifest
        {
            ComponentId = ComponentId,
            Schema = s,
            Version = CurrentVersion,
            Enums = new[]
            {
                new ExpectedEnum("typ_parametru", new[] { "tekst", "liczba", "wybor", "pojemnosc", "tak_nie", "data" })
            },
            Tables = tables,
            Indexes = indexes,
            Functions = functions,
            Triggers = triggers,
            Views = views,
            RuntimePrivileges = privileges
        };
    }

    private static ExpectedTable Archive(string name)
    {
        return new ExpectedTable(name,
            new[]
            {
                C("lp", "bigint", true, $"nextval('{name}_lp_seq'::regclass)"), C("id", "text", true),
                C("migawka", "jsonb", true),
                C("usunieto", "timestamp with time zone", true, "now()"), C("rozszerzenie_id", "text", true),
                C("powod", "text")
            },
            new[] { Pk(name, "lp") },
            $"""
             CREATE TABLE public.{name}
             (
                 lp              bigserial PRIMARY KEY,
                 id              text                                   NOT NULL,
                 migawka         jsonb                                  NOT NULL,
                 usunieto        timestamp with time zone DEFAULT now() NOT NULL,
                 rozszerzenie_id text                                   NOT NULL,
                 powod           text
             )
             """);
    }
}