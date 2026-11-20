using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.SDK;

namespace EwidencjaHomeLab.Extensions.Sample.Barcode;

/// <summary>
/// Device Barcode: pierwsza kolumna tabeli Urządzenia z kodem kreskowym CODE_128 z ID urządzenia oraz zakładka
/// „Etykiety” z historią wydruków przechowywaną we własnym schemacie ext_device_barcode.
/// Rozszerzenie nic nie rysuje i nie wysyła SQL: podaje deklaracje, a kontrolki i DDL tworzy host.
/// </summary>
public sealed class DeviceBarcodeExtension : IExtension
{
    public string Id => "qbsss.device-barcode";

    public async Task InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        var devices = await context.Data.GetDevicesAsync(cancellationToken);
        context.Logger.Information($"Retrieved {devices.Count} devices.");

        await context.UI.Grid.RegisterColumnAsync(new GridColumnDefinition(
                Id: "device-barcode",
                Header: "Kod kreskowy",
                Position: "first",
                Width: 220,
                Source: new ColumnSource("property", "Id"),
                Renderer: new ColumnRenderer(CellRenderer.Barcode, "CODE_128", Height: 48, ShowText: true)),
            cancellationToken);

        // Schemat: host zna migracje z manifestu; rozszerzenie może jedynie poprosić o ich wykonanie (użytkownik decyduje).
        var state = await context.Schema.GetSchemaStateAsync(cancellationToken);
        foreach (var migrationId in state.PendingMigrations)
        {
            var result = await context.Schema.RequestMigrationAsync(migrationId, cancellationToken);
            if (!result.Success)
            {
                context.Logger.Warning($"Migration {migrationId} not applied: {result.Error}");
                return; // bez schematu działa tylko kolumna z kodem
            }
        }

        await context.UI.Tabs.RegisterTabAsync(new ExtensionTabDefinition(
            "device-barcode.history", "Etykiety", "barcode", 100, "data-table", "table:label_prints"), cancellationToken);

        var rows = await context.Storage.ListAsync("label_prints", 1, 0, cancellationToken);
        if (rows.Rows.Count == 0 && devices.Count > 0)
        {
            await context.Storage.InsertAsync("label_prints", new Dictionary<string, JsonElement>
            {
                ["device_id"] = JsonSerializer.SerializeToElement(devices[0].Id),
                ["note"] = JsonSerializer.SerializeToElement("Pierwsze uruchomienie rozszerzenia")
            }, cancellationToken);
        }
    }

    public Task ShutdownAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
