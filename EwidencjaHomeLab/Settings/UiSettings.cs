using System.Text.Json;

namespace EwidencjaHomeLab.Settings;

/// <summary>Ustawienia interfejsu (osobno od danych połączenia z bazą).</summary>
public sealed class UiSettings
{
    public string Jezyk { get; set; } = "";
}

public sealed class UiSettingsStore
{
    private static readonly JsonSerializerOptions Opcje = new() { WriteIndented = true };

    /// <summary>Windows: %APPDATA%\Inwentarz\ui.json, Linux: ~/.config/Inwentarz/ui.json.</summary>
    public string Sciezka { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Inwentarz", "ui.json");

    public UiSettings Load()
    {
        try
        {
            if (File.Exists(Sciezka))
                return JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(Sciezka)) ?? new UiSettings();
        }
        catch
        {
            // uszkodzony plik -> ustawienia domyślne
        }

        return new UiSettings();
    }

    public void Save(UiSettings ustawienia)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Sciezka)!);
            File.WriteAllText(Sciezka, JsonSerializer.Serialize(ustawienia, Opcje));
        }
        catch
        {
            // brak możliwości zapisu nie powinien psuć pracy aplikacji
        }
    }
}