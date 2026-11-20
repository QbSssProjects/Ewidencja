/*using System.Globalization;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.Extensions.Data;

/// <summary>
/// Datasety dla eksportów: znormalizowane dane tabelaryczne (kolumny z typami + wartości kanoniczne) składane PO STRONIE HOSTA
/// z repozytorium. Rozszerzenie nie dostaje SQL-a ani modeli aplikacji, tylko gotową tabelę i tylko tych datasetów,
/// do których ma wszystkie wymagane uprawnienia. Strony są skracane tak, żeby mieściły się w ramce RPC.
/// </summary>
internal sealed class DatasetService
{
    private const int MaxPageRows = 1000;
    private const int MaxPageWeight = 400_000;     // przybliżony rozmiar strony (znaki * 2 + narzut), z zapasem na ramkę 1 MB
    private const int PagingCacheSeconds = 30;
    private const int PagingCacheMax = 8;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly (string Name, string[] Permissions)[] Catalog =
    {
        ("devices", new[] { Permissions.DevicesRead }),
        ("sets", new[] { Permissions.SetsRead }),
        ("kinds", new[] { Permissions.KindsRead }),
        ("parameters", new[] { Permissions.ParametersRead }),
        ("device-parameters", new[] { Permissions.DevicesRead, Permissions.ParametersRead }),
        ("devices-wide", new[] { Permissions.DevicesRead, Permissions.ParametersRead })
    };

    private sealed class Table
    {
        public required List<DatasetColumnDto> Columns { get; init; }
        public List<string?[]> Rows { get; } = new();
    }

    private readonly InwentarzRepository _repo;
    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTime At, Table Table)> _cache = new();

    public DatasetService(InwentarzRepository repo) => _repo = repo;

    public static string[]? RequiredPermissions(string name) => Catalog.FirstOrDefault(c => c.Name == name).Permissions;

    /// <summary>Datasety, do których rozszerzenie ma wszystkie wymagane uprawnienia (dla devices-wide tylko kolumny stałe).</summary>
    public IReadOnlyList<DatasetInfoDto> Describe(Func<string, bool> isGranted) => Catalog
        .Where(c => c.Permissions.All(isGranted))
        .Select(c => new DatasetInfoDto(c.Name, c.Permissions, FixedColumns(c.Name)))
        .ToList();

    // ---------- kolumny ----------

    private static DatasetColumnDto Col(string id, string header, DatasetColumnType type = DatasetColumnType.Text) => new(id, header, type);

    private static List<DatasetColumnDto> DeviceColumns() => new()
    {
        Col("Id", Loc.T("lbl_id")), Col("Name", Loc.T("lbl_name")), Col("Manufacturer", Loc.T("lbl_vendor")),
        Col("Model", Loc.T("lbl_model")), Col("SerialNumber", Loc.T("lbl_serial")), Col("SetId", Loc.T("ds_set_id")),
        Col("KindId", Loc.T("ds_kind_id"), DatasetColumnType.Integer), Col("KindName", Loc.T("lbl_kind"))
    };

    private static List<DatasetColumnDto> FixedColumns(string name) => name switch
    {
        "devices" or "devices-wide" => DeviceColumns(),
        "sets" => new() { Col("Id", Loc.T("lbl_id")), Col("Name", Loc.T("lbl_name")), Col("Description", Loc.T("lbl_desc")) },
        "kinds" => new()
        {
            Col("Id", Loc.T("lbl_id"), DatasetColumnType.Integer), Col("Name", Loc.T("lbl_name")),
            Col("BuiltIn", Loc.T("builtin"), DatasetColumnType.Boolean)
        },
        "parameters" => new()
        {
            Col("Id", Loc.T("lbl_id"), DatasetColumnType.Integer), Col("Name", Loc.T("lbl_name")), Col("Type", Loc.T("ds_type")),
            Col("DefaultUnit", Loc.T("ds_default_unit")), Col("MultiChoice", Loc.T("multiple"), DatasetColumnType.Boolean),
            Col("Role", Loc.T("ds_role"))
        },
        "device-parameters" => new()
        {
            Col("DeviceId", Loc.T("ds_device_id")), Col("DeviceName", Loc.T("ds_device_name")),
            Col("ParameterId", Loc.T("ds_parameter_id"), DatasetColumnType.Integer), Col("Parameter", Loc.T("ds_parameter")),
            Col("Type", Loc.T("ds_type")), Col("Value", Loc.T("ds_value")),
            Col("Number", Loc.T("ds_number"), DatasetColumnType.Number), Col("Unit", Loc.T("ds_unit"))
        },
        _ => new()
    };

    // ---------- strony ----------

    /// <returns>Strona albo (kod, komunikat) błędu: "invalid" dla złych filtrów.</returns>
    public async Task<(DatasetPageDto? Page, string? Code, string? Error)> GetPageAsync(DatasetRequest request)
    {
        var offset = Math.Max(0, request.Offset);
        var limit = Math.Clamp(request.Limit, 1, MaxPageRows);

        Table table;
        try
        {
            table = await GetTableAsync(request.Name, request.Filters, offset > 0);
        }
        catch (ArgumentException ex)
        {
            return (null, "invalid", ex.Message);
        }

        var rows = new List<IReadOnlyList<string?>>();
        var weight = 0;
        for (var i = offset; i < table.Rows.Count && rows.Count < limit; i++)
        {
            var row = table.Rows[i];
            var rowWeight = row.Sum(c => (c?.Length ?? 0) * 2 + 8);

            if (rows.Count > 0 && weight + rowWeight > MaxPageWeight) break; // reszta w następnej stronie
            weight += rowWeight;
            rows.Add(row);
        }

        return (new DatasetPageDto(request.Name, table.Columns, rows, offset, table.Rows.Count), null, null);
    }

    /// <summary>
    /// Pierwsza strona (offset 0) zawsze buduje dane od nowa, więc eksport startuje ze świeżych danych.
    /// Kolejne strony czytają tę samą migawkę z krótkiej pamięci podręcznej, więc dane nie zmieniają się w trakcie stronicowania.
    /// </summary>
    private async Task<Table> GetTableAsync(string name, IReadOnlyDictionary<string, string>? filters, bool useCache)
    {
        var key = name + "|" + string.Join(";", (filters ?? new Dictionary<string, string>()).OrderBy(f => f.Key).Select(f => $"{f.Key}={f.Value}"));

        if (useCache)
            lock (_lock)
                if (_cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromSeconds(PagingCacheSeconds))
                    return hit.Table;

        var table = await BuildAsync(name, filters);

        lock (_lock)
        {
            var expired = _cache.Where(e => DateTime.UtcNow - e.Value.At >= TimeSpan.FromSeconds(PagingCacheSeconds)).Select(e => e.Key).ToList();
            foreach (var k in expired) _cache.Remove(k);

            if (_cache.Count >= PagingCacheMax) _cache.Remove(_cache.OrderBy(e => e.Value.At).First().Key);
            _cache[key] = (DateTime.UtcNow, table);
        }

        return table;
    }

    // ---------- budowa datasetów ----------

    private async Task<Table> BuildAsync(string name, IReadOnlyDictionary<string, string>? filters)
    {
        var deviceDataset = name is "devices" or "device-parameters" or "devices-wide";
        if (!deviceDataset && filters is { Count: > 0 })
            throw new ArgumentException($"Filters are not supported for dataset '{name}'.");

        switch (name)
        {
            case "devices":
            {
                var table = new Table { Columns = DeviceColumns() };
                foreach (var d in await FilteredDevicesAsync(filters)) table.Rows.Add(DeviceCells(d));
                return table;
            }

            case "sets":
            {
                var table = new Table { Columns = FixedColumns(name) };
                foreach (var z in await _repo.ZestawyAsync()) table.Rows.Add(new[] { z.Id, z.Nazwa, z.Opis });
                return table;
            }

            case "kinds":
            {
                var table = new Table { Columns = FixedColumns(name) };
                foreach (var r in await _repo.RodzajeAsync(zWbudowanymi: true))
                    table.Rows.Add(new[] { Num(r.Id), r.Nazwa, Bool(r.Wbudowany) });
                return table;
            }

            case "parameters":
            {
                var table = new Table { Columns = FixedColumns(name) };
                foreach (var p in await _repo.DefinicjeAsync())
                    table.Rows.Add(new[] { Num(p.Id), p.Nazwa, p.Typ.ToDb(), p.JednostkaDomyslna, Bool(p.Wielokrotny), p.Rola });
                return table;
            }

            case "device-parameters":
                return await BuildDeviceParametersAsync(filters);

            case "devices-wide":
                return await BuildWideAsync(filters);

            default:
                throw new ArgumentException($"Unknown dataset '{name}'.");
        }
    }

    private async Task<List<Urzadzenie>> FilteredDevicesAsync(IReadOnlyDictionary<string, string>? filters)
    {
        var devices = await _repo.UrzadzeniaAsync();
        if (filters is null) return devices;

        foreach (var (key, value) in filters)
        {
            switch (key)
            {
                case "SetId":
                    devices = devices.Where(d => (d.ZestawId ?? "") == value).ToList(); // "" = urządzenia bez zestawu
                    break;
                case "KindId":
                    if (!long.TryParse(value, NumberStyles.Integer, Inv, out var kind)) throw new ArgumentException("KindId must be an integer.");
                    devices = devices.Where(d => d.RodzajId == kind).ToList();
                    break;
                default:
                    throw new ArgumentException($"Unsupported filter '{key}' (allowed: SetId, KindId).");
            }
        }

        return devices;
    }

    private static string?[] DeviceCells(Urzadzenie d) =>
        new[] { d.Id, d.Nazwa, d.Producent, d.Model, d.NumerSeryjny, d.ZestawId, d.RodzajId is { } k ? Num(k) : null, d.RodzajNazwa };

    private static string Num(long value) => value.ToString(Inv);
    private static string Bool(bool value) => value ? "true" : "false";
    private static string Dec(decimal value) => value.ToString("0.############", Inv);

    /// <summary>Lista wielokrotnego wyboru ma w bazie wiersz na opcję; składamy je w jedną wartość na parametr (jak w WartosciAsync).</summary>
    private static Dictionary<(string Device, long Param), WartoscRow> Merge(IEnumerable<WartoscUrzadzenia> values) => values
        .GroupBy(v => (v.UrzadzenieId, v.Wartosc.ParametrId))
        .ToDictionary(
            g => (g.Key.UrzadzenieId, g.Key.ParametrId),
            g =>
            {
                var first = g.First().Wartosc;
                if (first.Typ != TypParametru.Wybor) return first;

                var options = g.Where(v => v.Wartosc.OpcjaId.HasValue).Select(v => v.Wartosc.OpcjaId!.Value).Distinct().ToList();
                return first with { OpcjeIds = options, OpcjaId = options.Count > 0 ? options[0] : null };
            });

    private async Task<Table> BuildDeviceParametersAsync(IReadOnlyDictionary<string, string>? filters)
    {
        var devices = await FilteredDevicesAsync(filters);
        var definitions = (await _repo.DefinicjeAsync()).ToDictionary(d => d.Id);
        var options = await _repo.OpcjeAsync();
        var units = await _repo.JednostkiParametrowAsync();
        var values = Merge((await _repo.WartosciWszystkichUrzadzenAsync()).Where(v => devices.Any(d => d.Id == v.UrzadzenieId)));

        var table = new Table { Columns = FixedColumns("device-parameters") };

        foreach (var device in devices)
        {
            foreach (var ((_, paramId), w) in values.Where(v => v.Key.Device == device.Id).OrderBy(v => v.Value.Nazwa, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!w.MaWartosc || !definitions.TryGetValue(paramId, out var def)) continue;

                var unit = units.FirstOrDefault(j => j.ParametrId == paramId && j.JednostkaId == w.JednostkaId)?.Symbol;
                table.Rows.Add(new[]
                {
                    device.Id, device.Nazwa, Num(paramId), def.Nazwa, def.Typ.ToDb(),
                    Formatowanie.Wartosc(w, options, units),                 // tekst do wyświetlenia (jak na karcie PDF)
                    w.Typ == TypParametru.Liczba && w.Liczba is { } n ? Dec(n) : null,
                    w.Typ == TypParametru.Liczba ? unit : null
                });
            }
        }

        return table;
    }

    /// <summary>
    /// Urządzenia + po jednej kolumnie na parametr (tylko takie, które mają wartość u któregoś z wybranych urządzeń).
    /// Wartości są typowane: liczby przeliczone na jednostkę domyślną parametru (w nagłówku [jednostka]), pojemności w bajtach [B].
    /// </summary>
    private async Task<Table> BuildWideAsync(IReadOnlyDictionary<string, string>? filters)
    {
        var devices = await FilteredDevicesAsync(filters);
        var ids = devices.Select(d => d.Id).ToHashSet();
        var options = await _repo.OpcjeAsync();
        var units = await _repo.JednostkiParametrowAsync();
        var values = Merge((await _repo.WartosciWszystkichUrzadzenAsync()).Where(v => ids.Contains(v.UrzadzenieId)));

        var used = (await _repo.DefinicjeAsync())
            .Where(d => values.Keys.Any(k => k.Param == d.Id))
            .OrderBy(d => d.Nazwa, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var columns = DeviceColumns();
        foreach (var d in used)
        {
            var (type, header) = d.Typ switch
            {
                TypParametru.Liczba => (DatasetColumnType.Number, d.JednostkaDomyslna is null ? d.Nazwa : $"{d.Nazwa} [{d.JednostkaDomyslna}]"),
                TypParametru.Pojemnosc => (DatasetColumnType.Integer, $"{d.Nazwa} [B]"),
                TypParametru.TakNie => (DatasetColumnType.Boolean, d.Nazwa),
                TypParametru.Data => (DatasetColumnType.Date, d.Nazwa),
                _ => (DatasetColumnType.Text, d.Nazwa)
            };
            columns.Add(Col("p" + Num(d.Id), header, type));
        }

        var table = new Table { Columns = columns };
        foreach (var device in devices)
        {
            var cells = new List<string?>(DeviceCells(device));
            foreach (var d in used)
                cells.Add(values.TryGetValue((device.Id, d.Id), out var w) && w.MaWartosc ? WideCell(w, options, units) : null);

            table.Rows.Add(cells.ToArray());
        }

        return table;
    }

    private static string? WideCell(WartoscRow w, IReadOnlyList<OpcjaParametru> options, IReadOnlyList<JednostkaParametru> units)
    {
        switch (w.Typ)
        {
            case TypParametru.Liczba:
            {
                if (w.Liczba is not { } value) return null;

                // przeliczenie na jednostkę domyślną parametru (mnożnik = krotność jednostki bazowej grupy)
                var own = units.FirstOrDefault(j => j.ParametrId == w.ParametrId && j.JednostkaId == w.JednostkaId);
                var target = units.FirstOrDefault(j => j.ParametrId == w.ParametrId && j.Domyslna);
                if (own is not null && target is { Mnoznik: not 0 }) value = value * own.Mnoznik / target.Mnoznik;

                return Dec(value);
            }

            case TypParametru.Pojemnosc: return w.Bajty is { } bytes ? Num(bytes) : null;
            case TypParametru.TakNie: return w.Bool is { } b ? Bool(b) : null;
            case TypParametru.Data: return w.Data?.ToString("yyyy-MM-dd", Inv);
            case TypParametru.Wybor:
            {
                var names = w.WybraneOpcje
                    .Select(id => options.FirstOrDefault(o => o.Id == id)?.Wartosc)
                    .Where(n => n is not null)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return names.Count == 0 ? null : string.Join(", ", names);
            }

            default: return w.Tekst;
        }
    }
}*/