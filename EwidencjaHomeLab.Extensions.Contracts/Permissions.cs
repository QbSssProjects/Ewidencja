namespace EwidencjaHomeLab.Extensions.Contracts;

/// <summary>
/// Uprawnienia API 1.0. Manifest może prosić tylko o te z listy <see cref="Supported"/>; resztę (np. system.*,
/// zapis zestawów) host odrzuca przy instalacji. Zasoby systemowe celowo nie mają odpowiednika w SDK.
/// </summary>
public static class Permissions
{
    public const string DevicesRead = "database.devices.read";
    public const string DevicesCreate = "database.devices.create";
    public const string DevicesUpdate = "database.devices.update";
    public const string DevicesDelete = "database.devices.delete";   // usunięcie z archiwizacją (bez trwałego DELETE)
    public const string SetsRead = "database.sets.read";
    public const string UiDevicesColumnsRegister = "ui.devices.columns.register";
    public const string UiDevicesRowsRead = "ui.devices.rows.read";
    public const string UiDevicesActionsRegister = "ui.devices.actions.register";   // przyciski akcji obok istniejących
    public const string FilesExport = "files.export";                 // zapis pliku w miejscu wskazanym przez użytkownika (okno zapisu)
    public const string FilesExportFolder = "files.export.folder";   // zapis bez pytania, wyłącznie do folderu eksportów rozszerzenia
    public const string KindsRead = "database.kinds.read";
    public const string ParametersRead = "database.parameters.read";   // definicje parametrów i ich wartości przy urządzeniach
    public const string SetsCreate = "database.sets.create";
    public const string SetsUpdate = "database.sets.update";
    public const string SetsDelete = "database.sets.delete";       // z archiwizacją; tylko puste zestawy
    public const string ParametersWrite = "database.parameters.write";   // wartości parametrów urządzeń i zestawów (wymaga też *.update obiektu)
    
    
    public static readonly IReadOnlyList<string> Supported = new[]
    {
        DevicesRead, DevicesCreate, DevicesUpdate, DevicesDelete, SetsRead, SetsCreate, SetsUpdate, SetsDelete,
        KindsRead, ParametersRead, ParametersWrite,
        UiDevicesColumnsRegister, UiDevicesRowsRead,
        UiDevicesActionsRegister, FilesExport, FilesExportFolder
    };

    public static bool IsSupported(string? permission) => permission is not null && Supported.Contains(permission);
}