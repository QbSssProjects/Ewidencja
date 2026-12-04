namespace EwidencjaHomeLab.Extensions.Contracts;

/// <summary>
/// Uprawnienia API 1.1. Manifest może prosić tylko o te z listy <see cref="Supported"/>; resztę (np. system.*,
/// zapis zestawów, instalacja/odinstalowanie) host odrzuca. Uprawnienia administracyjne zostają po stronie hosta.
/// </summary>
public static class Permissions
{
    public const string DevicesRead = "database.devices.read";
    public const string DevicesCreate = "database.devices.create";
    public const string DevicesUpdate = "database.devices.update";
    public const string DevicesDelete = "database.devices.delete"; // usunięcie z archiwizacją (bez trwałego DELETE)
    public const string SetsRead = "database.sets.read";
    public const string UiDevicesColumnsRegister = "ui.devices.columns.register";
    public const string UiDevicesRowsRead = "ui.devices.rows.read";

    // API 1.1
    public const string UiTabsRegister = "ui.tabs.register";
    public const string UiTabsRemove = "ui.tabs.remove";
    public const string ExtensionSchemaRead = "database.extension-schema.read";
    public const string ExtensionSchemaMigrate = "database.extension-schema.migrate";
    public const string ExtensionSchemaDelete = "database.extension-schema.delete";
    public const string ExtensionDataRead = "database.extension-data.read";
    public const string ExtensionDataWrite = "database.extension-data.write";
    public const string CoreSchemaContribute = "database.core-schema.contribute";
    public const string CoreSchemaRead = "database.core-schema.read";
    public const string LifecycleRequest = "extensions.lifecycle.request";
    public const string UiActionsRegister = "ui.actions.register";
    public const string FilesRead = "files.read";
    public const string FilesWrite = "files.write";

    public static readonly IReadOnlyList<string> Supported = new[]
    {
        DevicesRead, DevicesCreate, DevicesUpdate, DevicesDelete, SetsRead, UiDevicesColumnsRegister, UiDevicesRowsRead,
        UiTabsRegister, UiTabsRemove, ExtensionSchemaRead, ExtensionSchemaMigrate, ExtensionSchemaDelete,
        ExtensionDataRead, ExtensionDataWrite, CoreSchemaContribute, CoreSchemaRead, LifecycleRequest,
        UiActionsRegister, FilesRead, FilesWrite
    };

    /// <summary>
    /// Uprawnienia, które host rozpoznaje, ale w tej wersji nie przyznaje nigdy (decyzja architektoniczna nr 7:
    /// rozszerzenia mają wyłącznie własne schematy; zmiany w Core i cykl życia zostają przy hoście).
    /// </summary>
    public static readonly IReadOnlyList<string> NeverGranted = new[] { CoreSchemaContribute, LifecycleRequest };

    public static bool IsSupported(string? permission)
    {
        return permission is not null && Supported.Contains(permission);
    }
}