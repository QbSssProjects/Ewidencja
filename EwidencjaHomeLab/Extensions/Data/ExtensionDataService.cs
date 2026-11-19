using System.Text.Json;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Models;
using YBNpgsql;
using System.Globalization;

namespace EwidencjaHomeLab.Extensions.Data;

/// <summary>
/// Application Service dla rozszerzeń: jedyne miejsce, w którym żądania addonów dotykają InwentarzRepository.
/// Nie ma tu SQL-a z danych rozszerzenia: pola mapuje host, a zapisy są warunkowe (wersja rekordu).
/// Zmiany idą do RejestrZmian z identyfikatorem addonu, usunięcia do archiwum.
/// </summary>
internal sealed class ExtensionDataService
{
    private readonly InwentarzRepository _repo;
    private readonly RejestrZmian _rejestr;

    public ExtensionDataService(InwentarzRepository repo, RejestrZmian rejestr)
    {
        _repo = repo;
        _rejestr = rejestr;
    }

    /// <summary>Po udanym zapisie (zbiór, id rekordu): host odświeża widoki.</summary>
    public Action<string, string?>? AfterWrite { get; set; }

    private static DeviceDto ToDto(UrzadzenieZWersja x) => new(
        x.Urzadzenie.Id, x.Urzadzenie.Nazwa, x.Urzadzenie.Producent, x.Urzadzenie.Model, x.Urzadzenie.NumerSeryjny,
        x.Urzadzenie.ZestawId, x.Urzadzenie.RodzajId, x.Urzadzenie.RodzajNazwa, x.Wersja);

