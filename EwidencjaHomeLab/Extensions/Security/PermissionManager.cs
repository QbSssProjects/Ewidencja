using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.Security;

/// <summary>Decyzje użytkownika o jednym rozszerzeniu. Wyłącznie host je zapisuje; manifest ich nie nadaje.</summary>
public sealed class ExtensionGrant
{
    public string ExtensionId { get; set; } = "";
    public bool Enabled { get; set; }

    /// <summary>SHA-256 zatwierdzonego pliku wejściowego. Zmiana pliku unieważnia zgodę.</summary>
    public string? ApprovedSha256 { get; set; }

    public List<string> Granted { get; set; } = new();

    /// <summary>Gdy true (domyślnie), tworzenie i zmiana danych wymagają potwierdzenia użytkownika. Usuwanie zawsze.</summary>
    public bool ConfirmWrites { get; set; } = true;

    /// <summary>Rozszerzenie wbudowane, które użytkownik odinstalował (plików programu nie usuwamy, tylko je ukrywamy).</summary>
    public bool Hidden { get; set; }
}

/// <summary>
/// Uprawnienia przyznane przez użytkownika. Brama sprawdza je przy KAŻDYM żądaniu, więc odebranie uprawnienia
/// działa natychmiast, także dla już uruchomionego rozszerzenia.
/// </summary>
internal sealed class PermissionManager
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly object _lock = new();
    private readonly Dictionary<string, ExtensionGrant> _grants;

    public PermissionManager()
    {
        StorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Inwentarz", "extensions.json");
        _grants = Load();
    }

    public string StorePath { get; }

    /// <summary>Zmieniono zgody (włączenie, uprawnienia). Argument: id rozszerzenia.</summary>
    public event Action<string>? Changed;

    public ExtensionGrant Get(string extensionId)
    {
        lock (_lock)
        {
            return _grants.TryGetValue(extensionId, out var g) ? g : new ExtensionGrant { ExtensionId = extensionId };
        }
    }

    public bool IsGranted(string extensionId, string permission)
    {
        lock (_lock)
        {
            return _grants.TryGetValue(extensionId, out var g) && g.Enabled && !g.Hidden &&
                   g.Granted.Contains(permission) &&
                   !Permissions.NeverGranted.Contains(permission);
        }
    }

    public bool ConfirmWrites(string extensionId)
    {
        return Get(extensionId).ConfirmWrites;
    }

    public bool IsApproved(string extensionId, string sha256)
    {
        return Get(extensionId).ApprovedSha256 is { } approved &&
               string.Equals(approved, sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Zatwierdzenie pakietu: zapamiętuje hash i przyznaje wskazane uprawnienia.</summary>
    public void Approve(string extensionId, string sha256, IEnumerable<string> permissions)
    {
        Update(extensionId, g =>
        {
            g.ApprovedSha256 = sha256;
            g.Hidden = false;
            // manifest tylko prosi; uprawnień spoza katalogu i tych, których host nie przyznaje w tej wersji, nie zapisujemy
            g.Granted = permissions.Where(p => Permissions.IsSupported(p) && !Permissions.NeverGranted.Contains(p))
                .Distinct().ToList();
        });
    }

    public void SetEnabled(string extensionId, bool enabled)
    {
        Update(extensionId, g => g.Enabled = enabled);
    }

    public void SetPermission(string extensionId, string permission, bool granted)
    {
        Update(extensionId, g =>
        {
            g.Granted.Remove(permission);
            if (granted && Permissions.IsSupported(permission) && !Permissions.NeverGranted.Contains(permission))
                g.Granted.Add(permission);
        });
    }

    public void SetHidden(string extensionId, bool hidden)
    {
        Update(extensionId, g =>
        {
            g.Hidden = hidden;
            if (hidden) g.Enabled = false;
        });
    }

    /// <summary>Odinstalowanie: zapomina zgody, hash i uprawnienia (ponowna instalacja wymaga ponownej zgody).</summary>
    public void Forget(string extensionId, bool keepHiddenMarker)
    {
        lock (_lock)
        {
            if (keepHiddenMarker)
                _grants[extensionId] = new ExtensionGrant { ExtensionId = extensionId, Hidden = true };
            else _grants.Remove(extensionId);
            Save();
        }

        Changed?.Invoke(extensionId);
    }

    private void Update(string extensionId, Action<ExtensionGrant> change)
    {
        lock (_lock)
        {
            if (!_grants.TryGetValue(extensionId, out var g))
                _grants[extensionId] = g = new ExtensionGrant { ExtensionId = extensionId };

            change(g);
            Save();
        }

        Changed?.Invoke(extensionId);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(_grants.Values.ToList(), Json));
        }
        catch
        {
            // brak zapisu = decyzja obowiązuje do zamknięcia aplikacji
        }
    }

    private Dictionary<string, ExtensionGrant> Load()
    {
        try
        {
            if (File.Exists(StorePath))
                return (JsonSerializer.Deserialize<List<ExtensionGrant>>(File.ReadAllText(StorePath)) ??
                        new List<ExtensionGrant>())
                    .ToDictionary(g => g.ExtensionId);
        }
        catch
        {
            // uszkodzony plik = brak zgód (bezpieczniejszy kierunek błędu)
        }

        return new Dictionary<string, ExtensionGrant>();
    }
}