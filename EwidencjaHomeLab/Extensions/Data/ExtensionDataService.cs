using System.Text.Json;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Models;
using YBNpgsql;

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

    private static DeviceDto ToDto(UrzadzenieZWersja x)
    {
        return new DeviceDto(
            x.Urzadzenie.Id, x.Urzadzenie.Nazwa, x.Urzadzenie.Producent, x.Urzadzenie.Model, x.Urzadzenie.NumerSeryjny,
            x.Urzadzenie.ZestawId, x.Urzadzenie.RodzajId, x.Urzadzenie.RodzajNazwa, x.Wersja);
    }

    private static string? Nz(string? s)
    {
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    public async Task<IReadOnlyList<DeviceDto>> ListDevicesAsync()
    {
        return (await _repo.UrzadzeniaZWersjaAsync()).Select(ToDto).ToList();
    }

    public async Task<DeviceDto?> GetDeviceAsync(string id)
    {
        return (await _repo.UrzadzeniaZWersjaAsync()).Where(x => x.Urzadzenie.Id == id).Select(ToDto).FirstOrDefault();
    }

    public async Task<IReadOnlyList<SetDto>> ListSetsAsync()
    {
        return (await _repo.ZestawyAsync()).Select(z => new SetDto(z.Id, z.Nazwa, z.Opis)).ToList();
    }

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

            string? Text(string key, string? now)
            {
                return ch.TryGetValue(key, out var e)
                    ? e.ValueKind == JsonValueKind.Null ? null : Nz(e.GetString())
                    : now;
            }

            var name = Text("Name", s.Nazwa) ?? s.Nazwa;
            var manufacturer = Text("Manufacturer", s.Producent);
            var model = Text("Model", s.Model);
            var serial = Text("SerialNumber", s.NumerSeryjny);
            var setId = Text("SetId", s.ZestawId);
            var kindId = ch.TryGetValue("KindId", out var k)
                ? k.ValueKind == JsonValueKind.Null ? (long?)null : k.GetInt64()
                : s.RodzajId;

            // warunkowy UPDATE: 0 wierszy = ktoś zmienił rekord między odczytem a zapisem
            var rows = await _repo.ZapiszUrzadzenieWarunkowoAsync(
                r.DeviceId, r.ExpectedVersion, name, manufacturer, model, serial, setId, kindId);
            if (rows == 0) return OperationResult.Failure("conflict", "The record was changed by someone else.");

            // identyczny diff jak z formularza aplikacji, podpisany identyfikatorem addonu
            var kinds = await _repo.RodzajeAsync(false);
            var sets = await _repo.ZestawyAsync();

            string? Kind(long? id)
            {
                return id is null ? null : kinds.FirstOrDefault(x => x.Id == id)?.Nazwa;
            }

            string? Set(string? id)
            {
                return id is null ? null : sets.FirstOrDefault(x => x.Id == id)?.Etykieta ?? id;
            }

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