    private static string? Nz(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public async Task<IReadOnlyList<DeviceDto>> ListDevicesAsync() =>
        (await _repo.UrzadzeniaZWersjaAsync()).Select(ToDto).ToList();

    public async Task<DeviceDto?> GetDeviceAsync(string id) =>
        (await _repo.UrzadzeniaZWersjaAsync()).Where(x => x.Urzadzenie.Id == id).Select(ToDto).FirstOrDefault();

    public async Task<IReadOnlyList<SetDto>> ListSetsAsync() =>
        (await _repo.ZestawyZWersjaAsync())
        .Select(z => new SetDto(z.Zestaw.Id, z.Zestaw.Nazwa, z.Zestaw.Opis, z.Wersja)).ToList();

    public async Task<OperationResult> CreateDeviceAsync(CreateDeviceRequest r)
    {
        try
        {
            var id = await _repo.DodajUrzadzenieAsync(
                r.Name.Trim(), Nz(r.Manufacturer), Nz(r.Model), Nz(r.SerialNumber), Nz(r.SetId), r.KindId);

            AfterWrite?.Invoke("devices", id);
            return OperationResult.Ok(id);
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }

    public async Task<OperationResult> UpdateDeviceAsync(string extensionId, UpdateDeviceRequest r)
    {
        try
        {
            var current = (await _repo.UrzadzeniaZWersjaAsync()).FirstOrDefault(x => x.Urzadzenie.Id == r.DeviceId);
            if (current is null) return OperationResult.Failure("not_found", "Device does not exist.");
            if (current.Wersja != r.ExpectedVersion)
                return OperationResult.Failure("conflict", "The record was changed by someone else.");

            var s = current.Urzadzenie;
            var ch = new Dictionary<string, JsonElement>(r.Changes, StringComparer.OrdinalIgnoreCase);

            string? Text(string key, string? now) =>
                ch.TryGetValue(key, out var e) ? (e.ValueKind == JsonValueKind.Null ? null : Nz(e.GetString())) : now;

            var name = Text("Name", s.Nazwa) ?? s.Nazwa;
            var manufacturer = Text("Manufacturer", s.Producent);
            var model = Text("Model", s.Model);
            var serial = Text("SerialNumber", s.NumerSeryjny);
            var setId = Text("SetId", s.ZestawId);
            var kindId = ch.TryGetValue("KindId", out var k)
                ? (k.ValueKind == JsonValueKind.Null ? (long?)null : k.GetInt64())
                : s.RodzajId;

            // warunkowy UPDATE: 0 wierszy = ktoś zmienił rekord między odczytem a zapisem
            var rows = await _repo.ZapiszUrzadzenieWarunkowoAsync(
                r.DeviceId, r.ExpectedVersion, name, manufacturer, model, serial, setId, kindId);
            if (rows == 0) return OperationResult.Failure("conflict", "The record was changed by someone else.");

            // identyczny diff jak z formularza aplikacji, podpisany identyfikatorem addonu
            var kinds = await _repo.RodzajeAsync(zWbudowanymi: false);
            var sets = await _repo.ZestawyAsync();
            string? Kind(long? id) => id is null ? null : kinds.FirstOrDefault(x => x.Id == id)?.Nazwa;
            string? Set(string? id) => id is null ? null : sets.FirstOrDefault(x => x.Id == id)?.Etykieta ?? id;

            var changes = new List<Zmiana>();

            void Diff(string label, string? before, string? after)
            {
                if (Nz(before) != Nz(after)) changes.Add(new Zmiana(label, Nz(before), Nz(after)));
            }

            Diff(Loc.T("lbl_name"), s.Nazwa, name);
            Diff(Loc.T("lbl_kind"), s.RodzajNazwa, Kind(kindId));
            Diff(Loc.T("lbl_vendor"), s.Producent, manufacturer);
            Diff(Loc.T("lbl_model"), s.Model, model);
            Diff(Loc.T("lbl_serial"), s.NumerSeryjny, serial);
            Diff(Loc.T("lbl_set"), Set(s.ZestawId), Set(setId));

            await _rejestr.ZglosAsync(r.DeviceId, "zmiana", changes, extensionId);

            AfterWrite?.Invoke("devices", r.DeviceId);
            return OperationResult.Ok(r.DeviceId);
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }


    public async Task<OperationResult> CreateSetAsync(CreateSetRequest r)
    {
        try
        {
            var id = await _repo.DodajZestawAsync(r.Name.Trim(), Nz(r.Description));
            AfterWrite?.Invoke("sets", id);
            return OperationResult.Ok(id);
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }

    public async Task<OperationResult> UpdateSetAsync(string extensionId, UpdateSetRequest r)
    {
        try
        {
            var current = (await _repo.ZestawyZWersjaAsync()).FirstOrDefault(x => x.Zestaw.Id == r.SetId);
            if (current is null) return OperationResult.Failure("not_found", "Set does not exist.");
            if (current.Wersja != r.ExpectedVersion)
                return OperationResult.Failure("conflict", "The record was changed by someone else.");

            var s = current.Zestaw;
            var ch = new Dictionary<string, JsonElement>(r.Changes, StringComparer.OrdinalIgnoreCase);

            string? Text(string key, string? now) =>
                ch.TryGetValue(key, out var e) ? (e.ValueKind == JsonValueKind.Null ? null : Nz(e.GetString())) : now;

            var name = Text("Name", s.Nazwa) ?? s.Nazwa;
            var description = Text("Description", s.Opis);

            if (await _repo.ZapiszZestawWarunkowoAsync(r.SetId, r.ExpectedVersion, name, description) == 0)
                return OperationResult.Failure("conflict", "The record was changed by someone else.");

            var changes = new List<Zmiana>();
            if (Nz(s.Nazwa) != Nz(name)) changes.Add(new Zmiana(Loc.T("lbl_name"), Nz(s.Nazwa), Nz(name)));
            if (Nz(s.Opis) != Nz(description)) changes.Add(new Zmiana(Loc.T("lbl_desc"), Nz(s.Opis), Nz(description)));

            await _rejestr.ZglosAsync(r.SetId, "zmiana", changes, extensionId);

            AfterWrite?.Invoke("sets", r.SetId);
            return OperationResult.Ok(r.SetId);
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }

    public async Task<OperationResult> DeleteSetAsync(string extensionId, DeleteSetRequest r)
    {
        try
        {
            var current = (await _repo.ZestawyZWersjaAsync()).FirstOrDefault(x => x.Zestaw.Id == r.SetId);
            if (current is null) return OperationResult.Failure("not_found", "Set does not exist.");
            if (current.Wersja != r.ExpectedVersion)
                return OperationResult.Failure("conflict", "The record was changed by someone else.");

            // usuwamy tylko puste zestawy: rozszerzenie nie ma jak "przy okazji" rozmontować sprzętu
            if (await _repo.LiczbaUrzadzenWZestawieAsync(r.SetId) > 0)
                return OperationResult.Failure("conflict", "The set still contains devices.");

            var reason = r.Reason is { Length: > 500 } ? r.Reason[..500] : r.Reason;
            if (!await _repo.ArchiwizujIUsunZestawAsync(r.SetId, r.ExpectedVersion, extensionId, reason))
                return OperationResult.Failure("conflict", "The record was changed by someone else.");

            AfterWrite?.Invoke("sets", null);
            return OperationResult.Ok(r.SetId);
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }

// ---------- wartości parametrów ----------

    /// <summary>
    /// Ustawia wartości wskazanych parametrów urządzenia lub zestawu. Reguły: parametr musi istnieć i być przypisany do rodzaju obiektu,
    /// parametry z rolą (status: naprawa, złomowanie) są zablokowane, wartości są parsowane wg typu parametru (wszystko albo nic).
    /// Zmiana trafia do rejestru zmian z identyfikatorem addonu.
    /// </summary>
    public async Task<OperationResult> SetParameterValuesAsync(string extensionId, SetParameterValuesRequest r)
    {
        try
        {
            var device = r.Target == "device";
            long? kindId;

            if (device)
            {
                var current = (await _repo.UrzadzeniaZWersjaAsync()).FirstOrDefault(x => x.Urzadzenie.Id == r.ObjectId);
                if (current is null) return OperationResult.Failure("not_found", "Device does not exist.");
                kindId = current.Urzadzenie.RodzajId;
            }
            else
            {
                if ((await _repo.ZestawyAsync()).All(z => z.Id != r.ObjectId))
                    return OperationResult.Failure("not_found", "Set does not exist.");
                kindId = await _repo.RodzajZestawuIdAsync();
            }

            var definitions = (await _repo.DefinicjeAsync()).ToDictionary(d => d.Id);
            var options = await _repo.OpcjeAsync();
            var units = await _repo.JednostkiParametrowAsync();
            var allowed =
                kindId is { } k
                    ? await _repo.ParametryRodzajuAsync(k)
                    : null; // null = rodzaj nieznany: wszystkie parametry

            var parsed = new List<WartoscRow>();
            foreach (var input in r.Values)
            {
                if (!definitions.TryGetValue(input.ParameterId, out var def))
                    return OperationResult.Failure("invalid", $"Unknown parameter {input.ParameterId}.");

                if (def.Rola is not null)
                    return OperationResult.Failure("denied",
                        $"Parameter '{def.Nazwa}' has a system role and cannot be set by extensions.");

                if (allowed is not null && !allowed.Contains(def.Id))
                    return OperationResult.Failure("invalid",
                        $"Parameter '{def.Nazwa}' is not assigned to the kind of this object.");

                var (row, error) = ParseValue(def, input, options, units);
                if (error is not null) return OperationResult.Failure("invalid", $"{def.Nazwa}: {error}");
                parsed.Add(row!);
            }

            var before = await _repo.WartosciAsync(r.ObjectId, device, kindId);
            await _repo.UstawWartosciParametrowAsync(r.ObjectId, device, parsed);

            var changes = new List<Zmiana>();
            foreach (var row in parsed)
            {
                var old = before.FirstOrDefault(b => b.ParametrId == row.ParametrId)
                          ?? new WartoscRow(row.ParametrId, row.Nazwa, row.Typ, null, null, null, null, null, null,
                              null);

                var was = Formatowanie.Wartosc(old, options, units);
                var now = Formatowanie.Wartosc(row, options, units);
                if (was != now) changes.Add(new Zmiana(row.Nazwa, was == "—" ? null : was, now == "—" ? null : now));
            }

            await _rejestr.ZglosAsync(r.ObjectId, "zmiana", changes, extensionId);

            AfterWrite?.Invoke(device ? "devices" : "sets", r.ObjectId);
            return OperationResult.Ok(r.ObjectId);
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }

    private static (WartoscRow? Row, string? Error) ParseValue(
        DefinicjaParametru def, ParameterValueInput input, IReadOnlyList<OpcjaParametru> options,
        IReadOnlyList<JednostkaParametru> units)
    {
        var inv = CultureInfo.InvariantCulture;
        var empty = new WartoscRow(def.Id, def.Nazwa, def.Typ, null, null, null, null, null, null, null)
            { Wielokrotny = def.Wielokrotny };

        var values = (input.Values ?? Array.Empty<string>()).Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim()).ToList();
        if (values.Count == 0) return (empty, null); // wyczyszczenie wartości

        if (def.Typ != TypParametru.Wybor && values.Count > 1) return (null, "only one value is allowed.");

        switch (def.Typ)
        {
            case TypParametru.Tekst:
                return (empty with { Tekst = values[0] }, null);

            case TypParametru.Liczba:
            {
                if (!decimal.TryParse(values[0], NumberStyles.Float, inv, out var number))
                    return (null, "expected a number like 12.5.");

                var symbol = input.Unit ?? def.JednostkaDomyslna;
                var unit = symbol is null
                    ? null
                    : units.FirstOrDefault(j =>
                        j.ParametrId == def.Id && string.Equals(j.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
                if (symbol is not null && unit is null)
                    return (null, $"unit '{symbol}' is not allowed for this parameter.");

                return (empty with { Liczba = number, JednostkaId = unit?.JednostkaId }, null);
            }

            case TypParametru.Pojemnosc:
                return long.TryParse(values[0], NumberStyles.None, inv, out var bytes)
                    ? (empty with { Bajty = bytes }, null)
                    : (null, "expected a number of bytes.");

            case TypParametru.TakNie:
                return bool.TryParse(values[0], out var flag)
                    ? (empty with { Bool = flag }, null)
                    : (null, "expected true or false.");

            case TypParametru.Data:
                return DateOnly.TryParseExact(values[0], "yyyy-MM-dd", inv, DateTimeStyles.None, out var date)
                    ? (empty with { Data = date }, null)
                    : (null, "expected a date like 2026-11-15.");

            case TypParametru.Wybor:
            {
                if (!def.Wielokrotny && values.Count > 1) return (null, "only one option is allowed.");

                var ids = new List<long>();
                foreach (var value in values)
                {
                    var option = options.FirstOrDefault(o =>
                        o.ParametrId == def.Id && string.Equals(o.Wartosc, value, StringComparison.OrdinalIgnoreCase));
                    if (option is null) return (null, $"unknown option '{value}'.");
                    if (!ids.Contains(option.Id)) ids.Add(option.Id);
                }

                return (empty with { OpcjaId = ids[0], OpcjeIds = ids }, null);
            }

            default:
                return (null, "unsupported parameter type.");
        }
    }

    public async Task<OperationResult> DeleteDeviceAsync(string extensionId, DeleteDeviceRequest r)
    {
        try
        {
            var current = (await _repo.UrzadzeniaZWersjaAsync()).FirstOrDefault(x => x.Urzadzenie.Id == r.DeviceId);
            if (current is null) return OperationResult.Failure("not_found", "Device does not exist.");
            if (current.Wersja != r.ExpectedVersion)
                return OperationResult.Failure("conflict", "The record was changed by someone else.");

            // jedna rekordowa operacja: migawka do archiwum + DELETE w jednej transakcji
            var reason = r.Reason is { Length: > 500 } ? r.Reason[..500] : r.Reason;
            if (!await _repo.ArchiwizujIUsunUrzadzenieAsync(r.DeviceId, r.ExpectedVersion, extensionId, reason))
                return OperationResult.Failure("conflict", "The record was changed by someone else.");

            AfterWrite?.Invoke("devices", null);
            return OperationResult.Ok(r.DeviceId);
        }
        catch (PostgresException ex)
        {
            return OperationResult.Failure("db_error", ex.MessageText);
        }
    }
}