using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.SDK;

namespace EwidencjaHomeLab.Extensions.Sample.Barcode;

/// <summary>
/// Device Barcode: pierwsza kolumna tabeli Urządzenia z kodem kreskowym CODE_128 z ID urządzenia.
/// Uprawnienia: tylko odczyt urządzeń i rejestracja kolumny. Rozszerzenie nic nie rysuje: podaje deklarację,
/// a kontrolkę (kod + tekst ID pod kodem) tworzy host.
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
    }

    public Task ShutdownAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}